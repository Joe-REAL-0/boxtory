#nullable enable
using System;
using System.Collections.Generic;

public sealed record ResearchNode(string Id, string Name, int RequiredData,
	IReadOnlyList<BuildingKind> Buildings, IReadOnlyList<string> Prerequisites)
{
	public bool IsStartingTechnology => RequiredData == 0;
}

/// <summary>Session-wide research values, unlocks and FIFO. Only the head can hold applied data.</summary>
public sealed class ResearchManager
{
	public const string BasicTrade = "basic_trade", BasicResources = "basic_resources", BasicProcessing = "basic_processing";
	public const string BasicLogistics = "basic_logistics", BasicResearch = "basic_research";
	public const string AutoPurchase = "auto_purchase", Smelting = "smelting", Warehousing = "warehousing", AdvancedSmelting = "advanced_smelting";

	public static IReadOnlyList<ResearchNode> Nodes { get; } = Array.AsReadOnly(new[]
	{
		Node(BasicTrade, "基础交易", 0, new[] { BuildingKind.Market }),
		Node(BasicResources, "基础资源", 0, new[] { BuildingKind.Source }),
		Node(BasicProcessing, "基础加工", 0, new[] { BuildingKind.Cutter }),
		Node(BasicLogistics, "基础物流", 0, new[] { BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter }),
		Node(BasicResearch, "基础研究", 0, new[] { BuildingKind.ResearchLab }),
		Node(AutoPurchase, "自动购入", 5_000, new[] { BuildingKind.Buyer }, BasicTrade),
		Node(Smelting, "熔炼", 5_000, new[] { BuildingKind.CopperSource, BuildingKind.IronSource, BuildingKind.Furnace }, BasicResources, BasicProcessing),
		Node(Warehousing, "仓储", 5_000, new[] { BuildingKind.Warehouse }, BasicLogistics),
		Node(AdvancedSmelting, "进阶熔炼", 10_000, new[] { BuildingKind.FurnaceMkII }, Smelting),
	});

	private static ResearchNode Node(string id, string name, int data, BuildingKind[] buildings, params string[] prerequisites) =>
		new(id, name, data, Array.AsReadOnly(buildings), Array.AsReadOnly(prerequisites));

	private static readonly Dictionary<string, ResearchNode> NodesById = new(StringComparer.Ordinal);
	private static readonly Dictionary<BuildingKind, ResearchNode> NodeByBuilding = new();

	static ResearchManager()
	{
		foreach (var node in Nodes)
		{
			NodesById.Add(node.Id, node);
			foreach (var building in node.Buildings)
				NodeByBuilding.Add(building, node);
		}
		Instance = new ResearchManager();
	}

	public static ResearchManager Instance { get; }
	private readonly Dictionary<string, int> _researchValues = new(StringComparer.Ordinal);
	private readonly HashSet<string> _unlocked = new(StringComparer.Ordinal);
	private readonly List<string> _queue = new();
	public IReadOnlyList<string> Queue { get; }
	public ResearchNode? CurrentProject => _queue.Count == 0 ? null : GetNode(_queue[0]);
	public int CurrentData { get; private set; }
	public int UnlockCount => _unlocked.Count;
	public IReadOnlyDictionary<string, int> ResearchValues { get; }

	private ResearchManager()
	{
		Queue = _queue.AsReadOnly();
		ResearchValues = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(_researchValues);
		Reset();
	}

	public void Reset()
	{
		ImportUnlocks(null);
		_queue.Clear();
		CurrentData = 0;
		ResetItemValues();
	}

	private void ResetItemValues()
	{
		_researchValues.Clear();
		foreach (string id in ItemManager.Instance.ItemIds)
			_researchValues[id] = ItemManager.Instance.GetInfo(id).ResearchValue;
	}

	public static ResearchNode GetNode(string id) => NodesById[id];
	public bool IsUnlocked(ResearchNode node) => node.IsStartingTechnology || _unlocked.Contains(node.Id);
	internal bool IsBuildingLocked(BuildingKind kind) =>
		kind is not (BuildingKind.BoxLv1 or BuildingKind.BoxLv2) && !IsUnlocked(NodeByBuilding[kind]);

	internal bool IsBlueprintLocked(BoxBlueprint blueprint)
	{
		foreach (var device in blueprint.Compiled.Devices)
			if (IsBuildingLocked(BuildingCatalog.Get(device.Layout.Kind, device.Layout.Variant).Kind)) return true;
		return false;
	}

	internal string MissingBlueprintResearch(BoxBlueprint blueprint)
	{
		var names = new List<string>();
		foreach (var node in Nodes)
		{
			if (IsUnlocked(node)) continue;
			foreach (var device in blueprint.Compiled.Devices)
			{
				if (!NodeByBuilding.TryGetValue(BuildingCatalog.Get(device.Layout.Kind, device.Layout.Variant).Kind, out var required) ||
					required != node) continue;
				names.Add(node.Name);
				break;
			}
		}
		return string.Join("、", names);
	}

	public bool HasPrerequisites(ResearchNode node)
	{
		foreach (string prerequisite in node.Prerequisites)
			if (!IsUnlocked(GetNode(prerequisite))) return false;
		return true;
	}

	public bool TryEnqueue(string id)
	{
		if (id == null || !NodesById.TryGetValue(id, out var node) || IsUnlocked(node) ||
			!HasPrerequisites(node) || _queue.Contains(id)) return false;
		_queue.Add(id);
		return true;
	}

	// A delivery can finish several queued projects, but cannot fund a future project.
	internal void ApplyData(int amount)
	{
		bool unlocked = false;
		while (amount > 0 && CurrentProject is { } project)
		{
			int applied = Math.Min(amount, project.RequiredData - CurrentData);
			CurrentData += applied;
			if (CurrentData < project.RequiredData) break;
			amount -= applied;
			_unlocked.Add(project.Id);
			unlocked = true;
			_queue.RemoveAt(0);
			CurrentData = 0;
		}
		if (unlocked) GameManager.Instance.ActiveWorld?.RefreshLockedBoxes();
	}

	internal void ImportQueue(IReadOnlyList<string>? ids, int data)
	{
		_queue.Clear();
		CurrentData = 0;
		if (ids == null || ids.Count == 0) return;
		foreach (var id in ids) TryEnqueue(id);
		// Never transfer a missing or invalid saved head's progress to a different project.
		if (CurrentProject is { } head && head.Id == ids[0])
			CurrentData = Math.Clamp(data, 0, head.RequiredData - 1);
	}

	internal List<string> ExportUnlocks() => new(_unlocked);

	internal void ImportUnlocks(IReadOnlyList<string>? ids)
	{
		_unlocked.Clear();
#if BOXTORY_DEBUG
		if (DebugMode.Enabled)
		{
			foreach (var node in Nodes)
				if (!node.IsStartingTechnology) _unlocked.Add(node.Id);
			return;
		}
#endif
		if (ids == null) return;
		// Definitions are ordered with prerequisites before their dependents.
		var saved = new HashSet<string>(ids, StringComparer.Ordinal);
		foreach (var node in Nodes)
			if (!node.IsStartingTechnology && saved.Contains(node.Id) && HasPrerequisites(node))
				_unlocked.Add(node.Id);
	}

	public int GetResearchValue(string itemId) =>
		_researchValues.TryGetValue(itemId, out int value) ? value : throw new KeyNotFoundException($"Unknown item '{itemId}'.");

	public int GetResearchValue(ItemDefinition item) => GetResearchValue(item.Id);

	public void SetResearchValue(string itemId, int value)
	{
		if (!_researchValues.ContainsKey(itemId)) throw new KeyNotFoundException($"Unknown item '{itemId}'.");
		if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
		_researchValues[itemId] = value;
	}

	public int AdjustResearchValue(string itemId, int delta)
	{
		int current = GetResearchValue(itemId);
		int next = (int)Math.Clamp((long)current + delta, 1, int.MaxValue);
		_researchValues[itemId] = next;
		return next;
	}

	/// <summary>Snapshot of every item's current research value for serialization.</summary>
	public Dictionary<string, int> ExportValues() => new(_researchValues, StringComparer.Ordinal);

	/// <summary>Restores a snapshot; missing or negative entries fall back to the prototype values.</summary>
	public void ImportValues(IReadOnlyDictionary<string, int>? values)
	{
		ResetItemValues();
		if (values == null) return;
		foreach (var (id, value) in values)
			if (_researchValues.ContainsKey(id) && value >= 0)
				_researchValues[id] = Math.Max(1, value);
	}
}
