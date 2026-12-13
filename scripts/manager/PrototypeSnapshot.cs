#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

// Save data deliberately contains no Godot resources or engine vector structs.
public sealed class PrototypeSnapshot
{
	public List<ItemPrototypeSnapshot> Items { get; set; } = new();
	public List<RecipePrototypeSnapshot> Recipes { get; set; } = new();
	public List<MachinePrototypeSnapshot> Machines { get; set; } = new();
	public List<ResearchPrototypeSnapshot> Research { get; set; } = new();
}
public sealed class ItemPrototypeSnapshot
{
	public string Id { get; set; } = "";
	public string Name { get; set; } = "";
	public int Value { get; set; }
	public int ProcessingDifficulty { get; set; } = 1;
	public int PackingLevel { get; set; }
	public int ResearchValue { get; set; } = 1;
	public bool Unlocked { get; set; } = true;
}
public sealed class AmountPrototypeSnapshot
{
	public string ResourceId { get; set; } = "";
	public int Amount { get; set; }
	public List<string> WildcardIds { get; set; } = new();
	public int InputIndex { get; set; } = -1;
	internal static List<AmountPrototypeSnapshot> Capture(IReadOnlyList<ResourceAmount> amounts) => amounts.Select(a => new AmountPrototypeSnapshot
		{ ResourceId = a.ResourceId, Amount = a.Amount, WildcardIds = a.WildcardIds.ToList(), InputIndex = a.InputIndex }).ToList();
	internal static Godot.Collections.Array<AmountResource> Resources(List<AmountPrototypeSnapshot> amounts)
	{
		var result = new Godot.Collections.Array<AmountResource>();
		foreach (var a in amounts) result.Add(new() { ResourceId = a.ResourceId, Amount = a.Amount, WildcardIds = a.WildcardIds.ToArray(), InputIndex = a.InputIndex });
		return result;
	}
}
public sealed class RecipePrototypeSnapshot
{
	public string Id { get; set; } = "";
	public int DurationTicks { get; set; }
	public int PackingLevelDelta { get; set; }
	public string StudyItemId { get; set; } = "";
	public bool Unlocked { get; set; } = true;
	public List<AmountPrototypeSnapshot> Inputs { get; set; } = new();
	public List<AmountPrototypeSnapshot> Outputs { get; set; } = new();
	internal RecipeResource ToResource() => new() { Id = Id, DurationTicks = DurationTicks, PackingLevelDelta = PackingLevelDelta,
		StudyItemId = StudyItemId, Unlocked = Unlocked, Inputs = AmountPrototypeSnapshot.Resources(Inputs), Outputs = AmountPrototypeSnapshot.Resources(Outputs) };
}
public sealed class PortPrototypeSnapshot
{
	public int X { get; set; }
	public int Y { get; set; }
	public int FacingX { get; set; }
	public int FacingY { get; set; }
	internal BuildingPort Create() => new(new(X, Y), new(FacingX, FacingY));
	internal static List<PortPrototypeSnapshot> Capture(IReadOnlyList<BuildingPort> ports) => ports.Select(p => new PortPrototypeSnapshot
		{ X = p.Cell.X, Y = p.Cell.Y, FacingX = p.Facing.X, FacingY = p.Facing.Y }).ToList();
}
public sealed class MachinePrototypeSnapshot
{
	public BuildingKind Kind { get; set; }
	public int Variant { get; set; }
	public string Name { get; set; } = "";
	public string Description { get; set; } = "";
	public int Price { get; set; }
	public bool Unlocked { get; set; }
	public int SizeX { get; set; } = 1;
	public int SizeY { get; set; } = 1;
	public List<PortPrototypeSnapshot> InputPorts { get; set; } = new();
	public List<PortPrototypeSnapshot> OutputPorts { get; set; } = new();
	public List<string> AcceptedItemIds { get; set; } = new();
	public string? SourceItemId { get; set; }
	public int? ProcessingLevel { get; set; }
	public List<string> RecipeIds { get; set; } = new();
	public bool AllowsConcurrentInputs { get; set; }
	public List<string?> InputBufferSlots { get; set; } = new();
	public List<string?> OutputBufferSlots { get; set; } = new();
	public List<AmountPrototypeSnapshot> InitialItems { get; set; } = new();
	public int InputStackLimit { get; set; } = 10;
	public int OutputStackLimit { get; set; } = 1;
	internal static MachinePrototypeSnapshot Capture(BuildingDefinition d, bool unlocked) => new()
	{
		Kind = d.Kind, Variant = d.Variant, Name = d.BaseName, Description = d.Description, Price = d.Price, Unlocked = unlocked,
		SizeX = d.Size.X, SizeY = d.Size.Y, InputPorts = PortPrototypeSnapshot.Capture(d.InputPorts), OutputPorts = PortPrototypeSnapshot.Capture(d.OutputPorts),
		AcceptedItemIds = d.AcceptedItemIds.ToList(), SourceItemId = d.SourceItemId, ProcessingLevel = d.ProcessingLevel,
		RecipeIds = d.Recipes.Select(r => r.Id).ToList(), AllowsConcurrentInputs = d.AllowsConcurrentInputs,
		InputBufferSlots = d.InputBufferSlots.Select(s => s.FilterItemId).ToList(),
		OutputBufferSlots = d.OutputBufferSlots.Select(s => s.FilterItemId).ToList(),
		InitialItems = AmountPrototypeSnapshot.Capture(d.InitialItems), InputStackLimit = d.InputStackLimit, OutputStackLimit = d.OutputStackLimit,
	};
	// Used only during import. Create() materializes independent definitions from these saved lists.
	internal MachinePrototypeSnapshot WithVariant(int variant)
	{
		var copy = (MachinePrototypeSnapshot)MemberwiseClone();
		copy.Variant = variant;
		return copy;
	}
	internal BuildingDefinition Create() => new(Kind, Name, Price, new(SizeX, SizeY), InputPorts.Select(p => p.Create()).ToArray(),
		OutputPorts.Select(p => p.Create()).ToArray(), Array.AsReadOnly(AcceptedItemIds.ToArray()), SourceItemId, ProcessingLevel,
		Array.AsReadOnly(RecipeIds.Select(id => RecipeManager.Instance.Create(id)).ToArray()), AllowsConcurrentInputs, Variant,
		InputBufferSlots.Select(id => new BufferSlotDefinition(id)).ToArray(), OutputBufferSlots.Select(id => new BufferSlotDefinition(id)).ToArray(),
		Recipe.ReadAmounts(AmountPrototypeSnapshot.Resources(InitialItems)), InputStackLimit, OutputStackLimit, Description);
}
public sealed class ResearchPrototypeSnapshot
{
	public string Id { get; set; } = "";
	public string Name { get; set; } = "";
	public int RequiredData { get; set; }
	public List<BuildingKind> Buildings { get; set; } = new();
	public List<string> Prerequisites { get; set; } = new();
	public List<string> Items { get; set; } = new();
	public List<string> Recipes { get; set; } = new();
	public bool Unlocked { get; set; }
}
public static class PrototypeCatalog
{
	public static long Revision { get; private set; }
	public static event Action? Changed;
	private static int _changeDepth;
	internal static void BeginChange() => _changeDepth++;
	internal static void EndChange() { if (--_changeDepth == 0) NotifyChanged(); }
	internal static void NotifyChanged() { if (_changeDepth != 0) return; Revision++; Changed?.Invoke(); }
	public static PrototypeSnapshot Capture() => new()
	{
		Items = ItemManager.Instance.ExportPrototypeSnapshot(), Recipes = RecipeManager.Instance.ExportPrototypeSnapshot(),
		Machines = MachineManager.Instance.ExportPrototypeSnapshot(), Research = ResearchManager.Instance.ExportPrototypeSnapshot(),
	};
	public static void Restore(PrototypeSnapshot snapshot, bool upgradeLegacyTransport = false)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		var baseline = CatalogLoader.Load();
		var machines = upgradeLegacyTransport ? UpgradeTransport(snapshot.Machines, baseline) : snapshot.Machines;
		Validate(snapshot, machines, baseline);
		BeginChange();
		try
		{
			ItemManager.Instance.ImportPrototypeSnapshot(snapshot.Items);
			RecipeManager.Instance.ImportPrototypeSnapshot(snapshot.Recipes);
			MachineManager.Instance.ImportPrototypeSnapshot(machines);
			ResearchManager.Instance.ImportPrototypeSnapshot(snapshot.Research);
		}
		finally { EndChange(); }
	}
	public static void ResetToResources()
	{
		ResearchManager.Instance.Reset();
	}

	// Keep saved overrides for existing items, recipes, services and research. The
	// replacement manufacturing bodies use the new catalog's geometry and recipe lists.
	internal static void UpgradeLegacyManufacturing(PrototypeSnapshot saved)
	{
		if (!saved.Research.Any(node => node.Id == "advanced_smelting")) return;
		ResetToResources();
		var defaults = Capture();
		var oldItems = saved.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		var oldRecipes = saved.Recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
		saved.Items.AddRange(defaults.Items.Where(item => !oldItems.Contains(item.Id)));
		saved.Recipes.AddRange(defaults.Recipes.Where(recipe => !oldRecipes.Contains(recipe.Id)));
		var prototypes = defaults.Machines.ToDictionary(machine => (machine.Kind, machine.Variant));
		for (int i = 0; i < saved.Machines.Count; i++)
		{
			var old = saved.Machines[i];
			if (old.Kind == BuildingKindJsonConverter.RemovedWoodSource) continue;
			var current = prototypes.TryGetValue((old.Kind, old.Variant), out var prototype) ? prototype :
				prototypes[(old.Kind, old.Kind == BuildingKind.Crossing ? old.Variant % 3 : 0)];
			if (old.Kind is BuildingKind.Furnace or BuildingKind.Processor or BuildingKind.Assembler)
			{
				current.Unlocked = old.Unlocked;
				if (old.Kind != BuildingKind.Assembler) current.Price = old.Price;
				saved.Machines[i] = current;
				continue;
			}
			old.RecipeIds.AddRange(current.RecipeIds.Where(id => !oldRecipes.Contains(id)));
			old.AcceptedItemIds.AddRange(current.AcceptedItemIds.Where(id => !oldItems.Contains(id)));
		}
		foreach (var node in saved.Research)
		{
			if (node.Id == "advanced_smelting")
			{
				node.Id = ResearchManager.Assembly;
				node.Name = defaults.Research.Single(n => n.Id == node.Id).Name;
				node.Buildings = [BuildingKind.Assembler];
			}
			for (int i = 0; i < node.Prerequisites.Count; i++)
				if (node.Prerequisites[i] == "advanced_smelting") node.Prerequisites[i] = ResearchManager.Assembly;
		}
	}

	internal static void UpgradeSingularityOreSource(PrototypeSnapshot saved)
	{
		var smelting = saved.Research.Single(r => r.Id == ResearchManager.Smelting);
		if (saved.Machines.Any(m => m.Kind == BuildingKind.SingularityOreSource)) return;
		ResetToResources();
		var defaults = Capture();
		var source = defaults.Machines.Single(m => m.Kind == BuildingKind.SingularityOreSource);
		string recipeId = source.RecipeIds.Single();
		if (!saved.Recipes.Any(r => r.Id == recipeId))
			saved.Recipes.Add(defaults.Recipes.Single(r => r.Id == recipeId));
		source.Unlocked = smelting.Unlocked;
		saved.Machines.Add(source);
		smelting.Buildings.Add(source.Kind);
	}

	private static List<MachinePrototypeSnapshot> UpgradeTransport(List<MachinePrototypeSnapshot> saved, CatalogResource baseline)
	{
		// V6 had one belt/splitter and three crossing routes. Only migrate that exact schema;
		// missing entries in other snapshots still fail validation. New tiers inherit saved overrides.
		var byKey = saved.ToDictionary(m => (m.Kind, m.Variant));
		var oldKeys = baseline.Machines.Where(m => BuildingDefinition.TransportLevelFor(m.Kind, m.Variant) <= 1)
			.Select(m => (m.Kind, m.Variant)).ToHashSet();
		if (!oldKeys.SetEquals(byKey.Keys)) return saved;
		var upgraded = new List<MachinePrototypeSnapshot>(baseline.Machines.Count);
		foreach (var resource in baseline.Machines)
		{
			var key = (resource.Kind, resource.Variant);
			if (byKey.TryGetValue(key, out var existing)) upgraded.Add(existing);
			else
			{
				int baseRoute = resource.Kind == BuildingKind.Crossing ? resource.Variant % 3 : 0;
				upgraded.Add(byKey[(resource.Kind, baseRoute)].WithVariant(resource.Variant));
			}
		}
		return upgraded;
	}
	private static HashSet<T> Unique<T>(IEnumerable<T> ids) where T : notnull
	{
		var result = new HashSet<T>();
		foreach (var id in ids) if (!result.Add(id)) throw new ArgumentException($"Duplicate prototype reference '{id}'.");
		return result;
	}
	private static void References<T>(IEnumerable<T> ids, HashSet<T> known) where T : notnull
	{
		foreach (var id in Unique(ids)) if (!known.Contains(id)) throw new ArgumentException($"Unknown prototype reference '{id}'.");
	}
	private static void Validate(PrototypeSnapshot s, List<MachinePrototypeSnapshot> machineSnapshots, CatalogResource baseline)
	{
		var items = Unique(s.Items.Select(x => x.Id)); var recipes = Unique(s.Recipes.Select(x => x.Id));
		var machines = Unique(machineSnapshots.Select(x => (x.Kind, x.Variant))); var research = Unique(s.Research.Select(x => x.Id));
		if (!items.SetEquals(baseline.Items.Select(x => x.Id)) || !recipes.SetEquals(baseline.Recipes.Select(x => x.Id)) ||
			!machines.SetEquals(baseline.Machines.Select(x => (x.Kind, x.Variant))) || !research.SetEquals(baseline.Research.Select(x => x.Id)))
			throw new ArgumentException("Prototype snapshot must contain exactly the catalog definitions.");
		var kinds = machines.Select(x => x.Kind).ToHashSet();
		void Amounts(List<AmountPrototypeSnapshot> amounts, int inputCount)
		{
			Unique(amounts.Where(a => !string.IsNullOrEmpty(a.ResourceId)).Select(a => a.ResourceId));
			foreach (var a in amounts)
			{
				if (a.Amount < 1 || a.InputIndex < -1 || a.InputIndex >= inputCount ||
					(!string.IsNullOrEmpty(a.ResourceId) && a.ResourceId != RecipeManager.FundsId && a.ResourceId != RecipeManager.ResearchDataId && !items.Contains(a.ResourceId)))
					throw new ArgumentException("Invalid recipe amount/reference.");
				foreach (string wildcard in Unique(a.WildcardIds)) if (!RecipeManager.Instance.HasWildcard(wildcard)) throw new ArgumentException("Unknown wildcard.");
			}
		}
		foreach (var item in s.Items) _ = new ItemDefinition(item.Id, item.Name, item.Value, item.ProcessingDifficulty, item.ResearchValue, item.PackingLevel, item.Unlocked);
		foreach (var r in s.Recipes)
		{
			Amounts(r.Inputs, r.Inputs.Count); Amounts(r.Outputs, r.Inputs.Count);
			if (!string.IsNullOrEmpty(r.StudyItemId) && !items.Contains(r.StudyItemId)) throw new ArgumentException("Unknown study item.");
		}
		foreach (var m in machineSnapshots)
		{
			References(m.AcceptedItemIds, items); References(m.RecipeIds, recipes);
			if (!string.IsNullOrEmpty(m.SourceItemId) && !items.Contains(m.SourceItemId)) throw new ArgumentException("Unknown source item.");
			foreach (var id in m.InputBufferSlots.Concat(m.OutputBufferSlots))
				if (id != null && !items.Contains(id)) throw new ArgumentException($"Unknown buffer filter '{id}'.");
			Amounts(m.InitialItems, 0);
			if (m.SizeX < 1 || m.SizeY < 1 || m.Variant < 0) throw new ArgumentException("Invalid machine geometry.");
		}
		var assignedBuildings = new HashSet<BuildingKind>();
		foreach (var r in s.Research)
		{
			References(r.Items, items); References(r.Recipes, recipes); References(r.Prerequisites, research); References(r.Buildings, kinds);
			if (r.RequiredData < 0) throw new ArgumentException("Negative research cost.");
			foreach (var kind in r.Buildings) if (!assignedBuildings.Add(kind)) throw new ArgumentException("Duplicate building research target.");
		}
		var byId = s.Research.ToDictionary(r => r.Id); var visiting = new HashSet<string>(); var visited = new HashSet<string>();
		void Visit(string id)
		{
			if (visited.Contains(id)) return;
			if (!visiting.Add(id)) throw new ArgumentException("Cyclic research prerequisites.");
			foreach (var prerequisite in byId[id].Prerequisites) Visit(prerequisite);
			visiting.Remove(id); visited.Add(id);
		}
		foreach (string id in research) Visit(id);
	}
}
