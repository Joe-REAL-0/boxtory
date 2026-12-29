#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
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
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long? PowerOffTick { get; set; }

	public int RemainingStock { get; set; }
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
	public long BeltIntakeReadyTick { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int BeltNextInput { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int BeltMotionVersion { get; set; }
	public int BeltIntakePort { get; set; } = -1;
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ItemSaveData?[]? SplitterOutputs { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ItemSaveData?[]? PortOutputs { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public JunctionMotionSaveData?[]? JunctionMotions { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long[]? JunctionInputReadyTicks { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long[]? JunctionOutputReadyTicks { get; set; }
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
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? UploadTargetSlot { get; set; }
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
	public Credits? PendingPurchasePrice { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int DeliveredEnginesLv1 { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int DeliveredEnginesLv2 { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int DeliveredSmallEngines { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int DeliveredTransceivers { get; set; }
}

public sealed record JunctionMotionSaveData(ItemSaveData Item, long ReadyTick, int DurationTicks = 0);

public sealed class BoxInstanceSaveData
{
	public int Version { get; set; }
	public string Revision { get; set; } = "";
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public CompiledBoxData? Definition { get; set; }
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
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? UploaderDestinationSlot { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool ProcessTransfer { get; set; }
	public ItemSaveData Item { get; set; } = new();
	public int? RemainingArrivalTicks { get; set; }
	public int? TravelTicks { get; set; }
	public long Sequence { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double RemainingArrivalSeconds { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double TravelSeconds { get; set; }
}

/// <summary>JSON DTO for the factory board simulation world.</summary>
public sealed class FactoryWorldSaveData
{
	public int Width { get; set; } = FactoryWorld.DefaultWidth;
	public int Height { get; set; } = FactoryWorld.DefaultHeight;
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public uint? PurchasedPlots { get; set; }
	public Credits Money { get; set; } = FactoryWorld.StartingMoney;
	public Credits Earned { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasEmergencyLoan { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int TicksWithoutReceipts { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int AidCooldownTicksRemaining { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public CashFlowTick[]? RecentCashFlow { get; set; }
	// Legacy input only: inventory restore converts these balances into physical engines.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int UploadedEnginesLv1 { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int UploadedEnginesLv2 { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PlayerInventorySaveData? Inventory { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long? WorldTick { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double WorldTime { get; set; }
	public List<BuildingSaveData> Buildings { get; set; } = new();
	public List<InFlightDeliverySaveData> InFlightDeliveries { get; set; } = new();
}

public readonly record struct MachineUnlockSaveData(BuildingKind Kind, int Variant, bool Unlocked);

/// <summary>Complete JSON document written per save slot (1..3).</summary>
public sealed class GameSaveDocument
{
	public int Version { get; set; } = SaveManager.CurrentSaveVersion;
	public int SlotIndex { get; set; } = 1;
	public string SaveName { get; set; } = string.Empty;
	public string SavedAtIso { get; set; } = string.Empty;
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double PlayTimeSeconds { get; set; }
	private long? _playTimeTicks;
	public long PlayTimeTicks
	{
		get => _playTimeTicks ?? checked((long)Math.Round(Math.Max(0, PlayTimeSeconds) * BuildingManager.TicksPerSecond));
		set => _playTimeTicks = Math.Max(0, value);
	}
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Dictionary<string, bool>? ItemUnlocks { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<MachineUnlockSaveData>? MachineUnlocks { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Dictionary<string, bool>? RecipeUnlocks { get; set; }
	public List<string>? UnlockedResearch { get; set; }
#if BOXTORY_DEBUG
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool DebugResearchOverride { get; set; }
#endif
	public List<string>? ResearchQueue { get; set; }
	// Pre-v27: progress belonged to the one saved queue head.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int CurrentResearchData { get; set; }
	public Dictionary<string, int>? ResearchProgress { get; set; }
	public int StoredResearchData { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Dictionary<string, int>? ResearchValues { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PrototypeSnapshot? Prototypes { get; set; }
	public FactoryWorldSaveData World { get; set; } = new();
}

/// <summary>Lightweight summary for save slot cards in the save selection UI.</summary>
public sealed record SaveSlotSummary(
	int SlotIndex,
	bool Exists,
	string SaveName,
	string SavedAtDisplay,
	Credits Funds,
	Credits TotalEarned,
	long PlayTimeTicks,
	int BuildingCount,
	bool IsCorrupted = false, bool IsIncompatible = false);

/// <summary>
/// Global save/load manager supporting up to 3 JSON save slots.
/// </summary>
public partial class SaveManager : Node
{
	public const int MaxSlots = 3;
	internal const int LegacyResearchSaveVersion = 11;
	internal const int PreEngineSaveVersion = 12;
	internal const int PreCrateVariantsSaveVersion = 13;
	internal const int PreIrisSaveVersion = 14;
	internal const int PrePlotSaveVersion = 15;
	private const int CreditQueueSaveVersion = 25;
	private const int NodeProgressSaveVersion = 27;
	private const int RecipeFreeCratesSaveVersion = 28;
	private const int SampleValueSaveVersion = 29;
	private const int CentralPlotSaveVersion = 30;
	private const int SessionValuesSaveVersion = 32;
	private const int CrossLandSaveVersion = 34;
	private const int StationLandSaveVersion = 35;
	public const int CurrentSaveVersion = StationLandSaveVersion;
	private static bool SupportsVersion(int version) => version is >= LegacyResearchSaveVersion and <= CurrentSaveVersion;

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
	// Only the main thread starts or joins writes. The worker owns a captured document, never the live world.
	private Task? _autosave;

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
		FinishAutosave();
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

	// Item research values are session state; prototype definitions always come from resources.
	private readonly record struct ResearchState(List<string> Unlocks, List<string> Queue, Dictionary<string, int> Progress, int StoredData,
		Dictionary<string, int> ItemValues)
	{
		internal static ResearchState Capture(ResearchManager research) =>
			new(research.ExportUnlocks(), new(research.Queue), research.ExportProgress(), research.StoredData,
				ItemManager.Instance.ItemIds.ToDictionary(id => id, id => research.GetResearchValue(id), StringComparer.Ordinal));

		internal void Restore(ResearchManager research)
		{
			research.ImportUnlocks(Unlocks, applyGrants: false);
			foreach (var (id, value) in ItemValues) research.SetResearchValue(id, value);
			research.ImportQueue(Queue, StoredData, Progress);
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
			previous.Restore(research);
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

	internal void AutosaveCurrentGame()
	{
		var game = GameManager.Instance;
		if (game.ActiveWorld is not { } world || _autosave is { IsCompleted: false }) return;
		FinishAutosave();
		int slot = game.CurrentSaveSlot;
		var document = CaptureWorld(slot, world, game.CurrentSaveName, game.PlayTimeTicks);
		string path = GetSlotFilePath(slot);
		_autosave = Task.Run(() => TryWriteDocument(path, document));
	}

	// An older periodic snapshot must never overwrite a later manual/exit save or recreate a deleted slot.
	private void FinishAutosave()
	{
		if (_autosave == null) return;
		_autosave.GetAwaiter().GetResult();
		_autosave = null;
	}

	private bool TryWriteWorld(int slotIndex, FactoryWorld world, string? saveName, long playTimeTicks)
	{
		FinishAutosave();
		return TryWriteDocument(GetSlotFilePath(slotIndex), CaptureWorld(slotIndex, world, saveName, playTimeTicks));
	}

	private static GameSaveDocument CaptureWorld(int slotIndex, FactoryWorld world, string? saveName, long playTimeTicks)
	{
		if (world == null) throw new ArgumentNullException(nameof(world));
		var research = ResearchState.Capture(ResearchManager.Instance);

		var doc = new GameSaveDocument
		{
			Version = CurrentSaveVersion,
			SlotIndex = slotIndex,
			SaveName = string.IsNullOrWhiteSpace(saveName) ? GameManager.DefaultSaveName(slotIndex) : saveName.Trim(),
			SavedAtIso = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss"),
			PlayTimeTicks = Math.Max(0, playTimeTicks),
			ItemUnlocks = ItemManager.Instance.ItemIds.ToDictionary(id => id, ItemManager.Instance.IsUnlocked, StringComparer.Ordinal),
			MachineUnlocks = MachineManager.Instance.ExportUnlocks(),
			RecipeUnlocks = RecipeManager.Instance.ExportUnlocks(),
			UnlockedResearch = research.Unlocks,
			ResearchQueue = research.Queue,
			ResearchProgress = research.Progress,
			StoredResearchData = research.StoredData,
			ResearchValues = research.ItemValues,
			World = world.Serialize()
		};
#if BOXTORY_DEBUG
		doc.DebugResearchOverride = world.DebugResearchOverride;
#endif
		return doc;
	}

	private static bool TryWriteDocument(string path, GameSaveDocument doc)
	{
		string? ownedTempPath = null;
		try
		{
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
			GD.PushWarning($"Failed to save slot {doc.SlotIndex}: {ex.Message}");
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
		FinishAutosave();
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path)) return null;
		using var stream = File.OpenRead(path);
		return JsonSerializer.Deserialize<GameSaveDocument>(stream, JsonOptions);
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
			if (!SupportsVersion(doc.Version) || (doc.Version < SessionValuesSaveVersion && doc.Prototypes == null))
				return false;
			if (doc.Version >= 33 && (doc.ItemUnlocks == null || doc.MachineUnlocks == null || doc.RecipeUnlocks == null || doc.ResearchValues == null))
				return false;

			var research = ResearchManager.Instance;
			previous = ResearchState.Capture(research);
			previousPrototypes = PrototypeCatalog.Capture();
			PrototypeCatalog.BeginChange();
			try
			{
				PrototypeCatalog.ResetToResources();
				if (doc.Version < SessionValuesSaveVersion && doc.Prototypes is { } saved)
				{
					if (doc.Version < RecipeFreeCratesSaveVersion)
					{
						static bool CrateRecipe(string id) => id is "source:iron_ore" or "source:copper_ore" or "source:singularity_crystal"
							or "source:carbon_ore" or "source:gold_ore" or "source:silicon_ore";
						doc.Prototypes.Recipes.RemoveAll(recipe => CrateRecipe(recipe.Id));
						foreach (var machine in doc.Prototypes.Machines) machine.RecipeIds.RemoveAll(CrateRecipe);
						if (doc.Version <= 21)
							foreach (var node in doc.Prototypes.Research) node.Recipes.RemoveAll(CrateRecipe);
					}
					if (doc.Version < 24)
					{
						if (doc.Version < 19 && !doc.World.PurchasedPlots.HasValue && !doc.Prototypes.Research.Exists(node => ResearchManager.LandExpansionTechnologies.Contains(node.Id)))
							CenterLegacyFloor(doc.World);
						ResearchSaveMigration.Apply(doc, PrototypeCatalog.Capture());
					}
					if (doc.Version < SampleValueSaveVersion)
						ResearchSaveMigration.UpgradeSampleValues(saved.Items, CatalogLoader.Load());
					ResearchSaveMigration.RestoreJobInputs(doc.World, saved.Recipes);
					foreach (var item in saved.Items)
					{
						ItemManager.Instance.SetUnlocked(item.Id, item.Unlocked);
						research.SetResearchValue(item.Id, item.ResearchValue);
					}
					foreach (var machine in saved.Machines) MachineManager.Instance.SetUnlocked(machine.Kind, machine.Unlocked, machine.Variant);
					foreach (var recipe in saved.Recipes) RecipeManager.Instance.SetUnlocked(recipe.Id, recipe.Unlocked);
				}
				else
				{
					if (doc.ItemUnlocks != null)
						foreach (var (id, unlocked) in doc.ItemUnlocks) ItemManager.Instance.SetUnlocked(id, unlocked);
					if (doc.MachineUnlocks != null)
						foreach (var machine in doc.MachineUnlocks) MachineManager.Instance.SetUnlocked(machine.Kind, machine.Unlocked, machine.Variant);
					if (doc.RecipeUnlocks != null)
						foreach (var (id, unlocked) in doc.RecipeUnlocks) RecipeManager.Instance.SetUnlocked(id, unlocked);
					if (doc.ResearchValues != null)
						foreach (var (id, value) in doc.ResearchValues) research.SetResearchValue(id, value);
				}
				if (doc.Version < CrossLandSaveVersion)
					MigrateCrossLand(doc.World);
				else if (doc.Version < StationLandSaveVersion && doc.World.PurchasedPlots.HasValue)
					MigrateStationLand(doc.World);
				var unlocks = doc.UnlockedResearch;
				if (unlocks == null && doc.Version <= 21)
				{
					unlocks = [];
					foreach (var node in doc.Prototypes!.Research) if (node.Unlocked) unlocks.Add(node.Id);
				}
				// Existing land-map sessions already own the full 5×5 central plot, even if empty.
				if (doc.Version < CentralPlotSaveVersion && doc.World.PurchasedPlots.HasValue)
					unlocks?.Add(ResearchManager.CentralPlotTechnology);
				bool applyDefaults = true;
#if BOXTORY_DEBUG
				applyDefaults = !(DebugMode.Enabled && doc.DebugResearchOverride);
#endif
				research.RestoreSavedUnlocks(unlocks ?? throw new InvalidDataException("Missing research unlock state."), applyDefaults,
					grantSaved: doc.Version == SessionValuesSaveVersion && doc.ItemUnlocks == null);
				if (doc.Version >= NodeProgressSaveVersion)
					research.ImportQueue(doc.ResearchQueue, doc.StoredResearchData, doc.ResearchProgress);
				else
					research.ImportQueue(doc.ResearchQueue, doc.StoredResearchData, legacyHeadProgress: doc.CurrentResearchData,
						allowCreditProjects: doc.Version >= CreditQueueSaveVersion);
			}
			finally { PrototypeCatalog.EndChange(); }
			BlueprintManager.Instance?.RefreshMigratedLayouts();
			world = FactoryWorld.Deserialize(doc.World);
#if BOXTORY_DEBUG
			world.DebugResearchOverride = DebugMode.Enabled && doc.DebugResearchOverride;
#endif
			GameManager.Instance.AttachSession(slotIndex, doc.SaveName, doc.PlayTimeTicks, world);
			return true;
		}
		catch (Exception ex)
		{
			if (previousPrototypes != null) PrototypeCatalog.Restore(previousPrototypes);
			previous?.Restore(ResearchManager.Instance);
			if (previousPrototypes != null) BlueprintManager.Instance?.RefreshMigratedLayouts();
			GD.PushError($"Failed to load save slot {slotIndex}: {ex}");
			world = null;
			return false;
		}
	}

	private static void CenterLegacyFloor(FactoryWorldSaveData world)
	{
		const int legacy = FactoryWorld.PlotSize;
		if (world.Width != legacy || world.Height != legacy)
			throw new InvalidDataException("Unexpected legacy factory dimensions.");
		var offset = FactoryWorld.PlotCenter(0) - Vector2I.One * (legacy / 2);
		world.Width = FactoryWorld.MapWidth;
		world.Height = FactoryWorld.MapHeight;
		world.PurchasedPlots = 0;
		// Only outer-world addresses move. Nested box layouts use local coordinates.
		foreach (var building in world.Buildings) { building.CellX += offset.X; building.CellY += offset.Y; }
		foreach (var shipment in world.InFlightDeliveries)
		{
			shipment.SenderX += offset.X; shipment.SenderY += offset.Y;
			shipment.ReceiverX += offset.X; shipment.ReceiverY += offset.Y;
		}
	}

	// The original 15×15 grid used clockwise purchase bits, starting at north.
	private static void MigrateCrossLand(FactoryWorldSaveData world)
	{
		if (world.Width != FactoryWorld.PlotSize * 3 || world.Height != FactoryWorld.PlotSize * 3 || !world.PurchasedPlots.HasValue)
			return;
		static Vector2I Cell(Vector2I cell)
		{
			ReadOnlySpan<int> plotByLocation = [3, 9, 6, 4, 0, 7, 5, 10, 8];
			var sector = cell / FactoryWorld.PlotSize;
			int plot = plotByLocation[sector.Y * 3 + sector.X];
			return FactoryWorld.PlotCenter(plot) + cell - sector * FactoryWorld.PlotSize - Vector2I.One * 2;
		}
		world.Width = FactoryWorld.MapWidth;
		world.Height = FactoryWorld.MapHeight;
		uint flags = world.PurchasedPlots.Value;
		uint migrated = 0;
		ReadOnlySpan<int> newIndexByOld = [9, 6, 7, 8, 10, 5, 4, 3];
		for (int old = 0; old < 8; old++)
			if ((flags & (1u << old)) != 0) migrated |= 1u << newIndexByOld[old];
		world.PurchasedPlots = migrated;
		MoveLandAddresses(world, Cell);
	}

	// Version 34: ten outer plots keep their bit numbers. Move live port inventories
	// and switches with their corridor, not with the tile beside the old port.
	private static void MigrateStationLand(FactoryWorldSaveData world)
	{
		if (world.Width != 43 || world.Height != 43) throw new InvalidDataException("Unexpected cross map dimensions.");
		world.Width = FactoryWorld.MapWidth;
		world.Height = FactoryWorld.MapHeight;
		MoveLandAddresses(world, Cell);

		static Vector2I Cell(Vector2I cell)
		{
			ReadOnlySpan<Vector2I> origins = [new(19, 19), new(14, 19), new(24, 19), new(0, 14), new(0, 19), new(0, 24),
				new(38, 14), new(38, 19), new(38, 24), new(19, 5), new(19, 33)];
			for (int i = 0; i < origins.Length; i++)
			{
				var offset = cell - origins[i];
				if ((uint)offset.X < 5 && (uint)offset.Y < 5)
					return FactoryWorld.PlotCenter(i) + offset - Vector2I.One * 2;
			}
			ReadOnlySpan<Vector2I> caps = [new(5, 20), new(13, 20), new(29, 20), new(37, 20),
				new(20, 10), new(20, 18), new(20, 24), new(20, 32)];
			for (int i = 0; i < caps.Length; i++)
			{
				var offset = cell - caps[i];
				var corridor = FactoryWorld.CorridorAt(i / 2);
				if (corridor.Horizontal ? offset.X == 0 && (uint)offset.Y < 3 : offset.Y == 0 && (uint)offset.X < 3)
					return (i % 2 == 0 ? corridor.CapA : corridor.CapB) + offset;
			}
			throw new InvalidDataException($"Invalid cross map address {cell}.");
		}
	}

	private static void MoveLandAddresses(FactoryWorldSaveData world, Func<Vector2I, Vector2I> move)
	{
		foreach (var building in world.Buildings)
		{
			var cell = move(new(building.CellX, building.CellY));
			building.CellX = cell.X; building.CellY = cell.Y;
		}
		foreach (var shipment in world.InFlightDeliveries)
		{
			var sender = move(new(shipment.SenderX, shipment.SenderY));
			var receiver = move(new(shipment.ReceiverX, shipment.ReceiverY));
			shipment.SenderX = sender.X; shipment.SenderY = sender.Y;
			shipment.ReceiverX = receiver.X; shipment.ReceiverY = receiver.Y;
		}
	}


	public bool DeleteSave(int slotIndex)
	{
		ValidateSlot(slotIndex);
		FinishAutosave();
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path)) return false;
		try { File.Delete(path); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			GD.PushWarning($"Failed to delete slot {slotIndex}: {ex.Message}");
			return false;
		}
		SlotDeleted?.Invoke(slotIndex);
		return true;
	}

	public SaveSlotSummary GetSlotSummary(int slotIndex)
	{
		ValidateSlot(slotIndex);
		string defaultName = GameManager.DefaultSaveName(slotIndex);
		string path = GetSlotFilePath(slotIndex);
		if (!File.Exists(path))
			return new SaveSlotSummary(slotIndex, false, defaultName, L10n.Text("ui.empty_slot"), 0, 0, 0, 0);

		try
		{
			var doc = ReadSaveDocument(slotIndex);
			if (doc?.World == null)
				return new SaveSlotSummary(slotIndex, false, defaultName, L10n.Text("ui.corrupt_save"), 0, 0, 0, 0, IsCorrupted: true);

			return new SaveSlotSummary(
				slotIndex,
				true,
				string.IsNullOrWhiteSpace(doc.SaveName) ? defaultName : doc.SaveName,
				string.IsNullOrWhiteSpace(doc.SavedAtIso) ? L10n.Text("ui.unknown_time") : doc.SavedAtIso,
				doc.World.Money,
				doc.World.Earned,
				doc.PlayTimeTicks,
				doc.World.Buildings.Count, IsIncompatible: !SupportsVersion(doc.Version));
		}
		catch
		{
			return new SaveSlotSummary(slotIndex, false, defaultName, L10n.Text("ui.corrupt_save"), 0, 0, 0, 0, IsCorrupted: true);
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
