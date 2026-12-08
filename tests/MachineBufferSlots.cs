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
            NativeArrivalAndConcurrentRecipes();
            IsolatedSlots();
            RestoreArrivalOrderedSlots();
            GD.Print("Machine buffers: immediate native admission, concurrent recipes, fixed slots, backpressure, and legacy save migration passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void NativeArrivalAndConcurrentRecipes()
    {
        const double epsilon = 0.00001;
        double tick = FactoryWorld.DefaultTickSeconds;
        double arrival = tick + FactoryWorld.DefaultTravelSeconds;

        var world = new FactoryWorld(freeBuild: true);
        Require(world.TryPlace(BuildingKind.Source, WarehouseCell, 0) && world.TryPlace(BuildingKind.Cutter, FurnaceCell, 0),
            "Could not place the direct saw line");
        var saw = world.At(FurnaceCell)!;
        world.Advance(arrival - epsilon);
        Require(saw.GetInputSlot(0) is { Count: 0, Reserved: 1 } && !saw.IsProducing,
            "The saw received wood before its upstream shipment arrived");
        world.Advance(2 * epsilon);
        Require(saw.GetInputSlot(0) is { Count: 1, Occupied: 1 } && saw.IsProducing && saw.ProcessingElapsedSeconds < 2 * epsilon,
            "The saw did not admit wood and start at the upstream arrival deadline");

        world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = BuildingKind.Furnace, CellX = FurnaceCell.X, CellY = FurnaceCell.Y },
                new()
                {
                    Kind = BuildingKind.Warehouse, CellX = WarehouseCell.X, CellY = WarehouseCell.Y,
                    Inventory = { [ItemManager.CopperOreId] = 1, [ItemManager.IronOreId] = 1 },
                },
            ],
        });
        var furnace = world.At(FurnaceCell)!;
        var warehouse = world.At(WarehouseCell)!;
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.Advance(arrival - epsilon);
        Require(furnace.GetInputSlot(0) is { Count: 0, Reserved: 1 } && !furnace.IsProducing,
            "The furnace received copper before its upstream shipment arrived");
        world.Advance(2 * epsilon);
        Require(furnace.GetInputSlot(0).Occupied == 1 && furnace.ProcessingElapsedSeconds < 2 * epsilon,
            "The furnace did not admit copper and start at the upstream arrival deadline");
        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        world.Advance(tick - 2 * epsilon);
        Require(furnace.GetInputSlot(1) is { Count: 0, Reserved: 1 }, "Iron missed its shipment deadline");
        world.Advance(2 * epsilon);
        Require(furnace.GetInputSlot(0).Occupied == 1 && furnace.GetInputSlot(1).Occupied == 1,
            "Iron did not start on arrival while copper was processing in the same furnace");

        world.Advance(2.5 - tick);
        Require(furnace.GetOutputSlot(0).Item?.Id == ItemManager.CopperIngotId && furnace.GetInputSlot(1).Occupied == 1,
            "Copper did not finish at its level-adjusted deadline independently of iron");
        world.Advance(tick);
        Require(furnace.GetOutputSlot(1).Item?.Id == ItemManager.IronIngotId && !furnace.IsProducing,
            "Iron did not finish at its own level-adjusted deadline");
    }

    private static void IsolatedSlots()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = BuildingKind.Furnace, CellX = FurnaceCell.X, CellY = FurnaceCell.Y },
                new()
                {
                    Kind = BuildingKind.Warehouse, CellX = WarehouseCell.X, CellY = WarehouseCell.Y,
                    Inventory = { [ItemManager.WoodId] = 1, [ItemManager.IronOreId] = 20, [ItemManager.CopperOreId] = 2 },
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
        Require(furnace.GetInputSlot(0).Item == null && furnace.GetInputSlot(1).Reserved == 1,
            "Iron arriving first reserved the copper slot");
        world = FactoryWorld.Deserialize(world.Serialize());
        furnace = world.At(FurnaceCell)!;
        warehouse = world.At(WarehouseCell)!;
        Require(furnace.GetInputSlot(0).Item == null && furnace.GetInputSlot(1).Reserved == 1,
            "Reload changed the slot of the in-flight iron");

        world.Advance(12);
        Require(!world.HasMovingItems && furnace.GetInputSlot(1).Count == PlacedBuilding.MachineInputCapacity && furnace.GetInputSlot(0).Item == null,
            "A full iron input did not backpressure while the copper input was empty");
        Require(furnace.GetOutputSlot(0).Item == null && furnace.GetOutputSlot(1).Item?.Id == ItemManager.IronIngotId,
            "The first iron ingot did not use its own output slot");

        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.Advance(5);
        Require(furnace.GetOutputSlot(0).Item?.Id == ItemManager.CopperIngotId && furnace.GetOutputSlot(1).Item?.Id == ItemManager.IronIngotId &&
            furnace.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId && furnace.GetInputSlot(0).Count == 1,
            "Copper could not enter or finish processing with both iron slots full");
    }

    private static void RestoreArrivalOrderedSlots()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new()
                {
                    Kind = BuildingKind.FurnaceMkII, CellX = FurnaceCell.X, CellY = FurnaceCell.Y,
                    ProcessingSlot = 0, ProcessingDurationSeconds = 2, ProcessingElapsedSeconds = 1.25,
                    InputSlots = [new() { ItemId = ItemManager.IronOreId, Count = 2 }, new() { ItemId = ItemManager.CopperOreId, Count = 1 }],
                    OutputSlots = [new() { ItemId = ItemManager.IronIngotId }, new() { ItemId = ItemManager.CopperIngotId, Count = 1 }],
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
        Require(furnace.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId && furnace.GetInputSlot(0).Count == 1 &&
            furnace.GetInputSlot(1).Item?.Id == ItemManager.IronOreId && furnace.GetInputSlot(1).Count == 2,
            "Legacy input stacks were not moved to their admitted slots");
        Require(furnace.DisplayInput()?.Id == ItemManager.IronOreId && furnace.ProcessingElapsedSeconds == 1.25,
            "Moving the active ingredient to its admitted slot changed processing progress");
        Require(furnace.GetOutputSlot(0).Item?.Id == ItemManager.CopperIngotId && furnace.GetOutputSlot(0).Count == 1 &&
            furnace.GetOutputSlot(1).Item?.Id == ItemManager.IronIngotId && furnace.GetOutputSlot(1).Reserved == 1,
            "Legacy output stock and the in-flight reservation did not move to their admitted slots");

        world.TryRemove(BeltCell);
        Require(furnace.GetOutputSlot(1).Count == 1 && furnace.GetOutputSlot(1).Reserved == 0 && furnace.GetOutputSlot(0).Count == 1,
            "Cancelled iron returned to the wrong output slot");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
