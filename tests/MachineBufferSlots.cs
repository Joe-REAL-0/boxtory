using System;
using Godot;

public partial class MachineBufferSlots : Node
{
    private static readonly Vector2I FurnaceCell = new(2, 2);
    private static readonly Vector2I WarehouseCell = FurnaceCell + Vector2I.Left;
    private static readonly Vector2I BeltCell = FurnaceCell + Vector2I.Right;

    public override void _Ready()
    {
        try
        {
            SharedFurnaceSlots(BuildingKind.Furnace);
            SharedFurnaceSlots(BuildingKind.FurnaceMkII);
            RestoreSharedFurnaceSlots();
            GenerateDefaultAdmissions();
            DiscardUnadmittedProducts();
            GD.Print("Machine buffers: shared furnace slots, recipe switching, backpressure, save migration, and custom slot admissions passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void SharedFurnaceSlots(BuildingKind kind)
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = kind, CellX = FurnaceCell.X, CellY = FurnaceCell.Y },
                new()
                {
                    Kind = BuildingKind.Warehouse, CellX = WarehouseCell.X, CellY = WarehouseCell.Y,
                    Inventory = { [ItemManager.WoodId] = 1, [ItemManager.IronOreId] = 1, [ItemManager.CopperOreId] = 1 },
                },
            ],
        });
        var furnace = world.At(FurnaceCell)!;
        var warehouse = world.At(WarehouseCell)!;
        warehouse.SetOutputFilter(1, ItemManager.WoodId);
        world.Advance(0.66);
        Require(!world.HasMovingItems && furnace.InputCount == 0, "An unlisted item entered an empty furnace");

        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        world.Advance(0.65);
        Require(furnace.InputSlots.Count == 1 && furnace.OutputSlots.Count == 1 &&
            furnace.InputSlots[0].Item?.Id == ItemManager.IronOreId && furnace.InputSlots[0].Reserved == 1,
            "The furnace must have one input slot and one output slot; incoming iron owns the input slot");
        world = FactoryWorld.Deserialize(world.Serialize());
        furnace = world.At(FurnaceCell)!;
        warehouse = world.At(WarehouseCell)!;
        Require(furnace.InputSlots[0].Item?.Id == ItemManager.IronOreId && furnace.InputSlots[0].Reserved == 1,
            "Reload lost the incoming iron reservation");

        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.Advance(1);
        Require(!world.HasMovingItems && furnace.InputCount == 1 && furnace.ProcessingInput?.Id == ItemManager.IronOreId,
            "Copper entered the shared input slot before the iron was consumed");
        world.Advance(4);
        Require(furnace.InputSlots[0].Item?.Id == ItemManager.CopperOreId &&
            furnace.OutputSlots[0].Item?.Id == ItemManager.IronIngotId && !furnace.IsProducing,
            "Copper did not enter after the input slot cleared, or bypassed the occupied output slot");

        Require(world.TryPlace(BuildingKind.Belt, BeltCell, 0), "Could not place a receiver for the iron ingot");
        world.Advance(5);
        Require(world.At(BeltCell)!.OutputBuffer[0].Id == ItemManager.IronIngotId && furnace.InputCount == 0 &&
            furnace.OutputSlots[0].Item?.Id == ItemManager.CopperIngotId,
            "The furnace did not switch from iron to copper after the shared output slot cleared");
    }

    private static void RestoreSharedFurnaceSlots()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new()
                {
                    Kind = BuildingKind.FurnaceMkII, CellX = FurnaceCell.X, CellY = FurnaceCell.Y,
                    ProcessingSlot = 1, ProcessingDurationSeconds = 2, ProcessingElapsedSeconds = 1.25,
                    InputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 1 }, new() { ItemId = ItemManager.IronOreId, Count = 2 }],
                    OutputSlots = [null, new() { ItemId = ItemManager.IronIngotId }],
                },
                new() { Kind = BuildingKind.Belt, CellX = BeltCell.X, CellY = BeltCell.Y },
            ],
            InFlightDeliveries =
            [
                new()
                {
                    SenderX = FurnaceCell.X, SenderY = FurnaceCell.Y, ReceiverX = BeltCell.X, ReceiverY = BeltCell.Y,
                    Item = new() { Id = ItemManager.IronIngotId }, RemainingArrivalSeconds = 0.3,
                },
            ],
        });
        var furnace = world.At(FurnaceCell)!;
        Require(furnace.InputSlots.Count == 1 && furnace.InputSlots[0].Count == 2 &&
            furnace.ProcessingInput?.Id == ItemManager.IronOreId && furnace.ProcessingElapsedSeconds == 1.25,
            "Shrinking the legacy input slots lost the active iron recipe or its progress");
        Require(furnace.OutputSlots.Count == 1 && furnace.OutputSlots[0].Item?.Id == ItemManager.IronIngotId &&
            furnace.OutputSlots[0].Reserved == 1,
            "Shrinking the legacy output slots lost the in-flight iron reservation");

        world.TryRemove(BeltCell);
        Require(furnace.OutputSlots[0].Count == 1 && furnace.OutputSlots[0].Reserved == 0,
            "Cancelled iron did not return to the shared output slot");
    }

    private static void GenerateDefaultAdmissions()
    {
        var definition = Machine(4, new()
        {
            [ItemManager.WoodId] = ItemManager.PlankId,
            [ItemManager.CopperOreId] = ItemManager.CopperIngotId,
            [ItemManager.IronOreId] = ItemManager.CopperIngotId,
        });
        var machine = new PlacedBuilding(definition, FurnaceCell, 0, false);
        Require(!machine.CanAccept(ItemManager.Instance.GetInfo(ItemManager.WoodId)) &&
            machine.InputSlots.Count == 2 && machine.OutputSlots.Count == 1,
            "Defaults did not exclude the level-ineligible recipe or deduplicate its shared product");
        DeliverIngredient(machine, ItemManager.IronOreId);
        DeliverIngredient(machine, ItemManager.CopperOreId);
        Require(machine.AdvanceProcessing(2, out _) && machine.OutputSlots[0].Item?.Id == ItemManager.CopperIngotId && machine.InputCount == 1 && !machine.IsProducing,
            "The shared product did not use its default output slot or backpressure the next recipe");
        DeliverIngredient(machine, ItemManager.IronOreId);
        var belt = new PlacedBuilding(BuildingCatalog.Get(BuildingKind.Belt), BeltCell, 0, false);
        var outgoing = machine.BeginDelivery(0, belt);
        belt.ReserveInput(0, outgoing);
        Require(machine.IsProducing && !machine.AdvanceProcessing(2, out _) && machine.InputCount == 2 && machine.OutputCount == 0,
            "A completed product did not wait for its in-flight output reservation");
        machine.DeliverTo(0, belt, 0, outgoing);
        Require(machine.AdvanceProcessing(0, out _) && machine.OutputSlots[0].Item?.Id == ItemManager.CopperIngotId && machine.InputCount == 1,
            "The waiting product did not enter the output slot when the reservation cleared");
    }

    private static void DiscardUnadmittedProducts()
    {
        var noOutputs = new PlacedBuilding(Machine(2, new() { [ItemManager.CopperOreId] = ItemManager.CopperIngotId }, []), FurnaceCell, 0, false);
        DeliverIngredient(noOutputs, ItemManager.CopperOreId);
        Require(noOutputs.AdvanceProcessing(2, out _) && noOutputs.InputCount == 0 && noOutputs.OutputCount == 0 && !noOutputs.IsProducing,
            "A machine with no output slots failed to finish and discard the product");
        DiscardProductWithMismatchedSlot();
    }

    private static void DiscardProductWithMismatchedSlot()
    {
        var definition = Machine(2, new()
        {
            [ItemManager.CopperOreId] = ItemManager.CopperIngotId,
            [ItemManager.IronOreId] = ItemManager.IronIngotId,
        }, [new(ItemManager.IronIngotId)]);
        var machine = new PlacedBuilding(definition, FurnaceCell, 0, false);
        DeliverIngredient(machine, ItemManager.CopperOreId);
        DeliverIngredient(machine, ItemManager.IronOreId);
        Require(machine.IsProducing && machine.CanFinishProcessing && !machine.AdvanceProcessing(1, out _) && machine.InputCount == 2,
            "An unadmitted product must start processing and take the normal time");
        Require(machine.AdvanceProcessing(1, out _) && machine.OutputCount == 0 && machine.InputCount == 1 && machine.IsProducing,
            "The unadmitted product was not discarded or blocked the next recipe");
        Require(machine.AdvanceProcessing(2, out _) && machine.OutputSlots[0].Item?.Id == ItemManager.IronIngotId && machine.InputCount == 0,
            "The admitted product did not enter its output slot after a discard");
        DeliverIngredient(machine, ItemManager.IronOreId);
        Require(!machine.AdvanceProcessing(2, out _) && machine.InputCount == 1 && machine.OutputCount == 1,
            "A full admissible output slot incorrectly discarded a product");
        DeliverIngredient(machine, ItemManager.CopperOreId);
        Require(machine.AdvanceProcessing(2, out _) && machine.InputCount == 1 && machine.OutputSlots[0].Item?.Id == ItemManager.IronIngotId,
            "A full slot for another product prevented an unadmitted product from being discarded");
    }

    private static BuildingDefinition Machine(int level, System.Collections.Generic.Dictionary<string, string> recipes,
        BufferSlotDefinition[]? outputs = null) => new(BuildingKind.Furnace, "Test furnace", 0, Vector2I.One,
            [new(Vector2I.Zero, Vector2I.Left)], [new(Vector2I.Zero, Vector2I.Right)],
            processingLevel: level, recipes: recipes, outputBufferSlots: outputs);

    private static void DeliverIngredient(PlacedBuilding machine, string id)
    {
        var belt = PlacedBuilding.Deserialize(new BuildingSaveData
        {
            Kind = BuildingKind.Belt, CellX = WarehouseCell.X, CellY = WarehouseCell.Y, OutputBuffer = [new() { Id = id }],
        });
        Require(belt.FindOutputFor(machine, 0) == 0, $"Machine refused {id}");
        var item = belt.BeginDelivery(0, machine);
        machine.ReserveInput(0, item);
        belt.DeliverTo(0, machine, 0, item);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
