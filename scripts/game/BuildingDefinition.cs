using System;
using System.Collections.Generic;
using Godot;

public enum BuildingKind { Source, Belt, Cutter, Market, Warehouse, Buyer, CopperSource, IronSource, Furnace, FurnaceMkII, Crossing, Splitter, BoxLv1, BoxLv2 }

// Facing points out of the building on both input and output ports.
public readonly record struct BuildingPort(Vector2I Cell, Vector2I Facing)
{
    internal BuildingPort Opposite => new(Cell + Facing, -Facing);

    public BuildingPort InWorld(Vector2I origin, Vector2I size, int rotation, bool mirrored = false)
    {
        var (x, y) = (Cell.X, Cell.Y);
        var (dx, dy) = (Facing.X, Facing.Y);
        if (mirrored) { x = size.X - 1 - x; dx = -dx; }
        return (rotation & 3) switch
        {
            0 => new(origin + new Vector2I(x, y), new Vector2I(dx, dy)),
            1 => new(origin + new Vector2I(size.Y - 1 - y, x), new Vector2I(-dy, dx)),
            2 => new(origin + new Vector2I(size.X - 1 - x, size.Y - 1 - y), new Vector2I(-dx, -dy)),
            _ => new(origin + new Vector2I(y, size.X - 1 - x), new Vector2I(dy, -dx)),
        };
    }
}

public sealed class BuildingDefinition
{
    public const int MaxAcceptedLevelGap = 2;
    public BuildingKind Kind { get; }
    public int Variant { get; }
    internal bool IsTransport => Kind is BuildingKind.Belt or BuildingKind.Crossing or BuildingKind.Splitter;
    internal bool IsBox => Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2;
    public int BoxLevel => Kind switch { BuildingKind.BoxLv1 => 1, BuildingKind.BoxLv2 => 2, _ => 0 };
    public string Name { get; }
    public int Price { get; }
    public Vector2I Size { get; }
    public IReadOnlyList<BuildingPort> InputPorts { get; }
    public IReadOnlyList<BuildingPort> OutputPorts { get; }
    internal bool AllowsConcurrentInputs { get; }
    public string? SourceItemId { get; }
    public int? ProcessingLevel { get; }
    private readonly IReadOnlyList<string> _acceptedItemIds;
    public IReadOnlyList<Recipe> Recipes { get; }
    internal IReadOnlyList<string> InputSlotIds { get; }
    internal IReadOnlyList<string> OutputSlotIds { get; }

    internal BuildingDefinition(BuildingKind kind, string name, int price, Vector2I size,
        BuildingPort[] inputs, BuildingPort[] outputs, IReadOnlyList<string> acceptedItemIds,
        string? sourceItemId = null, int? processingLevel = null, IReadOnlyList<Recipe>? recipes = null,
        bool allowsConcurrentInputs = false, int variant = 0)
    {
        Kind = kind;
        Variant = variant;
        Name = name;
        Price = price;
        Size = size;
        InputPorts = Array.AsReadOnly(inputs);
        OutputPorts = Array.AsReadOnly(outputs);
        AllowsConcurrentInputs = allowsConcurrentInputs;
        _acceptedItemIds = acceptedItemIds;
        SourceItemId = sourceItemId;
        if (processingLevel is < 1 or > ItemDefinition.MaxLevel) throw new ArgumentOutOfRangeException(nameof(processingLevel));
        ProcessingLevel = processingLevel;
        Recipes = recipes ?? Array.Empty<Recipe>();
        InputSlotIds = processingLevel.HasValue ? SlotIds(Recipes, outputs: false) : Array.Empty<string>();
        OutputSlotIds = processingLevel.HasValue ? SlotIds(Recipes, outputs: true) : Array.Empty<string>();
    }

    private static IReadOnlyList<string> SlotIds(IReadOnlyList<Recipe> recipes, bool outputs)
    {
        var ids = new List<string>();
        foreach (var recipe in recipes)
            foreach (var resource in outputs ? recipe.Outputs : recipe.Inputs)
                if (resource.ResourceId != RecipeManager.FundsId && !ids.Contains(resource.ResourceId))
                    ids.Add(resource.ResourceId);
        return ids.AsReadOnly();
    }

    public Vector2I RotatedSize(int rotation) => (rotation & 1) == 0 ? Size : new(Size.Y, Size.X);

    public bool Accepts(ItemDefinition item)
    {
        if (ProcessingLevel is int level && Math.Abs(item.ProcessingDifficulty - level) > MaxAcceptedLevelGap)
            return false;
        if (ProcessingLevel.HasValue)
        {
            foreach (var recipe in Recipes)
                foreach (var ingredient in recipe.Inputs)
                    if (ingredient.ResourceId == item.Id) return true;
            return false;
        }
        for (int i = 0; i < _acceptedItemIds.Count; i++)
            if (_acceptedItemIds[i] == item.Id)
                return true;
        return false;
    }
}

public static class BuildingCatalog
{
    private const int BeltPrice = 5;
    private static BuildingPort Port(Vector2I facing) => new(Vector2I.Zero, facing);
    private static readonly BuildingPort[] WarehousePorts = { Port(Vector2I.Up), Port(Vector2I.Right), Port(Vector2I.Down), Port(Vector2I.Left) };

    internal static int RestoreWarehouseDirection(int legacyPort, int rotation, bool mirrored)
    {
        // Legacy filters and shipments used local left, up, right, down before the transform.
        var local = WarehousePorts[(legacyPort + 3) % WarehousePorts.Length];
        return local.InWorld(Vector2I.Zero, Vector2I.One, rotation, mirrored).Facing switch
        {
            { Y: -1 } => 0, { X: 1 } => 1, { Y: 1 } => 2, _ => 3,
        };
    }
    private static readonly IReadOnlyList<Recipe> SawmillRecipes = Array.AsReadOnly(new[]
    {
        RecipeManager.Instance.GetInfo(RecipeManager.SawingId),
    });
    private static readonly IReadOnlyList<Recipe> FurnaceRecipes = Array.AsReadOnly(new[]
    {
        RecipeManager.Instance.GetInfo(RecipeManager.CopperSmeltingId),
        RecipeManager.Instance.GetInfo(RecipeManager.IronSmeltingId),
    });

    private static BuildingDefinition Source(BuildingKind kind, string itemId) =>
        new(kind, ItemManager.Instance.GetInfo(itemId).Name + "资源箱", 10, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }, Array.Empty<string>(), sourceItemId: itemId,
            recipes: Array.AsReadOnly(new[] { RecipeManager.Instance.GetInfo(RecipeManager.SourceId(itemId)) }));

    private static BuildingDefinition Machine(BuildingKind kind, string name, int price, int level, IReadOnlyList<Recipe> recipes) =>
        new(kind, name, price, Vector2I.One, new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right) },
            Array.Empty<string>(), processingLevel: level, recipes: recipes);

    // Index i on either side belongs to route i, including after rotation.
    private static BuildingDefinition Crossing(int variant, Vector2I secondInput, Vector2I firstOutput, Vector2I secondOutput) =>
        new(BuildingKind.Crossing, "交叉器", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left), Port(secondInput) }, new[] { Port(firstOutput), Port(secondOutput) },
            ItemManager.Instance.ItemIds, allowsConcurrentInputs: true, variant: variant);

    private static readonly BuildingDefinition[] Crossings =
    {
        Crossing(0, Vector2I.Down, Vector2I.Right, Vector2I.Up),
        Crossing(1, Vector2I.Down, Vector2I.Up, Vector2I.Right),
        Crossing(2, Vector2I.Right, Vector2I.Up, Vector2I.Down),
    };
    internal static int CrossingVariantCount => Crossings.Length;

    private static readonly BuildingDefinition[] Definitions =
    {
        Source(BuildingKind.Source, ItemManager.WoodId),
        new(BuildingKind.Belt, "传送带", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left), Port(Vector2I.Up), Port(Vector2I.Down) },
            new[] { Port(Vector2I.Right) }, ItemManager.Instance.ItemIds),
        Machine(BuildingKind.Cutter, "锯木机", 30, 1, SawmillRecipes),
        new(BuildingKind.Market, "出售站", 15, Vector2I.One,
            new[] { Port(Vector2I.Left) }, Array.Empty<BuildingPort>(), ItemManager.Instance.ItemIds,
            recipes: Array.AsReadOnly(Array.ConvertAll(System.Linq.Enumerable.ToArray(ItemManager.Instance.ItemIds),
                id => RecipeManager.Instance.GetInfo(RecipeManager.SaleId(id))))),
        new(BuildingKind.Warehouse, "仓库", 40, Vector2I.One,
            WarehousePorts, WarehousePorts, ItemManager.Instance.ItemIds, allowsConcurrentInputs: true),
        new(BuildingKind.Buyer, "采购站", 20, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }, ItemManager.Instance.ItemIds),
        Source(BuildingKind.CopperSource, ItemManager.CopperOreId),
        Source(BuildingKind.IronSource, ItemManager.IronOreId),
        Machine(BuildingKind.Furnace, "熔炉", 30, 1, FurnaceRecipes),
        Machine(BuildingKind.FurnaceMkII, "熔炉 Mk.II", 50, 2, FurnaceRecipes),
        Crossings[0],
        new(BuildingKind.Splitter, "分流器", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right), Port(Vector2I.Down), Port(Vector2I.Up) }, ItemManager.Instance.ItemIds),
        CreateBox(BuildingKind.BoxLv1, "工厂盒子 Lv.1", 60, 1),
        CreateBox(BuildingKind.BoxLv2, "工厂盒子 Lv.2", 140, 2),
    };

    /// <summary>
    /// Factory boxes expose every exterior edge cell as a potential bidirectional port slot.
    /// Actual active input/output ports are determined by the assigned BoxBlueprint.
    /// </summary>
    private static BuildingDefinition CreateBox(BuildingKind kind, string name, int price, int n)
    {
        var ports = BoxGeometry.ExteriorPorts(n);
        return new(kind, name, price, new Vector2I(n, n), ports, ports, ItemManager.Instance.ItemIds, allowsConcurrentInputs: true);
    }

    public static BuildingDefinition Get(BuildingKind kind, int variant = 0) =>
        variant == 0 ? Definitions[(int)kind] : kind == BuildingKind.Crossing && (uint)variant < Crossings.Length
            ? Crossings[variant] : throw new ArgumentOutOfRangeException(nameof(variant));
}
