using System;
using System.Collections.Generic;
using Godot;

public enum BuildingKind { Belt = 1, Processor, Market, Warehouse, Buyer, CopperSource, IronSource, Furnace, Crossing = 10, Splitter, BoxLv1, BoxLv2, ResearchLab, Packer, Unpacker, Assembler, SingularityOreSource, CarbonSource, GoldSource, SiliconSource, Uploader, CorridorPort = 23 }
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

internal static class CrossingLane
{
    // In cell units. Each half of a bent lane covers (1/2 - inset) + inset, just like a straight lane.
    internal const float CornerInset = 7f / 32;

    // Walk from one port edge toward the lane midpoint. Swap ports and reverse progress for the exit half.
    internal static Vector2 FromEdge(Vector2I facing, Vector2I pairedFacing, float progress)
    {
        float remaining = 0.5f * (1 - progress);
        if (facing == -pairedFacing || remaining >= CornerInset) return (Vector2)facing * remaining;
        return (Vector2)facing * CornerInset + (Vector2)pairedFacing * (CornerInset - remaining);
    }
}

internal sealed record BufferSlotDefinition(string? FilterItemId = null, int? RecipeCapacity = null)
{
    internal bool Accepts(string id) => FilterItemId == null || FilterItemId == id;
}

public sealed class BuildingDefinition
{
    public const int MaxAcceptedLevelGap = 2;
    public BuildingKind Kind { get; }
    public bool RequiresRecipeSelection => Kind is BuildingKind.Furnace or BuildingKind.Processor or BuildingKind.Assembler;
    public int Variant { get; }
    // Corner routing is a placement shape, not a separately priced or unlocked prototype.
    internal static bool HasCornerLayout(BuildingKind kind) => kind is BuildingKind.Furnace or BuildingKind.Processor;
    internal bool IsTransport => IsTransportKind(Kind);
    internal static bool IsTransportKind(BuildingKind kind) => kind is BuildingKind.Belt or BuildingKind.Crossing or BuildingKind.Splitter or BuildingKind.CorridorPort;
    public int TransportLevel => TransportLevelFor(Kind, Variant);
    internal static int TransportLevelFor(BuildingKind kind, int variant) => kind switch
    {
        BuildingKind.Crossing => variant / 3 + 1,
        BuildingKind.Splitter or BuildingKind.Belt => variant + 1,
        _ => 0,
    };
    internal static int HalfTransferTicksFor(BuildingKind kind, int variant) => TransportLevelFor(kind, variant) switch
    {
        1 => 10,
        2 => 5,
        3 => 2,
        _ => 1,
    };
    internal static int TravelTicksBetween(BuildingKind sender, int senderVariant, BuildingKind receiver, int receiverVariant)
    {
        int outgoing = HalfTransferTicksFor(sender, senderVariant);
        // A junction inlet and the upstream outlet share one edge-to-center movement.
        if (receiver is BuildingKind.Splitter or BuildingKind.Crossing)
            return Math.Max(outgoing, HalfTransferTicksFor(receiver, receiverVariant));
        return !IsTransportKind(sender) && receiver == BuildingKind.Belt ? HalfTransferTicksFor(receiver, receiverVariant) : outgoing;
    }
    internal int TransferTicks => 2 * HalfTransferTicks;
    internal int HalfTransferTicks => HalfTransferTicksFor(Kind, Variant);
    internal int TravelTicksTo(BuildingDefinition receiver) => TravelTicksBetween(Kind, Variant, receiver.Kind, receiver.Variant);
    internal int ItemsPerMinute => BuildingManager.TicksPerSecond * 60 / HalfTransferTicks;
    internal string TransportRate => L10n.Format("game.items_min_per_tile", ItemsPerMinute, GameManager.FormatDuration(TransferTicks));
    internal bool IsBox => Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2;
    public int BoxLevel => Kind switch { BuildingKind.BoxLv1 => 1, BuildingKind.BoxLv2 => 2, _ => 0 };
    internal string BaseName { get; }
    public string Name => TransportLevel > 0 ? $"{L10n.Text(BaseName)} Lv.{TransportLevel}" : L10n.Text(BaseName);
    public int Price { get; }
    internal IReadOnlyList<ResourceAmount> InitialItems { get; }
    internal Credits PlacementPrice { get; }
    public bool Locked => !MachineManager.Instance.IsUnlocked(Kind, Variant);
    internal string HoverDescription => L10n.Text(Description);

    internal string Description { get; }
    public Vector2I Size { get; }
    public IReadOnlyList<BuildingPort> InputPorts { get; }
    public IReadOnlyList<BuildingPort> OutputPorts { get; }
    internal bool AllowsConcurrentInputs { get; }
    public string? SourceItemId { get; }
    public int? ProcessingLevel { get; }
    private readonly IReadOnlyList<string> _acceptedItemIds;
    internal IReadOnlyList<string> AcceptedItemIds => _acceptedItemIds;
    public IReadOnlyList<Recipe> Recipes { get; }
    internal IReadOnlyList<BufferSlotDefinition> InputBufferSlots { get; }
    internal IReadOnlyList<BufferSlotDefinition> OutputBufferSlots { get; }
    public int InputStackLimit { get; }
    public int OutputStackLimit { get; }

    internal BuildingDefinition(BuildingKind kind, string name, int price, Vector2I size,
        BuildingPort[] inputs, BuildingPort[] outputs, IReadOnlyList<string>? acceptedItemIds = null,
        string? sourceItemId = null, int? processingLevel = null, IReadOnlyList<Recipe>? recipes = null,
        bool allowsConcurrentInputs = false, int variant = 0,
        BufferSlotDefinition[]? inputBufferSlots = null, BufferSlotDefinition[]? outputBufferSlots = null,
        ResourceAmount[]? initialItems = null, int inputStackLimit = 10, int outputStackLimit = 1,
        string description = "")
    {
        Kind = kind;
        Variant = variant;
        BaseName = name;
        Price = price;
        Description = description;
        if (inputStackLimit < 1 || outputStackLimit < 1) throw new ArgumentOutOfRangeException(nameof(inputStackLimit));
        InputStackLimit = inputStackLimit;
        OutputStackLimit = outputStackLimit;
        InitialItems = initialItems == null ? Array.Empty<ResourceAmount>() : Array.AsReadOnly(initialItems);
        PlacementPrice = price;
        foreach (var item in InitialItems)
            PlacementPrice += (Credits)ItemManager.Instance.GetInfo(item.ResourceId).Value * item.Amount;
#if BOXTORY_DEBUG
        if (DebugMode.Enabled) PlacementPrice = Price = 0;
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

    internal Recipe? FindRecipe(string id)
    {
        foreach (var recipe in Recipes) if (recipe.Id == id) return recipe;
        return null;
    }

    public bool CanSelectRecipe(Recipe recipe) => RequiresRecipeSelection && FindRecipe(recipe.Id) is { } supported &&
        RecipeManager.Instance.IsUnlocked(supported.Id) && Eligible(supported.Inputs, input: true) && Eligible(supported.Outputs, input: false);

    private bool Eligible(IReadOnlyList<ResourceAmount> resources, bool input)
    {
        foreach (var resource in resources)
        {
            if (string.IsNullOrEmpty(resource.ResourceId) || resource.ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId) continue;
            if (!ItemManager.Instance.IsUnlocked(resource.ResourceId)) return false;
            if (input && ProcessingLevel is int level && Math.Abs(ItemManager.Instance.GetInfo(resource.ResourceId).ProcessingDifficulty - level) > MaxAcceptedLevelGap) return false;
        }
        return true;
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
                if (!string.IsNullOrEmpty(input.ResourceId) && input.ResourceId != RecipeManager.FundsId &&
                    Math.Abs(ItemManager.Instance.GetInfo(input.ResourceId).ProcessingDifficulty - level) > MaxAcceptedLevelGap)
                    eligible = false;
            if (!eligible) continue;
            foreach (var resource in outputs ? recipe.Outputs : recipe.Inputs)
            {
                if (resource.ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId) continue;
                if (string.IsNullOrEmpty(resource.ResourceId))
                {
                    foreach (string id in ItemManager.Instance.ItemIds)
                        if (ids.Add(id)) slots.Add(new(id));
                }
                else if (ids.Add(resource.ResourceId)) slots.Add(new(resource.ResourceId));
            }
        }
        return slots.AsReadOnly();
    }

    public Vector2I RotatedSize(int rotation) => (rotation & 1) == 0 ? Size : new(Size.Y, Size.X);

    public bool Accepts(ItemDefinition item)
    {
        if (Kind is BuildingKind.Uploader or BuildingKind.ResearchLab or BuildingKind.CorridorPort)
            return true; // These sinks accept existing cargo regardless of grade or processing difficulty.
        if (Kind == BuildingKind.Packer) return item.PackingLevel < item.MaxPackingLevel && AcceptsSlot(item.Id);
        if (Kind == BuildingKind.Unpacker) return item.PackingLevel > 0 && AcceptsSlot(item.Id);
        if (Kind != BuildingKind.Market && ProcessingLevel is int level && Math.Abs(item.ProcessingDifficulty - level) > MaxAcceptedLevelGap)
            return false;
        if (RequiresRecipeSelection) return true; // Placed stages apply the selected recipe's actual input filters.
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

    private bool AcceptsSlot(string id)
    {
        foreach (var slot in InputBufferSlots)
            if (slot.Accepts(id)) return true;
        return false;
    }

    internal BuildingDefinition Copy(int? placementVariant = null)
    {
        var recipes = new Recipe[Recipes.Count];
        for (int i = 0; i < recipes.Length; i++) recipes[i] = Recipes[i].Copy();
        int variant = placementVariant ?? Variant;
        var outputs = CopyArray(OutputPorts);
        if (HasCornerLayout(Kind) && variant == 1 && Variant == 0)
            for (int i = 0; i < outputs.Length; i++)
            {
                var facing = outputs[i].Facing;
                outputs[i] = outputs[i] with { Facing = new(-facing.Y, facing.X) };
            }
        return new(Kind, BaseName, Price, Size, CopyArray(InputPorts), outputs,
            Array.AsReadOnly(CopyArray(_acceptedItemIds)), SourceItemId, ProcessingLevel,
            Array.AsReadOnly(recipes), AllowsConcurrentInputs, variant,
            CopyArray(InputBufferSlots), CopyArray(OutputBufferSlots), CopyArray(InitialItems),
            InputStackLimit, OutputStackLimit, Description);
    }

    private static T[] CopyArray<T>(IReadOnlyList<T> values)
    {
        var copy = new T[values.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = values[i];
        return copy;
    }
}


