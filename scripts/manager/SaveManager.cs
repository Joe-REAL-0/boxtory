#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

/// <summary>JSON DTO for an item instance.</summary>
public sealed class ItemSaveData
{
	public string Id { get; set; } = string.Empty;
}

public sealed class BufferSlotSaveData
{
	public string ItemId { get; set; } = string.Empty;
	public int Count { get; set; }
}

/// <summary>JSON DTO for a placed building and all of its operational buffers/configuration.</summary>
public sealed class BuildingSaveData
{
	public BuildingKind Kind { get; set; }
	public int Variant { get; set; }
	public int CellX { get; set; }
	public int CellY { get; set; }
	public int Rotation { get; set; }
	public bool Mirrored { get; set; }

	public int RemainingStock { get; set; }
	public double ProcessingElapsedSeconds { get; set; }
	public double ProcessingDurationSeconds { get; set; }
	public bool IsProducing { get; set; }

	public List<ItemSaveData> InputBuffer { get; set; } = new();
	public List<ItemSaveData> OutputBuffer { get; set; } = new();
	public BufferSlotSaveData?[]? InputSlots { get; set; }
	public BufferSlotSaveData?[]? OutputSlots { get; set; }
	public int ProcessingSlot { get; set; }
	public ItemSaveData?[] BeltInputs { get; set; } = Array.Empty<ItemSaveData?>();
	public ItemSaveData?[] CrossingInputs { get; set; } = Array.Empty<ItemSaveData?>();
	public ItemSaveData?[] CrossingOutputs { get; set; } = Array.Empty<ItemSaveData?>();

	public int? PriorityOutputPort { get; set; }
	public int NextInputPort { get; set; }
	public int NextSplitterOutputPort { get; set; }

	public Dictionary<string, int> Inventory { get; set; } = new();
	public Dictionary<string, int>? NextOutputByItem { get; set; }
	public string?[] OutputFilters { get; set; } = Array.Empty<string?>();
	public string? PurchaseItemId { get; set; }
	public string? BlueprintId { get; set; }
	public MachineState? Machine { get; set; }
	public ProcessingStageSaveData? Processing { get; set; }
	public BoxInstanceSaveData? Box { get; set; }
	public List<List<ItemSaveData>>? BoxInputs { get; set; }
	public ItemSaveData?[]? BoxOutputs { get; set; }
	public int PendingBoxSaleIncome { get; set; }
}

public sealed class BoxInstanceSaveData
{
	public int Version { get; set; }
	public string Revision { get; set; } = "";
	public Dictionary<string, BuildingSaveData> Devices { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>JSON DTO for an in-flight item shipment between two buildings.</summary>
public sealed class InFlightDeliverySaveData
{
	public int SenderX { get; set; }
	public int SenderY { get; set; }
	public int SenderPort { get; set; }
	public string? SenderDevice { get; set; }
	public int ReceiverX { get; set; }
	public int ReceiverY { get; set; }
	public int ReceiverInputPort { get; set; }
	public string? ReceiverDevice { get; set; }
	public ItemSaveData Item { get; set; } = new();
	public double RemainingArrivalSeconds { get; set; }
	public double TravelSeconds { get; set; }
	public long Sequence { get; set; }
}

/// <summary>JSON DTO for the factory board simulation world.</summary>
public sealed class FactoryWorldSaveData
{
	public int Width { get; set; } = FactoryWorld.DefaultWidth;
	public int Height { get; set; } = FactoryWorld.DefaultHeight;
	public int Money { get; set; } = FactoryWorld.StartingMoney;
	public int Earned { get; set; }
	public double WorldTime { get; set; }
	public double RemainingToNextTickSeconds { get; set; } = GameManager.DefaultTickDurationSeconds;
	public List<BuildingSaveData> Buildings { get; set; } = new();
	public List<InFlightDeliverySaveData> InFlightDeliveries { get; set; } = new();
}

/// <summary>Complete JSON document written per save slot (1..3).</summary>
public sealed class GameSaveDocument
{
	public int Version { get; set; } = SaveManager.CurrentSaveVersion;
	public int SlotIndex { get; set; } = 1;
	public string SaveName { get; set; } = "存档 01";
	public string SavedAtIso { get; set; } = string.Empty;
	public double PlayTimeSeconds { get; set; }
	public double TickDurationSeconds { get; set; } = GameManager.DefaultTickDurationSeconds;
	public double TravelDurationSeconds { get; set; } = GameManager.DefaultTravelDurationSeconds;
	public FactoryWorldSaveData World { get; set; } = new();
}

/// <summary>Lightweight summary for save slot cards in the save selection UI.</summary>
public sealed record SaveSlotSummary(
	int SlotIndex,
	bool Exists,
	string SaveName,
	string SavedAtDisplay,
	int Funds,
	int TotalEarned,
	double PlayTimeSeconds,
	int BuildingCount,
	bool IsCorrupted = false);

/// <summary>
/// Global save/load manager supporting up to 3 JSON save slots in user://saves/.
/// </summary>
public partial class SaveManager : Node
{
	public const int MaxSlots = 3;
	public const int CurrentSaveVersion = 3;

	public static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	private static SaveManager? _instance;
	public static SaveManager Instance => _instance ??= CreateFallbackInstance();

	public event Action<int>? SlotSaved;
	public event Action<int>? SlotDeleted;

	private string _customSaveDirectory = string.Empty;

	/// <summary>Allows tests to redirect saves to an isolated directory; empty uses user://saves.</summary>
	public string SaveDirectoryPath
	{
		get => string.IsNullOrEmpty(_customSaveDirectory)
			? ProjectSettings.GlobalizePath("user://saves")
			: _customSaveDirectory;
		set => _customSaveDirectory = value ?? string.Empty;
	}

	private static SaveManager CreateFallbackInstance()
	{
		var fallback = new SaveManager();
		_instance = fallback;
		return fallback;
	}

	public override void _EnterTree() => _instance = this;

	public override void _ExitTree()
	{
		if (_instance == this) _instance = null;
	}

	public static void ValidateSlot(int slotIndex)
	{
		if (slotIndex is < 1 or > MaxSlots)
			throw new ArgumentOutOfRangeException(nameof(slotIndex), $"Save slot must be between 1 and {MaxSlots}.");
	}

	public string GetSlotFilePath(int slotIndex)
	{
		ValidateSlot(slotIndex);
		return Path.Combine(SaveDirectoryPath, $"save_slot_{slotIndex}.json");
	}

	public bool HasSave(int slotIndex)
	{
		ValidateSlot(slotIndex);
		return File.Exists(GetSlotFilePath(slotIndex));
	}

	/// <summary>Saves the active game session in GameManager into the specified slot (1..3).</summary>
	public bool SaveCurrentGame(int? slotOverride = null, string? saveNameOverride = null)
	{
		var gm = GameManager.Instance;
		if (gm.ActiveWorld == null) return false;
		int slot = slotOverride ?? gm.CurrentSaveSlot;
		ValidateSlot(slot);
		string name = saveNameOverride ?? gm.CurrentSaveName;
		return SaveWorld(slot, gm.ActiveWorld, name, gm.PlayTimeSeconds, gm.TickDurationSeconds, gm.TravelDurationSeconds);
	}

	/// <summary>Serializes a FactoryWorld and game metadata to JSON in slot 1..3.</summary>
	public bool SaveWorld(
		int slotIndex,
		FactoryWorld world,
		string? saveName = null,
		double playTimeSeconds = 0.0,
		double? tickDurationSeconds = null,
		double? travelDurationSeconds = null)
	{
		ValidateSlot(slotIndex);
		if (world == null) throw new ArgumentNullException(nameof(world));

		var gm = GameManager.Instance;
		var doc = new GameSaveDocument
		{
			Version = CurrentSaveVersion,
			SlotIndex = slotIndex,
			SaveName = string.IsNullOrWhiteSpace(saveName) ? $"存档 {slotIndex:00}" : saveName.Trim(),
			SavedAtIso = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss"),
			PlayTimeSeconds = Math.Max(0.0, playTimeSeconds),
			TickDurationSeconds = tickDurationSeconds ?? gm.TickDurationSeconds,
			TravelDurationSeconds = travelDurationSeconds ?? gm.TravelDurationSeconds,
			World = world.Serialize()
		};

		string dir = SaveDirectoryPath;
		Directory.CreateDirectory(dir);
		string path = GetSlotFilePath(slotIndex);
		string tempPath = path + ".tmp";

		string json = JsonSerializer.Serialize(doc, JsonOptions);
		File.WriteAllText(tempPath, json);
		File.Move(tempPath, path, overwrite: true);

		SlotSaved?.Invoke(slotIndex);
		return true;
	}

	/// <summary>Reads and deserializes a GameSaveDocument from slot 1..3 without mutating GameManager.</summary>
	public GameSaveDocument? ReadSaveDocument(int slotIndex)
	{
		ValidateSlot(slotIndex);
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path)) return null;
		string json = File.ReadAllText(path);
		return JsonSerializer.Deserialize<GameSaveDocument>(json, JsonOptions);
	}

	/// <summary>Loads slot 1..3, reconstructs FactoryWorld, and attaches it to GameManager.</summary>
	public bool TryLoadGame(int slotIndex, out FactoryWorld? world)
	{
		ValidateSlot(slotIndex);
		world = null;
		try
		{
			var doc = ReadSaveDocument(slotIndex);
			if (doc?.World == null) return false;

			var gm = GameManager.Instance;
			if (doc.TickDurationSeconds > 0)
				gm.TickDurationSeconds = doc.TickDurationSeconds;
			if (doc.TravelDurationSeconds > 0)
				gm.TravelDurationSeconds = doc.TravelDurationSeconds;

			world = FactoryWorld.Deserialize(doc.World, bindToGameManager: true);
			gm.AttachLoadedSession(slotIndex, doc.SaveName, doc.PlayTimeSeconds, world);
			return true;
		}
		catch (Exception ex)
		{
			GD.PushError($"Failed to load save slot {slotIndex}: {ex}");
			world = null;
			return false;
		}
	}

	public bool DeleteSave(int slotIndex)
	{
		ValidateSlot(slotIndex);
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path)) return false;
		File.Delete(path);
		SlotDeleted?.Invoke(slotIndex);
		return true;
	}

	public SaveSlotSummary GetSlotSummary(int slotIndex)
	{
		ValidateSlot(slotIndex);
		string defaultName = $"存档 {slotIndex:00}";
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path))
			return new SaveSlotSummary(slotIndex, false, defaultName, "空槽位", 0, 0, 0.0, 0);

		try
		{
			var doc = ReadSaveDocument(slotIndex);
			if (doc?.World == null)
				return new SaveSlotSummary(slotIndex, false, defaultName, "存档损坏", 0, 0, 0.0, 0, IsCorrupted: true);

			return new SaveSlotSummary(
				slotIndex,
				true,
				string.IsNullOrWhiteSpace(doc.SaveName) ? defaultName : doc.SaveName,
				string.IsNullOrWhiteSpace(doc.SavedAtIso) ? "未知时间" : doc.SavedAtIso,
				doc.World.Money,
				doc.World.Earned,
				doc.PlayTimeSeconds,
				doc.World.Buildings.Count);
		}
		catch
		{
			return new SaveSlotSummary(slotIndex, false, defaultName, "存档损坏", 0, 0, 0.0, 0, IsCorrupted: true);
		}
	}

	public IReadOnlyList<SaveSlotSummary> GetAllSlotSummaries()
	{
		var list = new SaveSlotSummary[MaxSlots];
		for (int i = 0; i < MaxSlots; i++)
			list[i] = GetSlotSummary(i + 1);
		return list;
	}
}
