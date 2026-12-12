#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed record ResearchNode(string Id, string Name, int RequiredData,
	IReadOnlyList<BuildingKind> Buildings, IReadOnlyList<string> Prerequisites,
	IReadOnlyList<string> Items, IReadOnlyList<string> Recipes)
{
	public bool IsStartingTechnology => RequiredData == 0;

	internal ResearchNode Copy()
	{
		var buildings = new BuildingKind[Buildings.Count];
		for (int i = 0; i < buildings.Length; i++) buildings[i] = Buildings[i];
		var prerequisites = new string[Prerequisites.Count];
		for (int i = 0; i < prerequisites.Length; i++) prerequisites[i] = Prerequisites[i];
		return new(Id, Name, RequiredData, Array.AsReadOnly(buildings), Array.AsReadOnly(prerequisites),
			Array.AsReadOnly(System.Linq.Enumerable.ToArray(Items)), Array.AsReadOnly(System.Linq.Enumerable.ToArray(Recipes)));
	}
}

/// <summary>Session-wide research values, unlocks and FIFO. Only the head can hold applied data.</summary>
public partial class ResearchManager : Node
{
	public const string BasicTrade = "basic_trade", BasicResources = "basic_resources", BasicProcessing = "basic_processing";
	public const string BasicLogistics = "basic_logistics", BasicResearch = "basic_research";
	public const string AutoPurchase = "auto_purchase", Smelting = "smelting", Warehousing = "warehousing", AdvancedSmelting = "advanced_smelting";

	private readonly List<ResearchNode> _nodes = new();
	public static IReadOnlyList<ResearchNode> Nodes
	{
		get
		{
			var nodes = new ResearchNode[Instance._nodes.Count];
			for (int i = 0; i < nodes.Length; i++) nodes[i] = Instance._nodes[i].Copy();
			return Array.AsReadOnly(nodes);
		}
	}

	private readonly Dictionary<string, ResearchNode> NodesById = new(StringComparer.Ordinal);
	private readonly Dictionary<BuildingKind, ResearchNode> NodeByBuilding = new();

	public override void _EnterTree()
	{
		Instance = this;
		Reset();
	}

	public override void _ExitTree()
	{
		if (Instance == this) Instance = null!;
	}

	public static ResearchManager Instance { get; private set; } = null!;
	private readonly HashSet<string> _unlocked = new(StringComparer.Ordinal);
	private readonly List<string> _queue = new();
	public IReadOnlyList<string> Queue { get; }
	private ResearchNode? _currentProject;
	public ResearchNode? CurrentProject
	{
		get
		{
			if (_queue.Count == 0) return _currentProject = null;
			if (_currentProject?.Id != _queue[0]) _currentProject = Create(_queue[0]);
			return _currentProject;
		}
	}
	public int CurrentData { get; private set; }
	public int UnlockCount => _unlocked.Count;
	public IReadOnlyDictionary<string, int> ResearchValues => ExportValues();

	public ResearchManager()
	{
		Queue = _queue.AsReadOnly();
	}

	public void Reset()
	{
		PrototypeCatalog.BeginChange();
		try
		{
			LoadDefinitions();
			_queue.Clear(); _currentProject = null; CurrentData = 0;
			ItemManager.Instance.ResetToResources();
			RecipeManager.Instance.ResetToResources();
			MachineManager.Instance.ResetToResources();
			ImportUnlocks(null);
		}
		finally { PrototypeCatalog.EndChange(); }
	}

	private void LoadDefinitions()
	{
		_nodes.Clear(); NodesById.Clear(); NodeByBuilding.Clear(); _resourceUnlocks.Clear();
		foreach (var resource in CatalogLoader.Load().Research)
		{
			var node = new ResearchNode(resource.Id, resource.DisplayName, resource.RequiredData,
				Array.AsReadOnly(System.Linq.Enumerable.ToArray(resource.Buildings)), Array.AsReadOnly((string[])resource.Prerequisites.Clone()),
				Array.AsReadOnly((string[])resource.Items.Clone()), Array.AsReadOnly((string[])resource.Recipes.Clone()));
			_nodes.Add(node); NodesById.Add(node.Id, node);
			foreach (var building in node.Buildings) NodeByBuilding.Add(building, node);
			if (resource.Unlocked) _resourceUnlocks.Add(node.Id);
		}
	}
	private readonly HashSet<string> _resourceUnlocks = new(StringComparer.Ordinal);
	private void Grant(ResearchNode node)
	{
		PrototypeCatalog.BeginChange();
		try
		{
			foreach (var building in node.Buildings) MachineManager.Instance.Grant(building);
			foreach (string item in node.Items) ItemManager.Instance.SetUnlocked(item, true);
			foreach (string recipe in node.Recipes) RecipeManager.Instance.SetUnlocked(recipe, true);
		}
		finally { PrototypeCatalog.EndChange(); }
	}
	public List<ResearchPrototypeSnapshot> ExportPrototypeSnapshot()
	{
		var result = new List<ResearchPrototypeSnapshot>();
		foreach (var node in _nodes) result.Add(new() { Id = node.Id, Name = node.Name, RequiredData = node.RequiredData,
			Buildings = new(node.Buildings), Prerequisites = new(node.Prerequisites), Items = new(node.Items), Recipes = new(node.Recipes), Unlocked = IsUnlocked(node) });
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<ResearchPrototypeSnapshot> snapshot)
	{
		_nodes.Clear(); NodesById.Clear(); NodeByBuilding.Clear(); _unlocked.Clear();
		_queue.Clear(); _currentProject = null; CurrentData = 0;
		foreach (var saved in snapshot)
		{
			var node = new ResearchNode(saved.Id, saved.Name, saved.RequiredData, saved.Buildings.ToArray(), saved.Prerequisites.ToArray(), saved.Items.ToArray(), saved.Recipes.ToArray());
			_nodes.Add(node); NodesById.Add(node.Id, node);
			foreach (var building in node.Buildings) NodeByBuilding.Add(building, node);
			if (saved.Unlocked) _unlocked.Add(node.Id);
		}
		PrototypeCatalog.NotifyChanged();
	}

	public static ResearchNode GetNode(string id) => Instance.NodesById[id].Copy();
	public ResearchNode Create(string id) => NodesById[id].Copy();
	public bool IsUnlocked(ResearchNode node) => _unlocked.Contains(node.Id);
	internal bool IsBuildingLocked(BuildingKind kind) => !MachineManager.Instance.IsUnlocked(kind);

	internal bool IsBlueprintLocked(BoxBlueprint blueprint)
	{
		foreach (var device in blueprint.Compiled.Devices)
			if (IsBuildingLocked(MachineManager.Instance.GetInfo(device.Layout.Kind, device.Layout.Variant).Kind)) return true;
		return false;
	}

	internal string MissingBlueprintResearch(BoxBlueprint blueprint)
	{
		var names = new List<string>();
		foreach (var node in _nodes)
		{
			if (IsUnlocked(node)) continue;
			foreach (var device in blueprint.Compiled.Devices)
			{
				if (!NodeByBuilding.TryGetValue(MachineManager.Instance.GetInfo(device.Layout.Kind, device.Layout.Variant).Kind, out var required) ||
					required.Id != node.Id) continue;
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
			_queue.RemoveAt(0);
			CurrentData = 0;
			_unlocked.Add(project.Id);
			Grant(project);
			unlocked = true;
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

	internal void ImportUnlocks(IReadOnlyList<string>? ids, bool applyGrants = true)
	{
		_unlocked.Clear();
		if (!applyGrants)
		{
			if (ids != null) foreach (string id in ids)
			{
				if (!NodesById.ContainsKey(id)) throw new ArgumentException($"Unknown research '{id}'.");
				_unlocked.Add(id);
			}
			PrototypeCatalog.NotifyChanged();
			return;
		}
		var saved = ids == null ? new HashSet<string>(_resourceUnlocks, StringComparer.Ordinal) : new HashSet<string>(ids, StringComparer.Ordinal);
		foreach (var node in _nodes) if (node.IsStartingTechnology) _unlocked.Add(node.Id);
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) foreach (var node in _nodes) saved.Add(node.Id);
#endif
		bool changed;
		do
		{
			changed = false;
			foreach (var node in _nodes)
				if (saved.Contains(node.Id) && HasPrerequisites(node) && _unlocked.Add(node.Id)) changed = true;
		} while (changed);
		if (applyGrants) foreach (var node in _nodes) if (IsUnlocked(node)) Grant(node);
		PrototypeCatalog.NotifyChanged();
	}

	public int GetResearchValue(string itemId) => ItemManager.Instance.GetResearchValue(itemId);

	public int GetResearchValue(ItemDefinition item) => GetResearchValue(item.Id);

	public void SetResearchValue(string itemId, int value)
	{
		ItemManager.Instance.SetResearchValue(itemId, value);
	}

	public int AdjustResearchValue(string itemId, int delta)
	{
		int current = GetResearchValue(itemId);
		int next = (int)Math.Clamp((long)current + delta, 1, int.MaxValue);
		SetResearchValue(itemId, next);
		return next;
	}

	/// <summary>Snapshot of every item's current research value for serialization.</summary>
	public Dictionary<string, int> ExportValues()
	{
		var result = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (string id in ItemManager.Instance.ItemIds) result.Add(id, GetResearchValue(id));
		return result;
	}

	/// <summary>Restores a snapshot; missing or negative entries fall back to the prototype values.</summary>
	public void ImportValues(IReadOnlyDictionary<string, int>? values)
	{
		foreach (var item in CatalogLoader.Load().Items) ItemManager.Instance.SetResearchValue(item.Id, item.ResearchValue);
		if (values != null)
			foreach (var (id, value) in values)
				if (ItemManager.Instance.TryGetInfo(id, out _) && value >= 0) ItemManager.Instance.SetResearchValue(id, Math.Max(1, value));
	}
}
