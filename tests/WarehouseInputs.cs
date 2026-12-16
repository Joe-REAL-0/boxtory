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
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        try
        {
            ResearchManager.Instance.ImportUnlocks([.. ResearchSystem.AllMachineTechnologies, ResearchManager.BackpackTechnology]);
            FourBelts();
            SharedOverflow();
            LargeStockTransactions();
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
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 240 });
        Place(world, BuildingKind.Warehouse, Center, 1);
        BuildingKind[] sources = { BuildingKind.CopperSource, BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.CopperSource };
        for (int i = 0; i < Inward.Length; i++)
        {
            Place(world, BuildingKind.Belt, Center - Inward[i], i);
            Place(world, sources[i], Center - Inward[i] * 2, i);
        }
        world.AdvanceTicks(1 + world.At(Center - Inward[0])!.Definition.TransferTicks);
        foreach (var direction in Inward)
            if (!world.TryGetDelivery(world.At(Center - direction)!, 0, out _, out _))
                throw new Exception($"No simultaneous warehouse delivery from {Center - direction}");

        world.TryRemove(Center - Inward[1]); // Cancel only the iron shipment, already in transit.
        world.AdvanceTicks(world.At(Center - Inward[0])!.Definition.HalfTransferTicks);
        var warehouse = world.At(Center)!;
        if (warehouse.InputCount != 3 || Stock(warehouse, ItemManager.CopperOreId) != 3 || Stock(warehouse, ItemManager.IronOreId) != 0)
            throw new Exception("Cancelling the iron belt changed another port's delivery");
        GD.Print("Four concurrent belts; after iron cancellation: wood=2, copper=1.");
    }

    private static int SourceDrainTicks => 2 +
        MachineManager.Instance.GetInfo(BuildingKind.CopperSource).InitialItems.Sum(item => item.Amount);

    private static void LargeStockTransactions()
    {
        var items = ItemManager.Instance;
        const string id = ItemManager.IronOreId;
        int originalValue = items.GetInfo(id).Value;
        items.SetValue(id, int.MaxValue);
        try
        {
            var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
            {
                Money = 0,
                Buildings = [
                    new() { Kind = BuildingKind.Warehouse, CellX = 1, CellY = 1, InputSlots = [new() { ItemId = id, Count = 3 }] },
                    new() { Kind = BuildingKind.Warehouse, CellX = 4, CellY = 1, InputSlots = [new() { ItemId = id, Count = 2 }] },
                ],
            });
            var first = world.At(new(1, 1))!;
            var second = world.At(new(4, 1))!;
            Credits receipts = 0;
            world.FundsGained += (_, amount) => receipts += amount;
            Credits sale = 2L * int.MaxValue;
            var slot = new StockLocation(first, first, StockArea.Input, 0);
            var inventory = world.Inventory;
            if (!inventory.TakeStock(world, slot, id, 0) || !inventory.TakeStock(world, slot, id, 0) ||
                inventory.SaleValue != sale || !inventory.Sell(world) || world.Money != sale || world.Earned != sale || receipts != 0)
                throw new Exception("A multi-item hand sale overflowed or was credited to a building");

            Credits stock = 3L * int.MaxValue;
            Credits refunds = stock + first.Definition.Price / 2 + second.Definition.Price / 2;
            if (world.RemovalRefund(first) + world.RemovalRefund(second) != refunds || !world.EditRemove([first, second]) ||
                world.Money != sale + refunds || receipts != refunds || world.Earned != sale + stock)
                throw new Exception("Group demolition lost stock value or counted body refunds as sales");
            if (!world.UndoEdit() || world.Money != sale || world.Earned != sale ||
                first.StoredItemValue + second.StoredItemValue != stock || world.At(first.Cell) != first || world.At(second.Cell) != second)
                throw new Exception("Undo did not restore the exact group sale and warehouse stock");
        }
        finally { items.SetValue(id, originalValue); }
    }

    private static void SharedOverflow()
    {
        var savedSlots = new BufferSlotSaveData?[10];
        for (int i = 0; i < 8; i++) savedSlots[i] = new() { ItemId = ItemManager.IronOreId, Count = 100 };
        savedSlots[8] = new() { ItemId = ItemManager.CopperOreId, Count = 99 };
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 350,
            Buildings = [new() { Kind = BuildingKind.Warehouse, CellX = Center.X, CellY = Center.Y, InputSlots = savedSlots }],
        });
        for (int i = 0; i < Inward.Length; i++) Place(world, BuildingKind.CopperSource, Center - Inward[i], i);
        world.AdvanceTicks(1);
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
			Stock(warehouse, ItemManager.CopperOreId) != 129 || world.HasMovingItems)
			throw new Exception($"Concurrent shipments after reload: slot8={warehouse.InputSlots[8].Count}/{warehouse.InputSlots[8].Reserved}, slot9={warehouse.InputSlots[9].Count}/{warehouse.InputSlots[9].Reserved}, wood={Stock(warehouse, ItemManager.CopperOreId)}, moving={world.HasMovingItems}");
        Place(world, BuildingKind.CopperSource, reservedSource, 1);
        world.AdvanceTicks(SourceDrainTicks);
		if (warehouse.InputCount != 939 || warehouse.InputSlots[9].Item?.Id != ItemManager.CopperOreId)
			throw new Exception($"The last occupied slot stopped accepting its own item type: inputs={warehouse.InputCount}, slot9={warehouse.InputSlots[9]}, moving={world.HasMovingItems}");

        var ironSource = Center - Vector2I.Right;
        Place(world, BuildingKind.Buyer, ironSource, 0);
        world.At(ironSource)!.SetInputSlotFilter(0, "carbon_ore");
        world.AdvanceTicks(40);
        if (warehouse.InputCount != 939 || world.At(ironSource)!.DisplayOutput()?.Id != "carbon_ore" || world.HasMovingItems)
            throw new Exception("A full set of warehouse slots did not backpressure a different item type");
        world.TryRemove(ironSource);

        for (int batch = 0; batch < 2; batch++)
        {
            for (int i = 0; i < Inward.Length; i++) Place(world, BuildingKind.CopperSource, Center - Inward[i], i);
            world.AdvanceTicks(SourceDrainTicks);
        }
        int retained = Inward.Sum(direction => world.At(Center - direction)!.RemainingStock);
        if (warehouse.InputCount != 1000 || Stock(warehouse, ItemManager.CopperOreId) != 200 ||
            warehouse.InputSlots.Any(slot => slot.Count != 100 || slot.Reserved != 0) || retained != 19 || world.HasMovingItems)
            throw new Exception("Ten full stacks failed to backpressure the remaining wood shipments");
        GD.Print("Unified warehouse: four incoming reservations survive reload, wood shares two stacks, and full stacks backpressure sources.");
        Credits balance = world.Money;
        int refund = warehouse.Definition.Price / 2 + 800 * ItemManager.Instance.GetInfo(ItemManager.IronOreId).Value +
            200 * ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value;
        if (world.RemovalRefund(warehouse) != refund || !world.TryRemove(Center) || world.Money != balance + refund)
            throw new Exception("Warehouse unified stacks did not settle at full item value");
    }

    private static void ConcurrentOutputs(int rotation, bool mirrored)
    {
        var world = new FactoryWorld();
        if (!world.TryPlace(BuildingKind.Warehouse, Center, rotation, mirrored: mirrored))
            throw new Exception("Could not place warehouse");
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        world.AdvanceTicks(SourceDrainTicks);
        var warehouse = world.At(Center)!;
        for (int port = 0; port < 4; port++)
        {
            if (warehouse.OutputPorts[port].Facing != WorldDirections[port])
                throw new Exception($"Warehouse port {port} changed world direction");
            warehouse.SetOutputFilter(port, ItemManager.CopperOreId);
        }
        world.AdvanceTicks(13);
        for (int port = 0; port < 4; port++)
            if (warehouse.GetOutputSlot(port).Item?.Id != ItemManager.CopperOreId || warehouse.GetOutputSlot(port).Count != 1)
                throw new Exception($"Disconnected port {port} did not stage wood");
        warehouse.SetOutputEnabled(0, false);
        world.AdvanceTicks(1);
        if (warehouse.GetOutputSlot(0).Count != 0 || Stock(warehouse, ItemManager.CopperOreId) != 7 ||
            warehouse.GetOutputFilter(0) != ItemManager.CopperOreId || warehouse.IsOutputPortActive(0))
            throw new Exception("A closed warehouse port held stock, cleared its selection, or remained active");
        warehouse.SetOutputEnabled(0, true);
        world.AdvanceTicks(1);
        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        if (warehouse.GetOutputSlot(1).Count != 0 || Stock(warehouse, ItemManager.CopperOreId) != 7)
            throw new Exception("Changing a filter did not return the staged item");
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.AdvanceTicks(13);
        for (int port = 0; port < 4; port++)
            Place(world, BuildingKind.Belt, Center + WorldDirections[port], Array.IndexOf(Inward, WorldDirections[port]));
        world.AdvanceTicks(1);
        for (int port = 0; port < 4; port++)
        {
            if (!world.TryGetDelivery(warehouse, port, out var item, out _) || item.Id != ItemManager.CopperOreId)
                throw new Exception($"Missing moving wood on rotated warehouse port {port}");
        }
        if (world.RemovalRefund(warehouse) != 40)
            throw new Exception("Warehouse demolition failed to include its four outbound shipments");
        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        warehouse.SetOutputEnabled(0, false); // Already-dispatched wood must survive the switch and reload.
        var snapshot = JsonSerializer.Serialize(world.Serialize(), SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(snapshot, SaveManager.JsonOptions)!);
        warehouse = world.At(Center)!;
        if (warehouse.IsOutputEnabled(0) || !world.TryGetDelivery(warehouse, 0, out _, out _))
            throw new Exception("Warehouse switch or existing shipment was lost in the save");
        if (world.TryRemove(Center + warehouse.OutputPorts[1].Facing) == false ||
            world.TryRemove(Center + warehouse.OutputPorts[2].Facing) == false)
            throw new Exception("Could not close cancelled warehouse output paths");
        world.AdvanceTicks(60);
        int heldWood = Stock(warehouse, ItemManager.CopperOreId) + warehouse.OutputCount +
            WorldDirections.Sum(direction => world.At(Center + direction) is { } belt ? belt.InputCount + belt.OutputCount : 0);
        if (heldWood != 10 || warehouse.GetOutputSlot(2).Item?.Id != ItemManager.CopperOreId)
            throw new Exception($"Cancelled wood was lost or duplicated: total={heldWood}");
        for (int port = 0; port < 4; port++)
            if (port != 1 && port != 2 && world.At(Center + warehouse.OutputPorts[port].Facing)!.GetOutputSlot(0).Item?.Id != ItemManager.CopperOreId)
                throw new Exception("A sibling shipment failed to arrive");
        GD.Print($"Four simultaneous outputs retained cancelled wood, rotation {rotation}, mirrored {mirrored}.");
    }

    private static void ScarceOutputs()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 120 });
        Place(world, BuildingKind.Warehouse, Center, 0);
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        var warehouse = world.At(Center)!;
        // Reverse placement order so receiver iteration cannot accidentally satisfy round robin.
        for (int port = 2; port >= 0; port--)
        {
            var direction = warehouse.OutputPorts[port].Facing;
            Place(world, BuildingKind.Market, Center + direction, Array.IndexOf(Inward, direction));
            warehouse.SetOutputFilter(port, ItemManager.CopperOreId);
        }
        world.AdvanceTicks(2);
        for (int shipment = 0; shipment < 10; shipment++)
        {
            for (int port = 0; port < 3; port++)
                if (world.TryGetDelivery(warehouse, port, out _, out _) != (port == shipment % 3))
                    throw new Exception($"Scarce shipment {shipment} did not use port {shipment % 3}");
            world.AdvanceTicks(1);
        }
        if (world.Earned != 20 || warehouse.InputCount + warehouse.OutputCount != 0) throw new Exception("Scarce wood was lost or duplicated");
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
                    Rotation = 1, Mirrored = true, OutputFilters = [ItemManager.CopperOreId, null, null, null],
                },
                new() { Kind = BuildingKind.Belt, CellX = receiver.X, CellY = receiver.Y, Rotation = 1 },
            ],
            InFlightDeliveries =
            [
                new()
                {
                    SenderX = Center.X, SenderY = Center.Y, SenderPort = legacyPort,
                    ReceiverX = receiver.X, ReceiverY = receiver.Y,
                    Item = new() { Id = ItemManager.CopperOreId }, RemainingArrivalSeconds = 0.25,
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
        if (warehouse.InputCount != 1 || warehouse.OutputCount != 0 || Stock(warehouse, ItemManager.CopperOreId) != 1)
            throw new Exception("Cancelling the reloaded legacy delivery did not return wood to unified storage");
        world.AdvanceTicks(13);
        var slot = warehouse.GetOutputSlot(worldPort);
        if (world.HasMovingItems || slot.Item?.Id != ItemManager.CopperOreId || slot.Count != 1)
            throw new Exception("Returned wood was not staged for its world-facing output");
    }

    private static void CheckLegacyOutput(FactoryWorld world, int worldPort)
    {
        var warehouse = world.At(Center)!;
        for (int port = 0; port < WorldDirections.Length; port++)
        {
            bool expected = port == worldPort;
            bool moving = world.TryGetDelivery(warehouse, port, out var item, out var offset);
            if (warehouse.GetOutputFilter(port) != (expected ? ItemManager.CopperOreId : null) || moving != expected ||
                (moving && (item.Id != ItemManager.CopperOreId || !offset.Normalized().IsEqualApprox(Vector2.Down))))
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
                    WarehouseFilters = [ItemManager.CopperOreId, ItemManager.IronOreId, null, null],
                },
            ],
        };
        var world = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint);
        world.At(Center)!.SetOutputEnabled(2, false);
        var placement = BlueprintManager.ExportWorldBuildings(world)[0];
        if (!placement.WarehouseFiltersUseWorldDirections ||
            placement.WarehouseFilters is not [null, ItemManager.IronOreId, ItemManager.CopperOreId, null])
            throw new Exception("Blueprint export did not migrate warehouse filters to world directions");
        blueprint.Buildings = [placement];
        var warehouse = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint).At(Center)!;
        if (warehouse.GetOutputFilter(1) != ItemManager.IronOreId || warehouse.GetOutputFilter(2) != ItemManager.CopperOreId ||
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
                Inventory = new() { [ItemManager.CopperOreId] = 50, [ItemManager.IronOreId] = 13 },
                InputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 49 }, null, null, null],
                OutputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 1 }, null, null, null],
                OutputFilters = [ItemManager.CopperOreId, null, null, null],
            }],
        });
        var save = world.Serialize();
        if (save.Buildings[0] is not { InputSlots.Length: 10, Inventory: null })
            throw new Exception("Migrated warehouse stock was not serialized as unified stacks");
        var snapshot = JsonSerializer.Serialize(save, SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(snapshot, SaveManager.JsonOptions)!);
        var warehouse = world.At(Center)!;
        if (warehouse.GetOutputSlot(0).Item?.Id != ItemManager.CopperOreId || warehouse.OutputCount != 1 ||
            Stock(warehouse, ItemManager.IronOreId) != 13 || Stock(warehouse, ItemManager.CopperOreId) != 99)
            throw new Exception("Migration lost the filtered output or mixed item types");
        warehouse.SetOutputFilter(0, null);
        if (warehouse.InputCount != 113 || warehouse.OutputCount != 0 ||
            !warehouse.InputSlots.Any(slot => slot.Item?.Id == ItemManager.CopperOreId && slot.Count == 100))
            throw new Exception("Legacy inventory, pending input and staged output did not merge without loss");
        GD.Print("Migrated separate legacy inventory, input and output; round trip preserved the staged item's source stack.");
    }

    private static int Stock(PlacedBuilding warehouse, string id) =>
        warehouse.InputSlots.Where(slot => slot.Item?.Id == id).Sum(slot => slot.Count);
}
