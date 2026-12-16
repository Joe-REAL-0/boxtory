#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed record ResearchNode(string Id, string Name, string Description, ResearchCategory Category, int Column, int RequiredData, int RequiredFunds,
	IReadOnlyList<BuildingKind> Buildings, IReadOnlyList<string> Prerequisites,
	IReadOnlyList<string> Items, IReadOnlyList<string> Recipes, IReadOnlyList<ResearchFeature> Features)
{
	public bool IsStartingTechnology => RequiredData == 0 && RequiredFunds == 0;

	internal ResearchNode Copy()
	{
		var buildings = new BuildingKind[Buildings.Count];
		for (int i = 0; i < buildings.Length; i++) buildings[i] = Buildings[i];
		var prerequisites = new string[Prerequisites.Count];
		for (int i = 0; i < prerequisites.Length; i++) prerequisites[i] = Prerequisites[i];
		return new(Id, Name, Description, Category, Column, RequiredData, RequiredFunds, Array.AsReadOnly(buildings), Array.AsReadOnly(prerequisites),
			Array.AsReadOnly(Items.ToArray()), Array.AsReadOnly(Recipes.ToArray()), Array.AsReadOnly(Features.ToArray()));
	}
}

/// <summary>Session-wide research values, unlocks and FIFO. Only the head can hold applied data.</summary>
public partial class ResearchManager : Node
{
	internal const int RequiredWorkingFunds = 65;
	internal const int MinimumTechPrice = 100;
	internal const string DataStorageTechnology = "M29";
	internal const int BaseStoredDataCapacity = 1000;
	internal const int ExpandedStoredDataCapacity = 5000;
	internal int StoredDataCapacity => HasFeature(ResearchFeature.DataStorage) ? ExpandedStoredDataCapacity : BaseStoredDataCapacity;
	internal bool IsDataStorageFull => StoredData >= StoredDataCapacity;
	internal const int InitialResearchValuePerStep = 50;
	internal const int ResearchValueStep = 10;
	internal const string ResearchStationTechnology = "K03";
	internal const string DemoFinaleTechnology = "K07";
	internal const string BackpackTechnology = "L02";
	internal const string BackpackSlotsTechnology = "L09";
	internal const string BackpackStackTechnology = "L10";
	internal const int PlotPurchasesPerGrant = 2;
	internal const int InitialBackpackSlots = 4, ExpandedBackpackSlots = 8;
	internal const int InitialBackpackStack = 10, ExpandedBackpackStack = 20;
	internal int BackpackSlotCount => !HasFeature(ResearchFeature.Backpack) ? 0 : HasFeature(ResearchFeature.BackpackSlots) ? ExpandedBackpackSlots : InitialBackpackSlots;
	internal int BackpackStackCapacity => HasFeature(ResearchFeature.BackpackStack) ? ExpandedBackpackStack : InitialBackpackStack;
	private static readonly string[] LandExpansionIds = ["T01", "T02", "T03", "T04"];
	internal static ReadOnlySpan<string> LandExpansionTechnologies => LandExpansionIds;
	public int UnlockedLandPairs => _featureGrants[(int)ResearchFeature.PlotPurchases];
	internal bool PhaseOneComplete => _unlocked.Contains(DemoFinaleTechnology);
	internal bool HasResearchStation
	{
		get
		{
			if (GameManager.Instance.ActiveWorld is not { } world) return false;
			foreach (var building in world.Buildings)
				if (ContainsResearchStation(building)) return true;
			return false;
		}
	}
	private static bool ContainsResearchStation(PlacedBuilding building)
	{
		if (building.PendingPurchase) return false;
		if (building.Kind == BuildingKind.ResearchLab) return true;
		if (building.Box is { } box)
			foreach (var device in box.Devices.Values)
				if (ContainsResearchStation(device)) return true;
		return false;
	}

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
	// Derived from completed nodes. Counts allow each expansion node to grant the same land feature.
	private readonly int[] _featureGrants = new int[Enum.GetValues<ResearchFeature>().Max(feature => (int)feature) + 1];
	private bool HasFeature(ResearchFeature feature) => _featureGrants[(int)feature] != 0;

	private bool Unlock(ResearchNode node)
	{
		if (!_unlocked.Add(node.Id)) return false;
		for (int i = 0; i < node.Features.Count; i++) _featureGrants[(int)node.Features[i]]++;
		return true;
	}

	private void ClearUnlocked()
	{
		_unlocked.Clear();
		Array.Clear(_featureGrants);
	}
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
	internal int StoredData { get; private set; }
	public int UnlockCount => _unlocked.Count;

	public ResearchManager()
	{
		Queue = _queue.AsReadOnly();
	}

	public void Reset()
	{
		PrototypeCatalog.BeginChange();
		try
		{
			LoadDefinitions(CatalogLoader.Load());
			_queue.Clear(); CurrentData = StoredData = 0;
			ItemManager.Instance.ResetToResources();
			RecipeManager.Instance.ResetToResources();
			MachineManager.Instance.ResetToResources();
			ImportUnlocks(null);
		}
		finally { PrototypeCatalog.EndChange(); }
	}

	internal void LoadDefinitions(CatalogResource catalog)
	{
		_nodes.Clear(); NodesById.Clear(); NodeByBuilding.Clear(); _resourceUnlocks.Clear();
		_currentProject = null;
		foreach (var resource in catalog.Research)
		{
			var node = new ResearchNode(resource.Id, resource.DisplayName, resource.Description, resource.Category, resource.Column, resource.RequiredData, resource.RequiredFunds,
				Array.AsReadOnly(System.Linq.Enumerable.ToArray(resource.Buildings)), Array.AsReadOnly((string[])resource.Prerequisites.Clone()),
				Array.AsReadOnly((string[])resource.Items.Clone()), Array.AsReadOnly((string[])resource.Recipes.Clone()), Array.AsReadOnly(resource.Features.ToArray()));
			_nodes.Add(node); NodesById.Add(node.Id, node);
			foreach (var building in node.Buildings) NodeByBuilding.Add(building, node);
			if (resource.Unlocked) _resourceUnlocks.Add(node.Id);
		}
		PrototypeCatalog.ValidateResearch(ExportPrototypeSnapshot(), catalog.Items.Select(item => item.Id).ToHashSet(),
			catalog.Recipes.Select(recipe => recipe.Id).ToHashSet(), catalog.Machines.Select(machine => machine.Kind).ToHashSet());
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
		foreach (var node in _nodes) result.Add(new() { Id = node.Id, Name = node.Name, Description = node.Description, Category = node.Category, Column = node.Column,
			RequiredData = node.RequiredData, RequiredFunds = node.RequiredFunds,
			Buildings = new(node.Buildings), Prerequisites = new(node.Prerequisites), Items = new(node.Items), Recipes = new(node.Recipes),
			Features = new(node.Features), Unlocked = IsUnlocked(node) });
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<ResearchPrototypeSnapshot> snapshot)
	{
		_nodes.Clear(); NodesById.Clear(); NodeByBuilding.Clear(); ClearUnlocked();
		_queue.Clear(); _currentProject = null; CurrentData = StoredData = 0;
		foreach (var saved in snapshot)
		{
			var node = new ResearchNode(saved.Id, saved.Name, saved.Description, saved.Category, saved.Column, saved.RequiredData, saved.RequiredFunds,
				saved.Buildings.AsReadOnly(), saved.Prerequisites.AsReadOnly(), saved.Items.AsReadOnly(), saved.Recipes.AsReadOnly(), saved.Features.AsReadOnly()).Copy();
			_nodes.Add(node); NodesById.Add(node.Id, node);
			foreach (var building in node.Buildings) NodeByBuilding.Add(building, node);
			if (saved.Unlocked) Unlock(node);
		}
		PrototypeCatalog.NotifyChanged();
	}

	public static ResearchNode GetNode(string id) => Instance.NodesById[id].Copy();
	public ResearchNode Create(string id) => NodesById[id].Copy();
	public bool IsUnlocked(ResearchNode node) => _unlocked.Contains(node.Id);

	internal bool IsRevealed(ResearchNode node) => IsUnlocked(node) || HasPrerequisites(node);
	internal bool IsBlueprintLocked(BoxBlueprint blueprint)
	{
		foreach (var device in blueprint.Compiled.Devices)
			if (!MachineManager.Instance.IsUnlocked(device.Layout.Kind, device.Layout.Variant)) return true;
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
			if (!_unlocked.Contains(prerequisite)) return false;
		return true;
	}

	internal Credits GetPurchaseShortfall(ResearchNode node)
	{
		Credits required = (long)node.RequiredFunds + RequiredWorkingFunds;
		Credits funds = GameManager.Instance.ActiveWorld?.Money ?? 0;
		return required > funds ? required - funds : default;
	}

	internal bool TryPurchase(string id)
	{
		if (!NodesById.TryGetValue(id, out var node) || node.RequiredFunds < MinimumTechPrice ||
			IsUnlocked(node) || !HasPrerequisites(node) || GetPurchaseShortfall(node) > 0 ||
			GameManager.Instance.ActiveWorld is not { } world || !world.TrySpend(node.RequiredFunds)) return false;
		Unlock(node);
		Grant(node);
		world.RefreshLockedBoxes();
		NotifyResearchComplete(node);
		return true;
	}

	public bool TryEnqueue(string id)
	{
		if (!Enqueue(id, HasResearchStation)) return false;
		SoundTriggers.Pulse(SoundCue.ResearchQueued);
		int stored = StoredData;
		StoredData = 0;
		AdvanceQueue(stored);
		return true;
	}

	private bool Enqueue(string id, bool hasStation)
	{
		if (id == null || !NodesById.TryGetValue(id, out var node) || IsUnlocked(node) ||
			!hasStation || node.RequiredData <= 0 || !HasPrerequisites(node) || _queue.Contains(id)) return false;
		_queue.Add(id);
		return true;
	}

	// Dynamic output of a research recipe. An unrepresentable batch can never fit in the queue and bank.
	internal long? GetSampleYield(string itemId, int packingLevel, int outputMultiplier)
	{
		long amount = (long)GetResearchValue(itemId) * outputMultiplier;
		if (amount == 0 || packingLevel == 0) return amount;
		int units = RecipeManager.Instance.UnitsPerPack;
		if (units == 1) return amount;
		for (int i = 0; i < packingLevel; i++)
		{
			if (amount > long.MaxValue / units) return null;
			amount *= units;
		}
		return amount;
	}

	// A sample is indivisible: don't consume it if its full yield won't fit.
	internal bool CanApplySample(long? amount)
	{
		if (amount is not long value || value <= 0) return false;
		int capacity = StoredDataCapacity;
		if (StoredData >= capacity) return false;
		long room = capacity - StoredData;
		if (room >= value) return true;
		room -= CurrentData;
		foreach (string id in _queue)
		{
			var node = NodesById[id];
			room += node.RequiredData;
			// Pay the project before banking the rest: its storage grant can hold this batch's remainder.
			if (capacity == BaseStoredDataCapacity && node.Features.Contains(ResearchFeature.DataStorage))
			{
				room += ExpandedStoredDataCapacity - capacity;
				capacity = ExpandedStoredDataCapacity;
			}
			if (room >= value) return true;
		}
		return false;
	}

	internal bool TryApplySample(ItemDefinition sample, int outputMultiplier)
	{
		if (GetSampleYield(sample.Id, sample.PackingLevel, outputMultiplier) is not long yield || !CanApplySample(yield)) return false;
		PrototypeCatalog.BeginChange();
		try
		{
			AdjustResearchValue(sample.Id, -ResearchValueStep);
			AdvanceQueue(yield);
		}
		finally { PrototypeCatalog.EndChange(); }
		return true;
	}

	internal void ApplyData(int amount)
	{
		if (amount > 0) AdvanceQueue(amount);
	}

	private void AdvanceQueue(long amount)
	{
		bool unlocked = false;
		while (amount > 0 && CurrentProject is { } project)
		{
			int applied = (int)Math.Min(amount, project.RequiredData - CurrentData);
			CurrentData += applied;
			amount -= applied;
			if (CurrentData < project.RequiredData) break;
			_queue.RemoveAt(0);
			CurrentData = 0;
			Unlock(project);
			Grant(project);
			NotifyResearchComplete(project);
			unlocked = true;
		}
		StoredData = (int)Math.Min(StoredDataCapacity, (long)StoredData + amount);
		if (unlocked) GameManager.Instance.ActiveWorld?.RefreshLockedBoxes();
	}

	private static void NotifyResearchComplete(ResearchNode node) => SoundTriggers.Pulse(
		node.Category == ResearchCategory.Main ? SoundCue.MilestoneComplete : SoundCue.ResearchComplete);

	internal void ImportQueue(IReadOnlyList<string>? ids, int data, int storedData = 0)
	{
		_queue.Clear();
		CurrentData = 0;
		StoredData = Math.Clamp(storedData, 0, StoredDataCapacity);
		if (ids == null || ids.Count == 0) return;
		// The active world is attached after the saved queue has been restored.
		foreach (var id in ids)
			if (NodesById.TryGetValue(id, out var node) && node.RequiredData > 0 && !_unlocked.Contains(id) && !_queue.Contains(id) &&
				node.Prerequisites.All(prerequisite => _unlocked.Contains(prerequisite) || _queue.Contains(prerequisite)))
				_queue.Add(id);
		// Never transfer a missing or invalid saved head's progress to a different project.
		if (CurrentProject is { } head && head.Id == ids[0])
			CurrentData = Math.Clamp(data, 0, head.RequiredData - 1);
	}

	internal List<string> ExportUnlocks() => new(_unlocked);

	// Completion is historical fact, not a new purchase under today's prerequisites.
	internal void RestoreSavedUnlocks(IReadOnlyList<string> ids)
	{
		ClearUnlocked();
		foreach (string id in ids)
			if (NodesById.TryGetValue(id, out var node)) Unlock(node);
		foreach (var node in _nodes)
		{
			bool enabled = node.IsStartingTechnology || _resourceUnlocks.Contains(node.Id);
#if BOXTORY_DEBUG
			if (DebugMode.Enabled) { Unlock(node); Grant(node); continue; }
#endif
			// Saved factory prototype flags are independent overrides. Grant defaults
			// only for newly enabled nodes, not for research already represented in the slot.
			if (enabled && Unlock(node)) Grant(node);
		}
		PrototypeCatalog.NotifyChanged();
	}

	internal void ImportUnlocks(IReadOnlyList<string>? ids, bool applyGrants = true)
	{
		ClearUnlocked();
		if (!applyGrants)
		{
			if (ids != null) foreach (string id in ids)
			{
				if (!NodesById.TryGetValue(id, out var node)) throw new ArgumentException($"Unknown research '{id}'.");
				Unlock(node);
			}
			PrototypeCatalog.NotifyChanged();
			return;
		}
		var saved = ids == null ? new HashSet<string>(_resourceUnlocks, StringComparer.Ordinal) : new HashSet<string>(ids, StringComparer.Ordinal);
		foreach (var node in _nodes) if (node.IsStartingTechnology) Unlock(node);
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) foreach (var node in _nodes) saved.Add(node.Id);
#endif
		bool changed;
		do
		{
			changed = false;
			foreach (var node in _nodes)
				if (saved.Contains(node.Id) && HasPrerequisites(node) && Unlock(node)) changed = true;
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
		int next = (int)Math.Clamp((long)current + delta, 0, int.MaxValue);
		SetResearchValue(itemId, next);
		return next;
	}
}
