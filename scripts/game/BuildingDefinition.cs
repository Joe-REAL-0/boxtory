using System;
using System.Collections.Generic;
using Godot;

public enum BuildingKind { Source, Belt, Cutter, Market, Warehouse, Buyer, CopperSource, IronSource, Furnace, FurnaceMkII, Crossing, Splitter, BoxLv1, BoxLv2, ResearchLab, Packer, Unpacker }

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
    internal bool IsBox => Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2;
    public int BoxLevel => Kind switch { BuildingKind.BoxLv1 => 1, BuildingKind.BoxLv2 => 2, _ => 0 };
    public string Name { get; }
    public int Price { get; }
    internal IReadOnlyList<ResourceAmount> InitialItems { get; }
    internal int PlacementPrice { get; }
    public bool Locked => !MachineManager.Instance.IsUnlocked(Kind, Variant);
    internal string HoverDescription => $"{Size.X}×{Size.Y} · ¥{PlacementPrice}\n{Description}";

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
        Name = name;
        Price = price;
        Description = description;
        if (inputStackLimit < 1 || outputStackLimit < 1) throw new ArgumentOutOfRangeException(nameof(inputStackLimit));
        InputStackLimit = inputStackLimit;
        OutputStackLimit = outputStackLimit;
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
                if (!string.IsNullOrEmpty(input.ResourceId) && input.ResourceId != RecipeManager.FundsId &&
                    Math.Abs(ItemManager.Instance.GetInfo(input.ResourceId).ProcessingDifficulty - level) > MaxAcceptedLevelGap)
                    eligible = false;
            // Study outputs are data, not transportable items; no output slots are needed.
            if (!eligible || (outputs && recipe.StudyItemId != null)) continue;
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
        if (Kind == BuildingKind.Packer) return item.PackingLevel < item.MaxPackingLevel && AcceptsSlot(item.Id);
        if (Kind == BuildingKind.Unpacker) return item.PackingLevel > 0 && AcceptsSlot(item.Id);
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

    private bool AcceptsSlot(string id)
    {
        foreach (var slot in InputBufferSlots)
            if (slot.Accepts(id)) return true;
        return false;
    }

    internal BuildingDefinition Copy()
    {
        var recipes = new Recipe[Recipes.Count];
        for (int i = 0; i < recipes.Length; i++) recipes[i] = Recipes[i].Copy();
        return new(Kind, Name, Price, Size, CopyArray(InputPorts), CopyArray(OutputPorts),
            Array.AsReadOnly(CopyArray(_acceptedItemIds)), SourceItemId, ProcessingLevel,
            Array.AsReadOnly(recipes), AllowsConcurrentInputs, Variant,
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

