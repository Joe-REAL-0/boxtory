using System;
using Godot;

public partial class WarehouseInputs : Node
{
    private static readonly Vector2I Center = new(2, 2);
    private static readonly Vector2I[] Inward = { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up };

    public override void _Ready()
    {
        try
        {
            ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.Smelting, ResearchManager.Warehousing });
            FourBelts();
            LastStackSlot();
            ConcurrentOutputs();
            ScarceOutputs();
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
        var world = new FactoryWorld();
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

    private static void LastStackSlot()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Warehouse, Center, 0);
        for (int i = 0; i < Inward.Length; i++) Place(world, BuildingKind.Source, Center - Inward[i], i);
        world.Advance(7.81); // Four exhausted boxes: 40 wood.
        Place(world, BuildingKind.Source, Center - Inward[0], 0);
        world.Advance(1.11); // One uncontested arrival leaves an odd number of free slots.
        Place(world, BuildingKind.Source, Center - Inward[1], 1);
        world.Advance(10);
        var left = world.At(Center - Inward[0])!;
        var top = world.At(Center - Inward[1])!;
        var stored = world.At(Center)!.Inventory[ItemManager.WoodId];
        if (stored != 50 || left.RemainingStock + top.RemainingStock != 10 || world.HasMovingItems)
            throw new Exception("Contending inputs exceeded capacity or lost upstream stock");
        GD.Print($"Stack limit: stored={stored}, retained upstream={left.RemainingStock + top.RemainingStock}.");
    }

    private static void ConcurrentOutputs()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Warehouse, Center, 1);
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        world.Advance(7.81);
        var warehouse = world.At(Center)!;
        for (int port = 0; port < 4; port++)
        {
            var direction = warehouse.OutputPorts[port].Facing;
            Place(world, BuildingKind.Belt, Center + direction, Array.IndexOf(Inward, direction));
            warehouse.SetOutputFilter(port, ItemManager.WoodId);
        }
        world.Advance(0.85);
        for (int port = 0; port < 4; port++)
        {
            if (!world.TryGetDelivery(warehouse, port, out var item, out var offset) || item.Id != ItemManager.WoodId ||
                !offset.Normalized().IsEqualApprox((Vector2)warehouse.OutputPorts[port].Facing))
                throw new Exception($"Missing moving wood on rotated warehouse port {port}");
        }
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.TryRemove(Center + warehouse.OutputPorts[1].Facing);
        world.Advance(3);
        if (warehouse.Inventory[ItemManager.WoodId] != 7) throw new Exception("Cancelled wood was not returned");
        for (int port = 0; port < 4; port++)
            if (port != 1 && world.At(Center + warehouse.OutputPorts[port].Facing)!.OutputBuffer[0].Id != ItemManager.WoodId)
                throw new Exception("A sibling shipment failed to arrive");
        GD.Print("Four simultaneous wood outputs; one cancelled, three delivered, seven retained.");
    }

    private static void ScarceOutputs()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Warehouse, Center, 0);
        Place(world, BuildingKind.Source, Center + Vector2I.Down, 3);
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
}
