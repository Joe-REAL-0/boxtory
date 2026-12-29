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
	internal int RequiredProgress => RequiredFunds > 0 ? RequiredFunds : RequiredData;

	// Authored Column orders cards within a tier; the tree's horizontal axis is prerequisite depth.
	internal int MapColumn(Func<string, int> prerequisiteColumn)
	{
		int depth = 0;
		foreach (string id in Prerequisites) depth = Math.Max(depth, prerequisiteColumn(id) + 1);
		return depth;
	}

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

/// <summary>The FIFO schedules work; unfinished progress belongs to the node, even outside the queue.</summary>
public partial class ResearchManager : Node
{
	internal const int BaseSpeedPerTick = 1;
	internal const int MinimumTechPrice = 220;
	internal const string DataStorageTechnology = "M29";
	internal const int BaseStoredDataCapacity = 1000;
	internal const int Tier1StoredDataCapacity = 3_000, Tier2StoredDataCapacity = 6_000, Tier3StoredDataCapacity = 10_000;
	internal const int LegacyStoredDataCapacity = 5_000;
	internal int StoredDataCapacity => HasFeature(ResearchFeature.DataStorageIII) ? Tier3StoredDataCapacity
		: HasFeature(ResearchFeature.DataStorageII) ? Tier2StoredDataCapacity
		: HasFeature(ResearchFeature.DataStorage) ? Tier1StoredDataCapacity : BaseStoredDataCapacity;
	internal bool IsDataStorageFull => StoredData >= StoredDataCapacity;
	internal const int InitialResearchValuePerStep = 50;
	internal const int ResearchValueStep = 10;
	internal const string ResearchStationTechnology = "K03";
	internal const string BoxTechnology = "K04";
	internal const string PackingTechnology = "K05";
	internal const string TransceiverId = "gravity_wave_transceiver";
	internal const int AccelerationDurationTicks = 400;
	internal int SpeedPerTick => GameManager.Instance.ActiveWorld?.ResearchSpeedPerTick ?? BaseSpeedPerTick;
	internal const string DemoFinaleTechnology = "K07";
	internal const string BackpackTechnology = "L02";
	internal const string BackpackSlotsTechnology = "L09";
	internal const string BackpackStackTechnology = "L10";
	internal const int FirstPlotGrant = 3, ExtraPlotGrant = 6;
	internal const int InitialBackpackSlots = 4, ExpandedBackpackSlots = 8;
	internal const int InitialBackpackStack = 10, ExpandedBackpackStack = 20;
	private static int BackpackSlotsFor(ReadOnlySpan<int> grants) => grants[(int)ResearchFeature.Backpack] == 0 ? 0 :
		grants[(int)ResearchFeature.BackpackSlots] == 0 ? InitialBackpackSlots : ExpandedBackpackSlots;
	private static int BackpackStackFor(ReadOnlySpan<int> grants) => grants[(int)ResearchFeature.BackpackStack] == 0 ? InitialBackpackStack : ExpandedBackpackStack;
	internal int BackpackSlotCount => BackpackSlotsFor(_featureGrants);
	internal int BackpackStackCapacity => BackpackStackFor(_featureGrants);
	internal const string CentralPlotTechnology = "T00";
	private static int CoreSizeFor(ReadOnlySpan<int> grants) => grants[(int)ResearchFeature.CoreNine] > 0 ? FactoryWorld.MaxCoreSize :
		grants[(int)ResearchFeature.CoreSeven] > 0 ? 7 : grants[(int)ResearchFeature.CentralPlotExpansion] > 0 ? 5 : FactoryWorld.StartingFloorSize;
	internal int CoreSize => CoreSizeFor(_featureGrants);
	private static readonly string[] LandExpansionIds = ["T01", "T02", "T03", "T04"];
	internal static ReadOnlySpan<string> LandExpansionTechnologies => LandExpansionIds;
	internal int PlotPurchaseLimit => HasFeature(ResearchFeature.AllPlots) ? FactoryWorld.PlotCount - 1 :
		_featureGrants[(int)ResearchFeature.PlotPurchases] * FirstPlotGrant + _featureGrants[(int)ResearchFeature.ExtraPlotPurchases] * ExtraPlotGrant;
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
	internal IReadOnlyList<ResearchNode> Definitions => _nodes;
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
		_progress.Remove(node.Id);
		for (int i = 0; i < node.Features.Count; i++) _featureGrants[(int)node.Features[i]]++;
		return true;
	}

	private void ClearUnlocked()
	{
		_unlocked.Clear();
		Array.Clear(_featureGrants);
	}
	private readonly List<string> _queue = new();
	private readonly Dictionary<string, int> _progress = new(StringComparer.Ordinal);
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
	public int CurrentProgress => _queue.Count == 0 ? 0 : _progress.GetValueOrDefault(_queue[0]);
	internal int GetProgress(ResearchNode node) => IsUnlocked(node) ? node.RequiredProgress : _progress.GetValueOrDefault(node.Id);
	internal Dictionary<string, int> ExportProgress() => new(_progress, StringComparer.Ordinal);
	internal int StoredData { get; private set; }
	internal string? QueueWaitReason => CurrentProject is not { } head ? null :
		GameManager.Instance.ActiveWorld is { HasEmergencyLoan: true } ? L10n.Text("ui.waiting_for_loan_repayment") :
		head.RequiredFunds > 0 && GameManager.Instance.Funds <= 0 ? L10n.Text("ui.waiting_for_credits") : null;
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
			_queue.Clear(); _progress.Clear(); StoredData = 0;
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
	private void SetGrants(ResearchNode node, bool unlocked)
	{
		PrototypeCatalog.BeginChange();
		try
		{
			foreach (var building in node.Buildings) MachineManager.Instance.SetResearchGrant(building, unlocked);
			foreach (string item in node.Items) ItemManager.Instance.SetUnlocked(item, unlocked);
			foreach (string recipe in node.Recipes) RecipeManager.Instance.SetUnlocked(recipe, unlocked);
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
		var baseline = CatalogLoader.Load().Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var text = new LegacyPrototypeText("research");
		_nodes.Clear(); NodesById.Clear(); NodeByBuilding.Clear(); ClearUnlocked();
		_queue.Clear(); _progress.Clear(); _currentProject = null; StoredData = 0;
		foreach (var saved in snapshot)
		{
			string name = saved.Name, description = saved.Description;
			if (baseline.TryGetValue(saved.Id, out var resource))
			{
				name = text.Normalize(name, resource.DisplayName);
				description = text.Normalize(description, resource.Description);
			}
			var node = new ResearchNode(saved.Id, name, description, saved.Category, saved.Column, saved.RequiredData, saved.RequiredFunds,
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
	internal bool IsUnlocked(string id) => _unlocked.Contains(id);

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
				names.Add(L10n.Text(node.Name));
				break;
			}
		}
		return string.Join(L10n.Text("game.text_611e05"), names);
	}

	public bool HasPrerequisites(ResearchNode node)
	{
		foreach (string prerequisite in node.Prerequisites)
			if (!_unlocked.Contains(prerequisite)) return false;
		return true;
	}

	internal static bool IsResearchable(ResearchNode node)
	{
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) return true;
#endif
		return !node.IsStartingTechnology;
	}

	public bool TryEnqueue(string id)
	{
		if (GameManager.Instance.ActiveWorld == null || id == null || !NodesById.TryGetValue(id, out var node) ||
			!IsResearchable(node) || IsUnlocked(node) || !HasPrerequisites(node) || _queue.Contains(id) ||
			node.RequiredData > 0 && !HasResearchStation) return false;
		_queue.Add(id);
		SoundTriggers.Pulse(SoundCue.ResearchQueued);
		return true;
	}

	internal bool TryWithdraw(string id)
	{
		int index = _queue.IndexOf(id);
		if (index < 0) return false;
		_queue.RemoveAt(index);
		// Migrated queues can include dependent projects before their prerequisites are completed.
		for (int i = index; i < _queue.Count;)
		{
			if (CanFollowQueue(NodesById[_queue[i]], i)) i++;
			else _queue.RemoveAt(i);
		}
		return true;
	}

	private bool CanFollowQueue(ResearchNode node, int position)
	{
		foreach (string prerequisite in node.Prerequisites)
		{
			if (_unlocked.Contains(prerequisite)) continue;
			int earlier = _queue.IndexOf(prerequisite);
			if (earlier < 0 || earlier >= position) return false;
		}
		return true;
	}

	// Samples carry their effective research value; only transceiver fuel has a duration-only effect.
	internal Credits? GetSampleYield(string itemId, int packingLevel, int outputMultiplier)
	{
		if (itemId == TransceiverId) return 0;
		if (packingLevel > 4) return null;
		return ItemManager.Instance.Create(itemId, packingLevel).ResearchValue * outputMultiplier;
	}

	internal bool TryGetStudyDurationTicks(string itemId, int packingLevel, int outputMultiplier, out int duration)
	{
		Credits? ticks = itemId == TransceiverId ? RecipeManager.Instance.ScalePacked(AccelerationDurationTicks, packingLevel)
			: GetSampleYield(itemId, packingLevel, outputMultiplier);
		if (ticks is Credits value && value > 0 && value <= int.MaxValue)
		{
			duration = value.ToInt32Checked();
			return true;
		}
		duration = 0;
		return false;
	}

	internal int ApplyData(int amount)
	{
		int accepted = Math.Max(0, Math.Min(amount, StoredDataCapacity - StoredData));
		StoredData += accepted;
		return accepted;
	}

	internal void AdvanceTick(int speed)
	{
		var world = GameManager.Instance.ActiveWorld;
		if (world == null || world.HasEmergencyLoan) return;
		bool unlocked = false;
		while (speed > 0 && CurrentProject is { } project)
		{
			int progress = _progress.GetValueOrDefault(project.Id);
			int applied = Math.Min(speed, project.RequiredProgress - progress);
			if (project.RequiredFunds > 0)
				applied = world.SpendResearchCredits(applied);
			else
			{
				applied = Math.Min(applied, StoredData);
				StoredData -= applied;
			}
			world.RecordResearchSpend(project.RequiredFunds > 0, applied);
			if (applied == 0 && progress < project.RequiredProgress) break;
			progress += applied;
			speed -= applied;
			if (progress < project.RequiredProgress)
			{
				_progress[project.Id] = progress;
				break;
			}
			_queue.RemoveAt(0);
			Unlock(project);
			SetGrants(project, true);
			NotifyResearchComplete(project);
			if (project.Id == ResearchStationTechnology) TutorialManager.Instance.Trigger(TutorialManager.ResearchStationUnlocked);
			if (project.Id == BackpackTechnology) TutorialManager.Instance.Trigger(TutorialManager.BackpackUnlocked);
			if (project.Id == BoxTechnology) TutorialManager.Instance.Trigger(TutorialManager.BoxUnlocked);
			if (project.Id == PackingTechnology) TutorialManager.Instance.Trigger(TutorialManager.PackingUnlocked);
			unlocked = true;
		}
		if (unlocked) world.RefreshLockedBoxes();
	}

	private static void NotifyResearchComplete(ResearchNode node) => SoundTriggers.Pulse(
		node.Category == ResearchCategory.Main ? SoundCue.MilestoneComplete : SoundCue.ResearchComplete);

	internal void ImportQueue(IReadOnlyList<string>? ids, int storedData, IReadOnlyDictionary<string, int>? progressById = null,
		int legacyHeadProgress = 0, bool allowCreditProjects = true)
	{
		_queue.Clear();
		_progress.Clear();
		int capacity = StoredDataCapacity;
		// Older saves could bank 5k / 10k / 50k. Surplus remains spendable but blocks new deposits.
		int savedLimit = capacity switch
		{
			Tier1StoredDataCapacity => LegacyStoredDataCapacity,
			Tier2StoredDataCapacity => 10_000,
			Tier3StoredDataCapacity => 50_000,
			_ => capacity
		};
		StoredData = Math.Clamp(storedData, 0, savedLimit);
		if (progressById != null)
			foreach (var (id, progress) in progressById)
				if (NodesById.TryGetValue(id, out var node) && !IsUnlocked(node)) RestoreProgress(node, progress);
		if (ids == null || ids.Count == 0) return;
		// The active world is attached after the saved queue has been restored.
		foreach (var id in ids)
			if (NodesById.TryGetValue(id, out var node) && IsResearchable(node) && (allowCreditProjects || node.RequiredFunds == 0) &&
				!_unlocked.Contains(id) && !_queue.Contains(id) &&
				CanFollowQueue(node, _queue.Count))
				_queue.Add(id);
		// Never transfer a missing or invalid saved head's progress to a different project.
		if (progressById == null && CurrentProject is { } head && head.Id == ids[0]) RestoreProgress(head, legacyHeadProgress);
	}

	private void RestoreProgress(ResearchNode node, int progress)
	{
		int amount = Math.Min(progress, node.RequiredProgress - 1);
		if (amount > 0) _progress[node.Id] = amount;
	}

	internal List<string> ExportUnlocks() => new(_unlocked);

	// Completion is historical fact, not a new purchase under today's prerequisites.
	internal void RestoreSavedUnlocks(IReadOnlyList<string> ids, bool applyDefaults, bool grantSaved)
	{
		ClearUnlocked();
		foreach (string id in ids)
			if (NodesById.TryGetValue(id, out var node) && Unlock(node) && grantSaved) SetGrants(node, true);
		if (applyDefaults) foreach (var node in _nodes)
		{
			bool enabled = node.IsStartingTechnology || _resourceUnlocks.Contains(node.Id);
#if BOXTORY_DEBUG
			if (DebugMode.Enabled) { Unlock(node); SetGrants(node, true); continue; }
#endif
			// Do not replay grants over independently saved locks.
			if (enabled && Unlock(node)) SetGrants(node, true);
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
		if (applyGrants) foreach (var node in _nodes) if (IsUnlocked(node)) SetGrants(node, true);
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
