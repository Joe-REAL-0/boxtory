#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>Owns resource-backed machine prototypes; placed machines receive independent copies.</summary>
public partial class MachineManager : Node
{
	public static MachineManager Instance { get; private set; } = null!;
	private readonly Dictionary<(BuildingKind Kind, int Variant), BuildingDefinition> _prototypes = new();
	private readonly Dictionary<BuildingKind, int> _variantCounts = new();
	private readonly Dictionary<(BuildingKind Kind, int Variant), bool> _unlocked = new();

	public override void _EnterTree()
	{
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
				ReadPorts(resource.InputPorts), ReadPorts(resource.OutputPorts), Array.AsReadOnly((string[])resource.AcceptedItemIds.Clone()),
				string.IsNullOrEmpty(resource.SourceItemId) ? null : resource.SourceItemId,
				resource.ProcessingLevel == 0 ? null : resource.ProcessingLevel, Array.AsReadOnly(recipes),
				resource.AllowsConcurrentInputs, resource.Variant, ReadSlots(resource.InputBufferSlots), ReadSlots(resource.OutputBufferSlots),
				Recipe.ReadAmounts(resource.InitialItems), resource.InputStackLimit, resource.OutputStackLimit, resource.Description);
			_prototypes.Add((definition.Kind, definition.Variant), definition);
			_unlocked.Add((definition.Kind, definition.Variant), resource.Unlocked || definition.IsBox);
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
		for (int i = 0; i < result.Length; i++) result[i] = new((string[])slots[i].AcceptedItemIds.Clone());
		return result;
	}
	private static (BuildingKind Kind, int Variant) Key(BuildingKind kind, int variant) =>
		kind == BuildingKind.Furnace && variant == 1 ? (BuildingKind.FurnaceMkII, 0) : (kind, variant);
	public bool IsUnlocked(BuildingKind kind, int variant = 0) => _unlocked[Key(kind, variant)];
	public void SetUnlocked(BuildingKind kind, bool unlocked, int variant = 0)
	{
		var key = Key(kind, variant);
		if (!_prototypes.ContainsKey(key)) throw new KeyNotFoundException($"Unknown machine '{kind}:{variant}'.");
		_unlocked[key] = unlocked;
		PrototypeCatalog.NotifyChanged();
	}
	public void SetUnlocked(BuildingKind kind, int variant, bool unlocked) => SetUnlocked(kind, unlocked, variant);
	internal void Grant(BuildingKind kind)
	{
		foreach (var key in _prototypes.Keys) if (key.Kind == kind) _unlocked[key] = true;
		PrototypeCatalog.NotifyChanged();
	}
	public List<MachinePrototypeSnapshot> ExportPrototypeSnapshot()
	{
		var result = new List<MachinePrototypeSnapshot>();
		foreach (var (key, definition) in _prototypes) result.Add(MachinePrototypeSnapshot.Capture(definition, _unlocked[key]));
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<MachinePrototypeSnapshot> snapshot)
	{
		var next = new Dictionary<(BuildingKind Kind, int Variant), BuildingDefinition>();
		foreach (var saved in snapshot) next.Add((saved.Kind, saved.Variant), saved.Create());
		_prototypes.Clear(); _variantCounts.Clear(); _unlocked.Clear();
		foreach (var saved in snapshot)
		{
			var key = (saved.Kind, saved.Variant);
			_prototypes.Add(key, next[key]); _unlocked.Add(key, saved.Unlocked);
			_variantCounts[saved.Kind] = Math.Max(_variantCounts.GetValueOrDefault(saved.Kind), saved.Variant + 1);
		}
		PrototypeCatalog.NotifyChanged();
	}

	public BuildingDefinition Create(BuildingKind kind, int variant = 0)
	{
		// Preserve the furnace selector and saved kind/variant identity.
		if (kind == BuildingKind.Furnace && variant == 1) return _prototypes[(BuildingKind.FurnaceMkII, 0)].Copy();
		return _prototypes[(kind, variant)].Copy();
	}

	public BuildingDefinition GetInfo(BuildingKind kind, int variant = 0) => Create(kind, variant);

	public int VariantCount(BuildingKind kind, bool freeBuild = false) =>
		kind == BuildingKind.Furnace && (freeBuild || IsUnlocked(BuildingKind.FurnaceMkII))
			? 2 : _variantCounts[kind];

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
