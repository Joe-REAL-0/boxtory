using System;
using Godot;

public partial class WarehouseInputs : Node
{
    private static readonly Vector2I Center = new(2, 2);
    private static readonly Vector2I[] Inward = { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up };
    private static readonly Vector2I[] WorldDirections = { Vector2I.Up, Vector2I.Right, Vector2I.Down, Vector2I.Left };

    public override void _Ready()
    {
        try
        {
            ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.Smelting, ResearchManager.Warehousing });
            FourBelts();
            SharedOverflow();
            for (int rotation = 0; rotation < 4; rotation++)
                for (int mirror = 0; mirror < 2; mirror++) ConcurrentOutputs(rotation, mirror != 0);
            ScarceOutputs();
            RestoreLegacyOutput();
            RestoreLegacyBlueprintFilter();
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void Place(FactoryWorld world, BuildingKind kind, Vector2I cell, int rotation)
    {
        if (!world.TryPlace(kind, cell, rotation)) throw new Exception($"Could not place {kind} at {cell}");
    }

    private static void FourBelts()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 120 });
        Place(world, BuildingKind.Warehouse, Center, 1);
        BuildingKind[] sources = { BuildingKind.Source, BuildingKind.CopperSource, BuildingKind.IronSource, BuildingKind.Source };
        for (int i = 0; i < Inward.Length; i++)
        {
            Place(world, BuildingKind.Belt, Center - Inward[i], i);
            Place(world, sources[i], Center - Inward[i] * 2, i);
        }
        world.Advance(1.11); // The four source shipments reached their belts at 1.10 s.
        foreach (var direction in Inward)
            if (!world.TryGetDelivery(world.At(Center - direction)!, 0, out _, out _))
                throw new Exception($"No simultaneous warehouse delivery from {Center - direction}");

        world.TryRemove(Center - Inward[2]); // Cancel only the iron shipment, already in transit.
        world.Advance(0.85);
        var stock = world.At(Center)!.Inventory;
        if (stock.Count != 2 || stock[ItemManager.WoodId] != 2 || stock[ItemManager.CopperOreId] != 1)
            throw new Exception("Cancelling the iron belt changed another port's delivery");
        GD.Print("Four concurrent belts; after iron cancellation: wood=2, copper=1.");
    }

    private static void SharedOverflow()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 160 });
        Place(world, BuildingKind.Warehouse, Center, 0);
        var warehouse = world.At(Center)!;
        for (int batch = 0; batch < 3; batch++)
        {
            for (int i = 0; i < Inward.Length; i++) Place(world, BuildingKind.Source, Center - Inward[i], i);
            world.Advance(8);
        }
        int retained = 0;
        foreach (var direction in Inward) retained += world.At(Center - direction)!.RemainingStock;
        if (warehouse.Inventory[ItemManager.WoodId] != 50 || warehouse.InputCount != 50 || retained != 20 || world.HasMovingItems)
            throw new Exception("Shared wood overflow failed to hold 50 buffered items and backpressure the sources");
        int occupied = 0;
        for (int i = 0; i < warehouse.InputSlotCount; i++)
        {
            var slot = warehouse.GetInputSlot(i);
            if (slot.Item?.Id == ItemManager.WoodId && slot.Count == 50) occupied++;
        }
        if (occupied != 1) throw new Exception("Wood overflow did not share one input stack");
        int balance = world.Money;
        if (world.RemovalRefund(warehouse) != 120 || !world.TryRemove(Center) || world.Money != balance + 120)
            throw new Exception("Warehouse overflow buffers and main stock did not settle at full item value");
    }

    private static void ConcurrentOutputs(int rotation, bool mirrored)
    {
        var world = new FactoryWorld();
        if (!world.TryPlace(BuildingKind.Warehouse, Center, rotation, mirrored: mirrored))
            throw new Exception("Could not place warehouse");
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        world.Advance(7.81);
        var warehouse = world.At(Center)!;
        for (int port = 0; port < 4; port++)
        {
            if (warehouse.OutputPorts[port].Facing != WorldDirections[port])
                throw new Exception($"Warehouse port {port} changed world direction");
            warehouse.SetOutputFilter(port, ItemManager.WoodId);
        }
        world.Advance(0.65);
        for (int port = 0; port < 4; port++)
            if (warehouse.GetOutputSlot(port).Item?.Id != ItemManager.WoodId || warehouse.GetOutputSlot(port).Count != 1)
                throw new Exception($"Disconnected port {port} did not stage wood");
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        if (warehouse.GetOutputSlot(1).Count != 0 || warehouse.Inventory[ItemManager.WoodId] != 7)
            throw new Exception("Changing a filter did not return the staged item");
        warehouse.SetOutputFilter(1, ItemManager.WoodId);
        world.Advance(0.65);
        for (int port = 0; port < 4; port++)
            Place(world, BuildingKind.Belt, Center + WorldDirections[port], Array.IndexOf(Inward, WorldDirections[port]));
        world.Advance(0.65);
        for (int port = 0; port < 4; port++)
        {
            if (!world.TryGetDelivery(warehouse, port, out var item, out var offset) || item.Id != ItemManager.WoodId ||
                !offset.Normalized().IsEqualApprox((Vector2)warehouse.OutputPorts[port].Facing))
                throw new Exception($"Missing moving wood on rotated warehouse port {port}");
        }
        if (world.RemovalRefund(warehouse) != 30)
            throw new Exception("Warehouse demolition failed to include its four outbound shipments");
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.TryRemove(Center + warehouse.OutputPorts[1].Facing);
        world.TryRemove(Center + warehouse.OutputPorts[2].Facing);
        world.Advance(3);
        warehouse.Inventory.TryGetValue(ItemManager.WoodId, out int retained);
        if (retained + warehouse.OutputCount != 8 || warehouse.GetOutputSlot(2).Item?.Id != ItemManager.WoodId)
            throw new Exception("Cancelled wood was not retained");
        for (int port = 0; port < 4; port++)
            if (port != 1 && port != 2 && world.At(Center + warehouse.OutputPorts[port].Facing)!.OutputBuffer[0].Id != ItemManager.WoodId)
                throw new Exception("A sibling shipment failed to arrive");
        GD.Print($"Four simultaneous outputs retained cancelled wood, rotation {rotation}, mirrored {mirrored}.");
    }

    private static void ScarceOutputs()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Warehouse, Center, 0);
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        var warehouse = world.At(Center)!;
        // Reverse placement order so receiver iteration cannot accidentally satisfy round robin.
        for (int port = 2; port >= 0; port--)
        {
            var direction = warehouse.OutputPorts[port].Facing;
            Place(world, BuildingKind.Market, Center + direction, Array.IndexOf(Inward, direction));
            warehouse.SetOutputFilter(port, ItemManager.WoodId);
        }
        world.Advance(0.66);
        for (int shipment = 0; shipment < 10; shipment++)
        {
            world.Advance(0.65);
            for (int port = 0; port < 3; port++)
                if (world.TryGetDelivery(warehouse, port, out _, out _) != (port == shipment % 3))
                    throw new Exception($"Scarce shipment {shipment} did not use port {shipment % 3}");
        }
        world.Advance(1);
        if (world.Earned != 10 || warehouse.Inventory.Count != 0) throw new Exception("Scarce wood was lost or duplicated");
        GD.Print("Ten single wood arrivals served three markets in order 0,1,2,0,1,2,0,1,2,0.");
    }

    private static void RestoreLegacyOutput()
    {
        // Mirroring local left gives right, then rotation 1 turns it down.
        const int legacyPort = 0;
        const int worldPort = 2;
        var receiver = Center + Vector2I.Down;
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new()
                {
                    Kind = BuildingKind.Warehouse, CellX = Center.X, CellY = Center.Y,
                    Rotation = 1, Mirrored = true, OutputFilters = [ItemManager.WoodId, null, null, null],
                },
                new() { Kind = BuildingKind.Belt, CellX = receiver.X, CellY = receiver.Y, Rotation = 1 },
            ],
            InFlightDeliveries =
            [
                new()
                {
                    SenderX = Center.X, SenderY = Center.Y, SenderPort = legacyPort,
                    ReceiverX = receiver.X, ReceiverY = receiver.Y,
                    Item = new() { Id = ItemManager.WoodId }, RemainingArrivalSeconds = 0.25,
                },
            ],
        });
        CheckLegacyOutput(world, worldPort);

        var save = world.Serialize();
        if (save.Buildings[0].OutputSlots == null || save.InFlightDeliveries.Count != 1 || save.InFlightDeliveries[0].SenderPort != worldPort)
            throw new Exception("Migrated save did not persist world-facing warehouse outputs");
        world = FactoryWorld.Deserialize(save);
        CheckLegacyOutput(world, worldPort);

        world.TryRemove(receiver);
        world.Advance(0.65);
        var slot = world.At(Center)!.GetOutputSlot(worldPort);
        if (world.HasMovingItems || slot.Item?.Id != ItemManager.WoodId || slot.Count != 1)
            throw new Exception("Cancelling the reloaded delivery did not restore wood to its world-facing output slot");
    }

    private static void CheckLegacyOutput(FactoryWorld world, int worldPort)
    {
        var warehouse = world.At(Center)!;
        for (int port = 0; port < WorldDirections.Length; port++)
        {
            bool expected = port == worldPort;
            bool moving = world.TryGetDelivery(warehouse, port, out var item, out var offset);
            if (warehouse.GetOutputFilter(port) != (expected ? ItemManager.WoodId : null) || moving != expected ||
                (moving && (item.Id != ItemManager.WoodId || !offset.Normalized().IsEqualApprox(Vector2.Down))))
                throw new Exception($"Legacy warehouse output was restored incorrectly on world port {port}");
        }
    }

    private static void RestoreLegacyBlueprintFilter()
    {
        var blueprint = new BoxBlueprint
        {
            Buildings =
            [
                new()
                {
                    Kind = BuildingKind.Warehouse, X = Center.X, Y = Center.Y, Rotation = 1, Mirrored = true,
                    WarehouseFilters = [ItemManager.WoodId, ItemManager.CopperOreId, null, null],
                },
            ],
        };
        var world = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint);
        var placement = BlueprintManager.ExportWorldBuildings(world)[0];
        if (!placement.WarehouseFiltersUseWorldDirections ||
            placement.WarehouseFilters is not [null, ItemManager.CopperOreId, ItemManager.WoodId, null])
            throw new Exception("Blueprint export did not migrate warehouse filters to world directions");
        blueprint.Buildings = [placement];
        var warehouse = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint).At(Center)!;
        if (warehouse.GetOutputFilter(1) != ItemManager.CopperOreId || warehouse.GetOutputFilter(2) != ItemManager.WoodId)
            throw new Exception("Blueprint reload changed world-facing warehouse filters");
    }
}
