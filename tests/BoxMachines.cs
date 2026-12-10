#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Godot;

public partial class BoxMachines : Node
{
    public override void _Ready()
    {
        try
        {
            EntryDelays();
            ExitDelays();
            ExitRouteIsolation();
            ExpandedComparison();
            SplitterBackpressure();
            CrossingAndEmptyLoop();
            NestedRoundTrip();
            LegacyBoxMigration();
            RevisionRebind();
            InventorySettlement();
            InstallationPricing();
            TradesAndRoundTrip();
            SerialProduction();
            IncompatibleStagesDoNotShareCore();
            SharedFurnace(BuildingKind.Furnace);
            SharedFurnace(BuildingKind.FurnaceMkII);
            ParallelProduction();
            BoxedResearch();
            GD.Print("Box machines: boundary timing, expanded-line parity, split routes and backpressure, nested saves, trade, and independent cores passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void EntryDelays()
    {
        foreach (int hops in new[] { 0, 1, 3 })
        {
            int level = hops == 3 ? 2 : 1;
            int size = BoxGeometry.InteriorSize(level);
            var layout = new FactoryWorld(size, size, freeBuild: true);
            for (int x = 0; x < size; x++) Place(layout, x == hops ? BuildingKind.Cutter : BuildingKind.Belt, x, 1);
            var blueprint = Compile(layout, $"latency-{hops}", level);
            var route = blueprint.Compiled.EntryRoutes.Single();
            Require(route.PortIndex == 0 && route.SlotIndex == 0 && route.ResourceId == ItemManager.WoodId &&
                route.TransportUnits == hops, $"Wrong compiled inlet for {hops} hops");

            var world = new FactoryWorld(5, 5, freeBuild: true);
            Place(world, BuildingKind.Source, 0, 1);
            var outer = Place(world, level == 1 ? BuildingKind.BoxLv1 : BuildingKind.BoxLv2, 1, 1);
            world.AssignBoxBlueprint(outer, blueprint);
            var stage = outer.Box!.Devices[route.StageId];
            double arrival = FactoryWorld.DefaultTickSeconds + (1 + hops) * FactoryWorld.DefaultTravelSeconds;
            world.Advance(arrival - 0.00001);
            Require(!outer.IsProducing, "Internal transport before the first job must not signal production");
            Require(!stage.IsProducing && stage.InputCount == 0, $"{hops} hops arrived before their deadline");
            world.Advance(0.00002);
            Require(stage.IsProducing && stage.InputCount == 1 && stage.ProcessingElapsedSeconds < 0.00002,
                $"{hops} hops did not enter and start at the deadline");
        }
    }

    private static void ExitDelays()
    {
        const double epsilon = 0.00001;
        foreach (int hops in new[] { 0, 1, 3 })
        {
            int level = hops == 3 ? 2 : 1;
            int size = BoxGeometry.InteriorSize(level);
            int stageX = size - 1 - hops;
            var layout = new FactoryWorld(size, size, freeBuild: true);
            for (int x = 0; x < size; x++) Place(layout, x == stageX ? BuildingKind.Cutter : BuildingKind.Belt, x, 1);
            var blueprint = Compile(layout, $"exit-latency-{hops}", level);

            var world = new FactoryWorld(5, 5, freeBuild: true);
            Place(world, BuildingKind.Source, 0, 1);
            var box = Place(world, level == 1 ? BuildingKind.BoxLv1 : BuildingKind.BoxLv2, 1, 1);
            world.AssignBoxBlueprint(box, blueprint);
            Place(world, BuildingKind.Market, 1 + level, 1);
            var core = box.Box!.Cores.Single();
            var route = core.ExitRoutes.Single();
            Require(route.PortIndex == 2 * level && route.CoreId == core.Id && route.StageId == $"{stageX},1" &&
                route.SlotIndex == 0 && route.ResourceId == ItemManager.PlankId && route.TransportUnits == hops,
                $"Wrong compiled outlet for {hops} hops");

            double finished = FactoryWorld.DefaultTickSeconds + (1 + stageX) * FactoryWorld.DefaultTravelSeconds + 2;
            double boundary = finished + route.DelaySeconds(FactoryWorld.DefaultTravelSeconds);
            world.Advance(boundary - epsilon);
            Require(!world.TryGetDelivery(box, route.PortIndex, out _, out _), $"{hops}-hop outlet sent before its deadline");
            world.Advance(2 * epsilon);
            Require(world.TryGetDelivery(box, route.PortIndex, out var item, out _) && item.Id == ItemManager.PlankId,
                $"{hops}-hop product did not reach the external interface at its deadline");
        }
    }

    private static void ExitRouteIsolation()
    {
        var split = new FactoryWorld(3, 3, freeBuild: true);
        Place(split, BuildingKind.Cutter, 0, 1);
        Place(split, BuildingKind.Splitter, 1, 1).PriorityOutputPort = 1;
        Place(split, BuildingKind.Belt, 2, 1);
        Place(split, BuildingKind.Belt, 1, 2, rotation: 1);
        Place(split, BuildingKind.Market, 1, 0, rotation: 3);
        var routes = Compile(split, "split-exits").Compiled.ExitRoutes;
        Require(routes.Select(route => (route.PortIndex, route.TransportUnits, route.Edges[1].From.Port))
            .SequenceEqual(new[] { (2, 2, 0), (3, 2, 1) }), "Exit routes lost a splitter branch or included internal sales");

        var crossing = new FactoryWorld(3, 3, freeBuild: true);
        Place(crossing, BuildingKind.Cutter, 0, 1);
        Place(crossing, BuildingKind.Cutter, 1, 2, rotation: 3);
        Place(crossing, BuildingKind.Crossing, 1, 1);
        Place(crossing, BuildingKind.Belt, 2, 1);
        Place(crossing, BuildingKind.Belt, 1, 0, rotation: 3);
        routes = Compile(crossing, "crossed-exits").Compiled.ExitRoutes;
        Require(routes.Select(route => (route.PortIndex, route.StageId)).SequenceEqual(new[] { (1, "1,2"), (2, "0,1") }),
            "Same-item outputs crossed between independent lanes");
    }

    private static void ExpandedComparison()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Cutter, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var blueprint = Compile(layout, "compared-line");

        var expanded = new FactoryWorld(5, 3, freeBuild: true);
        var packed = new FactoryWorld(3, 3, freeBuild: true);
        var expandedBuyer = Place(expanded, BuildingKind.Buyer, 0, 1);
        var packedBuyer = Place(packed, BuildingKind.Buyer, 0, 1);
        expandedBuyer.PurchaseRecipe = packedBuyer.PurchaseRecipe = RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId));
        var saw = Place(expanded, BuildingKind.Cutter, 1, 1);
        Place(expanded, BuildingKind.Belt, 2, 1);
        var outlet = Place(expanded, BuildingKind.Belt, 3, 1);
        var box = Place(packed, BuildingKind.BoxLv1, 1, 1);
        packed.AssignBoxBlueprint(box, blueprint);
        var packedSaw = box.Box!.Devices["0,1"];
        Place(expanded, BuildingKind.Market, 4, 1);
        Place(packed, BuildingKind.Market, 2, 1);

        for (int i = 0; i < 1600; i++)
        {
            if (i == 280)
            {
                Require(expanded.TryRemove(new Vector2I(4, 1)) && packed.TryRemove(new Vector2I(2, 1)), "Could not block the output");
            }
            if (i == 800)
            {
                Require(saw.InputCount == PlacedBuilding.MachineInputCapacity, "Output blockage did not fill the processing inlet");
                Place(expanded, BuildingKind.Market, 4, 1);
                Place(packed, BuildingKind.Market, 2, 1);
            }

            expanded.Advance(0.05);
            packed.Advance(0.05);
            bool feeding = expanded.TryGetDelivery(expandedBuyer, 0, out var looseFeed, out var looseFeedOffset);
            bool boxedFeeding = packed.TryGetDelivery(packedBuyer, 0, out var boxFeed, out var boxFeedOffset);
            Require(feeding == boxedFeeding && (!feeding || looseFeed.Id == boxFeed.Id && looseFeedOffset.IsEqualApprox(boxFeedOffset)),
                $"Inlet item or departure time diverged at step {i}");
            bool sending = expanded.TryGetDelivery(outlet, 0, out var looseItem, out var looseOffset);
            bool boxedSending = packed.TryGetDelivery(box, 2, out var boxItem, out var boxOffset);
            Require(sending == boxedSending && (!sending || looseItem.Id == boxItem.Id && looseOffset.IsEqualApprox(boxOffset)),
                $"Outlet item or departure time diverged at step {i}");
            Require(expanded.Money == packed.Money && expanded.Earned == packed.Earned &&
                saw.InputCount == packedSaw.InputCount && saw.OutputCount == packedSaw.OutputCount &&
                saw.IsProducing == packedSaw.IsProducing, $"Backpressure, production, or funds diverged at step {i}");
        }
        Require(packed.Earned > 40, "The line did not recover sustained sales after reconnecting");
    }

    private static void SplitterBackpressure()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Splitter, 1, 1).PriorityOutputPort = 1;
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Cutter, 1, 2, rotation: 1);
        var blueprint = Compile(layout, "split-to-saw-or-export");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.Buyer, 1, 2).PurchaseRecipe = RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId));
        var box = Place(world, BuildingKind.BoxLv1, 2, 2);
        world.AssignBoxBlueprint(box, blueprint);
        var saw = box.Box!.Devices["1,2"];
        var sorter = box.Box.Devices["1,1"];
        world.Advance(1.56);
        var shipment = world.Serialize().InFlightDeliveries.Single(d => d.SenderDevice == "1,1");
        Require(shipment.SenderPort == 1 && shipment.ReceiverDevice == "1,2" &&
            saw.GetInputSlot(0).Reserved == 1 && saw.InputCount == 0, "Preferred branch did not reserve the saw without delivering early");

        world.Advance(25);
        Require(!world.HasMovingItems && saw.InputCount == 10 && saw.OutputCount == 1 && sorter.OutputCount == 1,
            "Fully blocked branches did not retain their cargo and propagate backpressure");
        int cursor = sorter.NextSplitterOutputPort;
        int balance = world.Money;
        world.Advance(2);
        Require(sorter.NextSplitterOutputPort == cursor && world.Money == balance, "A blocked splitter consumed its turn or pulled more supply");

        Place(world, BuildingKind.Market, 3, 2);
        world.Advance(5);
        Require(world.Earned > 0 && saw.InputCount == 10, "Blocked priority did not fall back to external wood sales");
        Place(world, BuildingKind.Market, 2, 3, rotation: 1);
        bool routedToSaw = false;
        bool exportedPlanks = false;
        for (int i = 0; i < 160 && !(routedToSaw && exportedPlanks); i++)
        {
            world.Advance(0.05);
            routedToSaw |= world.TryGetDelivery(sorter, 1, out var wood, out _) && wood.Id == ItemManager.WoodId;
            exportedPlanks |= world.TryGetDelivery(box, 3, out var plank, out _) && plank.Id == ItemManager.PlankId;
        }
        Require(routedToSaw && exportedPlanks, "Preferred processing branch did not resume when its outlet reopened");
    }

    private static void CrossingAndEmptyLoop()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Crossing, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Belt, 1, 0, rotation: 3);
        Place(layout, BuildingKind.Belt, 1, 2, rotation: 3);
        var blueprint = Compile(layout, "crossing");
        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.Source, 1, 2);
        var box = Place(world, BuildingKind.BoxLv1, 2, 2);
        world.AssignBoxBlueprint(box, blueprint);
        Require(!new GameSettingsData().ShowsProductionLight(box), "A box containing only logistics must not show a production light");
        Place(world, BuildingKind.Market, 2, 1, rotation: 3);
        world.Advance(12);
        Require(world.Earned == 0 && !world.HasMovingItems, "Wood escaped through the crossing's unrelated output");
        Place(world, BuildingKind.Market, 3, 2);
        world.Advance(20);
        Require(world.Earned == 10, "Reopening the correct crossing lane lost or duplicated wood");

        var withLoop = new FactoryWorld(5, 5, freeBuild: true);
        for (int x = 0; x < 5; x++) Place(withLoop, BuildingKind.Belt, x, 3);
        Place(withLoop, BuildingKind.Belt, 1, 0);
        Place(withLoop, BuildingKind.Belt, 2, 0, rotation: 1);
        Place(withLoop, BuildingKind.Belt, 2, 1, rotation: 2);
        Place(withLoop, BuildingKind.Belt, 1, 1, rotation: 3);
        var tunnel = Compile(withLoop, "empty-loop", level: 2);
        var withCargo = new FactoryWorld(5, 5, freeBuild: true);
        Place(withCargo, BuildingKind.Source, 0, 2);
        withCargo.AssignBoxBlueprint(Place(withCargo, BuildingKind.BoxLv2, 1, 1), tunnel);
        Place(withCargo, BuildingKind.Market, 3, 2);
        withCargo.Advance(40);
        Require(withCargo.Earned == 10 && !withCargo.HasMovingItems, "An empty logistics loop created or obstructed tunnel cargo");
    }

    private static void NestedRoundTrip()
    {
        ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.AutoPurchase });
        var childLayout = new FactoryWorld(3, 3, freeBuild: true);
        var splitter = Place(childLayout, BuildingKind.Splitter, 1, 1);
        Place(childLayout, BuildingKind.Belt, 0, 1);
        Place(childLayout, BuildingKind.Cutter, 2, 1);
        Place(childLayout, BuildingKind.Market, 1, 2, rotation: 1);
        Place(childLayout, BuildingKind.Market, 1, 0, rotation: 3);
        var child = Compile(childLayout, "nested-child");

        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Buyer, 0, 1).PurchaseRecipe = RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId));
        layout.AssignBoxBlueprint(Place(layout, BuildingKind.BoxLv1, 1, 1), child);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Belt, 3, 1);
        Place(layout, BuildingKind.Belt, 4, 1);
        var parent = Compile(layout, "nested-parent", level: 2);
        Require(parent.Compiled.Cores.Single().StageIds.Single() == "1,1/2,1", "Nested stage did not retain its instance path");
        var exit = parent.Compiled.ExitRoutes.Single();
        Require(exit.StageId == "1,1/2,1" && exit.PortIndex == 4 && exit.TransportUnits == 3 &&
            exit.Edges.Select(edge => edge.From.DeviceId).SequenceEqual(new[] { "1,1/2,1", "2,1", "3,1" }),
            "Exit route did not follow the nested stage through the parent in shipping order");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        var box = Place(world, BuildingKind.BoxLv2, 1, 1, rotation: 2, mirrored: true);
        world.AssignBoxBlueprint(box, parent);
        var port = box.OutputPorts[parent.Compiled.ActiveOutputPorts.Single()];
        Require(world.TryPlace(BuildingKind.Market, port.Cell + port.Facing, 0), "Could not place rotated box's receiver");
        var stage = box.Box!.Devices["1,1/2,1"];
        var junction = box.Box.Devices[$"1,1/{splitter.Cell.X},{splitter.Cell.Y}"];
        for (int i = 0; i < 200 && !(stage.IsProducing && junction.NextSplitterOutputPort != 0 && world.HasMovingItems); i++)
            world.Advance(0.05);
        Require(stage.IsProducing && junction.NextSplitterOutputPort != 0 && world.HasMovingItems,
            "The save point did not exercise an active job, a reservation and a noninitial cursor");
        var saved = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(world.Serialize()))!;
        var resumed = FactoryWorld.Deserialize(saved, blueprintResolver: id => id == parent.Id ? parent : null);
        Require(resumed.LoadWarnings.Count == 0, string.Join("; ", resumed.LoadWarnings));
        var resumedBox = resumed.At(box.Cell)!.Box!;
        var resumedStage = resumedBox.Devices["1,1/2,1"];
        var resumedJunction = resumedBox.Devices["1,1/1,1"];
        for (int i = 0; i < 600; i++)
        {
            world.Advance(0.05);
            resumed.Advance(0.05);
            Require(world.Money == resumed.Money && world.Earned == resumed.Earned &&
                stage.GetInputSlot(0) == resumedStage.GetInputSlot(0) && stage.GetOutputSlot(0) == resumedStage.GetOutputSlot(0) &&
                Math.Abs(stage.ProcessingElapsedSeconds - resumedStage.ProcessingElapsedSeconds) < 1e-7 &&
                junction.NextSplitterOutputPort == resumedJunction.NextSplitterOutputPort, $"Resumed nested line diverged at step {i}");
            var expected = world.Serialize().InFlightDeliveries;
            var actual = resumed.Serialize().InFlightDeliveries;
            Require(expected.Count == actual.Count, $"Resumed line changed shipment count at step {i}");
            for (int j = 0; j < expected.Count; j++)
                Require(expected[j].SenderDevice == actual[j].SenderDevice && expected[j].SenderPort == actual[j].SenderPort &&
                    expected[j].ReceiverDevice == actual[j].ReceiverDevice && expected[j].ReceiverInputPort == actual[j].ReceiverInputPort &&
                    expected[j].Item.Id == actual[j].Item.Id &&
                    Math.Abs(expected[j].RemainingArrivalSeconds - actual[j].RemainingArrivalSeconds) < 1e-7,
                    $"Restoring the nested line changed shipment order, routing or timing at step {i}");
        }
        Require(resumed.Earned > 15, "Restored nested line did not continue trading");
    }

    private static void RevisionRebind()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Cutter, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var original = Compile(layout, "rebinding");
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var source = Place(world, BuildingKind.Source, 0, 1);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Place(world, BuildingKind.Market, 2, 1);
        world.AssignBoxBlueprint(box, original);
        world.Advance(0.8);
        Require(world.HasMovingItems && box.Box!.Devices["0,1"].GetInputSlot(0).Reserved == 1,
            "The save point did not reserve an input from outside the box");
        var saved = world.Serialize();

        original.Name = "Renamed";
        world.AssignBoxBlueprint(box, original);
        Require(world.HasMovingItems && box.Box!.Devices["0,1"].GetInputSlot(0).Reserved == 1,
            "Renaming the blueprint cancelled a delivery");

        var replacement = new FactoryWorld(3, 3, freeBuild: true);
        for (int x = 0; x < 3; x++) Place(replacement, BuildingKind.Belt, x, 1);
        var updated = Compile(replacement, original.Id);
        world.AssignBoxBlueprint(box, updated);
        var loaded = FactoryWorld.Deserialize(saved, blueprintResolver: _ => updated);
        Require(!world.HasMovingItems && !loaded.HasMovingItems && loaded.LoadWarnings.Count == 1 &&
            source.RemainingStock == 10 && loaded.At(source.Cell)!.RemainingStock == 10,
            "Rebinding or loading a changed graph did not cancel the old reservation and retain supplier stock");
        world.Advance(20);
        loaded.Advance(20);
        Require(world.Earned == 10 && loaded.Earned == 10, "The replacement graph lost or duplicated cancelled cargo");
    }

    private static void InventorySettlement()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Source, 2, 1);
        var original = Compile(layout, "wood");
        var copy = Compile(layout, "wood-copy");
        var world = new FactoryWorld();
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        var market = Place(world, BuildingKind.Market, 2, 1);
        int proceeds = 0;
        world.FundsGained += (owner, value) =>
        {
            if (owner == box) proceeds += value;
            else Require(owner == market && value == 8, "Receipts appeared over the wrong building or with the wrong amount");
        };
        Require(world.AssignBoxBlueprint(box, original) && world.Money == 15, "Initial blueprint stock was not charged");
        world.Advance(0.8);
        Require(world.HasMovingItems && world.RemovalRefund(box) == 40 && world.RemovalRefund(market) == 7,
            "In-flight wood must count exactly once, at its sender");
        var runtime = box.Box;
        world.AssignBoxBlueprint(box, original);
        Require(world.HasMovingItems && box.Box == runtime && proceeds == 0, "Re-selecting the current blueprint sold its stock");
        Place(layout, BuildingKind.Source, 0, 0);
        Place(layout, BuildingKind.Source, 1, 0);
        var larger = Compile(layout, "three-crates");
        Require(!world.AssignBoxBlueprint(box, larger) && world.HasMovingItems && box.Box == runtime &&
            proceeds == 0 && world.Money == 15, "An unaffordable switch altered the current shipment or balance");
        Require(world.AssignBoxBlueprint(box, copy) && box.Box != runtime && !world.HasMovingItems &&
            proceeds == 10 && world.Money == 15, "Switching between identical layouts lost or duplicated cargo");
        world.Advance(1.01);
        Require(world.RemovalRefund(box) == 39 && world.RemovalRefund(market) == 8, "Arrival did not transfer cargo ownership");
        Require(world.AssignBoxBlueprint(box, null) && proceeds == 19 && world.Money == 24,
            "Clearing a blueprint did not immediately sell remaining contents");
        Require(world.TryRemove(box.Cell) && world.Money == 54, "Empty box refund differs from the preview");
        Require(world.TryRemove(market.Cell) && world.Money == 62, "Market input cargo was not paid on demolition");
    }

    private static void InstallationPricing()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Cutter, 0, 0);
        Place(layout, BuildingKind.Source, 2, 0);
        var child = Compile(layout, "priced-child");
        int childCost = 3 * BuildingCatalog.Get(BuildingKind.Belt).PlacementPrice +
            BuildingCatalog.Get(BuildingKind.Cutter).PlacementPrice + BuildingCatalog.Get(BuildingKind.Source).PlacementPrice;
        Require(child.Compiled.ConnectedBuildingCount < child.Compiled.TotalBuildingCount && child.Compiled.InstallationCost == childCost,
            "The scanner omitted disconnected buildings or charged source stock twice");

        var parentLayout = new FactoryWorld(5, 5, freeBuild: true);
        var nested = Place(parentLayout, BuildingKind.BoxLv1, 0, 1);
        Require(parentLayout.AssignBoxBlueprint(nested, child), "Could not bind the nested pricing blueprint");
        for (int x = 1; x < 5; x++) Place(parentLayout, BuildingKind.Belt, x, 1);
        var parent = Compile(parentLayout, "priced-parent", level: 2);
        int parentCost = childCost + BuildingCatalog.Get(BuildingKind.BoxLv1).PlacementPrice +
            4 * BuildingCatalog.Get(BuildingKind.Belt).PlacementPrice;
        Require(parent.Compiled.InstallationCost == parentCost, "Nested installation omitted its shell or child buildings");

        int shellCost = BuildingCatalog.Get(BuildingKind.BoxLv2).PlacementPrice;
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = shellCost + parentCost - 1 });
        var box = Place(world, BuildingKind.BoxLv2, 1, 1);
        Require(!world.AssignBoxBlueprint(box, parent) && box.Blueprint == null && box.Box == null && world.Money == parentCost - 1,
            "An unaffordable installation changed the empty box or its balance");
        world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = shellCost + parentCost });
        box = Place(world, BuildingKind.BoxLv2, 1, 1);
        Require(world.AssignBoxBlueprint(box, parent) && box.Box != null && world.Money == 0,
            "Exact-balance installation did not charge the scanned price");
        var runtime = box.Box;
        Require(world.AssignBoxBlueprint(box, parent) && box.Box == runtime && world.Money == 0,
            "Re-selecting an installed blueprint charged it again");
        var loaded = FactoryWorld.Deserialize(world.Serialize(), blueprintResolver: _ => parent);
        Require(loaded.Money == 0 && loaded.At(box.Cell)!.Box != null, "Loading an installed blueprint charged its price again");
        Require(world.AssignBoxBlueprint(box, null) && world.Money == 10 && world.Earned == 10,
            "Clearing an unused blueprint did not settle its source contents");
    }

    private static void LegacyBoxMigration()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Cutter, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var blueprint = Compile(layout, "legacy-saw");
        var save = new FactoryWorldSaveData
        {
            Money = 70, Earned = 8,
            Buildings =
            [
                new() { Kind = BuildingKind.Source, CellX = 0, CellY = 1, RemainingStock = 7,
                    OutputBuffer = [new() { Id = ItemManager.WoodId }] },
                new() { Kind = BuildingKind.BoxLv1, CellX = 1, CellY = 1, BlueprintId = blueprint.Id,
                    InputBuffer = [new() { Id = ItemManager.WoodId }] },
                new() { Kind = BuildingKind.Market, CellX = 2, CellY = 1 }
            ],
            InFlightDeliveries =
            [
                new() { SenderX = 0, SenderY = 1, ReceiverX = 1, ReceiverY = 1,
                    RemainingArrivalSeconds = 0.25, Item = new() { Id = ItemManager.WoodId } }
            ]
        };
        var migrated = FactoryWorld.Deserialize(save, blueprintResolver: _ => blueprint);
        var boxCell = new Vector2I(1, 1);
        Require(migrated.LoadWarnings.Count == 1 && !migrated.HasMovingItems &&
            migrated.At(boxCell)!.Box!.Devices["0,1"].InputCount == 0 &&
            migrated.At(new Vector2I(0, 1))!.RemainingStock == 7 && migrated.Money == 70 && migrated.Earned == 8,
            "Unattributable shared stock did not reset only the affected box and cancel its delivery");
        migrated.Advance(40);
        Require(migrated.Earned == 22, "Reset did not retain the cancelled source shipment exactly once");

        save.Buildings[1].InputBuffer.Clear();
        save.Buildings[1].Machine = new MachineState
        {
            Inputs = new() { [ItemManager.WoodId] = 1 },
            Jobs = [new() { RecipeId = RecipeManager.SawingId, ElapsedSeconds = 1.5 }]
        };
        var recovered = FactoryWorld.Deserialize(save, blueprintResolver: _ => blueprint);
        var saw = recovered.At(boxCell)!.Box!.Devices["0,1"];
        Require(recovered.LoadWarnings.Count == 0 && recovered.HasMovingItems && saw.InputCount == 2 && saw.IsProducing,
            "Uniquely owned pooled inputs and the in-flight delivery were not recovered");
        recovered.Advance(0.49);
        Require(saw.OutputCount == 0, "The recovered job finished ahead of its saved deadline");
        recovered.Advance(0.02);
        Require(saw.InputCount == 2 && recovered.Serialize().InFlightDeliveries.Any(delivery =>
            delivery.SenderDevice == "0,1" && delivery.Item.Id == ItemManager.PlankId),
            "The recovered job did not finish once at its saved deadline");
        recovered.Advance(40);
        Require(recovered.Earned == 26, "Pooled stock, the active job, or the original source shipment was lost or duplicated");
    }

    private static void TradesAndRoundTrip()
    {
        ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.AutoPurchase });
        var isolated = new FactoryWorld(3, 3, freeBuild: true);
        Place(isolated, BuildingKind.Market, 1, 1);
        Require(!BlueprintCompiler.Compile(isolated, 1, _ => null).Ok, "An enclosed machine was accepted without any boundary port");

        var purchaseLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(purchaseLayout, BuildingKind.Buyer, 2, 1).PurchaseRecipe = RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId));
        var saleLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(saleLayout, BuildingKind.Market, 0, 1);
        var buyer = Compile(purchaseLayout, "buyer");
        var seller = Compile(saleLayout, "seller");
        Require(buyer.Compiled.ActiveInputPorts.Count == 0 && buyer.Compiled.ActiveOutputPorts.SequenceEqual(new[] { 2 }),
            "An output-only buyer had incorrect ports");
        Require(seller.Compiled.ActiveOutputPorts.Count == 0 && seller.Compiled.ActiveInputPorts.SequenceEqual(new[] { 0 }),
            "An input-only seller had incorrect ports");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 1, 2), buyer);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 2, 2), seller);
        world.Advance(0.8);
        var saved = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(world.Serialize()))!;
        var restored = FactoryWorld.Deserialize(saved, blueprintResolver: id => id == buyer.Id ? buyer : seller);
        Require(restored.Money == 99 && restored.Earned == 0, "Purchase did not debit its recipe before completion, or double-charged at load");
        int receipt = 0;
        restored.FundsGained += (owner, value) =>
        {
            Require(owner == restored.At(new Vector2I(2, 2)), "Internal sale receipt was not attributed to its factory box");
            receipt += value;
        };
        restored.Advance(0.6);
        Require(restored.Earned == 1 && receipt == 1, "Restored buyer did not produce exactly one settled sale");
        var inFlight = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(restored.Serialize()))!;
        var resumed = FactoryWorld.Deserialize(inFlight, blueprintResolver: id => id == buyer.Id ? buyer : seller);
        restored.Advance(5);
        resumed.Advance(5);
        Require(resumed.Earned == restored.Earned && resumed.Money == restored.Money, "Save and load changed subsequent trade results");
    }

    private static void SerialProduction()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Source, 0, 1);
        Place(layout, BuildingKind.Cutter, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.CopperSource, 1, 0);
        var blueprint = Compile(layout, "source-saw");
        Require(blueprint.Compiled.ActiveInputPorts.Count == 0 && blueprint.Compiled.ActiveOutputPorts.SequenceEqual(new[] { 2 }),
            "Source and saw did not form an output-only production line");
        Require(blueprint.Compiled.Cores.Count == 1 &&
            blueprint.Compiled.Outputs.Single().ResourceIds.SequenceEqual(new[] { ItemManager.PlankId }),
            "Serial machines were scheduled independently or exposed a disconnected product");
        var world = new FactoryWorld(5, 5, freeBuild: true);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 1, 2), blueprint);
        Place(world, BuildingKind.Market, 2, 2);
        world.Advance(80);
        Require(world.Earned == 20, "A compiled finite source produced the wrong total of planks");
    }

    private static void IncompatibleStagesDoNotShareCore()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Cutter, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Furnace, 2, 1);
        for (int x = 0; x < 5; x++) Place(layout, BuildingKind.Belt, x, 3);
        var blueprint = Compile(layout, "incompatible-stages", level: 2);
        Require(!blueprint.Compiled.Cores.Any(core => core.StageIds.Contains("0,1") && core.StageIds.Contains("2,1")),
            "A saw and a furnace with no admissible intermediate product shared a serial core");
    }

    private static void SharedFurnace(BuildingKind kind)
    {
        ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.Smelting, ResearchManager.AdvancedSmelting });
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, kind, 2, 1);
        var blueprint = Compile(layout, $"shared-{kind}");
        var entries = blueprint.Compiled.EntryRoutes;
        var exits = blueprint.Compiled.ExitRoutes;
        Require(entries.Count == 2 && entries.All(r => r.StageId == "2,1" && r.SlotIndex == 0 && r.PortIndex == 0) &&
            entries.Select(r => r.ResourceId).ToHashSet().SetEquals([ItemManager.CopperOreId, ItemManager.IronOreId]),
            $"Boxed {kind} did not route both ores to the same physical input");
        Require(exits.Count == 2 && exits.All(r => r.StageId == "2,1" && r.SlotIndex == 0 && r.PortIndex == 2) &&
            exits.Select(r => r.ResourceId).ToHashSet().SetEquals([ItemManager.CopperIngotId, ItemManager.IronIngotId]),
            $"Boxed {kind} did not route both ingots through the same physical output");

        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = BuildingCatalog.Get(BuildingKind.BoxLv1).PlacementPrice + blueprint.Compiled.InstallationCost +
                BuildingCatalog.Get(BuildingKind.Belt).PlacementPrice,
            Buildings = [new() { Kind = BuildingKind.Warehouse, CellX = 0, CellY = 1,
                Inventory = { [ItemManager.CopperOreId] = 1, [ItemManager.IronOreId] = 1 } }],
        });
        var warehouse = world.At(new(0, 1))!;
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        world.AssignBoxBlueprint(box, blueprint);
        var furnace = box.Box!.Devices["2,1"];
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.Advance(2.1);
        Require(furnace.IsProducing && furnace.DisplayInput()?.Id == ItemManager.CopperOreId &&
            furnace.InputSlotCount == 1 && furnace.OutputSlotCount == 1 && furnace.InputCapacity == 10 && furnace.OutputCapacity == 1,
            $"Boxed {kind} did not start copper in its shared slot");

        // A pre-merge box with this exact layout addressed iron at slot 1 in its revision hash.
        var data = blueprint.Compiled;
        var oldEntries = entries.Select(r => r.ResourceId == ItemManager.IronOreId ? r with { SlotIndex = 1 } : r).ToArray();
        var saved = world.Serialize();
        saved.Buildings.Single(b => b.Kind == BuildingKind.BoxLv1).Box!.Revision = Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { data.Version, data.Devices, data.Edges, data.Inputs, data.Outputs, data.Cores, EntryRoutes = oldEntries })));
        double elapsed = furnace.ProcessingElapsedSeconds;
        world = FactoryWorld.Deserialize(saved, blueprintResolver: id => id == blueprint.Id ? blueprint : null);
        warehouse = world.At(warehouse.Cell)!;
        furnace = world.At(box.Cell)!.Box!.Devices["2,1"];
        Require(world.LoadWarnings.Count == 0 && furnace.IsProducing && furnace.DisplayInput()?.Id == ItemManager.CopperOreId &&
            furnace.ProcessingElapsedSeconds == elapsed, $"Legacy box revision reset active {kind} production");

        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        world.Advance(12);
        Require(!furnace.IsProducing && furnace.GetInputSlot(0).Item?.Id == ItemManager.IronOreId && furnace.InputCount == 1 &&
            furnace.DisplayOutput()?.Id == ItemManager.CopperIngotId, $"Boxed {kind} bypassed output backpressure");
        var belt = Place(world, BuildingKind.Belt, 2, 1);
        world.Advance(8);
        Require(belt.DisplayOutput()?.Id == ItemManager.CopperIngotId && furnace.InputCount == 0 &&
            furnace.DisplayOutput()?.Id == ItemManager.IronIngotId, $"Boxed {kind} did not resume the iron recipe");
    }

    private static void BoxedResearch()
    {
        var research = ResearchManager.Instance;
        research.Reset();
        research.SetResearchValue(ItemManager.WoodId, 100);
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.ResearchLab, 0, 1);
        var blueprint = Compile(layout, "boxed-lab");
        Require(blueprint.Compiled.EntryRoutes.Any(r => r.PortIndex == 0 && r.ResourceId == ItemManager.WoodId) &&
            blueprint.Compiled.ActiveOutputPorts.Count == 0 && blueprint.Compiled.ExitRoutes.Count == 0,
            "Compiled study must expose its item inlet but no data outlet");
        var world = new FactoryWorld(3, 3, freeBuild: true);
        Place(world, BuildingKind.Source, 0, 1);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        world.AssignBoxBlueprint(box, blueprint);
        var lab = box.Box!.Devices["0,1"];
        world.Advance(3);
        Require(!lab.IsProducing && lab.InputCount == 1 && research.GetResearchValue(ItemManager.WoodId) == 100,
            "Boxed study did not respect an empty global queue");
        Require(research.TryEnqueue(ResearchManager.Smelting), "Could not queue boxed research");
        for (int i = 0; i < 100 && !lab.IsProducing; i++) world.Advance(0.01);
        Require(lab.IsProducing && Math.Abs(lab.ProcessingDurationSeconds - 1) < 1e-6, "Boxed lab failed to start buffered study");
        world.Advance(0.25);
        double elapsed = lab.ProcessingElapsedSeconds;
        research.SetResearchValue(ItemManager.WoodId, 36);
        world = FactoryWorld.Deserialize(world.Serialize(), blueprintResolver: id => id == blueprint.Id ? blueprint : null);
        lab = world.At(box.Cell)!.Box!.Devices["0,1"];
        Require(world.LoadWarnings.Count == 0 && lab.IsProducing && Math.Abs(lab.ProcessingDurationSeconds - 1) < 1e-6 &&
            Math.Abs(lab.ProcessingElapsedSeconds - elapsed) < 1e-6, "Boxed study was reset or retimed on reload");
        world.Advance(1 - elapsed + 0.001);
        Require(research.CurrentData == 36 && research.GetResearchValue(ItemManager.WoodId) == 35 && lab.OutputCount == 0,
            "Boxed study did not settle globally with the completion-time value");
    }

    private static void ParallelProduction()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Cutter, 3, 1);
        Place(layout, BuildingKind.Belt, 4, 1);
        Place(layout, BuildingKind.Belt, 0, 3);
        Place(layout, BuildingKind.Belt, 1, 3);
        Place(layout, BuildingKind.Belt, 2, 3);
        Place(layout, BuildingKind.Cutter, 3, 3);
        Place(layout, BuildingKind.Belt, 4, 3);

        var blueprint = Compile(layout, "parallel", level: 2);
        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.Buyer, 0, 2).PurchaseRecipe = RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId));
        var packed = Place(world, BuildingKind.BoxLv2, 1, 1);
        world.AssignBoxBlueprint(packed, blueprint);
        Place(world, BuildingKind.Market, 3, 1);
        Require(blueprint.Compiled.Cores.Count == 2, "Parallel saws were merged into one core");
        var first = packed.Box!.Devices["3,1"];
        var second = packed.Box.Devices["3,3"];
        Require(new GameSettingsData().ShowsProductionLight(packed) && !packed.IsProducing, "An idle multicore box should show an idle production light");
        double elapsed = 0;
        while (!second.IsProducing && elapsed < 10) { world.Advance(0.05); elapsed += 0.05; }
        Require(!first.IsProducing && second.IsProducing && packed.IsProducing, "The box must signal production even when only its second core runs");
        world.Advance(25 - elapsed);
        Require(second.GetInputSlot(0).Count == PlacedBuilding.MachineInputCapacity && !world.HasMovingItems &&
            first.InputCount == 0 && first.OutputCount == 0 && world.Earned == 0,
            "A full wood slot consumed capacity or leaked cargo into the disconnected sibling slot");

        Place(world, BuildingKind.Source, 0, 1);
        Place(world, BuildingKind.Market, 3, 2);
        for (int i = 0; i < 120 && !(first.IsProducing && second.IsProducing); i++) world.Advance(0.05);
        Require(first.IsProducing && second.IsProducing, "Independent cores could not run the same recipe concurrently");
        world.Advance(40);
        Require(world.Earned > 40, "The two branches did not recover sustained sales");
    }

    private static BoxBlueprint Compile(FactoryWorld layout, string id, int level = 1)
    {
        var result = BlueprintCompiler.Compile(layout, level, _ => null);
        Require(result.Ok, result.Message);
        var blueprint = new BoxBlueprint { Id = id, Level = level, Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = result.Compiled };
        return JsonSerializer.Deserialize<BoxBlueprint>(JsonSerializer.Serialize(blueprint))!;
    }

    private static PlacedBuilding Place(FactoryWorld world, BuildingKind kind, int x, int y, int rotation = 0, bool mirrored = false)
    {
        var cell = new Vector2I(x, y);
        Require(world.TryPlace(kind, cell, rotation, mirrored: mirrored), $"Could not place {kind} at {cell}");
        return world.At(cell)!;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
