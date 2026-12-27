#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>Owns resource-backed machine prototypes; placed machines receive independent copies.</summary>
public partial class MachineManager : Node
{
	public static MachineManager Instance { get; private set; } = null!;
	[Export] private Godot.Collections.Dictionary<BuildingKind, Texture2D> _machineArt = new();
	[Export] private Texture2D _junctionStates = null!;
	[Export] private Godot.Collections.Array<Texture2D> _beltArt = new();
	internal Texture2D MachineArt(BuildingKind kind) => _machineArt[kind];
	internal Texture2D JunctionStates => _junctionStates;
	internal Texture2D BeltArt(int variant) => _beltArt[variant];

	private readonly Dictionary<(BuildingKind Kind, int Variant), BuildingDefinition> _prototypes = new();
	private readonly Dictionary<BuildingKind, int> _variantCounts = new();
	private readonly Dictionary<(BuildingKind Kind, int Variant), bool> _unlocked = new();

	internal IEnumerable<(BuildingKind Kind, int Variant, string Name)> MosaicMachines
	{
		get
		{
			foreach (var definition in _prototypes.Values)
				yield return (definition.Kind, definition.Variant, definition.BaseName);
		}
	}

	public override void _EnterTree()
	{
		if (_junctionStates is null) throw new InvalidOperationException("MachineManager scene is missing the junction state atlas.");
		Instance = this;
		ResetToResources();
	}

	public void ResetToResources()
	{
		_prototypes.Clear();
		_variantCounts.Clear();
		_unlocked.Clear();
		foreach (var resource in CatalogLoader.Load().Machines)
		{
			var recipes = new Recipe[resource.RecipeIds.Length];
			for (int i = 0; i < recipes.Length; i++) recipes[i] = RecipeManager.Instance.Create(resource.RecipeIds[i]);
			var definition = new BuildingDefinition(resource.Kind, resource.DisplayName, resource.Price, resource.Size,
				ReadPorts(resource.InputPorts), ReadPorts(resource.OutputPorts),
				resource.AcceptsAllItems ? ItemManager.Instance.ItemIds : Array.AsReadOnly((string[])resource.AcceptedItemIds.Clone()),
				string.IsNullOrEmpty(resource.SourceItemId) ? null : resource.SourceItemId,
				resource.ProcessingLevel == 0 ? null : resource.ProcessingLevel, Array.AsReadOnly(recipes),
				resource.AllowsConcurrentInputs, resource.Variant, ReadSlots(resource.InputBufferSlots), ReadSlots(resource.OutputBufferSlots),
				Recipe.ReadAmounts(resource.InitialItems), resource.InputStackLimit, resource.OutputStackLimit, resource.Description);
			_prototypes.Add((definition.Kind, definition.Variant), definition);
			_unlocked.Add((definition.Kind, definition.Variant), resource.Unlocked);
			_variantCounts[definition.Kind] = Math.Max(_variantCounts.GetValueOrDefault(definition.Kind), definition.Variant + 1);
		}
		PrototypeCatalog.NotifyChanged();
	}

	public override void _ExitTree()
	{
		if (Instance == this) Instance = null!;
	}

	private static BuildingPort[] ReadPorts(Godot.Collections.Array<PortResource> ports)
	{
		var result = new BuildingPort[ports.Count];
		for (int i = 0; i < result.Length; i++) result[i] = new(ports[i].Cell, ports[i].Facing);
		return result;
	}

	private static BufferSlotDefinition[] ReadSlots(Godot.Collections.Array<BufferSlotResource> slots)
	{
		var result = new BufferSlotDefinition[slots.Count];
		for (int i = 0; i < result.Length; i++) result[i] = new(string.IsNullOrEmpty(slots[i].FilterItemId) ? null : slots[i].FilterItemId);
		return result;
	}
	private static (BuildingKind, int) PrototypeKey(BuildingKind kind, int variant) =>
		(kind, variant == 1 && BuildingDefinition.HasCornerLayout(kind) ? 0 : variant);

	public bool IsUnlocked(BuildingKind kind, int variant = 0) => _unlocked[PrototypeKey(kind, variant)];
	public void SetUnlocked(BuildingKind kind, bool unlocked, int variant = 0)
	{
		var key = PrototypeKey(kind, variant);
		if (!_prototypes.ContainsKey(key)) throw new KeyNotFoundException($"Unknown machine '{kind}:{variant}'.");
		_unlocked[key] = unlocked;
		PrototypeCatalog.NotifyChanged();
	}
	public void SetUnlocked(BuildingKind kind, int variant, bool unlocked) => SetUnlocked(kind, unlocked, variant);
	internal void SetResearchGrant(BuildingKind kind, bool unlocked)
	{
		foreach (var key in _prototypes.Keys)
			if (key.Kind == kind && BuildingDefinition.TransportLevelFor(kind, key.Variant) <= 1) _unlocked[key] = unlocked;
		PrototypeCatalog.NotifyChanged();
	}
	internal List<MachineUnlockSaveData> ExportUnlocks()
	{
		var result = new List<MachineUnlockSaveData>(_unlocked.Count);
		foreach (var (key, unlocked) in _unlocked) result.Add(new(key.Kind, key.Variant, unlocked));
		return result;
	}
	public List<MachinePrototypeSnapshot> ExportPrototypeSnapshot()
	{
		var result = new List<MachinePrototypeSnapshot>();
		foreach (var (key, definition) in _prototypes) result.Add(MachinePrototypeSnapshot.Capture(definition, _unlocked[key]));
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<MachinePrototypeSnapshot> snapshot)
	{
		var baseline = CatalogLoader.Load().Machines.ToDictionary(machine => (machine.Kind, machine.Variant));
		var text = new LegacyPrototypeText("machine");
		var next = new Dictionary<(BuildingKind Kind, int Variant), BuildingDefinition>();
		foreach (var saved in snapshot)
		{
			var key = (saved.Kind, saved.Variant);
			string name = saved.Name, description = saved.Description;
			if (baseline.TryGetValue(key, out var resource))
			{
				name = text.Normalize(name, resource.DisplayName);
				description = text.Normalize(description, resource.Description);
			}
			next.Add(key, saved.Create(name, description));
		}
		_prototypes.Clear(); _variantCounts.Clear(); _unlocked.Clear();
		foreach (var saved in snapshot)
		{
			var key = (saved.Kind, saved.Variant);
			_prototypes.Add(key, next[key]); _unlocked.Add(key, saved.Unlocked);
			_variantCounts[saved.Kind] = Math.Max(_variantCounts.GetValueOrDefault(saved.Kind), saved.Variant + 1);
		}
		PrototypeCatalog.NotifyChanged();
	}

	public BuildingDefinition Create(BuildingKind kind, int variant = 0) => _prototypes[PrototypeKey(kind, variant)].Copy(variant);
	internal Vector2I GetRotatedSize(BuildingKind kind, int variant, int rotation) => _prototypes[PrototypeKey(kind, variant)].RotatedSize(rotation);

	public BuildingDefinition GetInfo(BuildingKind kind, int variant = 0) => Create(kind, variant);

	public int VariantCount(BuildingKind kind) => BuildingDefinition.HasCornerLayout(kind) ? 2 : _variantCounts[kind];
	internal int DemoVariantCount(BuildingKind kind) => BuildingDefinition.IsTransportKind(kind)
		? kind == BuildingKind.Crossing ? 3 : 1
		: VariantCount(kind);

	internal static int RestoreWarehouseDirection(int legacyPort, int rotation, bool mirrored)
	{
		// Legacy filters and shipments used local left, up, right, down before the transform.
		var ports = Instance._prototypes[(BuildingKind.Warehouse, 0)].OutputPorts;
		var local = ports[(legacyPort + 3) % ports.Count];
		return local.InWorld(Vector2I.Zero, Vector2I.One, rotation, mirrored).Facing switch
		{
			{ Y: -1 } => 0, { X: 1 } => 1, { Y: 1 } => 2, _ => 3,
		};
	}
}
