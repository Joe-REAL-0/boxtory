using System;
using System.Linq;
using System.Text.Json;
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
            LegacyWarehouse();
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
        world.AdvanceTicks(33); // Supply arrives at the belts and begins all four warehouse transfers.
        foreach (var direction in Inward)
            if (!world.TryGetDelivery(world.At(Center - direction)!, 0, out _, out _))
                throw new Exception($"No simultaneous warehouse delivery from {Center - direction}");

        world.TryRemove(Center - Inward[2]); // Cancel only the iron shipment, already in transit.
        world.AdvanceTicks(20);
        var warehouse = world.At(Center)!;
        if (warehouse.InputCount != 3 || Stock(warehouse, ItemManager.WoodId) != 2 || Stock(warehouse, ItemManager.CopperOreId) != 1)
            throw new Exception("Cancelling the iron belt changed another port's delivery");
        GD.Print("Four concurrent belts; after iron cancellation: wood=2, copper=1.");
    }

    private static void SharedOverflow()
    {
        var savedSlots = new BufferSlotSaveData?[10];
        for (int i = 0; i < 8; i++) savedSlots[i] = new() { ItemId = ItemManager.CopperOreId, Count = 100 };
        savedSlots[8] = new() { ItemId = ItemManager.WoodId, Count = 99 };
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 160,
            Buildings = [new() { Kind = BuildingKind.Warehouse, CellX = Center.X, CellY = Center.Y, InputSlots = savedSlots }],
        });
        for (int i = 0; i < Inward.Length; i++) Place(world, BuildingKind.Source, Center - Inward[i], i);
        world.AdvanceTicks(13);
        var snapshot = JsonSerializer.Serialize(world.Serialize(), SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(snapshot, SaveManager.JsonOptions)!);
        var warehouse = world.At(Center)!;
        if (warehouse.InputSlots.Count != 10 || warehouse.InputSlots[8] is not { Count: 99, Reserved: 1 } ||
            warehouse.InputSlots[9] is not { Count: 0, Reserved: 3 })
            throw new Exception("Reload did not restore the four concurrent shipments to their original stacks");

        var reservedSource = Center - Vector2I.Down; // The first intake is the world-up port.
        if (!world.TryRemove(reservedSource) || warehouse.InputSlots[8].Reserved != 0 || warehouse.InputSlots[9].Reserved != 3)
            throw new Exception("Cancelling the north source did not release only its reservation");
		world.AdvanceTicks(280);
		if (warehouse.InputSlots[8].Count != 100 || warehouse.InputSlots[9].Count != 29 ||
			Stock(warehouse, ItemManager.WoodId) != 129 || world.HasMovingItems)
			throw new Exception($"Concurrent shipments after reload: slot8={warehouse.InputSlots[8].Count}/{warehouse.InputSlots[8].Reserved}, slot9={warehouse.InputSlots[9].Count}/{warehouse.InputSlots[9].Reserved}, wood={Stock(warehouse, ItemManager.WoodId)}, moving={world.HasMovingItems}");
        Place(world, BuildingKind.Source, reservedSource, 1);
        world.AdvanceTicks(MachineManager.Instance.Create(BuildingKind.Source).InputStackLimit * (RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks + BuildingManager.TravelTicks));
		if (warehouse.InputCount != 939 || warehouse.InputSlots[9].Item?.Id != ItemManager.WoodId)
			throw new Exception($"The last occupied slot stopped accepting its own item type: inputs={warehouse.InputCount}, slot9={warehouse.InputSlots[9]}, moving={world.HasMovingItems}");

        var ironSource = Center - Vector2I.Right;
        Place(world, BuildingKind.IronSource, ironSource, 0);
        world.AdvanceTicks(40);
        if (warehouse.InputCount != 939 || world.At(ironSource)!.RemainingStock != 10 || world.HasMovingItems)
            throw new Exception("A full set of warehouse slots did not backpressure a different item type");
        world.TryRemove(ironSource);

        for (int batch = 0; batch < 2; batch++)
        {
            for (int i = 0; i < Inward.Length; i++) Place(world, BuildingKind.Source, Center - Inward[i], i);
            world.AdvanceTicks(MachineManager.Instance.Create(BuildingKind.Source).InputStackLimit * (RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks + BuildingManager.TravelTicks));
        }
        int retained = Inward.Sum(direction => world.At(Center - direction)!.RemainingStock);
        if (warehouse.InputCount != 1000 || Stock(warehouse, ItemManager.WoodId) != 200 ||
            warehouse.InputSlots.Any(slot => slot.Count != 100 || slot.Reserved != 0) || retained != 19 || world.HasMovingItems)
            throw new Exception("Ten full stacks failed to backpressure the remaining wood shipments");
        GD.Print("Unified warehouse: four incoming reservations survive reload, wood shares two stacks, and full stacks backpressure sources.");
        int balance = world.Money;
        int refund = warehouse.Definition.Price / 2 + 800 * ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value +
            200 * ItemManager.Instance.GetInfo(ItemManager.WoodId).Value;
        if (world.RemovalRefund(warehouse) != refund || !world.TryRemove(Center) || world.Money != balance + refund)
            throw new Exception("Warehouse unified stacks did not settle at full item value");
    }

    private static void ConcurrentOutputs(int rotation, bool mirrored)
    {
        var world = new FactoryWorld();
        if (!world.TryPlace(BuildingKind.Warehouse, Center, rotation, mirrored: mirrored))
            throw new Exception("Could not place warehouse");
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        world.AdvanceTicks(MachineManager.Instance.Create(BuildingKind.Source).InputStackLimit * (RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks + BuildingManager.TravelTicks));
        var warehouse = world.At(Center)!;
        for (int port = 0; port < 4; port++)
        {
            if (warehouse.OutputPorts[port].Facing != WorldDirections[port])
                throw new Exception($"Warehouse port {port} changed world direction");
            warehouse.SetOutputFilter(port, ItemManager.WoodId);
        }
        world.AdvanceTicks(13);
        for (int port = 0; port < 4; port++)
            if (warehouse.GetOutputSlot(port).Item?.Id != ItemManager.WoodId || warehouse.GetOutputSlot(port).Count != 1)
                throw new Exception($"Disconnected port {port} did not stage wood");
        warehouse.SetOutputEnabled(0, false);
        world.AdvanceTicks(RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks);
        if (warehouse.GetOutputSlot(0).Count != 0 || Stock(warehouse, ItemManager.WoodId) != 7 ||
            warehouse.GetOutputFilter(0) != ItemManager.WoodId || warehouse.IsOutputPortActive(0))
            throw new Exception("A closed warehouse port held stock, cleared its selection, or remained active");
        warehouse.SetOutputEnabled(0, true);
        world.AdvanceTicks(RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks);
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        if (warehouse.GetOutputSlot(1).Count != 0 || Stock(warehouse, ItemManager.WoodId) != 7)
            throw new Exception("Changing a filter did not return the staged item");
        warehouse.SetOutputFilter(1, ItemManager.WoodId);
        world.AdvanceTicks(13);
        for (int port = 0; port < 4; port++)
            Place(world, BuildingKind.Belt, Center + WorldDirections[port], Array.IndexOf(Inward, WorldDirections[port]));
        world.AdvanceTicks(2);
        for (int port = 0; port < 4; port++)
        {
            if (!world.TryGetDelivery(warehouse, port, out var item, out var offset) || item.Id != ItemManager.WoodId ||
                !offset.Normalized().IsEqualApprox((Vector2)warehouse.OutputPorts[port].Facing))
                throw new Exception($"Missing moving wood on rotated warehouse port {port}");
        }
        if (world.RemovalRefund(warehouse) != 30)
            throw new Exception("Warehouse demolition failed to include its four outbound shipments");
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        warehouse.SetOutputEnabled(0, false); // Already-dispatched wood must survive the switch and reload.
        var snapshot = JsonSerializer.Serialize(world.Serialize(), SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(snapshot, SaveManager.JsonOptions)!);
        warehouse = world.At(Center)!;
        if (warehouse.IsOutputEnabled(0) || !world.TryGetDelivery(warehouse, 0, out _, out _))
            throw new Exception("Warehouse switch or existing shipment was lost in the save");
        world.TryRemove(Center + warehouse.OutputPorts[1].Facing);
        world.TryRemove(Center + warehouse.OutputPorts[2].Facing);
        world.AdvanceTicks(60);
        if (Stock(warehouse, ItemManager.WoodId) + warehouse.OutputCount != 8 || warehouse.GetOutputSlot(2).Item?.Id != ItemManager.WoodId)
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
        world.AdvanceTicks(RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks + BuildingManager.TravelTicks);
        for (int shipment = 0; shipment < 10; shipment++)
        {
            for (int port = 0; port < 3; port++)
                if (world.TryGetDelivery(warehouse, port, out _, out _) != (port == shipment % 3))
                    throw new Exception($"Scarce shipment {shipment} did not use port {shipment % 3}");
            world.AdvanceTicks(2 * RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks);
        }
        world.AdvanceTicks(20);
        if (world.Earned != 10 || warehouse.InputCount + warehouse.OutputCount != 0) throw new Exception("Scarce wood was lost or duplicated");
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
        if (save.Buildings[0].InputSlots is not { Length: 10 } || save.Buildings[0].OutputSlots == null ||
            save.InFlightDeliveries.Count != 1 || save.InFlightDeliveries[0].SenderPort != worldPort)
            throw new Exception("Migrated save did not persist world-facing warehouse outputs");
        world = FactoryWorld.Deserialize(save);
        CheckLegacyOutput(world, worldPort);

        world.TryRemove(receiver);
        var warehouse = world.At(Center)!;
        if (warehouse.InputCount != 1 || warehouse.OutputCount != 0 || Stock(warehouse, ItemManager.WoodId) != 1)
            throw new Exception("Cancelling the reloaded legacy delivery did not return wood to unified storage");
        world.AdvanceTicks(13);
        var slot = warehouse.GetOutputSlot(worldPort);
        if (world.HasMovingItems || slot.Item?.Id != ItemManager.WoodId || slot.Count != 1)
            throw new Exception("Returned wood was not staged for its world-facing output");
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
        world.At(Center)!.SetOutputEnabled(2, false);
        var placement = BlueprintManager.ExportWorldBuildings(world)[0];
        if (!placement.WarehouseFiltersUseWorldDirections ||
            placement.WarehouseFilters is not [null, ItemManager.CopperOreId, ItemManager.WoodId, null])
            throw new Exception("Blueprint export did not migrate warehouse filters to world directions");
        blueprint.Buildings = [placement];
        var warehouse = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint).At(Center)!;
        if (warehouse.GetOutputFilter(1) != ItemManager.CopperOreId || warehouse.GetOutputFilter(2) != ItemManager.WoodId ||
            warehouse.IsOutputEnabled(2) || !warehouse.IsOutputEnabled(1))
            throw new Exception("Blueprint reload changed world-facing warehouse filters");
    }

    private static void LegacyWarehouse()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings = [new()
            {
                Kind = BuildingKind.Warehouse, CellX = Center.X, CellY = Center.Y,
                Inventory = new() { [ItemManager.WoodId] = 50, [ItemManager.CopperOreId] = 13 },
                InputSlots = [new() { ItemId = ItemManager.WoodId, Count = 49 }, null, null, null],
                OutputSlots = [new() { ItemId = ItemManager.WoodId, Count = 1 }, null, null, null],
                OutputFilters = [ItemManager.WoodId, null, null, null],
            }],
        });
        var save = world.Serialize();
        if (save.Buildings[0] is not { InputSlots.Length: 10, Inventory: null })
            throw new Exception("Migrated warehouse stock was not serialized as unified stacks");
        var snapshot = JsonSerializer.Serialize(save, SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(snapshot, SaveManager.JsonOptions)!);
        var warehouse = world.At(Center)!;
        if (warehouse.GetOutputSlot(0).Item?.Id != ItemManager.WoodId || warehouse.OutputCount != 1 ||
            Stock(warehouse, ItemManager.CopperOreId) != 13 || Stock(warehouse, ItemManager.WoodId) != 99)
            throw new Exception("Migration lost the filtered output or mixed item types");
        warehouse.SetOutputFilter(0, null);
        if (warehouse.InputCount != 113 || warehouse.OutputCount != 0 ||
            !warehouse.InputSlots.Any(slot => slot.Item?.Id == ItemManager.WoodId && slot.Count == 100))
            throw new Exception("Legacy inventory, pending input and staged output did not merge without loss");
        GD.Print("Migrated separate legacy inventory, input and output; round trip preserved the staged item's source stack.");
    }

    private static int Stock(PlacedBuilding warehouse, string id) =>
        warehouse.InputSlots.Where(slot => slot.Item?.Id == id).Sum(slot => slot.Count);
}
