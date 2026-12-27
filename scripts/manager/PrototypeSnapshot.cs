#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Godot;

// Save data deliberately contains no Godot resources or engine vector structs.
public sealed class PrototypeSnapshot
{
	public List<ItemPrototypeSnapshot> Items { get; set; } = new();
	public List<RecipePrototypeSnapshot> Recipes { get; set; } = new();
	public List<MachinePrototypeSnapshot> Machines { get; set; } = new();
	// The backing list exists only for full in-memory snapshots and pre-v22 save migrations.
	[JsonInclude, JsonPropertyName("research"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	private List<ResearchPrototypeSnapshot>? _research;
	[JsonIgnore]
	public List<ResearchPrototypeSnapshot> Research { get => _research ??= []; set => _research = value; }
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
	public bool Unlocked { get; set; } = true;
	public List<AmountPrototypeSnapshot> Inputs { get; set; } = new();
	public List<AmountPrototypeSnapshot> Outputs { get; set; } = new();
	internal RecipeResource ToResource() => new() { Id = Id, DurationTicks = DurationTicks, PackingLevelDelta = PackingLevelDelta,
		Unlocked = Unlocked, Inputs = AmountPrototypeSnapshot.Resources(Inputs), Outputs = AmountPrototypeSnapshot.Resources(Outputs) };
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
	internal BuildingDefinition Create(string name, string description) => new(Kind, name, Price, new(SizeX, SizeY), InputPorts.Select(p => p.Create()).ToArray(),
		OutputPorts.Select(p => p.Create()).ToArray(), Array.AsReadOnly(AcceptedItemIds.ToArray()), SourceItemId, ProcessingLevel,
		Array.AsReadOnly(RecipeIds.Select(id => RecipeManager.Instance.Create(id)).ToArray()), AllowsConcurrentInputs, Variant,
		InputBufferSlots.Select(id => new BufferSlotDefinition(id)).ToArray(), OutputBufferSlots.Select(id => new BufferSlotDefinition(id)).ToArray(),
		Recipe.ReadAmounts(AmountPrototypeSnapshot.Resources(InitialItems)), InputStackLimit, OutputStackLimit, description);
}
public sealed class ResearchPrototypeSnapshot
{
	public string Id { get; set; } = "";
	public string Name { get; set; } = "";
	public string Description { get; set; } = "";
	public ResearchCategory Category { get; set; }
	public int Column { get; set; }
	public int RequiredData { get; set; }
	public int RequiredFunds { get; set; }
	public List<BuildingKind> Buildings { get; set; } = new();
	public List<string> Prerequisites { get; set; } = new();
	public List<string> Items { get; set; } = new();
	public List<string> Recipes { get; set; } = new();
	public List<ResearchFeature> Features { get; set; } = new();
	public bool Unlocked { get; set; }
}
internal readonly struct LegacyPrototypeText
{
	private readonly Translation _chinese;

	internal LegacyPrototypeText(string domain)
	{
		_chinese = ResourceLoader.Load<Translation>($"res://data/localization/zh/{domain}.po")
			?? throw new InvalidOperationException($"The Chinese {domain} translation could not be loaded.");
	}

	internal string Normalize(string source, string key)
	{
		if (source == key) return source;
		// The engine coupler retains historical IDs so saved stock and blueprint filters still match.
		if (key == "item.folding_iris.name" && source is "折叠光圈" or "奇点飞轮") return key;
		if (key == "research.p06.name" && source is "折叠光圈装配" or "奇点飞轮装配") return key;
		if (key == "research.p06.description" && source is "以奇点薄片制成能一起闭合的光圈叶片，由电机带动叶片收拢。电机与光圈可直接装成一级折叠引擎，不必另造电池、盒芯和盒壳。" or
			"把两片奇点薄片对称嵌在铜散热片两端，做成奇点飞轮。电机带动飞轮匀速旋转，两片薄片交替维持工厂盒的折叠场，铜鳍片随飞轮转动，把热量散出去。") return key;
		string chinese = _chinese.GetMessage(key).ToString();
		return chinese.Length > 0 && source == chinese ? key : source;
	}
}

public static class PrototypeCatalog
{
	public static long Revision { get; private set; }
	public static event Action? Changed;
	private static int _changeDepth;
	internal static void BeginChange() => _changeDepth++;
	internal static void EndChange() { if (--_changeDepth == 0) NotifyChanged(); }
	internal static void NotifyChanged() { if (_changeDepth != 0) return; Revision++; Changed?.Invoke(); }
	internal static PrototypeSnapshot CaptureFactory() => new()
	{
		Items = ItemManager.Instance.ExportPrototypeSnapshot(), Recipes = RecipeManager.Instance.ExportPrototypeSnapshot(),
		Machines = MachineManager.Instance.ExportPrototypeSnapshot(),
	};

	// Full, in-memory snapshots are used for rollback and historical migrations, never for new slots.
	public static PrototypeSnapshot Capture()
	{
		var snapshot = CaptureFactory();
		snapshot.Research = ResearchManager.Instance.ExportPrototypeSnapshot();
		return snapshot;
	}
	public static void Restore(PrototypeSnapshot snapshot)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		var baseline = CatalogLoader.Load();
		if (!Unique(snapshot.Research.Select(r => r.Id)).SetEquals(baseline.Research.Select(r => r.Id)))
			throw new ArgumentException("Incomplete in-memory research catalog.");
		ValidateResearch(snapshot.Research, baseline.Items.Select(i => i.Id).ToHashSet(), baseline.Recipes.Select(r => r.Id).ToHashSet(),
			baseline.Machines.Select(m => m.Kind).ToHashSet());
		BeginChange();
		try
		{
			Validate(snapshot, snapshot.Machines, baseline);
			ItemManager.Instance.ImportPrototypeSnapshot(snapshot.Items);
			RecipeManager.Instance.ImportPrototypeSnapshot(snapshot.Recipes);
			MachineManager.Instance.ImportPrototypeSnapshot(snapshot.Machines);
			ResearchManager.Instance.ImportPrototypeSnapshot(snapshot.Research);
		}
		finally { EndChange(); }
	}
	public static void ResetToResources()
	{
		ResearchManager.Instance.Reset();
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
		var machines = Unique(machineSnapshots.Select(x => (x.Kind, x.Variant)));
		if (!items.SetEquals(baseline.Items.Select(x => x.Id)) || !recipes.SetEquals(baseline.Recipes.Select(x => x.Id)) ||
			!machines.SetEquals(baseline.Machines.Select(x => (x.Kind, x.Variant))))
			throw new ArgumentException("Prototype snapshot must contain exactly the catalog definitions.");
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
	}

	internal static void ValidateResearch(List<ResearchPrototypeSnapshot> nodes, HashSet<string> items,
		HashSet<string> recipes, HashSet<BuildingKind> kinds)
	{
		var research = Unique(nodes.Select(r => r.Id));
		_ = Unique(nodes.Select(r => (r.Category, r.Column)));
		var assignedBuildings = new HashSet<BuildingKind>();
		foreach (var r in nodes)
		{
			References(r.Items, items); References(r.Recipes, recipes); References(r.Prerequisites, research); References(r.Buildings, kinds);
			foreach (var feature in Unique(r.Features))
				if (!Enum.IsDefined(feature)) throw new ArgumentException($"Unknown research feature '{feature}' in '{r.Id}'.");
			if (!Enum.IsDefined(r.Category) || r.Column < 0 || string.IsNullOrWhiteSpace(r.Description) ||
				r.RequiredData < 0 || r.RequiredFunds < 0 || r.RequiredData > 0 && r.RequiredFunds > 0 ||
				r.RequiredFunds is > 0 and < ResearchManager.MinimumTechPrice ||
				r.RequiredData == 0 && r.RequiredFunds == 0 && r.Prerequisites.Count != 0)
				throw new ArgumentException($"Invalid layout or cost for research '{r.Id}'.");
			foreach (var kind in r.Buildings) if (!assignedBuildings.Add(kind)) throw new ArgumentException("Duplicate building research target.");
		}
		var byId = nodes.ToDictionary(r => r.Id); var visiting = new HashSet<string>(); var visited = new HashSet<string>();
		void Visit(string id)
		{
			if (visited.Contains(id)) return;
			if (!visiting.Add(id)) throw new ArgumentException("Cyclic research prerequisites.");
			foreach (var prerequisite in byId[id].Prerequisites) Visit(prerequisite);
			visiting.Remove(id); visited.Add(id);
		}
		foreach (string id in research) Visit(id);
		var main = nodes.Where(r => r.Category == ResearchCategory.Main).OrderBy(r => r.Column).ToArray();
		string[] milestones = ["K00", "K01", "K03", "K04", "K05", "K06", "K07"];
		if (main.Length != milestones.Length) throw new ArgumentException("Expected seven main research milestones.");
		for (int i = 0; i < main.Length; i++)
			if (main[i].Id != milestones[i] || i > 0 && !main[i].Prerequisites.Contains(main[i - 1].Id))
				throw new ArgumentException("Invalid main research sequence.");
		bool DependsOn(string node, string prerequisite) =>
			node == prerequisite || byId[node].Prerequisites.Any(id => DependsOn(id, prerequisite));
		foreach (var r in nodes)
			if (r.RequiredFunds > 0 && r.Id != ResearchManager.ResearchStationTechnology && DependsOn(r.Id, ResearchManager.ResearchStationTechnology) ||
				r.RequiredData > 0 && (r.Id == ResearchManager.ResearchStationTechnology || !DependsOn(r.Id, ResearchManager.ResearchStationTechnology)))
				throw new ArgumentException($"Research '{r.Id}' is on the wrong side of the research station milestone.");
	}
}
