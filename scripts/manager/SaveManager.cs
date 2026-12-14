#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Godot;

/// <summary>JSON DTO for an item instance.</summary>
public sealed class ItemSaveData
{
	public string Id { get; set; } = string.Empty;
	public int PackingLevel { get; set; }
}

public sealed class BufferSlotSaveData
{
	public string ItemId { get; set; } = string.Empty;
	public int PackingLevel { get; set; }
	public int Count { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? WarehouseSourceSlot { get; set; }
}

/// <summary>JSON DTO for a placed building and all of its operational buffers/configuration.</summary>
public sealed class BuildingSaveData
{
	// Version 4 records moving A separately and only in-flight deliveries own dispatched B.
	internal const int CurrentBeltMotionVersion = 4;

	public BuildingKind Kind { get; set; }
	public int Variant { get; set; }
	public int CellX { get; set; }
	public int CellY { get; set; }
	public int Rotation { get; set; }
	public bool Mirrored { get; set; }

	public int RemainingStock { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public long SourceOutputReadyTick { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double ProcessingElapsedSeconds { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double ProcessingDurationSeconds { get; set; }
	public bool IsProducing { get; set; }

	public List<ItemSaveData> InputBuffer { get; set; } = new();
	public List<ItemSaveData> OutputBuffer { get; set; } = new();
	public BufferSlotSaveData?[]? InputSlots { get; set; }
	public BufferSlotSaveData?[]? OutputSlots { get; set; }
	public int ProcessingSlot { get; set; }
	public ItemSaveData?[] BeltInputs { get; set; } = Array.Empty<ItemSaveData?>();
	public ItemSaveData?[] CrossingInputs { get; set; } = Array.Empty<ItemSaveData?>();
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ItemSaveData?[]? BeltOutputs { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ItemSaveData? BeltMovingItem { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long[]? BeltInputReadyTicks { get; set; } // Legacy directional intake timing.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public long BeltAReadyTick { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int BeltNextInput { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int BeltMotionVersion { get; set; }
	public int BeltIntakePort { get; set; } = -1;
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ItemSaveData?[]? SplitterOutputs { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public JunctionMotionSaveData?[]? JunctionMotions { get; set; }
	public ItemSaveData?[] CrossingOutputs { get; set; } = Array.Empty<ItemSaveData?>();

	public int? PriorityOutputPort { get; set; }
	public int DisabledOutputMask { get; set; }
	public bool LogisticsInputOnly { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int NextInputPort { get; set; } // Legacy belt round-robin state.
	public int NextSplitterOutputPort { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Dictionary<string, int>? Inventory { get; set; } // Legacy warehouse stock.
	public Dictionary<string, int>? NextOutputByItem { get; set; }
	public string?[] OutputFilters { get; set; } = Array.Empty<string?>();
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string[]?[]? OutputAllowlists { get; set; }
	public string? SelectedRecipeId { get; set; }
	public string?[]? InputSlotFilters { get; set; }
	public string? PurchaseItemId { get; set; }
	public string? BlueprintId { get; set; }
	public MachineState? Machine { get; set; }
	public ProcessingStageSaveData? Processing { get; set; }
	public BoxInstanceSaveData? Box { get; set; }
	public List<List<ItemSaveData>>? BoxInputs { get; set; }
	public ItemSaveData?[]? BoxOutputs { get; set; }
	public int PendingBoxSaleIncome { get; set; }
	public bool PendingPurchase { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? PendingPurchasePrice { get; set; }
}

public sealed record JunctionMotionSaveData(ItemSaveData Item, long ReadyTick);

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
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? WarehouseSourceSlot { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? WarehouseDestinationSlot { get; set; }
	public ItemSaveData Item { get; set; } = new();
	public int? RemainingArrivalTicks { get; set; }
	public int? TravelTicks { get; set; }
	public long Sequence { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public float DockDistance { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double RemainingArrivalSeconds { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double TravelSeconds { get; set; }
}

public sealed class DockMotionSaveData
{
	public int SenderX { get; set; }
	public int SenderY { get; set; }
	public string? SenderDevice { get; set; }
	public int SenderPort { get; set; }
	public string ItemId { get; set; } = string.Empty;
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int PackingLevel { get; set; }
	public long StartTick { get; set; }
}

/// <summary>JSON DTO for the factory board simulation world.</summary>
public sealed class FactoryWorldSaveData
{
	public int Width { get; set; } = FactoryWorld.DefaultWidth;
	public int Height { get; set; } = FactoryWorld.DefaultHeight;
	public int Money { get; set; } = FactoryWorld.StartingMoney;
	public int Earned { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long? WorldTick { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double WorldTime { get; set; }
	public List<BuildingSaveData> Buildings { get; set; } = new();
	public List<InFlightDeliverySaveData> InFlightDeliveries { get; set; } = new();
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<DockMotionSaveData>? WaitingDocks { get; set; }
}

/// <summary>Complete JSON document written per save slot (1..3).</summary>
public sealed class GameSaveDocument
{
	public int Version { get; set; } = SaveManager.CurrentSaveVersion;
	public int SlotIndex { get; set; } = 1;
	public string SaveName { get; set; } = "存档 01";
	public string SavedAtIso { get; set; } = string.Empty;
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double PlayTimeSeconds { get; set; }
	private long? _playTimeTicks;
	public long PlayTimeTicks
	{
		get => _playTimeTicks ?? checked((long)Math.Round(Math.Max(0, PlayTimeSeconds) * BuildingManager.TicksPerSecond));
		set => _playTimeTicks = Math.Max(0, value);
	}
	public Dictionary<string, int> ResearchValues { get; set; } = new();
	public List<string>? UnlockedResearch { get; set; }
	public List<string>? ResearchQueue { get; set; }
	public int CurrentResearchData { get; set; }
	public PrototypeSnapshot? Prototypes { get; set; }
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
	long PlayTimeTicks,
	int BuildingCount,
	bool IsCorrupted = false);

/// <summary>
/// Global save/load manager supporting up to 3 JSON save slots.
/// </summary>
public partial class SaveManager : Node
{
	public const int MaxSlots = 3;
	public const int CurrentSaveVersion = 10;

	public static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		Converters = { new BuildingKindJsonConverter(JsonNamingPolicy.CamelCase), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	private static SaveManager? _instance;
	public static SaveManager Instance => _instance ??= CreateFallbackInstance();

	public event Action<int>? SlotSaved;
	public event Action<int>? SlotDeleted;

	private string _customSaveDirectory = string.Empty;

	/// <summary>Allows tests to redirect saves to an isolated directory.</summary>
	public string SaveDirectoryPath
	{
		get => string.IsNullOrEmpty(_customSaveDirectory)
			? ProjectSettings.GlobalizePath(GameDataPaths.SaveDirectory)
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

	// Loading an in-flight study needs the incoming research values before its world is built.
	// Keep the previous session intact if reconstruction or a new-slot write fails.
	private readonly record struct ResearchState(Dictionary<string, int> Values, List<string>? Unlocks,
		List<string>? Queue, int CurrentData)
	{
		internal static ResearchState Capture(ResearchManager research) =>
			new(research.ExportValues(), research.ExportUnlocks(), new(research.Queue), research.CurrentData);

		internal void Restore(ResearchManager research, bool applyGrants = true)
		{
			if (applyGrants) research.ImportValues(Values);
			research.ImportUnlocks(Unlocks, applyGrants);
			research.ImportQueue(Queue, CurrentData);
		}
	}

	/// <summary>Writes a fresh world before replacing the active session.</summary>
	public bool TryStartNewSavedSession(int slotIndex, string saveName)
	{
		var gm = GameManager.Instance;
		var research = ResearchManager.Instance;
		ValidateSlot(slotIndex);
		var previous = ResearchState.Capture(research);
		var previousPrototypes = PrototypeCatalog.Capture();
		PrototypeCatalog.ResetToResources();
		var world = FactoryWorld.CreateForSession(gm);
		if (!TryWriteWorld(slotIndex, world, saveName, 0))
		{
			PrototypeCatalog.Restore(previousPrototypes);
			previous.Restore(research, applyGrants: false);
			return false;
		}

		gm.AttachSession(slotIndex, saveName, 0, world);
		SlotSaved?.Invoke(slotIndex);
		return true;
	}

	/// <summary>Saves the active world under a new identity without restarting the session.</summary>
	public bool TrySaveCurrentGameAs(int slotIndex, string saveName)
	{
		var gm = GameManager.Instance;
		if (gm.ActiveWorld == null || !TryWriteWorld(slotIndex, gm.ActiveWorld, saveName, gm.PlayTimeTicks))
			return false;

		gm.SetSaveIdentity(slotIndex, saveName);
		SlotSaved?.Invoke(slotIndex);
		return true;
	}

	/// <summary>Saves the active game session to its current slot.</summary>
	public bool SaveCurrentGame()
	{
		var gm = GameManager.Instance;
		return gm.ActiveWorld != null && SaveWorld(gm.CurrentSaveSlot, gm.ActiveWorld, gm.CurrentSaveName, gm.PlayTimeTicks);
	}

	/// <summary>Serializes a FactoryWorld and game metadata to JSON in slot 1..3.</summary>
	public bool SaveWorld(
		int slotIndex,
		FactoryWorld world,
		string? saveName = null,
		long playTimeTicks = 0)
	{
		if (!TryWriteWorld(slotIndex, world, saveName, playTimeTicks))
			return false;

		SlotSaved?.Invoke(slotIndex);
		return true;
	}

	private bool TryWriteWorld(int slotIndex, FactoryWorld world, string? saveName, long playTimeTicks)
	{
		ValidateSlot(slotIndex);
		if (world == null) throw new ArgumentNullException(nameof(world));
		var research = ResearchState.Capture(ResearchManager.Instance);

		var doc = new GameSaveDocument
		{
			Version = CurrentSaveVersion,
			SlotIndex = slotIndex,
			SaveName = string.IsNullOrWhiteSpace(saveName) ? $"存档 {slotIndex:00}" : saveName.Trim(),
			SavedAtIso = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss"),
			PlayTimeTicks = Math.Max(0, playTimeTicks),
			ResearchValues = research.Values,
			UnlockedResearch = research.Unlocks,
			ResearchQueue = research.Queue,
			CurrentResearchData = research.CurrentData,
			Prototypes = PrototypeCatalog.Capture(),
			World = world.Serialize()
		};

		string? ownedTempPath = null;
		try
		{
			string path = GetSlotFilePath(slotIndex);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			using (var stream = new FileStream(tempPath, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
			{
				ownedTempPath = tempPath;
				JsonSerializer.Serialize(stream, doc, JsonOptions);
			}
			File.Move(tempPath, path, overwrite: true);
			ownedTempPath = null;
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			GD.PushWarning($"Failed to save slot {slotIndex}: {ex.Message}");
			return false;
		}
		finally
		{
			if (ownedTempPath != null)
			{
				try { File.Delete(ownedTempPath); }
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					GD.PushWarning($"Failed to remove temporary save: {ex.Message}");
				}
			}
		}
	}

	/// <summary>Reads and deserializes a GameSaveDocument from slot 1..3 without mutating GameManager.</summary>
	public GameSaveDocument? ReadSaveDocument(int slotIndex)
	{
		ValidateSlot(slotIndex);
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path)) return null;
		using var stream = File.OpenRead(path);
		using var document = JsonDocument.Parse(stream);
		var root = document.RootElement;
		if (root.TryGetProperty("version", out var version) && version.GetInt32() < 8)
		{
			var legacy = JsonNode.Parse(root.GetRawText())!.AsObject();
			UpgradeLegacyDocument(legacy);
			return legacy.Deserialize<GameSaveDocument>(JsonOptions);
		}
		return root.Deserialize<GameSaveDocument>(JsonOptions);
	}

	private static void UpgradeLegacyDocument(JsonObject document)
	{
		if (document["prototypes"]?["machines"] is JsonArray machines)
			foreach (var machine in machines)
			{
				if (machine is not JsonObject prototype) continue;
				if (string.Equals(prototype["kind"]?.ToString(), "furnaceMkII", StringComparison.OrdinalIgnoreCase) || prototype["kind"]?.ToString() == "9" ||
					prototype["kind"]?.ToString().ToLowerInvariant() is ("furnace" or "8") && prototype["variant"]?.ToString() == "1")
				{
					prototype["kind"] = "assembler";
					prototype["variant"] = 0;
				}
				CollapseSlots(prototype, "inputBufferSlots", buyer: false);
				CollapseSlots(prototype, "outputBufferSlots", buyer: false);
			}
		if (document["world"]?["buildings"] is JsonArray buildings)
			foreach (var building in buildings) if (building is JsonObject placement) UpgradePlacement(placement);
		foreach (var key in new[] { "unlockedResearch", "researchQueue" })
			if (document[key] is JsonArray ids)
				for (int i = 0; i < ids.Count; i++) if (ids[i]?.ToString() == "advanced_smelting") ids[i] = ResearchManager.Assembly;

		static void UpgradePlacement(JsonObject placement)
		{
			string? kind = placement["kind"]?.ToString().ToLowerInvariant();
			if (kind is ("furnace" or "8") && placement["variant"]?.ToString() == "1") placement["variant"] = 0;
			if (placement.Remove("inputSlotAcceptedItemIds", out var lists) && lists != null &&
				kind is not ("cutter" or "2" or "furnace" or "8" or "furnacemkii" or "9"))
			{
				placement["inputSlotFilters"] = lists;
				CollapseSlots(placement, "inputSlotFilters", buyer: kind is "buyer" or "5");
			}
			if (placement["box"]?["devices"] is JsonObject devices)
				foreach (var (_, child) in devices) if (child is JsonObject nested) UpgradePlacement(nested);
		}

		static void CollapseSlots(JsonObject owner, string key, bool buyer)
		{
			if (owner[key] is not JsonArray slots) return;
			for (int i = 0; i < slots.Count; i++)
				if (slots[i] is JsonArray ids) slots[i] = (ids.Count == 1 || buyer && ids.Count > 0) ? ids[0]?.ToString() : null;
		}
	}

	/// <summary>Loads slot 1..3, reconstructs FactoryWorld, and attaches it to GameManager.</summary>
	public bool TryLoadGame(int slotIndex, out FactoryWorld? world)
	{
		ValidateSlot(slotIndex);
		world = null;
		ResearchState? previous = null;
		PrototypeSnapshot? previousPrototypes = null;
		try
		{
			var doc = ReadSaveDocument(slotIndex);
			if (doc?.World == null) return false;
			if (doc.Version >= 6 && doc.Prototypes == null)
				throw new ArgumentException("Save document is missing its prototype snapshot.");

			var research = ResearchManager.Instance;
			previous = ResearchState.Capture(research);
			previousPrototypes = PrototypeCatalog.Capture();
			if (doc.Prototypes != null)
			{
				if (doc.Version < 8) PrototypeCatalog.UpgradeLegacyManufacturing(doc.Prototypes);
				if (doc.Version < 9) RetiredMaterials.UpgradePrototypes(doc.Prototypes);
				if (doc.Version < 10) PrototypeCatalog.UpgradeSingularityOreSource(doc.Prototypes);
				PrototypeCatalog.Restore(doc.Prototypes, upgradeLegacyTransport: doc.Version <= 6);
			}
			else PrototypeCatalog.ResetToResources();
			if (doc.Version < 9) RetiredMaterials.UpgradeWorld(doc.World);
			if (doc.Prototypes == null)
				new ResearchState(doc.ResearchValues, doc.UnlockedResearch, doc.ResearchQueue, doc.CurrentResearchData).Restore(research);
			else
				research.ImportQueue(doc.ResearchQueue, doc.CurrentResearchData);
			world = FactoryWorld.Deserialize(doc.World);
			GameManager.Instance.AttachSession(slotIndex, doc.SaveName, doc.PlayTimeTicks, world);
			return true;
		}
		catch (Exception ex)
		{
			if (previousPrototypes != null) PrototypeCatalog.Restore(previousPrototypes);
			previous?.Restore(ResearchManager.Instance, applyGrants: false);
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
			return new SaveSlotSummary(slotIndex, false, defaultName, "空槽位", 0, 0, 0, 0);

		try
		{
			var doc = ReadSaveDocument(slotIndex);
			if (doc?.World == null)
				return new SaveSlotSummary(slotIndex, false, defaultName, "存档损坏", 0, 0, 0, 0, IsCorrupted: true);

			return new SaveSlotSummary(
				slotIndex,
				true,
				string.IsNullOrWhiteSpace(doc.SaveName) ? defaultName : doc.SaveName,
				string.IsNullOrWhiteSpace(doc.SavedAtIso) ? "未知时间" : doc.SavedAtIso,
				doc.World.Money,
				doc.World.Earned,
				doc.PlayTimeTicks,
				doc.World.Buildings.Count);
		}
		catch
		{
			return new SaveSlotSummary(slotIndex, false, defaultName, "存档损坏", 0, 0, 0, 0, IsCorrupted: true);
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
