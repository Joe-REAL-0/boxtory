using System;
using System.Collections.Generic;
using Godot;

public enum BuildingKind { Source, Belt, Cutter, Market, Warehouse, Buyer, CopperSource, IronSource, Furnace, FurnaceMkII, Crossing, Splitter }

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

internal sealed class BufferSlotDefinition(params string[] acceptedItemIds)
{
    internal IReadOnlyList<string> AcceptedItemIds { get; } = Array.AsReadOnly(acceptedItemIds);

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
    public Vector2I Size { get; }
    public IReadOnlyList<BuildingPort> InputPorts { get; }
    public IReadOnlyList<BuildingPort> OutputPorts { get; }
    internal bool AllowsConcurrentInputs { get; }
    public string? SourceItemId { get; }
    public int? ProcessingLevel { get; }
    internal IReadOnlyList<BufferSlotDefinition> InputBufferSlots { get; }
    internal IReadOnlyList<BufferSlotDefinition> OutputBufferSlots { get; }
    private readonly IReadOnlyDictionary<string, string>? _recipes;

    internal BuildingDefinition(BuildingKind kind, string name, int price, Vector2I size,
        BuildingPort[] inputs, BuildingPort[] outputs,
        string? sourceItemId = null, int? processingLevel = null, IReadOnlyDictionary<string, string>? recipes = null,
        BufferSlotDefinition[]? inputBufferSlots = null, BufferSlotDefinition[]? outputBufferSlots = null,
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
        SourceItemId = sourceItemId;
        if (processingLevel is < 1 or > ItemDefinition.MaxLevel) throw new ArgumentOutOfRangeException(nameof(processingLevel));
        ProcessingLevel = processingLevel;
        _recipes = recipes;
        InputBufferSlots = inputBufferSlots == null ? Array.Empty<BufferSlotDefinition>() : Array.AsReadOnly(inputBufferSlots);
        OutputBufferSlots = outputBufferSlots == null ? Array.Empty<BufferSlotDefinition>() : Array.AsReadOnly(outputBufferSlots);
    }

    public Vector2I RotatedSize(int rotation) => (rotation & 1) == 0 ? Size : new(Size.Y, Size.X);

    internal string ProductFor(string inputId) => _recipes![inputId];

    internal bool CanProcess(ItemDefinition item) => ProcessingLevel is int level &&
        Math.Abs(item.ProcessingDifficulty - level) <= MaxAcceptedLevelGap && _recipes?.ContainsKey(item.Id) == true;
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
    private static readonly BufferSlotDefinition[] FurnaceInputs = { new(ItemManager.CopperOreId), new(ItemManager.IronOreId) };
    private static readonly BufferSlotDefinition[] FurnaceOutputs = { new(ItemManager.CopperIngotId), new(ItemManager.IronIngotId) };

    private static BuildingDefinition Source(BuildingKind kind, string itemId) =>
        new(kind, ItemManager.Instance.GetInfo(itemId).Name + "资源箱", 10, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }, sourceItemId: itemId);

    private static BuildingDefinition Machine(BuildingKind kind, string name, int price, int level, IReadOnlyDictionary<string, string> recipes,
        BufferSlotDefinition[] inputs, BufferSlotDefinition[] outputs) =>
        new(kind, name, price, Vector2I.One, new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right) },
            processingLevel: level, recipes: recipes, inputBufferSlots: inputs, outputBufferSlots: outputs);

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
        BuildingKind.Furnace => 2,
        _ => 1
    };

    private static readonly BuildingDefinition[] Definitions =
    {
        Source(BuildingKind.Source, ItemManager.WoodId),
        new(BuildingKind.Belt, "传送带", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left), Port(Vector2I.Up), Port(Vector2I.Down) },
            new[] { Port(Vector2I.Right) }),
        Machine(BuildingKind.Cutter, "锯木机", 30, 1, SawmillRecipes,
            new BufferSlotDefinition[] { new(ItemManager.WoodId) }, new BufferSlotDefinition[] { new(ItemManager.PlankId) }),
        new(BuildingKind.Market, "出售站", 15, Vector2I.One,
            new[] { Port(Vector2I.Left) }, Array.Empty<BuildingPort>()),
        new(BuildingKind.Warehouse, "仓库", 40, Vector2I.One,
            WarehousePorts, WarehousePorts, allowsConcurrentInputs: true),
        new(BuildingKind.Buyer, "采购站", 20, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }),
        Source(BuildingKind.CopperSource, ItemManager.CopperOreId),
        Source(BuildingKind.IronSource, ItemManager.IronOreId),
        Machine(BuildingKind.Furnace, "熔炉", 30, 1, FurnaceRecipes, FurnaceInputs, FurnaceOutputs),
        Machine(BuildingKind.FurnaceMkII, "熔炉 Mk.II", 50, 2, FurnaceRecipes, FurnaceInputs, FurnaceOutputs),
        Crossings[0],
        new(BuildingKind.Splitter, "分流器", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right), Port(Vector2I.Down), Port(Vector2I.Up) }),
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
