using System;
using System.Collections.Generic;
using System.Linq;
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
            SplitterControls();
            LogisticsOnlyBelt();
            LogisticsOnlyBoxBoundary();
            ReplaceActiveBelt(BuildingKind.Crossing, -1);
            ReplaceActiveBelt(BuildingKind.Splitter, 2);
            ReplaceOnBudget();
            BlueprintPreviewFlow();
            BlueprintPreviewEconomy();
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

    private static void BlueprintPreviewFlow()
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var blocked = Place(world, BuildingKind.Belt, new(0, 1), 0);
        blocked.LogisticsInputOnly = true;
        Place(world, BuildingKind.Belt, new(1, 0), 1);
        var exit = Place(world, BuildingKind.Belt, new(1, 2), 1);
        var source = Place(world, BuildingKind.Source, new(2, 0), 0);
        var cutter = Place(world, BuildingKind.Cutter, new(1, 1), 1);
        var preview = new BlueprintPreview(world, 1);
        Require(!preview.Advance(10) && !world.HasMovingItems, "Idle preview advanced");
        Require(preview.TrySetInput(0, ItemManager.CopperOreId) && preview.TrySetInput(1, ItemManager.WoodId), "Preview rejected physical inputs");
        int departures = 0;
        bool moving = false;
        for (int frame = 0; frame < 1200; frame++)
        {
            preview.Advance(1.0 / 60.0);
            bool next = world.TryGetDelivery(exit, 0, out var item, out _);
            if (next && !moving && item.Id == ItemManager.PlankId) departures++;
            moving = next;
        }
        Require(departures >= 3 && cutter.InputCount > 0, "Continuous feed or exterior output stalled");
        Require(blocked.DisplayOutput()?.Id == ItemManager.CopperOreId && !preview.TryGetIncoming(0, out _, out _),
            "Blocked lane overfilled or interfered with another inlet");
        preview.Stop();
        Require(!preview.Playing && !preview.IsPlaying(1) && !preview.Advance(10) && !world.HasMovingItems &&
                world.Buildings.All(b => b.StoredItemValue == 0 && !b.IsProducing) && source.RemainingStock == 0 &&
                world.At(source.Cell) == source && world.At(blocked.Cell) == blocked && blocked.LogisticsInputOnly,
            "Stop did not clear every item or retain configured layout");
        Require(preview.TrySetInput(1, ItemManager.WoodId), "Could not restart preview");
        preview.Advance(1.11);
        Require(world.HasMovingItems && !preview.IsPlaying(0), "Restart reused a stale feed or reservation");
    }

    private static void BlueprintPreviewEconomy()
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var lab = Place(world, BuildingKind.ResearchLab, new(0, 1), 0);
        var buyer = Place(world, BuildingKind.Buyer, new(1, 0), 0);
        buyer.SetInputSlotAcceptedItemIds(0, new[] { ItemManager.CopperOreId });
        Place(world, BuildingKind.Market, new(2, 0), 0);
        var preview = new BlueprintPreview(world, 1);
        // The lab should complete work even with an empty queue, without contributing session data.
        var research = ResearchManager.Instance;
        int researchValue = research.GetResearchValue(ItemManager.WoodId);
        int researchData = research.CurrentData;
        int money = world.Money, earned = world.Earned;
        int credits = 0;
        world.FundsGained += (_, _) => credits++;
        Require(preview.TrySetInput(0, ItemManager.WoodId), "Could not start lab preview");
        preview.Advance(1.2);
        Require(lab.IsProducing, "Preview lab did not start");
        preview.Advance(12);
        Require(money == world.Money && earned == world.Earned && credits == 0 &&
                researchData == research.CurrentData && researchValue == research.GetResearchValue(ItemManager.WoodId),
            "Preview changed economy or research");
        preview.Stop();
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
        int balance = world.Money;
        Require(world.CanPlace(kind, Center, 0) && world.TryPlace(kind, Center, 0), "Could not replace active belt");
        Require(world.Buildings.Count == 3 && world.Money == balance - expectedCost && !world.HasMovingItems, "Wrong replacement cost or stale shipment");
        Require(!world.TryPlace(kind, Center, 0) && !world.TryPlace(kind, source.Cell, 0), "Replaced a non-belt");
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
        Require(world.Money == 0 && !world.TryPlace(BuildingKind.Crossing, Center + Vector2I.Right, 0), "Built on empty ground without funds");
        Require(world.CanPlace(BuildingKind.Crossing, Center, 1, 2) && world.TryPlace(BuildingKind.Crossing, Center, 1, 2, mirrored: true), "Could not upgrade a belt with zero funds");
        var crossing = world.At(Center)!;
        Require(crossing.Kind == BuildingKind.Crossing && crossing.Mirrored && crossing.Rotation == 1 && crossing.Definition.Variant == 2 && world.Money == 0, "Free upgrade changed the selected layout or balance");
        Require(world.TryRemove(Vector2I.One) && world.Money == 10, "Demolition did not return the value of ten wood");
        Require(world.TryPlace(BuildingKind.Crossing, Center + Vector2I.Right, 0) && world.Money == 5, "New crossing on empty ground should cost ¥5");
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

    private static void SplitterControls()
    {
        for (int rotation = 0; rotation < 4; rotation++)
        {
            var world = new FactoryWorld();
            var splitter = Place(world, BuildingKind.Splitter, Center, rotation);
            Place(world, BuildingKind.Source, Center - Directions[rotation], rotation);
            for (int port = 0; port < splitter.OutputPorts.Count; port++)
            {
                var facing = splitter.OutputPorts[port].Facing;
                Place(world, BuildingKind.Market, Center + facing, Array.IndexOf(Directions, facing));
            }
            splitter.PriorityOutputPort = 0;
            splitter.SetOutputEnabled(0, false);
            string[] ores = [ItemManager.CopperOreId, ItemManager.IronOreId];
            splitter.SetOutputAllowlist(1, ores);
            splitter.SetOutputAllowlist(2, [ItemManager.WoodId, ItemManager.CopperOreId]);
            Require(!splitter.IsOutputPortActive(0) && splitter.IsOutputPortActive(1), "Disabled splitter output remained active");
            var restored = PlacedBuilding.Deserialize(splitter.Serialize());
            Require(!restored.IsOutputEnabled(0) && restored.GetOutputAllowlist(1)!.SequenceEqual(ores) &&
                restored.PriorityOutputPort == 0, "Splitter settings did not survive serialization");
            var legacy = splitter.Serialize();
            legacy.OutputAllowlists = null;
            legacy.OutputFilters = [null, ItemManager.IronOreId, null];
            var migrated = PlacedBuilding.Deserialize(legacy);
            Require(migrated.GetOutputAllowlist(0) == null && migrated.GetOutputAllowlist(1)!.SequenceEqual([ItemManager.IronOreId]),
                "Legacy singleton or unrestricted splitter filter changed");
            restored.SetOutputAllowlist(1, []);
            Require(PlacedBuilding.Deserialize(restored.Serialize()).GetOutputAllowlist(1) is { Count: 0 },
                "An empty allowlist became unrestricted on reload");
            world.Advance(1.11);
            Require(world.TryGetDelivery(splitter, 2, out var item, out _) && item.Id == ItemManager.WoodId,
                $"Disabled or filtered splitter output received cargo at rotation {rotation}");
            splitter.SetOutputEnabled(0, true);
            world.Advance(0.65);
            Require(world.TryGetDelivery(splitter, 0, out _, out _), "Re-enabled priority output did not resume");
        }
    }

    private static void LogisticsOnlyBelt()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        var belt = Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        belt.LogisticsInputOnly = true;
        Require(PlacedBuilding.Deserialize(belt.Serialize()).LogisticsInputOnly, "Belt setting did not survive serialization");
        world.Advance(3);
        Require(belt.InputCount == 0 && belt.OutputBuffer.Count == 0 && world.Earned == 0,
            "Logistics-only belt accepted a direct source");
        belt.LogisticsInputOnly = false;
        world.Advance(3);
        Require(world.Earned > 0, "Reopened belt did not accept its source");

        var chain = new FactoryWorld();
        Place(chain, BuildingKind.Source, new Vector2I(0, 2), 0);
        Place(chain, BuildingKind.Belt, new Vector2I(1, 2), 0);
        var restricted = Place(chain, BuildingKind.Belt, Center, 0);
        restricted.LogisticsInputOnly = true;
        Place(chain, BuildingKind.Market, Center + Vector2I.Right, 0);
        chain.Advance(5);
        Require(chain.Earned > 0, "Logistics-only belt rejected a transport sender");
    }

    private static void LogisticsOnlyBoxBoundary()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        var first = Place(layout, BuildingKind.Belt, new Vector2I(0, 1), 0);
        first.LogisticsInputOnly = true;
        Place(layout, BuildingKind.Belt, new Vector2I(1, 1), 0);
        Place(layout, BuildingKind.Belt, new Vector2I(2, 1), 0);
        var result = BlueprintCompiler.Compile(layout, 1, _ => null);
        Require(result.Ok, result.Message);
        var blueprint = new BoxBlueprint { Id = "logistics-boundary", Level = 1, Compiled = result.Compiled };
        var runtime = new BoxRuntime(result.Compiled);
        var restored = new BoxRuntime(result.Compiled, runtime.Serialize());
        Require(restored.Devices["0,1"].LogisticsInputOnly, "Box belt setting did not survive serialization");

        var world = new FactoryWorld(freeBuild: true);
        var source = Place(world, BuildingKind.Source, Center + Vector2I.Left, 0);
        var box = Place(world, BuildingKind.BoxLv1, Center, 0);
        Require(world.AssignBoxBlueprint(box, blueprint), "Could not assign transport blueprint");
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.Advance(3);
        Require(world.Earned == 0 && box.InputCount == 0, "Box boundary admitted a direct physical source");
        Require(world.TryRemove(source.Cell), "Could not replace box source");
        Place(world, BuildingKind.Source, new Vector2I(0, 2), 0);
        Place(world, BuildingKind.Belt, new Vector2I(1, 2), 0);
        world.Advance(8);
        Require(world.Earned > 0, "Box boundary lost valid logistics hops");
    }
}
