using System;
using System.Collections.Generic;
using Godot;

public partial class LogisticsJunctions : Node
{
    private static readonly Vector2I Center = new(2, 2);
    private static readonly Vector2I[] Directions = { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up };

    public override void _Ready()
    {
        try
        {
            ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.Smelting, ResearchManager.AdvancedSmelting, ResearchManager.AutoPurchase });
            for (int variant = 0; variant < 3; variant++)
                for (int rotation = 0; rotation < 4; rotation++) Crossing(variant, rotation);
            BlockedCrossing();
            RoundRobin();
            BeltMerge();
            SplitterPriority();
            SaturatedPriority();
            ReopenedSplitters();
            ReplaceActiveBelt(BuildingKind.Crossing, -1);
            ReplaceActiveBelt(BuildingKind.Splitter, 2);
            ReplaceOnBudget();
            GD.Print("Logistics: 12 crossing layouts, belt merge, isolated cancellation/backpressure, splitter rotation, priority/fallback/recovery passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static PlacedBuilding Place(FactoryWorld world, BuildingKind kind, Vector2I cell, int rotation, int variant = 0)
    {
        Require(world.TryPlace(kind, cell, rotation, variant), $"Cannot place {kind} at {cell}");
        return world.At(cell)!;
    }

    private static void BeltMerge()
    {
        var world = new FactoryWorld();
        var rear = new Vector2I(0, 2);
        var side = new Vector2I(2, 1);
        Place(world, BuildingKind.Source, rear, 0);
        Place(world, BuildingKind.Belt, rear + Vector2I.Right, 0);
        var sideSource = side + Vector2I.Up;
        Place(world, BuildingKind.CopperSource, sideSource, 1);
        Place(world, BuildingKind.Belt, side, 1);
        world.Advance(1.35); // Equal-length feeders have cargo ready when the merge opens.
        Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);

        var sales = new List<int>();
        for (int frame = 0; frame < 1800; frame++)
        {
            int before = world.Earned;
            world.Advance(1.0 / 60.0);
            if (world.Earned != before) sales.Add(world.Earned - before);
        }
        Require(sales.Count == 20, $"Belt merge sold {sales.Count} items instead of 20");
        for (int i = 0; i < sales.Count; i++)
            Require(sales[i] == 1 + i % 2, $"Belt merge did not alternate rear wood and side copper at sale {i}");

        Place(world, BuildingKind.Source, rear, 0);
        Place(world, BuildingKind.Buyer, sideSource, 1); // An unconfigured buyer is idle.
        int beforeIdle = world.Earned;
        world.Advance(20.0);
        Require(world.Earned - beforeIdle == 10, "Idle buyer starved the rear belt");
    }

    private static void ReplaceActiveBelt(BuildingKind kind, int expectedCost)
    {
        var world = new FactoryWorld();
        var source = Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        var belt = Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.Advance(1.31); // One wood leaving the belt, the next wood arriving from the source.
        Require(world.TryGetDelivery(belt, 0, out _, out _) && world.TryGetDelivery(source, 0, out _, out _), "Expected two active belt transfers");
        Require(world.TryPlace(BuildingKind.Belt, Center, 0) && world.TryGetDelivery(belt, 0, out _, out _), "Repeat build interrupted an active belt delivery");
        int balance = world.Money;
        Require(world.CanPlace(kind, Center, 0) && world.TryPlace(kind, Center, 0), "Could not replace active belt");
        Require(world.Buildings.Count == 3 && world.Money == balance - expectedCost && !world.HasMovingItems, "Wrong replacement cost or stale shipment");
        Require(world.TryPlace(kind, Center, 0) && world.Money == balance - expectedCost, "Repeat build charged for the junction twice");
        Require(!world.TryPlace(kind, source.Cell, 0), "Junction replaced a supply crate");
        world.Advance(12);
        Require(world.Earned == 10, "Replacement failed to settle one belt item and nine subsequent deliveries");
    }

    private static void ReplaceOnBudget()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.FurnaceMkII, Vector2I.Zero, 0);
        Place(world, BuildingKind.Cutter, Vector2I.Right, 0);
        Place(world, BuildingKind.Belt, Vector2I.Down, 0);
        Place(world, BuildingKind.Source, Vector2I.One, 0);
        var plannedCell = Center + Vector2I.Right;
        Require(world.Money == 0 && world.TryPlace(BuildingKind.Crossing, plannedCell, 0) && world.At(plannedCell) is { PendingPurchase: true }, "Unfunded crossing did not reserve empty ground");
        Require(world.CanPlace(BuildingKind.Crossing, Center, 1, 2) && world.TryPlace(BuildingKind.Crossing, Center, 1, 2, mirrored: true), "Could not upgrade a belt with zero funds");
        var crossing = world.At(Center)!;
        Require(crossing.Kind == BuildingKind.Crossing && crossing.Mirrored && crossing.Rotation == 1 && crossing.Definition.Variant == 2 && world.Money == 0, "Free upgrade changed the selected layout or balance");
        Require(world.TryRemove(Vector2I.One) && world.Money == 5 && world.At(plannedCell) is { PendingPurchase: false }, "Ten wood should fund the reserved crossing for ¥5");
    }

    private static void Crossing(int variant, int rotation)
    {
        var world = new FactoryWorld();
        var cross = Place(world, BuildingKind.Crossing, Center, rotation, variant);
        int bIn = variant == 2 ? 0 : 1;
        int aOut = variant == 0 ? 0 : 3;
        int bOut = variant == 0 ? 3 : variant == 1 ? 0 : 1;
        Vector2I Side(int side) => Directions[(side + rotation) & 3];
        Place(world, BuildingKind.Source, Center + Side(2), rotation);
        Place(world, BuildingKind.CopperSource, Center + Side(bIn), (bIn + rotation + 2) & 3);
        var cutter = Place(world, BuildingKind.Cutter, Center + Side(aOut), (aOut + rotation) & 3);
        var furnace = Place(world, BuildingKind.Furnace, Center + Side(bOut), (bOut + rotation) & 3);
        world.Advance(1.11); // Both inputs arrived at 1.10; neither lane waits for the 1.30 tick.
        Require(world.TryGetDelivery(cross, 0, out var a, out _) && a.Id == ItemManager.WoodId &&
                world.TryGetDelivery(cross, 1, out var b, out _) && b.Id == ItemManager.CopperOreId,
            $"Wrong dispatch at crossing variant {variant}, rotation {rotation}");
        world.Advance(0.45);
        Require(cutter.GetInputSlot(0).Item?.Id == ItemManager.WoodId && furnace.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId,
            "Crossing swapped machine inputs");
    }

    private static void BlockedCrossing()
    {
        var world = new FactoryWorld();
        var cross = Place(world, BuildingKind.Crossing, Center, 0);
        var source = Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Down, 3);
        Place(world, BuildingKind.Market, Center + Vector2I.Up, 3);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.Advance(1.11);
        world.TryRemove(Center + Vector2I.Right); // Lane A and its next input may be in flight.
        world.Advance(12);
        Require(world.Earned == 20 && cross.CrossingOutputSlots[0]?.Id == ItemManager.WoodId &&
                source.RemainingStock + (cross.CrossingInputSlots[0] != null ? 1 : 0) == 9,
            "A blocked/cancelled lane stalled B or lost wood");
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.Advance(12);
        Require(world.Earned == 30, "Reconnected crossing duplicated or discarded cargo");
    }

    private static void RoundRobin()
    {
        var world = new FactoryWorld();
        var splitter = Place(world, BuildingKind.Splitter, Center, 1);
        Place(world, BuildingKind.Source, Center + Vector2I.Up, 1);
        for (int port = 2; port >= 0; port--)
        {
            var facing = splitter.OutputPorts[port].Facing;
            Place(world, BuildingKind.Market, Center + facing, Array.IndexOf(Directions, facing));
        }
        world.Advance(1.11);
        for (int n = 0; n < 10; n++)
        {
            for (int port = 0; port < 3; port++)
                Require(world.TryGetDelivery(splitter, port, out _, out _) == (port == n % 3), $"Round robin: item {n}, port {port}");
            world.Advance(0.65);
        }
        world.Advance(0.65);
        Require(world.Earned == 10, "Splitter duplicated or lost a sale");
    }

    private static void ReopenedSplitters()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Source, Center + Vector2I.Left * 2, 0);
        var upstream = Place(world, BuildingKind.Splitter, Center + Vector2I.Left, 0);
        var downstream = Place(world, BuildingKind.Splitter, Center, 0);
        upstream.PriorityOutputPort = 0;
        world.Advance(4);
        // Both splitters are holding cargo. New demand opens the chain at the same deadline.
        Place(world, BuildingKind.Market, upstream.Cell + Vector2I.Up, 3);
        Place(world, BuildingKind.Market, downstream.Cell + Vector2I.Right, 0);
        world.Advance(0.56);
        Require(world.TryGetDelivery(downstream, 0, out _, out _) && world.TryGetDelivery(upstream, 0, out _, out _),
            "Upstream splitter bypassed its preferred route while the downstream splitter was opening it");
    }

    private static void SaturatedPriority()
    {
        var world = new FactoryWorld();
        var splitter = Place(world, BuildingKind.Splitter, Center, 0);
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        var deadEnd = Place(world, BuildingKind.Belt, Center + Vector2I.Down, 1);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Up, 3);
        splitter.PriorityOutputPort = 1;
        world.Advance(1.11);
        Require(world.TryGetDelivery(splitter, 1, out _, out _), "First item skipped an empty priority belt");
        int previous = -1;
        for (int n = 1; n < 10; n++)
        {
            world.Advance(0.65);
            int fallback = world.TryGetDelivery(splitter, 0, out _, out _) ? 0 :
                world.TryGetDelivery(splitter, 2, out _, out _) ? 2 : -1;
            Require(fallback >= 0 && fallback != previous, "Blocked priority did not alternate between available exits");
            previous = fallback;
        }
        world.Advance(2);
        Require(deadEnd.OutputBuffer.Count == 1 && world.Earned == 9, "Backpressure lost or duplicated cargo");
    }

    private static void SplitterPriority()
    {
        var world = new FactoryWorld();
        var splitter = Place(world, BuildingKind.Splitter, Center, 0);
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        var preferred = Place(world, BuildingKind.Cutter, Center + Vector2I.Down, 1);
        splitter.PriorityOutputPort = 1;
        world.Advance(2.9);
        Require(world.Earned == 0 && preferred.InputCount > 0 && preferred.IsProducing,
            "Fallback used while preferred machine was open, or preferred input was not processed");
        world.TryRemove(preferred.Cell);
        var blocked = Place(world, BuildingKind.Furnace, preferred.Cell, 1); // Connected but cannot accept wood.
        world.Advance(2.6);
        Require(!blocked.IsProducing && world.Earned > 0, "Rejected item did not fall back");
        world.TryRemove(blocked.Cell);
        preferred = Place(world, BuildingKind.Cutter, preferred.Cell, 1);
        world.Advance(20);
        Require(world.Earned == 7 && preferred.Machine!.OutputCount == 1 &&
            preferred.InputCount + preferred.Machine.OutputCount == 3,
            $"Preference did not recover: input={preferred.InputCount}, output={preferred.Machine!.OutputCount}, sold={world.Earned}");
    }
}
