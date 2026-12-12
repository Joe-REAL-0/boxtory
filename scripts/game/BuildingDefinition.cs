using System;
using System.Collections.Generic;
using Godot;

public enum BuildingKind { Source, Belt, Cutter, Market, Warehouse, Buyer, CopperSource, IronSource, Furnace, FurnaceMkII, Crossing, Splitter, BoxLv1, BoxLv2, ResearchLab }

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

    internal bool Accepts(string id)
    {
        for (int i = 0; i < AcceptedItemIds.Count; i++)
            if (AcceptedItemIds[i] == id) return true;
        return false;
    }
}

public sealed class BuildingDefinition
{
    public const int MaxAcceptedLevelGap = 2;
    public BuildingKind Kind { get; }
    public int Variant { get; }
    internal bool IsTransport => Kind is BuildingKind.Belt or BuildingKind.Crossing or BuildingKind.Splitter;
    public int TransportLevel => IsTransport ? (Kind == BuildingKind.Crossing ? Variant / 3 : Variant) + 1 : 0;
    private int DispatchIntervalTicks => TransportLevel switch { 1 => 20, 2 => 10, 3 => 4, _ => 1 };
    internal int TransferTicks => Kind == BuildingKind.Belt ? 2 * DispatchIntervalTicks : DispatchIntervalTicks;
    internal int HalfTransferTicks => Math.Max(1, TransferTicks / 2);
    internal int TravelTicksTo(BuildingDefinition receiver) => Kind == BuildingKind.Belt ? HalfTransferTicks :
        receiver.Kind == BuildingKind.Belt ? receiver.HalfTransferTicks + (IsTransport ? HalfTransferTicks : 0) : TransferTicks;
    internal int ItemsPerMinute => BuildingManager.TicksPerSecond * 60 / DispatchIntervalTicks;
    internal string TransportRate => $"{ItemsPerMinute} 件/min · {(Kind == BuildingKind.Belt ? "整格用时" : "发货间隔")} {TransferTicks} tick";
    internal bool IsBox => Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2;
    public int BoxLevel => Kind switch { BuildingKind.BoxLv1 => 1, BuildingKind.BoxLv2 => 2, _ => 0 };
    public string Name { get; }
    public int Price { get; }
    internal IReadOnlyList<ResourceAmount> InitialItems { get; }
    internal int PlacementPrice { get; }
    public bool Locked => ResearchManager.Instance.IsBuildingLocked(Kind);
    internal string HoverDescription => IsTransport
        ? $"Lv.{TransportLevel} · {TransportRate} · {Size.X}×{Size.Y} · ¥{PlacementPrice}\n{Description}"
        : $"{Size.X}×{Size.Y} · ¥{PlacementPrice}\n{Description}";

    private string Description => Kind switch
    {
        BuildingKind.Source or BuildingKind.CopperSource or BuildingKind.IronSource =>
            $"供应{ItemManager.Instance.GetInfo(SourceItemId!).Name}（{PlacedBuilding.ResourceBoxCapacity} 单位）",
        BuildingKind.Belt => "输送物品 · Tab 切换等级",
        BuildingKind.Cutter => "将木材切割加工为木板",
        BuildingKind.Market => "接收并出售物品换取资金",
        BuildingKind.Warehouse => $"四向输入，可按出口筛选物品 · {PlacedBuilding.WarehouseInputSlots} 个通用槽，每槽 {PlacedBuilding.WarehouseInputCapacity} 件",
        BuildingKind.Buyer => "消耗资金按设定自动采购物品",
        BuildingKind.Furnace => "将铜矿石或铁矿石冶炼为对应的金属锭",
        BuildingKind.FurnaceMkII => "以更高加工等级冶炼铜矿石或铁矿石",
        BuildingKind.Crossing => $"线路 {Variant % 3 + 1}/3 · 两条独立线路交错输送 · Tab 依次切换线路，每三条循环到下一等级 · 可免费替换传送带",
        BuildingKind.Splitter => "单向输入，向三个出口分流 · Tab 切换等级 · 各出口可开关、筛选物品并设置优先级 · 可直接替换传送带",
        BuildingKind.ResearchLab => "消耗物品生成科研数据，直接投入队首研究项目；队列为空时暂停",
        BuildingKind.BoxLv1 or BuildingKind.BoxLv2 => $"部署 Lv.{BoxLevel} 蓝图，按蓝图端口收发物品",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };
    public Vector2I Size { get; }
    public IReadOnlyList<BuildingPort> InputPorts { get; }
    public IReadOnlyList<BuildingPort> OutputPorts { get; }
    internal bool AllowsConcurrentInputs { get; }
    public string? SourceItemId { get; }
    public int? ProcessingLevel { get; }
    private readonly IReadOnlyList<string> _acceptedItemIds;
    public IReadOnlyList<Recipe> Recipes { get; }
    internal IReadOnlyList<BufferSlotDefinition> InputBufferSlots { get; }
    internal IReadOnlyList<BufferSlotDefinition> OutputBufferSlots { get; }

    internal BuildingDefinition(BuildingKind kind, string name, int price, Vector2I size,
        BuildingPort[] inputs, BuildingPort[] outputs, IReadOnlyList<string>? acceptedItemIds = null,
        string? sourceItemId = null, int? processingLevel = null, IReadOnlyList<Recipe>? recipes = null,
        bool allowsConcurrentInputs = false, int variant = 0,
        BufferSlotDefinition[]? inputBufferSlots = null, BufferSlotDefinition[]? outputBufferSlots = null,
        ResourceAmount[]? initialItems = null)
    {
        Kind = kind;
        Variant = variant;
        Name = IsTransport ? $"{name} Lv.{TransportLevel}" : name;
        Price = price;
        InitialItems = initialItems == null ? Array.Empty<ResourceAmount>() : Array.AsReadOnly(initialItems);
        PlacementPrice = price;
        foreach (var item in InitialItems)
            PlacementPrice = checked(PlacementPrice + ItemManager.Instance.GetInfo(item.ResourceId).Value * item.Amount);
#if BOXTORY_DEBUG
        if (DebugMode.Enabled) Price = PlacementPrice = 0;
#endif
        Size = size;
        InputPorts = Array.AsReadOnly(inputs);
        OutputPorts = Array.AsReadOnly(outputs);
        AllowsConcurrentInputs = allowsConcurrentInputs;
        _acceptedItemIds = acceptedItemIds ?? Array.Empty<string>();
        SourceItemId = sourceItemId;
        if (processingLevel is < 1 or > ItemDefinition.MaxLevel) throw new ArgumentOutOfRangeException(nameof(processingLevel));
        ProcessingLevel = processingLevel;
        Recipes = recipes ?? Array.Empty<Recipe>();
        InputBufferSlots = inputBufferSlots == null ? DefaultSlots(outputs: false) : Array.AsReadOnly(inputBufferSlots);
        OutputBufferSlots = outputBufferSlots == null ? DefaultSlots(outputs: true) : Array.AsReadOnly(outputBufferSlots);
    }

    private IReadOnlyList<BufferSlotDefinition> DefaultSlots(bool outputs)
    {
        if (ProcessingLevel is not int level) return Array.Empty<BufferSlotDefinition>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var slots = new List<BufferSlotDefinition>();
        foreach (var recipe in Recipes)
        {
            bool eligible = true;
            foreach (var input in recipe.Inputs)
                if (input.ResourceId != RecipeManager.FundsId && Math.Abs(ItemManager.Instance.GetInfo(input.ResourceId).ProcessingDifficulty - level) > MaxAcceptedLevelGap)
                    eligible = false;
            // Study outputs are data, not transportable items; no output slots are needed.
            if (!eligible || (outputs && recipe.StudyItemId != null)) continue;
            foreach (var resource in outputs ? recipe.Outputs : recipe.Inputs)
                if (resource.ResourceId != RecipeManager.FundsId && ids.Add(resource.ResourceId))
                    slots.Add(new(resource.ResourceId));
        }
        return slots.AsReadOnly();
    }

    public Vector2I RotatedSize(int rotation) => (rotation & 1) == 0 ? Size : new(Size.Y, Size.X);

    public bool Accepts(ItemDefinition item)
    {
        if (Kind != BuildingKind.Market && ProcessingLevel is int level && Math.Abs(item.ProcessingDifficulty - level) > MaxAcceptedLevelGap)
            return false;
        if (ProcessingLevel.HasValue)
        {
            foreach (var slot in InputBufferSlots)
                if (slot.Accepts(item.Id)) return true;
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
    private static readonly BufferSlotDefinition[] FurnaceInputSlots = [new(ItemManager.CopperOreId, ItemManager.IronOreId)];
    private static readonly BufferSlotDefinition[] FurnaceOutputSlots = [new(ItemManager.CopperIngotId, ItemManager.IronIngotId)];

    private static IReadOnlyList<Recipe> PerItemRecipes(Func<string, string> recipeId)
    {
        var ids = ItemManager.Instance.ItemIds;
        var recipes = new Recipe[ids.Count];
        for (int i = 0; i < ids.Count; i++) recipes[i] = RecipeManager.Instance.GetInfo(recipeId(ids[i]));
        return Array.AsReadOnly(recipes);
    }

    private static BuildingDefinition Source(BuildingKind kind, string itemId) =>
        new(kind, ItemManager.Instance.GetInfo(itemId).Name + "资源箱", 0, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }, Array.Empty<string>(), sourceItemId: itemId,
            recipes: Array.AsReadOnly(new[] { RecipeManager.Instance.GetInfo(RecipeManager.SourceId(itemId)) }),
            inputBufferSlots: [new(itemId)], outputBufferSlots: [new(itemId)],
            initialItems: [new(itemId, PlacedBuilding.ResourceBoxCapacity)]);

    private static BuildingDefinition Machine(BuildingKind kind, string name, int price, int level, IReadOnlyList<Recipe> recipes) =>
        new(kind, name, price, Vector2I.One, new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right) },
            Array.Empty<string>(), processingLevel: level, recipes: recipes);

    private static BuildingDefinition Furnace(BuildingKind kind, string name, int price, int level) =>
        new(kind, name, price, Vector2I.One, [Port(Vector2I.Left)], [Port(Vector2I.Right)],
            processingLevel: level, recipes: FurnaceRecipes, inputBufferSlots: FurnaceInputSlots, outputBufferSlots: FurnaceOutputSlots);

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
        Crossing(3, Vector2I.Down, Vector2I.Right, Vector2I.Up),
        Crossing(4, Vector2I.Down, Vector2I.Up, Vector2I.Right),
        Crossing(5, Vector2I.Right, Vector2I.Up, Vector2I.Down),
        Crossing(6, Vector2I.Down, Vector2I.Right, Vector2I.Up),
        Crossing(7, Vector2I.Down, Vector2I.Up, Vector2I.Right),
        Crossing(8, Vector2I.Right, Vector2I.Up, Vector2I.Down),
    };

    private static BuildingDefinition Belt(int variant) =>
        new(BuildingKind.Belt, "传送带", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left), Port(Vector2I.Up), Port(Vector2I.Down) },
            new[] { Port(Vector2I.Right) }, ItemManager.Instance.ItemIds, variant: variant);

    private static BuildingDefinition Splitter(int variant) =>
        new(BuildingKind.Splitter, "分流器", BeltPrice, Vector2I.One,
            new[] { Port(Vector2I.Left) }, new[] { Port(Vector2I.Right), Port(Vector2I.Down), Port(Vector2I.Up) },
            ItemManager.Instance.ItemIds, variant: variant);

    private static readonly BuildingDefinition[] Belts = { Belt(0), Belt(1), Belt(2) };
    private static readonly BuildingDefinition[] Splitters = { Splitter(0), Splitter(1), Splitter(2) };

    internal static int VariantCount(BuildingKind kind, bool freeBuild = false) => kind switch
    {
        BuildingKind.Crossing => Crossings.Length,
        BuildingKind.Belt => Belts.Length,
        BuildingKind.Splitter => Splitters.Length,
        BuildingKind.Furnace when freeBuild || !Get(BuildingKind.FurnaceMkII).Locked => 2,
        _ => 1,
    };

    private static readonly BuildingDefinition[] Definitions =
    {
        Source(BuildingKind.Source, ItemManager.WoodId),
        Belts[0],
        Machine(BuildingKind.Cutter, "锯木机", 30, 1, SawmillRecipes),
        new(BuildingKind.Market, "出售站", 15, Vector2I.One,
            new[] { Port(Vector2I.Left) }, Array.Empty<BuildingPort>(), ItemManager.Instance.ItemIds,
            processingLevel: 1, recipes: PerItemRecipes(RecipeManager.SaleId), inputBufferSlots: [new(ItemManager.Instance.ItemIds)]),
        new(BuildingKind.Warehouse, "仓库", 40, Vector2I.One,
            WarehousePorts, WarehousePorts, ItemManager.Instance.ItemIds, allowsConcurrentInputs: true),
        new(BuildingKind.Buyer, "采购站", 20, Vector2I.One,
            Array.Empty<BuildingPort>(), new[] { Port(Vector2I.Right) }, processingLevel: 1,
            recipes: RecipeManager.Instance.PurchaseRecipes, inputBufferSlots: [new(Array.Empty<string>())],
            outputBufferSlots: [new(ItemManager.Instance.ItemIds)]),
        Source(BuildingKind.CopperSource, ItemManager.CopperOreId),
        Source(BuildingKind.IronSource, ItemManager.IronOreId),
        Furnace(BuildingKind.Furnace, "熔炉", 30, 1),
        Furnace(BuildingKind.FurnaceMkII, "熔炉 Mk.II", 50, 2),
        Crossings[0],
        Splitters[0],
        CreateBox(BuildingKind.BoxLv1, "工厂盒子 Lv.1", 60, 1),
        CreateBox(BuildingKind.BoxLv2, "工厂盒子 Lv.2", 140, 2),
        new(BuildingKind.ResearchLab, "研究站", 45, new Vector2I(2, 1), [Port(Vector2I.Left)], [],
            processingLevel: 1, recipes: PerItemRecipes(RecipeManager.StudyId), inputBufferSlots: [new(ItemManager.Instance.ItemIds)]),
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

    public static BuildingDefinition Get(BuildingKind kind, int variant = 0) => (kind, variant) switch
    {
        (_, 0) => Definitions[(int)kind],
        (BuildingKind.Furnace, 1) => Definitions[(int)BuildingKind.FurnaceMkII],
        (BuildingKind.Crossing, _) when (uint)variant < Crossings.Length => Crossings[variant],
        (BuildingKind.Belt, _) when (uint)variant < Belts.Length => Belts[variant],
        (BuildingKind.Splitter, _) when (uint)variant < Splitters.Length => Splitters[variant],
        _ => throw new ArgumentOutOfRangeException(nameof(variant)),
    };
}
