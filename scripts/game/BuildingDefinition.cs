using System;
using System.Collections.Generic;
using Godot;

public enum BuildingKind { Source, Belt, Cutter, Market, Warehouse, Buyer, CopperSource, IronSource, Furnace, FurnaceMkII, Crossing, Splitter, ResearchLab }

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

internal sealed class BufferSlotDefinition(IReadOnlyList<string> acceptedItemIds)
{
    internal BufferSlotDefinition(params string[] acceptedItemIds) : this(Array.AsReadOnly(acceptedItemIds)) { }

    internal IReadOnlyList<string> AcceptedItemIds { get; } = acceptedItemIds;

    internal bool Accepts(string itemId)
    {
        for (int i = 0; i < AcceptedItemIds.Count; i++)
            if (AcceptedItemIds[i] == itemId) return true;
        return false;
    }
}

public sealed class BuildingDefinition
{
    public const int MaxAcceptedLevelGap = 2;
    public BuildingKind Kind { get; }
    public int Variant { get; }
    internal bool IsTransport => Kind is BuildingKind.Belt or BuildingKind.Crossing or BuildingKind.Splitter;
    public string Name { get; }
    public int Price { get; }
    public bool Locked => ResearchManager.Instance.IsBuildingLocked(Kind);
    internal string HoverDescription => $"{Name} ({Size.X}×{Size.Y}) · ¥{Price}\n{Description}";

    private string Description => Kind switch
    {
        BuildingKind.Source or BuildingKind.CopperSource or BuildingKind.IronSource =>
            $"供应{ItemManager.Instance.GetInfo(SourceItemId!).Name}（{PlacedBuilding.ResourceBoxCapacity} 单位）",
        BuildingKind.Belt => "单格定向输送物品",
        BuildingKind.Cutter => "将木材切割加工为木板",
        BuildingKind.Market => "接收并出售物品换取资金",
        BuildingKind.Warehouse => $"四向输入，可按出口筛选物品 · 最多 {PlacedBuilding.WarehouseTypeLimit} 种物品，每种 {PlacedBuilding.WarehouseStackLimit} 个",
        BuildingKind.Buyer => "消耗资金按设定自动采购物品",
        BuildingKind.Furnace => "将铜矿石或铁矿石冶炼为对应的金属锭",
        BuildingKind.FurnaceMkII => "以更高加工等级冶炼铜矿石或铁矿石",
        BuildingKind.Crossing => "两条独立线路交错输送 · Tab 切换线路 · 可免费替换传送带",
        BuildingKind.Splitter => "单向输入，向三个出口分流 · 可设优先出口 · 可直接替换传送带",
        BuildingKind.ResearchLab => "消耗有科研价值的物品积累独立进度，满 100% 产出 1 研究点",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };

    public Vector2I Size { get; }
    public IReadOnlyList<BuildingPort> InputPorts { get; }
    public IReadOnlyList<BuildingPort> OutputPorts { get; }
    internal bool AllowsConcurrentInputs { get; }
    public string? SourceItemId { get; }
    public int? ProcessingLevel { get; }
    public double BaseProcessingSeconds { get; }
    internal IReadOnlyList<BufferSlotDefinition> InputBufferSlots { get; }
    internal IReadOnlyList<BufferSlotDefinition> OutputBufferSlots { get; }
    private readonly IReadOnlyDictionary<string, string>? _recipes;

    internal BuildingDefinition(BuildingKind kind, string name, int price, Vector2I size,
        BuildingPort[] inputs, BuildingPort[] outputs,
        string? sourceItemId = null, int? processingLevel = null, IReadOnlyDictionary<string, string>? recipes = null,
        BufferSlotDefinition[]? inputBufferSlots = null, BufferSlotDefinition[]? outputBufferSlots = null,
        bool allowsConcurrentInputs = false, int variant = 0, double baseProcessingSeconds = 2.0)
    {
        Kind = kind;
        Variant = variant;
        Name = name;
        Price = price;
        Size = size;
        InputPorts = Array.AsReadOnly(inputs);
        OutputPorts = Array.AsReadOnly(outputs);
        AllowsConcurrentInputs = allowsConcurrentInputs;
        SourceItemId = sourceItemId;
        if (processingLevel is < 1 or > ItemDefinition.MaxLevel) throw new ArgumentOutOfRangeException(nameof(processingLevel));
        ProcessingLevel = processingLevel;
        BaseProcessingSeconds = baseProcessingSeconds;
        _recipes = recipes;
        if (processingLevel is int level && recipes != null && (inputBufferSlots == null || outputBufferSlots == null))
            ApplyDefaultBufferSlots(level, recipes, ref inputBufferSlots, ref outputBufferSlots);
        InputBufferSlots = inputBufferSlots == null ? Array.Empty<BufferSlotDefinition>() : Array.AsReadOnly(inputBufferSlots);
        OutputBufferSlots = outputBufferSlots == null ? Array.Empty<BufferSlotDefinition>() : Array.AsReadOnly(outputBufferSlots);
    }

    public Vector2I RotatedSize(int rotation) => (rotation & 1) == 0 ? Size : new(Size.Y, Size.X);

    internal string ProductFor(string inputId) => _recipes![inputId];

    internal bool CanProcess(ItemDefinition item) => ProcessingLevel is int level && MeetsProcessingLevel(item, level) &&
        (Kind == BuildingKind.ResearchLab || _recipes?.ContainsKey(item.Id) == true);

    private static bool MeetsProcessingLevel(ItemDefinition item, int level) =>
        Math.Abs(item.ProcessingDifficulty - level) <= MaxAcceptedLevelGap;

    private static void ApplyDefaultBufferSlots(int level, IReadOnlyDictionary<string, string> recipes,
        ref BufferSlotDefinition[]? inputSlots, ref BufferSlotDefinition[]? outputSlots)
    {
        var inputs = inputSlots == null ? new List<BufferSlotDefinition>(recipes.Count) : null;
        var outputs = outputSlots == null ? new List<BufferSlotDefinition>(recipes.Count) : null;
        var products = outputs != null ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (var (ingredient, product) in recipes)
        {
            if (!MeetsProcessingLevel(ItemManager.Instance.GetInfo(ingredient), level)) continue;
            inputs?.Add(new(ingredient));
            if (products?.Add(product) == true) outputs!.Add(new(product));
        }
        inputSlots ??= inputs!.ToArray();
        outputSlots ??= outputs!.ToArray();
    }
}

public static class BuildingCatalog
{
    private const int BeltPrice = 5;
    private static BuildingPort Port(Vector2I facing) => new(Vector2I.Zero, facing);
    internal static int WarehouseDirectionIndex(Vector2I facing) => facing switch
    {
        { Y: -1 } => 0, { X: 1 } => 1, { Y: 1 } => 2, _ => 3,
    };
    private static readonly BuildingPort[] WarehousePorts = { Port(Vector2I.Up), Port(Vector2I.Right), Port(Vector2I.Down), Port(Vector2I.Left) };
    private static readonly Dictionary<string, string> SawmillRecipes = new() { [ItemManager.WoodId] = ItemManager.PlankId };
    private static readonly Dictionary<string, string> FurnaceRecipes = new()
    {
        [ItemManager.CopperOreId] = ItemManager.CopperIngotId,
        [ItemManager.IronOreId] = ItemManager.IronIngotId,
    };
    private static readonly BufferSlotDefinition[] FurnaceInputSlots = [new(ItemManager.CopperOreId, ItemManager.IronOreId)];
    private static readonly BufferSlotDefinition[] FurnaceOutputSlots = [new(ItemManager.CopperIngotId, ItemManager.IronIngotId)];

    private static BuildingDefinition Source(BuildingKind kind, string itemId) =>
        new(kind, ItemManager.Instance.GetInfo(itemId).Name + "资源箱", 10, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }, sourceItemId: itemId);

    private static BuildingDefinition Machine(BuildingKind kind, string name, int price, int level, IReadOnlyDictionary<string, string> recipes) =>
        new(kind, name, price, Vector2I.One, new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right) },
            processingLevel: level, recipes: recipes);

    private static BuildingDefinition Furnace(BuildingKind kind, string name, int price, int level) =>
        new(kind, name, price, Vector2I.One, new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right) },
            processingLevel: level, recipes: FurnaceRecipes, inputBufferSlots: FurnaceInputSlots, outputBufferSlots: FurnaceOutputSlots);

    // Index i on either side belongs to route i, including after rotation.
    private static BuildingDefinition Crossing(int variant, Vector2I secondInput, Vector2I firstOutput, Vector2I secondOutput) =>
        new(BuildingKind.Crossing, "交叉器", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left), Port(secondInput) }, new[] { Port(firstOutput), Port(secondOutput) },
            allowsConcurrentInputs: true, variant: variant);

    private static readonly BuildingDefinition[] Crossings =
    {
        Crossing(0, Vector2I.Down, Vector2I.Right, Vector2I.Up),
        Crossing(1, Vector2I.Down, Vector2I.Up, Vector2I.Right),
        Crossing(2, Vector2I.Right, Vector2I.Up, Vector2I.Down),
    };

    internal static int VariantCount(BuildingKind kind) => kind switch
    {
        BuildingKind.Crossing => Crossings.Length,
        BuildingKind.Furnace when !Definitions[(int)BuildingKind.FurnaceMkII].Locked => 2,
        _ => 1
    };

    private static readonly BuildingDefinition[] Definitions =
    {
        Source(BuildingKind.Source, ItemManager.WoodId),
        new(BuildingKind.Belt, "传送带", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left), Port(Vector2I.Up), Port(Vector2I.Down) },
            new[] { Port(Vector2I.Right) }),
        Machine(BuildingKind.Cutter, "锯木机", 30, 1, SawmillRecipes),
        new(BuildingKind.Market, "出售站", 15, Vector2I.One,
            new[] { Port(Vector2I.Left) }, Array.Empty<BuildingPort>()),
        new(BuildingKind.Warehouse, "仓库", 40, Vector2I.One,
            WarehousePorts, WarehousePorts, allowsConcurrentInputs: true),
        new(BuildingKind.Buyer, "采购站", 20, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }),
        Source(BuildingKind.CopperSource, ItemManager.CopperOreId),
        Source(BuildingKind.IronSource, ItemManager.IronOreId),
        Furnace(BuildingKind.Furnace, "熔炉", 30, 1),
        Furnace(BuildingKind.FurnaceMkII, "熔炉 Mk.II", 50, 2),
        Crossings[0],
        new(BuildingKind.Splitter, "分流器", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right), Port(Vector2I.Down), Port(Vector2I.Up) }),
        new(BuildingKind.ResearchLab, "研究站", 45, new Vector2I(2, 1),
            new[] { Port(Vector2I.Left) }, Array.Empty<BuildingPort>(), processingLevel: 1,
            inputBufferSlots: [new(ItemManager.Instance.ItemIds)], baseProcessingSeconds: 10.0),
    };

    public static BuildingDefinition Get(BuildingKind kind, int variant = 0) => (kind, variant) switch
    {
        (_, 0) => Definitions[(int)kind],
        // Both furnace tiers keep their existing definitions and saved building IDs.
        (BuildingKind.Furnace, 1) => Definitions[(int)BuildingKind.FurnaceMkII],
        (BuildingKind.Crossing, _) when (uint)variant < Crossings.Length => Crossings[variant],
        _ => throw new ArgumentOutOfRangeException(nameof(variant))
    };
}
