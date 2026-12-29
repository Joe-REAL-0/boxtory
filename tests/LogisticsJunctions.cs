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
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        try
        {
            ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
            foreach (var kind in new[] { BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter })
                for (int variant = 1; variant < MachineManager.Instance.VariantCount(kind); variant++)
                    MachineManager.Instance.SetUnlocked(kind, variant, true);
            BeltInputsOpenOnDeparture();
            PowerHoldsCargoAndJobs();
            BeltMotionAndThroughput();
            BeltDispatchWithoutCooldown();
            BeltMixedTiersAndInlets();
            TransportRates();
            MixedJunctionHandoffs();
            CancelledJunctionOutput();
            DirectOutputRate();
            BoxDeliveryPositions();
            MachineBeltIntakeVisuals();
            ProcessorOutputMotion();
            BlockedMachineBeltMotion();
            DockRequiresLocalStock();
            for (int variant = 0; variant < 9; variant++)
                for (int rotation = 0; rotation < 4; rotation++) Crossing(variant, rotation);
            CycleLoadedCrossing();
            CycleBlueprintCrossing();
            ReverseChain();
            BlockedCrossing();
            RoundRobin();
            BeltMerge();
            SplitterPriority();
            OutputQueueCapacity();
            InFlightQueuePersistenceAndValue();
            BeltInputRoundRobin();
            SaturatedPriority();
            ReopenedSplitters();
            SplitterControls();
            SplitterPortStaging();
            LogisticsOnlyBelt();
            LogisticsOnlyBoxBoundary();
            ReplaceActiveBelt(BuildingKind.Crossing);
            ReplaceActiveBelt(BuildingKind.Splitter);
            ReplaceOnBudget();
            BlueprintPreviewFlow();
            BlueprintPreviewEconomy();
            GD.Print("Logistics: three transport tiers, 20 items/second direct warehouse transfer, transformed box ports, crossing isolation, merge, splitter controls and backpressure passed.");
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

    private static PlacedBuilding Place(FactoryWorld world, BuildingKind kind, Vector2I cell, int rotation, int variant = 0, string recipe = RecipeManager.CopperSmeltingId)
    {
        Require(world.TryPlace(kind, cell, rotation, variant), $"Cannot place {kind} at {cell}");
        var building = world.At(cell)!;
        if (kind == BuildingKind.Furnace) Require(building.TrySelectRecipe(recipe), "Cannot configure processor");
        return building;
    }

    private static void PowerHoldsCargoAndJobs()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
        var belt = Place(world, BuildingKind.Belt, Vector2I.Zero, 0);
        var furnace = Place(world, BuildingKind.Furnace, Vector2I.Right, 0);
        var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
        Require(world.FeedMachine(belt, ore, 1) == 1, "Could not prime the belt");
        world.AdvanceTicks(3);
        float offset = world.BeltAVisualOffset(belt, 0);
        world.SetBuildingPower(belt, false);
        world.AdvanceTicks(100);
        Require(offset > 0 && world.BeltAVisualOffset(belt, 0.9) == offset && !world.HasMovingItems,
            "A stopped belt finished its internal handoff");
        world.SetBuildingPower(belt, true);
        world.AdvanceTicks(belt.Definition.HalfTransferTicks);
        int left = world.Serialize().InFlightDeliveries.Single().RemainingArrivalTicks!.Value;
        world.SetBuildingPower(furnace, false);
        world.SetBuildingPower(belt, false);
        world.AdvanceTicks(100);
        world = FactoryWorld.Deserialize(world.Serialize());
        belt = world.At(Vector2I.Zero)!;
        furnace = world.At(Vector2I.Right)!;
        world.SetBuildingPower(belt, true);
        world.AdvanceTicks(100);
        var input = new StockLocation(furnace, furnace, StockArea.Input, 0);
        Require(furnace.InputCount == 0 && furnace.GetInputSlot(0).Reserved == 1 && world.FeedMachine(furnace, ore, 1) == 0 &&
            world.PutStock(input, ore, 1) == 0 && world.Serialize().InFlightDeliveries.Single().RemainingArrivalTicks == left,
            "An off destination accepted stock, or its shipment resumed before both ends were on");
        world.SetBuildingPower(furnace, true);
        world.AdvanceTicks(left - 1);
        Require(furnace.InputCount == 0, "Resuming skipped the remaining travel time");
        world.AdvanceTicks(4);
        int elapsed = furnace.ProcessingElapsedTicks;
        int remaining = furnace.ProcessingDurationTicks - elapsed;
        Require(elapsed == 3 && world.FeedMachine(furnace, ore, 1) == 1, "Resumed cargo did not start the expected batch");
        world.SetBuildingPower(furnace, false);
        world.AdvanceTicks(remaining + 1);
        world = FactoryWorld.Deserialize(world.Serialize());
        furnace = world.At(Vector2I.Right)!;
        Require(!furnace.PoweredOn && !furnace.IsProducing && furnace.ProcessingElapsedTicks == elapsed && furnace.OutputCount == 0 &&
            world.TryTakeStock(new(furnace, furnace, StockArea.Input, 0), ore.Id, 0).Count == 0, "Stopped job or stock changed on reload");
        world.SetBuildingPower(furnace, true);
        world.AdvanceTicks(remaining);
        Require(furnace.OutputCount == 1 && furnace.InputCount == 1, "Resuming duplicated or restarted the paused batch");
    }

    private static void MachineBeltIntakeVisuals()
    {
        for (int tier = 0; tier < 3; tier++)
        {
            int duration = new[] { 20, 10, 4 }[tier];
            var world = StockedWarehouse();
            var sender = world.At(new(1, 2))!;
            var belt = Place(world, BuildingKind.Belt, new(2, 2), 0, tier);
            world.AdvanceTicks(1);
            Require(world.MachineOutputMotion(sender, 1, 0, out _) == null &&
                world.TryGetDelivery(sender, 1, out var incoming, out var start) && incoming.Id == ItemManager.CopperOreId &&
                start.IsEqualApprox(Vector2.Right * 0.5f), "Machine shipment did not start at the shared edge");
            string saved = System.Text.Json.JsonSerializer.Serialize(world.Serialize());
            for (int elapsed = 0; elapsed < duration / 2; elapsed++)
            {
                Require(world.TryGetDelivery(sender, 1, out _, out var position, 0.5) &&
                    position.IsEqualApprox(Vector2.Right * (0.5f + (elapsed + 0.5f) / duration)),
                    $"Tier {tier}: intake diverged from belt speed at tick {elapsed} + 0.5");
                if (elapsed == 0) Require(saved == System.Text.Json.JsonSerializer.Serialize(world.Serialize()), "Drawing changed the simulation");
                if (elapsed + 1 < duration / 2) world.AdvanceTicks(1);
            }
            Require(belt.OutputCount == 0, "Machine shipment reached A early");
            const float timeToArrival = 0.001f;
            world.TryGetDelivery(sender, 1, out _, out var almostThere, 1 - timeToArrival);
            Require(Math.Abs((1 - almostThere.X) / timeToArrival - 1f / duration) < 0.001f,
                "Machine shipment did not match the receiving belt speed at handoff");
            world.AdvanceTicks(1);
            Require(belt.BeltMovingItem?.Id == ItemManager.CopperOreId && world.BeltAVisualOffset(belt, 0) == 0,
                "Arrival did not start A movement from the directional intake");
            world.AdvanceTicks(duration / 2 - 1);
            Require(belt.InputCount == 0 && belt.OutputCount == 0 && belt.BeltMovingItem?.Id == ItemManager.CopperOreId,
                "Moving A occupied a waiting slot or settled before T/2");
            world.AdvanceTicks(1);
            Require(belt.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId && belt.GetOutputSlot(0).Item?.Id == ItemManager.CopperOreId && belt.BeltMovingItem == null &&
                !world.HasMovingItems && world.MachineOutputMotion(sender, 1, 0, out _)?.Id == ItemManager.CopperOreId,
                "With B blocked, the second item must wait at A and the third at the warehouse dock");
        }
        for (int port = 0; port < 3; port++)
        {
            var inputs = new ItemSaveData?[3];
            inputs[port] = new() { Id = ItemManager.CopperOreId };
            var belt = PlacedBuilding.Deserialize(new BuildingSaveData
            {
                Kind = BuildingKind.Belt, BeltInputs = inputs, BeltOutputs = new ItemSaveData?[1],
                BeltInputReadyTicks = [10, 10, 10], BeltMotionVersion = 3, Rotation = 1, Mirrored = true,
            });
            Require(belt.GetInputSlot(port).Item?.Id == ItemManager.CopperOreId &&
                belt.BeltMovingInput == -1, "Legacy directional inputs or idle motion did not survive restore");
        }
    }

    private static void ProcessorOutputMotion()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
        var processor = Place(world, BuildingKind.Processor, Center, 1);
        int half = Place(world, BuildingKind.Belt, Center + Vector2I.Down, 1, 2).Definition.HalfTransferTicks;
        Require(processor.TrySelectRecipe("copper_wire") &&
            world.FeedMachine(processor, ItemManager.Instance.Create(ItemManager.CopperIngotId), 1) == 1,
            "Could not start a two-wire batch");
        world.AdvanceTicks(1);
        int cooldown = ProcessingStage.LogisticsIntervalTicks;
        world.AdvanceTicks(processor.ProcessingDurationTicks - 1);
        Require(world.MachineOutputMotion(processor, 0, 0.99, out _) == null && processor.OutputCount == 0,
            "A claimed wire appeared at the outlet before production finished");
        world.AdvanceTicks(1);
        CheckDispatch();
        Require(world.MachineOutputMotion(processor, 0, 0, out float start)?.Id == "copper_wire" && start == 0,
            "The second wire did not start at the center when the first left");
        for (int elapsed = 0; elapsed < cooldown; elapsed++)
        {
            if (elapsed == cooldown / 2)
            {
                world.SetBuildingPower(processor, false);
                world.AdvanceTicks(cooldown);
                world = FactoryWorld.Deserialize(world.Serialize());
                processor = world.At(Center)!;
                Require(world.MachineOutputMotion(processor, 0, 0.75, out float held)?.Id == "copper_wire" && held == 0.5f,
                    "Stopped output advanced through its cooldown or lost its position on reload");
                world.SetBuildingPower(processor, true);
                var slot = new StockLocation(processor, processor, StockArea.Output, 0);
                Require(world.TryTakeStock(slot, "copper_wire", 0).Count == 1 &&
                    world.MachineOutputMotion(processor, 0, 0, out _) == null &&
                    world.PutStock(slot, ItemManager.Instance.Create("copper_wire"), 1) == 1,
                    "An empty cooling slot still displayed cargo or could not be refilled");
            }
            Require(world.MachineOutputMotion(processor, 0, 0.5, out float progress)?.Id == "copper_wire" &&
                Mathf.IsEqualApprox(progress, (elapsed + 0.5f) / cooldown) && processor.OutputCount == 1,
                $"Second wire did not follow the slot clock at {elapsed} + 0.5");
            world.AdvanceTicks(1);
        }
        CheckDispatch();
        Require(world.MachineOutputMotion(processor, 0, 0, out _) == null, "Empty slot replayed the last shipment");

        void CheckDispatch()
        {
            Require(world.TryGetDelivery(processor, 0, out var wire, out var start) && wire.Id == "copper_wire" &&
                start.IsEqualApprox(Vector2.Down * 0.5f) &&
                world.TryGetDelivery(processor, 0, out _, out var offset, 0.5) &&
                offset.IsEqualApprox(Vector2.Down * (0.5f + 0.25f / half)),
                "Rotated outlet did not hand off at belt speed on its ready tick");
        }
    }

    private static BuildingSaveData FullIntakeBelt(int tier) => new()
    {
        Kind = BuildingKind.Belt, CellX = Center.X, CellY = Center.Y, Variant = tier, BeltMotionVersion = 3,
        BeltInputs = [new() { Id = ItemManager.IronOreId }], BeltOutputs = [new() { Id = ItemManager.IronOreId }],
    };

    private static FactoryWorld BlockedWarehouse(int tier, int grade = 0) => FactoryWorld.Deserialize(new FactoryWorldSaveData
    {
        Buildings = [new() { Kind = BuildingKind.Warehouse, CellX = Center.X - 1, CellY = Center.Y,
            InputSlots = [new() { ItemId = ItemManager.CopperOreId, PackingLevel = grade, Count = 1 }],
            OutputFilters = [null, ItemManager.CopperOreId, null, null], OutputSlots = new BufferSlotSaveData?[4] }, FullIntakeBelt(tier)],
    });

    private static void BlockedMachineBeltMotion()
    {
        for (int tier = 0; tier < 3; tier++)
        foreach (bool early in new[] { false, true })
        {
            int grade = early ? 0 : 1;
            var world = BlockedWarehouse(tier, grade);
            int half = world.At(Center)!.Definition.HalfTransferTicks;
            int wait = early ? 1 : half / 2 + 2;
            world.AdvanceTicks(1); // Only the warehouse outlet owns the waiting item.
            for (int elapsed = 0; elapsed < wait; elapsed++)
            {
                var sender = world.At(Center + Vector2I.Left)!;
                var belt = world.At(Center)!;
                Require(world.MachineOutputMotion(sender, 1, 0, out float progress) is { Id: ItemManager.CopperOreId } item &&
                    item.PackingLevel == grade && progress == 1,
                    $"Tier {tier}: blocked outlet lost its staged cargo at tick {elapsed}");
                Require(sender.GetOutputSlot(1).Count == 1 && sender.InputCount == 0 &&
                    !world.TryGetDelivery(sender, 1, out _, out _) && belt.GetInputSlot(0).Item?.Id == ItemManager.IronOreId,
                    "Waiting animation transferred or duplicated inventory");
                if (elapsed == Math.Min(1, wait - 1) || elapsed == half / 2)
                    world = FactoryWorld.Deserialize(world.Serialize());
                if (elapsed + 1 < wait) world.AdvanceTicks(1);
            }

            var warehouse = world.At(Center + Vector2I.Left)!;
            var receiver = world.At(Center)!;
            Require(world.MachineOutputMotion(warehouse, 1, 0, out _) is { Id: ItemManager.CopperOreId } waiting && waiting.PackingLevel == grade,
                "Reload lost the waiting dock before dispatch");
            Require(world.TryTakeStock(new(receiver, receiver, StockArea.Input, 0), ItemManager.IronOreId, 0).Count == 1, "Failed to clear blocked intake");
            world.AdvanceTicks(1);
            Require(world.TryGetDelivery(warehouse, 1, out var moving, out var start) && moving.Id == ItemManager.CopperOreId && moving.PackingLevel == grade &&
                start.IsEqualApprox(Vector2.Right * 0.5f) && world.MachineOutputMotion(warehouse, 1, 0, out _) == null &&
                warehouse.OutputCount == 0 && warehouse.InputCount == 0 && receiver.InputCount == 0,
                "Dispatch jumped from the dock or left two owners of the staged item");
            for (int elapsed = 0; elapsed < half; elapsed++)
            {
                Require(world.TryGetDelivery(warehouse, 1, out _, out var offset, 0.5) && offset.X > start.X && offset.X < 1 && offset.Y == 0,
                    "Resumed cargo did not advance toward the belt center");
                Require(Math.Abs(offset.X - (0.5 + (elapsed + 0.5) * 0.5 / half)) < 0.0001,
                    $"Tier {tier}: parked cargo did not resume at belt speed");
                if (elapsed == half / 2)
                {
                    world = FactoryWorld.Deserialize(world.Serialize());
                    warehouse = world.At(Center + Vector2I.Left)!;
                    receiver = world.At(Center)!;
                    Require(world.TryGetDelivery(warehouse, 1, out _, out var restored, 0.5) && restored.IsEqualApprox(offset),
                        "Reload changed the in-flight dock trajectory");
                }
                start = offset;
                world.AdvanceTicks(1);
            }
            Require(!world.TryGetDelivery(warehouse, 1, out _, out _) && warehouse.OutputCount == 0 &&
                receiver.GetInputSlot(0).Item is { Id: ItemManager.CopperOreId } received && received.PackingLevel == grade &&
                receiver.GetOutputSlot(0).Item?.Id == ItemManager.IronOreId,
                "Dock shipment did not settle in the intake at its original transfer deadline");
        }
    }

    private static void DockRequiresLocalStock()
    {
        var world = BlockedWarehouse(0);
        var warehouse = world.At(Center + Vector2I.Left)!;
        warehouse.SetOutputFilter(0, ItemManager.CopperOreId); // Port zero stages the only item first.
        world.AdvanceTicks(2);
        Require(warehouse.GetOutputSlot(0).Count == 1 && warehouse.GetOutputSlot(1).Count == 0 &&
            world.MachineOutputMotion(warehouse, 1, 0, out _) == null,
            "An empty outlet displayed another outlet's staged cargo");
        warehouse.SetOutputFilter(0, null);
        world.AdvanceTicks(1);
        Require(world.MachineOutputMotion(warehouse, 1, 0, out _)?.Id == ItemManager.CopperOreId,
            "Locally staged stock was not displayed");
        warehouse.SetOutputEnabled(1, false);
        Require(world.MachineOutputMotion(warehouse, 1, 0, out _) == null,
            "Disabled warehouse outlet still displayed its dock item");

        var pickup = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings = [new() { Kind = BuildingKind.Furnace, CellX = Center.X - 1, CellY = Center.Y,
                OutputSlots = [new() { ItemId = ItemManager.CopperIngotId, Count = 1 }] }, FullIntakeBelt(0)],
        });
        var furnace = pickup.At(Center + Vector2I.Left)!;
        pickup.AdvanceTicks(2);
        Require(pickup.MachineOutputMotion(furnace, 0, 0, out float ready)?.Id == ItemManager.CopperIngotId && ready == 1 &&
            pickup.TryTakeStock(new(furnace, furnace, StockArea.Output, 0), ItemManager.CopperIngotId, 0).Count == 1 &&
            pickup.MachineOutputMotion(furnace, 0, 0, out _) == null, "Removed machine output remained visible at the dock");
    }

    private static void BeltInputsOpenOnDeparture()
    {
        for (int tier = 0; tier < 3; tier++)
        for (int reverse = 0; reverse < 2; reverse++)
        {
            var saved = new FactoryWorldSaveData { Width = 6, Height = 3 };
            saved.Buildings.Add(new() { Kind = BuildingKind.Warehouse, CellX = 0, CellY = 1,
                InputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 100 }],
                OutputFilters = [null, ItemManager.CopperOreId, null, null], OutputSlots = new BufferSlotSaveData?[4] });
            for (int x = 1; x <= 3; x++) saved.Buildings.Add(new() { Kind = BuildingKind.Belt, Variant = tier, CellX = x, CellY = 1,
                BeltMotionVersion = 3, BeltInputs = [new() { Id = ItemManager.CopperOreId }], BeltOutputs = [new() { Id = ItemManager.IronOreId }] });
            saved.Buildings.Add(new() { Kind = BuildingKind.Market, CellX = 4, CellY = 1 });
            if (reverse != 0) saved.Buildings.Reverse();
            var world = FactoryWorld.Deserialize(saved);
            var schedule = new BuildingManager();
            schedule.Rebuild(world, world.Buildings.ToList());
            Require(schedule.TransportOrder.Select(b => b.Cell.X).SequenceEqual(new[] { 3, 2, 1 }),
                "Transport order followed production/placement order instead of walking back from the tail");
            world.AdvanceTicks(1);
            Require(world.Serialize().InFlightDeliveries.Count == 4,
                "One connected intake reservation per belt did not propagate demand in the same tick");
            for (int x = 1; x <= 3; x++)
            {
                var belt = world.At(new(x, 1))!;
                Require(world.TryGetDelivery(belt, 0, out var shipment, out _) && shipment.Id == ItemManager.IronOreId &&
                    belt.OutputCount == 0 && belt.InputCount == 0 && belt.BeltMovingItem?.Id == ItemManager.CopperOreId &&
                    belt.BeltAReadyTick == world.CurrentTick + belt.Definition.HalfTransferTicks,
                    $"Belt {x} did not release B and start A together");
            }
        }

        // Different roots share one marked traversal; dead ends and closed loops
        // must also be covered exactly once, even without any production inlet.
        var branched = new FactoryWorld(8, 8, freeBuild: true);
        var fork = Place(branched, BuildingKind.Splitter, new(1, 2), 0);
        var shortBranch = Place(branched, BuildingKind.Belt, new(2, 2), 0);
        Place(branched, BuildingKind.Market, new(3, 2), 0);
        var longBranch = Place(branched, BuildingKind.Belt, new(1, 3), 1);
        Place(branched, BuildingKind.Belt, new(1, 4), 1);
        Place(branched, BuildingKind.Market, new(1, 5), 1);
        var isolated = Place(branched, BuildingKind.Belt, new(5, 0), 0);
        Place(branched, BuildingKind.Belt, new(4, 3), 0);
        var tail = Place(branched, BuildingKind.Belt, new(5, 3), 0);
        Place(branched, BuildingKind.Belt, new(5, 5), 0);
        Place(branched, BuildingKind.Belt, new(6, 5), 1);
        Place(branched, BuildingKind.Belt, new(6, 6), 2);
        Place(branched, BuildingKind.Belt, new(5, 6), 3);
        branched.AdvanceTicks(1); // Materialize the edited topology before inspecting its order.
        var branchSchedule = new BuildingManager();
        branchSchedule.Rebuild(branched, branched.Buildings.ToList());
        Require(branchSchedule.TransportOrder.Count == 11 && branchSchedule.TransportOrder.Distinct().Count() == 11 &&
            new[] { fork, shortBranch, longBranch, isolated, tail }.All(branchSchedule.TransportOrder.Contains),
            "Marked traversal repeated a shared branch or omitted a dead end, isolated belt or loop");
        var loopState = branched.Serialize();
        var loopSaveBelt = loopState.Buildings.Single(b => b.CellX == 5 && b.CellY == 5);
        loopSaveBelt.BeltMotionVersion = 3;
        loopSaveBelt.BeltOutputs = [new() { Id = ItemManager.CopperOreId }];
        var loopWorld = FactoryWorld.Deserialize(loopState);
        bool loopMoved = false;
        for (int tick = 0; tick < 100; tick++)
        {
            loopWorld.AdvanceTicks(1);
            loopMoved |= loopWorld.HasMovingItems;
        }
        Require(loopMoved && loopWorld.Earned == 0 && loopWorld.Buildings.Aggregate((Credits)0, (sum, b) => sum + b.StoredItemValue) + 2 * loopWorld.Serialize().InFlightDeliveries.Count == 2,
            "Reusing traversal seeds stalled or duplicated cargo in a closed loop");

        // Fast A starts moving while its B takes longer to enter a slow receiver.
        // Admission must depend on A's moving flag, not B's future arrival deadline.
        var mixed = StockedWarehouse();
        var fast = Place(mixed, BuildingKind.Belt, Center, 0, 2);
        var state = mixed.Serialize();
        var mixedBeltSave = state.Buildings.Single(b => b.Kind == BuildingKind.Belt);
        mixedBeltSave.BeltMotionVersion = 3;
        mixedBeltSave.BeltOutputs = [new() { Id = ItemManager.IronOreId }];
        mixedBeltSave.BeltInputs = [new() { Id = ItemManager.CopperOreId }];
        mixed = FactoryWorld.Deserialize(state);
        fast = mixed.At(Center)!;
        Place(mixed, BuildingKind.Belt, Center + Vector2I.Right, 0);
        mixed.AdvanceTicks(1);
        var warehouse = mixed.At(new(1, 2))!;
        Require(fast.BeltAReadyTick == mixed.CurrentTick + fast.Definition.HalfTransferTicks && mixed.TryGetDelivery(warehouse, 1, out _, out _),
            "A->B departure waited for the slower downstream shipment before accepting input");
        var inTransit = mixed.Serialize();
        Require(System.Text.Json.JsonSerializer.Serialize(FactoryWorld.Deserialize(inTransit).Serialize()) ==
            System.Text.Json.JsonSerializer.Serialize(inTransit), "Reload changed the two concurrent shipments before arrival");
        mixed.AdvanceTicks(fast.Definition.HalfTransferTicks);
        string motionSave = System.Text.Json.JsonSerializer.Serialize(mixed.Serialize());
        var resumed = FactoryWorld.Deserialize(mixed.Serialize());
        Require(System.Text.Json.JsonSerializer.Serialize(resumed.Serialize()) == motionSave,
            "Reload changed mixed-tier stock ownership or in-flight motion");
    }

    private static void BeltMotionAndThroughput()
    {
        foreach (int tier in new[] { 0, 1, 2 })
        {
            int period = new[] { 20, 10, 4 }[tier], half = period / 2;
            var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
            {
                Width = 6, Height = 3,
                Money = 1000,
                Buildings = [new() { Kind = BuildingKind.Warehouse, CellX = 0, CellY = 1,
                    InputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 100 }],
                    OutputFilters = [null, ItemManager.CopperOreId, null, null], OutputSlots = new BufferSlotSaveData?[4] }],
            });
            for (int x = 1; x <= 3; x++) Place(world, BuildingKind.Belt, new(x, 1), 0, tier);
            var sink = Place(world, BuildingKind.Warehouse, new(4, 1), 0);
            var singleState = world.Serialize();
            singleState.Buildings.Single(b => b.CellX == 0).InputSlots![0]!.Count = 1;
            var single = FactoryWorld.Deserialize(singleState);
            single.AdvanceTicks(7 * half);
            Require(single.At(sink.Cell)!.InputCount == 0, "Sparse cargo arrived before completing its seven half-cell legs");
            single.AdvanceTicks(1);
            Require(single.At(sink.Cell)!.InputCount == 1, "Sparse cargo waited for a nonexistent follower");
            int firstArrival = 1 + 7 * half;
            for (int tick = 1; tick <= 40 * period; tick++)
            {
                int expected = tick < firstArrival ? 0 : 1 + (tick - firstArrival) / half;
                world.AdvanceTicks(1);
                for (int x = 1; x <= 3; x++)
                {
                    var belt = world.At(new(x, 1))!;
                    Require(belt.InputCount <= 1 && belt.OutputCount <= 1, "Normal traffic exceeded the shared intake plus one output");
                    if (world.TryGetDelivery(belt, 0, out _, out var offset))
                    {
                        Require(offset.X >= 0.5f && offset.X <= 1, "B shipment left its half-cell path");
                        world.TryGetDelivery(belt, 0, out _, out var later, 0.5);
                        Require(Math.Abs(later.X - offset.X - 0.5f / period) < 0.0001f, "Wrong half-cell speed");
                    }
                }
                Require(sink.InputCount == expected,
                    $"Tier {tier + 1} chain delivered {sink.InputCount} instead of {expected} at tick {tick}");
            }

            // Full A/B: both half-cell motions start together; their timing survives reload.
            var blocked = FactoryWorld.Deserialize(new FactoryWorldSaveData
            {
                Buildings = [new() { Kind = BuildingKind.Belt, Variant = tier, CellX = 2, CellY = 2,
                    BeltMotionVersion = 3, BeltInputs = [new() { Id = ItemManager.IronOreId }], BeltOutputs = [new() { Id = ItemManager.CopperOreId }] }],
            });
            var sender = blocked.At(Center)!;
            var receiver = Place(blocked, BuildingKind.Warehouse, Center + Vector2I.Right, 0);
            blocked.AdvanceTicks(1);
            blocked.TryGetDelivery(sender, 0, out _, out var movingB, 0.5);
            float aOffset = blocked.BeltAVisualOffset(sender, 0.5);
            Require(Math.Abs(aOffset - (0.5f / period)) < 0.0001f && Math.Abs(movingB.X - 0.5f - aOffset) < 0.0001f,
                $"A/B fractional motion mismatch: A={aOffset}, B={movingB.X}, tier={tier}");
            var resumed = FactoryWorld.Deserialize(blocked.Serialize());
            for (int tick = 0; tick <= period + half; tick++)
            {
                Require(Math.Abs(blocked.BeltAVisualOffset(sender, 0.25) -
                    resumed.BeltAVisualOffset(resumed.At(Center)!, 0.25)) < 0.0001f &&
                    receiver.InputCount == resumed.At(receiver.Cell)!.InputCount,
                    "Reload changed motion progress or output cadence");
                blocked.AdvanceTicks(1);
                resumed.AdvanceTicks(1);
            }
            Require(receiver.InputCount == 2 && sender.OutputCount == 0, "Parallel A/B motion lost or duplicated stock");
        }
    }
    private static void BeltDispatchWithoutCooldown()
    {
        for (int tier = 0; tier < 3; tier++)
        {
            int half = new[] { 10, 5, 2 }[tier];
            var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
            {
                Buildings = [new() { Kind = BuildingKind.Belt, Variant = tier, CellX = 1, CellY = 2,
                    BeltMotionVersion = 3, BeltOutputs = [new() { Id = ItemManager.CopperOreId }],
                    BeltInputs = [new() { Id = ItemManager.IronOreId }] }],
            });
            var upstream = world.At(new(1, 2))!;
            var downstream = Place(world, BuildingKind.Belt, new(2, 2), 0, tier);
            Place(world, BuildingKind.Market, new(3, 2), 0);

            world.AdvanceTicks(1);
            Require(world.TryGetDelivery(upstream, 0, out var first, out _) && first.Id == ItemManager.CopperOreId,
                "First belt output did not leave immediately");
            world.AdvanceTicks(half);
            Require(world.TryGetDelivery(upstream, 0, out var second, out _) && second.Id == ItemManager.IronOreId,
                $"Tier {tier + 1} belt kept an unnecessary outlet cooldown after T/2");
            world.AdvanceTicks(half);
            Require(downstream.GetInputSlot(0).Item?.Id == ItemManager.IronOreId ||
                downstream.BeltMovingItem?.Id == ItemManager.IronOreId,
                $"Tier {tier + 1} following belt did not receive the back-to-back shipment");
        }
    }

    private static void BeltMixedTiersAndInlets()
    {
        for (int first = 0; first < 3; first++)
        for (int second = 0; second < 3; second++)
        {
            var world = StockedWarehouse();
            var a = Place(world, BuildingKind.Belt, Center, 0, first);
            var b = Place(world, BuildingKind.Belt, Center + Vector2I.Right, 0, second);
            var sink = Place(world, BuildingKind.Warehouse, Center + Vector2I.Right * 2, 0);
            int limit = 105 * Math.Max(a.Definition.TransferTicks, b.Definition.TransferTicks);
            for (int tick = 0; tick < limit && sink.InputCount < 100; tick++)
            {
                world.AdvanceTicks(1);
                Require(a.InputCount <= 1 && b.InputCount <= 1 && a.OutputCount <= 1 && b.OutputCount <= 1,
                    $"Mixed tiers {first}/{second} admitted more than one item into the shared inlet");
            }
            Require(sink.InputCount == 100 && a.OutputCount + b.OutputCount == 0,
                $"Mixed tiers {first}/{second} lost cargo or failed to sustain the bottleneck rate");
        }
        for (int rotation = 0; rotation < 4; rotation++)
        for (int mirror = 0; mirror < 2; mirror++)
        for (int inlet = 0; inlet < 3; inlet++)
        {
            var world = new FactoryWorld(freeBuild: true);
            Require(world.TryPlace(BuildingKind.Belt, Center, rotation, mirrored: mirror != 0), "Cannot place transformed inlet");
            var belt = world.At(Center)!;
            var port = belt.InputPorts[inlet];
            var source = Place(world, BuildingKind.CopperSource, port.Cell + port.Facing, Array.IndexOf(Directions, -port.Facing));
            world.AdvanceTicks(1);
            Require(world.TryGetDelivery(source, 0, out _, out var start) && start.IsEqualApprox((Vector2)port.Facing * -0.5f),
                "Transformed machine shipment did not start at the receiving edge");
            world.AdvanceTicks(belt.Definition.HalfTransferTicks - 1);
            world.TryGetDelivery(source, 0, out _, out var end, 0.999);
            var beforeArrival = (Vector2)source.Cell + Vector2.One * 0.5f + end;
            world.AdvanceTicks(1);
            var afterArrival = (Vector2)Center + Vector2.One * 0.5f +
                (Vector2)belt.OutputPorts[0].Facing * world.BeltAVisualOffset(belt, 0);
            int physicalPort = mirror != 0 && inlet != 0 ? 3 - inlet : inlet;
            Require(beforeArrival.DistanceTo(afterArrival) < 0.0001f && belt.BeltMovingInput == physicalPort &&
                belt.BeltMovingItem?.Id == ItemManager.CopperOreId && belt.InputCount == 0,
                "Side/rotated/mirrored arrival did not enter motion from its physical intake");
        }
    }

    private static void TransportRates()
    {
        foreach (var kind in new[] { BuildingKind.Splitter, BuildingKind.Crossing })
            for (int level = 0; level < 3; level++)
            {
                int half = new[] { 10, 5, 2 }[level];
                int variant = kind == BuildingKind.Crossing ? level * 3 : level;
                var world = StockedWarehouse();
                var transport = Place(world, kind, new(2, 2), 0, variant);
                var sink = Place(world, BuildingKind.Warehouse, new(3, 2), 0);
                var source = world.At(Center + Vector2I.Left)!;
                Require(transport.Definition.HalfTransferTicks == half, $"Wrong half-cell duration for {kind} tier {level + 1}");
                world.AdvanceTicks(1);
                Require(world.TryGetDelivery(source, 1, out _, out var inletEdge) && inletEdge.IsEqualApprox(Vector2.Right * 0.5f),
                    "Warehouse shipment did not start at the shared inlet edge");
                world.AdvanceTicks(half - 1);
                Require(world.TryGetDelivery(source, 1, out _, out var approaching, 0.5) &&
                    approaching.IsEqualApprox(Vector2.Right * (1 - 0.25f / half)) && transport.InputCount == 0 &&
                    !transport.TryGetJunctionMotion(0, world.CurrentTick, 0, out _, out _), "Cargo skipped or accelerated its intake half");
                world.AdvanceTicks(1);
                Require(transport.TryGetJunctionMotion(0, world.CurrentTick, 0, out var cargo, out float progress) &&
                    cargo.Id == ItemManager.CopperOreId && progress == 0 && transport.InputCount == 0 && transport.OutputCount == 0,
                    $"{kind} tier {level + 1} did not release its inlet when starting internal motion");
                Require(world.TryGetDelivery(world.At(new(1, 2))!, 1, out _, out _), "Internal movement blocked a new intake reservation");
                var resumed = FactoryWorld.Deserialize(world.Serialize());
                world.AdvanceTicks(half - 1);
                resumed.AdvanceTicks(half - 1);
                Require(!world.TryGetDelivery(transport, 0, out _, out _) && !resumed.TryGetDelivery(resumed.At(Center)!, 0, out _, out _),
                    "The item left the exit before the internal half elapsed");
                world.AdvanceTicks(1);
                resumed.AdvanceTicks(1);
                Require(world.TryGetDelivery(transport, 0, out _, out var frameStart, 0) && frameStart == Vector2.Right * 0.5f &&
                    world.TryGetDelivery(transport, 0, out _, out var frameMiddle, 0.5) && frameMiddle.X > frameStart.X,
                    "The shipment did not start on the output edge and interpolate toward the receiver");
                Require(resumed.TryGetDelivery(resumed.At(Center)!, 0, out _, out var restoredStart) && restoredStart == frameStart,
                    "Reload changed the internal deadline");
                resumed = FactoryWorld.Deserialize(world.Serialize());
                for (int item = 1; item <= 5; item++)
                {
                    world.AdvanceTicks(half - 1);
                    resumed.AdvanceTicks(half - 1);
                    Require(sink.InputCount == item - 1 && resumed.At(sink.Cell)!.InputCount == sink.InputCount,
                        $"{kind} tier {level + 1} delivered early");
                    world.AdvanceTicks(1);
                    resumed.AdvanceTicks(1);
                    Require(sink.InputCount == item && resumed.At(sink.Cell)!.InputCount == sink.InputCount,
                        $"{kind} tier {level + 1} missed delivery {item}, including after reload");
                }
            }
    }

    private static void MixedJunctionHandoffs()
    {
        foreach (var sendingKind in new[] { BuildingKind.Belt, BuildingKind.Splitter, BuildingKind.Crossing })
        foreach (var receivingKind in new[] { BuildingKind.Splitter, BuildingKind.Crossing })
        foreach (int senderLevel in new[] { 0, 2 })
        {
            int receiverLevel = 2 - senderLevel;
            var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
            var sender = Place(world, sendingKind, Center + Vector2I.Left, 0, sendingKind == BuildingKind.Crossing ? senderLevel * 3 : senderLevel);
            var receiver = Place(world, receivingKind, Center, 0, receivingKind == BuildingKind.Crossing ? receiverLevel * 3 : receiverLevel);
            var sink = Place(world, BuildingKind.Warehouse, Center + Vector2I.Right, 0);
            var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
            Require(world.PutStock(new(sender, sender, StockArea.Output, 0), ore, 1) == 1, "Could not prime the mixed-tier outlet");
            world.AdvanceTicks(1);
            Require(world.TryGetDelivery(sender, 0, out _, out var start) && start.IsEqualApprox(Vector2.Right * 0.5f),
                "Mixed-tier handoff did not start at the shared edge");
            int sharedHalf = Math.Max(sender.Definition.HalfTransferTicks, receiver.Definition.HalfTransferTicks);
            world.AdvanceTicks(sharedHalf / 2);
            world = FactoryWorld.Deserialize(world.Serialize());
            sender = world.At(sender.Cell)!;
            receiver = world.At(receiver.Cell)!;
            sink = world.At(sink.Cell)!;
            Require(world.TryGetDelivery(sender, 0, out _, out var middle) && middle.IsEqualApprox(Vector2.Right * 0.75f),
                "Mixed-tier transfer did not preserve linear progress across reload");
            world.AdvanceTicks(sharedHalf - sharedHalf / 2 - 1);
            Require(world.TryGetDelivery(sender, 0, out _, out _) && !receiver.TryGetJunctionMotion(0, world.CurrentTick, 0, out _, out _),
                "The faster endpoint shortened the shared leg");
            world.AdvanceTicks(1);
            Require(!world.TryGetDelivery(sender, 0, out _, out _) && receiver.TryGetJunctionMotion(0, world.CurrentTick, 0, out var arriving, out float progress) &&
                arriving.Id == ore.Id && progress == 0, "Mixed-tier handoff repeated the receiving half or delayed routing");
            world.AdvanceTicks(receiver.Definition.HalfTransferTicks);
            Require(world.TryGetDelivery(receiver, 0, out _, out var edge) && edge.IsEqualApprox(Vector2.Right * 0.5f),
                "Receiver did not dispatch at its local exit deadline");
            world.AdvanceTicks(receiver.Definition.HalfTransferTicks);
            Require(sink.InputCount == 1 && !world.HasMovingItems, "Mixed-tier handoff lost cargo or delivered twice");
        }
    }

    private static void CancelledJunctionOutput()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
        var splitter = Place(world, BuildingKind.Splitter, Center, 0);
        var first = Place(world, BuildingKind.Warehouse, Center + splitter.OutputPorts[0].Facing, 0);
        var second = Place(world, BuildingKind.Warehouse, Center + splitter.OutputPorts[1].Facing, 0);
        var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
        Require(world.PutStock(new(splitter, splitter, StockArea.Output, 0), ore, 1) == 1, "Could not prime the first outlet");
        world.AdvanceTicks(1);
        Require(world.TryGetDelivery(splitter, 0, out _, out _) && world.TryRemove(first.Cell) && splitter.GetOutputSlot(0).Item?.Id == ore.Id,
            "Disconnecting the receiver did not return the in-flight item to its outlet");
        first = Place(world, BuildingKind.Warehouse, first.Cell, 0);
        Require(world.PutStock(new(splitter, splitter, StockArea.Output, 1), ore, 1) == 1, "Could not prime the independent outlet");
        world.AdvanceTicks(1);
        Require(world.TryGetDelivery(splitter, 1, out _, out _) && !world.TryGetDelivery(splitter, 0, out _, out _),
            "Cancellation reset the sending outlet's cooldown or held another outlet");
        world.SetBuildingPower(splitter, false);
        world.AdvanceTicks(30);
        world = FactoryWorld.Deserialize(world.Serialize());
        splitter = world.At(Center)!;
        world.SetBuildingPower(splitter, true);
        int half = splitter.Definition.HalfTransferTicks;
        world.AdvanceTicks(half - 2);
        Require(splitter.GetOutputSlot(0).Item?.Id == ore.Id && !world.TryGetDelivery(splitter, 0, out _, out _), "Reload released the returned item early");
        world.AdvanceTicks(1);
        Require(world.TryGetDelivery(splitter, 0, out _, out _) && splitter.OutputCount == 0, "Returned output missed its original deadline");
        world.AdvanceTicks(half);
        Require(world.At(first.Cell)!.InputCount == 1 && world.At(second.Cell)!.InputCount == 1 && !world.HasMovingItems,
            "Cancellation and independent dispatch did not conserve both items");
    }

    private static FactoryWorld StockedWarehouse() => FactoryWorld.Deserialize(new FactoryWorldSaveData
    {
        Money = 100,
        Buildings = [new()
        {
            Kind = BuildingKind.Warehouse, CellX = 1, CellY = 2,
            InputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 100 }],
            OutputFilters = [null, ItemManager.CopperOreId, null, null],
            OutputSlots = new BufferSlotSaveData?[4],
        }],
    });

    private static void DirectOutputRate()
    {
        var world = StockedWarehouse();
        var sink = Place(world, BuildingKind.Warehouse, new(2, 2), 0);
        world.AdvanceTicks(1);
        Require(sink.InputCount == 0 && world.HasMovingItems, "Direct output arrived before its dispatch tick ended");
        for (int tick = 1; tick <= 20; tick++)
        {
            world.AdvanceTicks(1);
            Require(sink.InputCount == tick, $"Direct output failed to transfer one item on tick {tick}");
        }
    }

    private static void BoxDeliveryPositions()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        for (int row = 1; row <= 3; row += 2)
            for (int x = 0; x < 5; x++) Place(layout, BuildingKind.Belt, new(x, row), 0, 2);
        var result = BlueprintCompiler.Compile(layout, 2, _ => null);
        Require(result.Ok, result.Message);
        var blueprint = new BoxBlueprint { Id = "port-positions", Level = 2, Compiled = result.Compiled };
        for (int rotation = 0; rotation < 4; rotation++)
            for (int mirror = 0; mirror < 2; mirror++)
            {
                var world = new FactoryWorld(7, 7, freeBuild: true);
                Require(world.TryPlace(BuildingKind.BoxLv2, Center, rotation, mirrored: mirror != 0), "Could not place transformed box");
                var box = world.At(Center)!;
                Require(world.AssignBoxBlueprint(box, blueprint), "Could not assign port-position blueprint");
                foreach (int input in result.Compiled.ActiveInputPorts)
                {
                    var port = box.InputPorts[input];
                    Place(world, BuildingKind.CopperSource, port.Cell + port.Facing, Array.IndexOf(Directions, -port.Facing));
                }
                foreach (int output in result.Compiled.ActiveOutputPorts)
                {
                    var port = box.OutputPorts[output];
                    Place(world, BuildingKind.Market, port.Cell + port.Facing, Array.IndexOf(Directions, port.Facing));
                }
                int first = result.Compiled.ActiveOutputPorts[0];
                for (int tick = 0; tick < 100 && !world.TryGetDelivery(box, first, out _, out _); tick++) world.AdvanceTicks(1);
                AssertPositions(0);
                world.AdvanceTicks(1);
                AssertPositions(0.5f);

                void AssertPositions(float progress)
                {
                    foreach (int output in result.Compiled.ActiveOutputPorts)
                    {
                        Require(world.TryGetDelivery(box, output, out _, out var offset), "Missing box outlet animation");
                        var port = box.OutputPorts[output];
                        var position = (Vector2)box.Cell + (Vector2)box.Size * 0.5f + offset;
                        var expected = (Vector2)port.Cell + Vector2.One * 0.5f + (Vector2)port.Facing * (0.5f + progress * 0.5f);
                        Require(position.IsEqualApprox(expected),
                            $"Box outlet {output}, rotation {rotation}, mirror {mirror}: {position} != {expected}");
                    }
                }
            }
    }

    private static void BlueprintPreviewFlow()
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var blocked = Place(world, BuildingKind.Belt, new(0, 1), 0);
        blocked.LogisticsInputOnly = true;
        Place(world, BuildingKind.Belt, new(1, 0), 1);
        var exit = Place(world, BuildingKind.Belt, new(1, 2), 1);
        var source = Place(world, BuildingKind.CopperSource, new(2, 0), 0);
        var cutter = Place(world, BuildingKind.Furnace, new(1, 1), 1);
        var preview = new BlueprintPreview(world, 1);
        Require(!preview.AdvanceTicks(10) && !world.HasMovingItems, "Idle preview advanced");
        Require(preview.TrySetInput(0, ItemManager.IronOreId) && preview.TrySetInput(1, ItemManager.CopperOreId), "Preview rejected physical inputs");
        int departures = 0;
        bool moving = false;
        for (int tick = 0; tick < 20 * BuildingManager.TicksPerSecond; tick++)
        {
            preview.AdvanceTicks(1);
            bool next = world.TryGetDelivery(exit, 0, out var item, out _);
            if (next && !moving && item.Id == ItemManager.CopperIngotId) departures++;
            moving = next;
        }
        Require(departures >= 3 && cutter.InputCount > 0, "Continuous feed or exterior output stalled");
        Require(blocked.DisplayOutput()?.Id == ItemManager.IronOreId && !world.TryGetDelivery(preview.FeederBelts[0]!, 0, out _, out _),
            "Blocked lane overfilled or interfered with another inlet");
        Require(world.EditRemove([blocked]), "Could not remove the loaded preview belt");
        preview.Stop();
        Require(world.UndoEdit() && blocked.DisplayOutput() == null, "Undo restored cargo from a stopped preview");
        Require(!preview.Playing && !preview.IsPlaying(1) && !preview.AdvanceTicks(10) && !world.HasMovingItems &&
                world.Buildings.All(b => b.StoredItemValue == 0 && !b.IsProducing) && source.RemainingStock == 0 &&
                world.At(source.Cell) == source && world.At(blocked.Cell) == blocked && blocked.LogisticsInputOnly,
            "Stop did not clear every item or retain configured layout");
        Require(preview.TrySetInput(1, ItemManager.CopperOreId), "Could not restart preview");
        preview.AdvanceTicks(1);
        Require(world.HasMovingItems && !preview.IsPlaying(0), "Restart reused a stale feed or reservation");
    }

    private static void BlueprintPreviewEconomy()
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var lab = Place(world, BuildingKind.ResearchLab, new(0, 1), 0);
        var buyer = Place(world, BuildingKind.Buyer, new(1, 0), 0);
        buyer.SetInputSlotFilter(0, ItemManager.IronOreId);
        Place(world, BuildingKind.Market, new(2, 0), 0);
        var preview = new BlueprintPreview(world, 1);
        // A preview streams a viable sample without touching the live bank or shared sample value.
        var research = ResearchManager.Instance;
        const string sample = ItemManager.CopperOreId;
        int previousValue = research.GetResearchValue(sample);
        research.SetResearchValue(sample, 50);
        research.ApplyData(research.StoredDataCapacity);
        Require(research.IsDataStorageFull, "Could not fill the live bank for the blueprint preview");
        int stored = research.StoredData;
        int researchData = research.CurrentProgress;
        Credits money = world.Money, earned = world.Earned;
        int credits = 0;
        world.FundsGained += (_, _) => credits++;
        Require(preview.TrySetInput(0, sample), "Could not start lab preview");
        preview.AdvanceTicks(1 + MachineManager.Instance.GetInfo(BuildingKind.Belt).HalfTransferTicks);
        Require(lab.IsProducing && !lab.Machine!.StudyPausedForStorage, "Full live storage paused the preview lab");
        preview.AdvanceTicks(12 * BuildingManager.TicksPerSecond);
        Require(money == world.Money && earned == world.Earned && credits == 0 &&
                researchData == research.CurrentProgress && stored == research.StoredData && research.GetResearchValue(sample) == 50,
            "Preview changed economy or research");
        preview.Stop();
        var packed = ItemManager.Instance.Create(sample, 2);
        Require(preview.TrySetInput(0, sample) && lab.Machine!.Accept(packed), "Could not stage a packed preview sample");
        preview.AdvanceTicks(1);
        Require(lab.IsProducing && lab.ProcessingDurationTicks == 50 * 100 * 100, "Packed preview did not simulate one tick per data point");
        lab.Machine!.AdvanceTicks(lab.ProcessingDurationTicks);
        Require(lab.InputCount == 0 && lab.OutputCount == 0 && research.CurrentProgress == researchData &&
                research.StoredData == stored && research.GetResearchValue(sample) == 50,
            "Completing a packed preview modified the live session's research");
        preview.Stop();
        research.SetResearchValue(sample, previousValue);
    }

    private static void ReverseChain()
    {
        for (int reverse = 0; reverse < 2; reverse++)
        {
            var world = new FactoryWorld(freeBuild: true);
            for (int i = 0; i < 5; i++)
            {
                int x = reverse == 0 ? i : 4 - i;
                Place(world, x == 0 ? BuildingKind.CopperSource : x == 4 ? BuildingKind.Furnace : BuildingKind.Belt, new Vector2I(x, 0), 0);
            }
            var saw = world.At(new Vector2I(4, 0))!;
            // Machine dock -> three belt cells -> machine center: seven half-cell legs.
            world.AdvanceTicks(7 * world.At(new(1, 0))!.Definition.HalfTransferTicks);
            Require(saw.InputCount == 0 && !saw.IsProducing, "A shipment skipped a tick or a conveyor hop");
            world.AdvanceTicks(1);
            Require(saw.IsProducing && saw.ProcessingElapsedTicks == 0, "Conveyor placement order delayed the first batch");
            world.AdvanceTicks(39);
            Require(saw.ProcessingElapsedTicks == 39 && saw.OutputCount == 0, "Saw finished before its last tick");
            world.AdvanceTicks(1);
            Require(saw.OutputCount == 1, "Saw did not finish on its fortieth tick");
        }
    }

    private static void BeltMerge()
    {
        var world = new FactoryWorld();
        var rear = new Vector2I(0, 2);
        var side = new Vector2I(2, 1);
        Place(world, BuildingKind.CopperSource, rear, 0);
        Place(world, BuildingKind.Belt, rear + Vector2I.Right, 0);
        var sideSource = side + Vector2I.Up;
        Place(world, BuildingKind.IronSource, sideSource, 1);
        Place(world, BuildingKind.Belt, side, 1);
        world.AdvanceTicks(1 + world.At(side)!.Definition.TransferTicks); // Both feeders hold cargo before the merge opens.
        Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);

        var sales = new List<string>();
        long sequence = 0;
        for (int tick = 0; tick < 900; tick++)
        {
            long previous = sequence;
            world.AdvanceTicks(1);
            var shipment = world.Serialize().InFlightDeliveries.SingleOrDefault(d => d.SenderX == Center.X && d.SenderY == Center.Y);
            if (shipment != null && (sequence = shipment.Sequence) != previous) sales.Add(shipment.Item.Id);
        }
        Require(sales.Count == 20, $"Belt merge sold {sales.Count} items instead of 20");
        for (int i = 0; i < sales.Count; i++)
            Require(sales[i] == (i % 2 == 0 ? ItemManager.CopperOreId : ItemManager.IronOreId), $"Belt merge did not settle both feeds at sale {i}");

        Place(world, BuildingKind.CopperSource, rear, 0);
        Place(world, BuildingKind.Buyer, sideSource, 1); // An unconfigured buyer is idle.
        Credits beforeIdle = world.Earned;
        world.AdvanceTicks(800);
        Require(world.Earned - beforeIdle == 20, "Idle buyer starved the rear belt");
    }

    private static void OutputQueueCapacity()
    {
        for (int tier = 0; tier < 3; tier++)
        {
            int duration = new[] { 20, 10, 4 }[tier];
            var world = new FactoryWorld(freeBuild: true);
            var source = Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
            var belt = Place(world, BuildingKind.Belt, Center, 0, tier);
            world.AdvanceTicks(1);
            Require(world.TryGetDelivery(source, 0, out _, out _) && belt.OutputCount == 0,
                "New cargo skipped the incoming half-cell");
            world.AdvanceTicks(duration / 2 - 1);
            Require(belt.GetOutputSlot(0).Count == 0, "Input reached A before its timer");
            var resumed = FactoryWorld.Deserialize(world.Serialize());
            resumed.AdvanceTicks(1);
            var resumedBelt = resumed.At(Center)!;
            Require(resumedBelt.BeltMovingItem?.Id == ItemManager.CopperOreId && resumedBelt.GetInputSlot(0).Count == 0 && resumedBelt.GetOutputSlot(0).Count == 0,
                "Input-to-A deadline did not survive save/load");
            resumed = FactoryWorld.Deserialize(resumed.Serialize());
            resumedBelt = resumed.At(Center)!;
            resumed.AdvanceTicks(duration / 2 - 1);
            Require(resumedBelt.GetOutputSlot(0).Count == 0, "A reached B before its timer");
            resumed.AdvanceTicks(1);
            Require(resumedBelt.GetOutputSlot(0).Item?.Id == ItemManager.CopperOreId && resumedBelt.BeltMovingItem == null,
                "Reloaded A did not settle at B on its original deadline");
            resumed.AdvanceTicks(20);
            Require(resumedBelt.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId && resumedBelt.InputCount == 1 && !resumedBelt.CanReceiveAt(0, resumed.CurrentTick),
                "Blocked belt did not hold one further item in the shared intake");
        }
    }

    private static void InFlightQueuePersistenceAndValue()
    {
        FactoryWorld Filled(int tier) => FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings = [new()
            {
                Kind = BuildingKind.Belt, CellX = Center.X, CellY = Center.Y, Variant = tier,
                BeltMotionVersion = 3, BeltOutputs = [new() { Id = ItemManager.IronOreId }], BeltInputs = [new() { Id = ItemManager.CopperOreId }],
            }],
        });
        for (int tier = 0; tier < 3; tier++)
        {
            var world = Filled(tier);
            var belt = world.At(Center)!;
            Require(belt.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId && belt.GetOutputSlot(0).Item?.Id == ItemManager.IronOreId,
                "Restored stock did not retain its waiting-input and output ownership");
            var sinkCell = Center + Vector2I.Right;
            Place(world, BuildingKind.Warehouse, sinkCell, 0);
            world.AdvanceTicks(1);
            Require(!belt.CanReceiveAt(0, world.CurrentTick), "Occupied shared intake accepted another shipment");
            world = FactoryWorld.Deserialize(world.Serialize());
            belt = world.At(Center)!;
            int duration = new[] { 20, 10, 4 }[tier];
            world.AdvanceTicks(duration / 2 - 1);
            var sink = world.At(sinkCell)!;
            Require(sink.InputCount == 0 && belt.OutputCount == 0 && belt.BeltMovingItem?.Id == ItemManager.CopperOreId, "B arrived or A settled early");
            world.AdvanceTicks(1);
            Require(sink.InputCount == 1 && belt.OutputCount == 0 && belt.BeltMovingItem == null &&
                world.TryGetDelivery(belt, 0, out var second, out _) && second.Id == ItemManager.CopperOreId,
                "Reloaded B did not arrive and release the second item at its half-period deadline");
            world.AdvanceTicks(duration / 2);
            Require(sink.InputCount == 2 && belt.OutputCount == 0, "A/B cargo did not settle once each");
        }
        var pickupWorld = Filled(0);
        var pickupBelt = pickupWorld.At(Center)!;
        Place(pickupWorld, BuildingKind.Market, Center + Vector2I.Right, 0);
        pickupWorld.AdvanceTicks(1);
        var output = new StockLocation(pickupBelt, pickupBelt, StockArea.Output, 0);
        Require(pickupWorld.TryTakeStock(output, ItemManager.IronOreId, 0).Count == 0 &&
            pickupWorld.PutStock(output, ItemManager.Instance.Create(ItemManager.IronOreId), 1) == 0, "Transferred in-flight B");
        Require(pickupBelt.BeltMovingItem?.Id == ItemManager.CopperOreId &&
            pickupWorld.TryTakeStock(new(pickupBelt, pickupBelt, StockArea.Input, 0), ItemManager.CopperOreId, 0).Count == 0,
            "Moving A was available as waiting stock");
        pickupWorld.AdvanceTicks(pickupBelt.Definition.HalfTransferTicks + 20);
        Require(pickupWorld.Earned == 4, "Attempted pickup duplicated or lost cargo");
        var demolition = Filled(0);
        var retained = demolition.At(Center)!;
        var market = Place(demolition, BuildingKind.Market, Center + Vector2I.Right, 0);
        demolition.AdvanceTicks(retained.Definition.HalfTransferTicks);
        Require(demolition.TryGetDelivery(retained, 0, out var intake, out _) && intake.Id == ItemManager.IronOreId,
            "Demolition must happen during the last tick of the intake animation");
        Credits refund = market.Definition.Price / 2 + intake.Value, money = demolition.Money;
        Require(demolition.RemovalRefund(market) == refund && demolition.TryRemove(market.Cell) && demolition.Money == money + refund &&
            demolition.Earned == intake.Value && !demolition.TryGetDelivery(retained, 0, out _, out _) && retained.OutputCount == 0,
            "Demolition did not sell the incoming item once or clear its animation");
        demolition.AdvanceTicks(1);
        Require(retained.OutputCount == 1 && retained.DisplayOutput()?.Id == ItemManager.CopperOreId,
            "The next item did not settle alone at the belt end on schedule");
        Place(demolition, BuildingKind.Market, market.Cell, 0);
        demolition.AdvanceTicks(1 + retained.Definition.HalfTransferTicks);
        Require(demolition.Earned == 4 && !demolition.HasMovingItems,
            "Reconnecting sold the intake again or lost the retained item");

        foreach (bool beltFirst in new[] { false, true })
        {
            var batch = Filled(0);
            var belt = batch.At(Center)!;
            var receiver = Place(batch, BuildingKind.Market, Center + Vector2I.Right, 0);
            Credits receiverProceeds = 0;
            batch.FundsGained += (owner, proceeds) => { if (owner == receiver) receiverProceeds += proceeds; };
            batch.AdvanceTicks(1);
            Require(batch.EditRemove(beltFirst ? [belt, receiver] : [receiver, belt]) &&
                receiverProceeds == refund && batch.Earned == 4,
                "Grouped demolition paid for the in-flight item at the wrong building or more than once");
            Require(batch.UndoEdit() && batch.Earned == 0 && receiver.DisplayInput()?.Id == ItemManager.IronOreId &&
                belt.BeltMovingItem?.Id == ItemManager.CopperOreId && belt.OutputCount == 0 && !batch.HasMovingItems,
                "Undo did not return the sold intake to the machine without replaying its animation");
        }
    }

    private static void ReplaceActiveBelt(BuildingKind kind)
    {
        var world = new FactoryWorld();
        var source = Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        int startingStock = source.RemainingStock;
        var belt = Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.AdvanceTicks(1 + belt.Definition.TransferTicks);
        Require(world.TryGetDelivery(belt, 0, out var shipment, out _) && world.TryGetDelivery(source, 0, out _, out _),
            "Expected both an active belt output and the next incoming shipment");
        Require(world.TryPlace(BuildingKind.Belt, Center, 0) && world.At(Center) == belt &&
            world.TryGetDelivery(belt, 0, out _, out _) && world.TryGetDelivery(source, 0, out _, out _),
            "Repeat build interrupted an active belt delivery");
        Credits balance = world.Money;
        Credits cargo = belt.StoredItemValue + shipment.Value;
        Credits replacementCost = kind == BuildingKind.Crossing ? 0 - cargo :
            MachineManager.Instance.GetInfo(kind).Price - belt.Definition.Price / 2 - cargo;
        Require(world.CanPlace(kind, Center, 0) && world.TryPlace(kind, Center, 0), "Could not replace active belt");
        Require(world.Buildings.Count == 3 && world.Money == balance - replacementCost && !world.HasMovingItems, "Wrong replacement cost or stale shipment");
        Require(world.TryPlace(kind, Center, 0) && world.Money == balance - replacementCost, "Repeat build charged for the junction twice");
        Require(!world.TryPlace(kind, source.Cell, 0), "Junction replaced a supply crate");
        world.AdvanceTicks(startingStock * (world.At(Center)!.Definition.TransferTicks + 20));
        Require(world.Earned == startingStock * ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value,
            "Replacement failed to settle belt cargo and subsequent deliveries exactly once");
    }

    private static void BeltInputRoundRobin()
    {
        // The rear inlet is connected but empty. A ready side must win this tick,
        // even after idle ticks, with or without the other side connected.
        for (int sides = 1; sides <= 3; sides++)
        {
            var setup = new FactoryWorld(freeBuild: true);
            var merge = Place(setup, BuildingKind.Belt, Center, 0);
            for (int port = 0; port < 3; port++)
            {
                if (port != 0 && (sides & (1 << (port - 1))) == 0) continue;
                var facing = merge.InputPorts[port].Facing;
                Place(setup, BuildingKind.Belt, Center + facing, Array.IndexOf(Directions, -facing));
            }
            setup.AdvanceTicks(3);
            var snapshot = setup.Serialize();
            foreach (var feeder in snapshot.Buildings.Where(b => b.CellY != Center.Y))
                feeder.BeltOutputs = [new() { Id = ItemManager.CopperOreId }];
            var resumed = FactoryWorld.Deserialize(snapshot);
            resumed.AdvanceTicks(1);
            var dispatch = resumed.Serialize().InFlightDeliveries.Single();
            Require(dispatch.ReceiverInputPort == ((sides & 1) != 0 ? 1 : 2),
                "An empty rear inlet delayed or reordered the first ready side");
        }
        // A waiting legacy splitter item commits to its priority market without claiming the rear inlet.
        var contested = FactoryWorld.Deserialize(new FactoryWorldSaveData { Buildings = [
            new() { Kind = BuildingKind.Belt, CellX = 2, CellY = 2 },
            new() { Kind = BuildingKind.Splitter, CellX = 1, CellY = 2, PriorityOutputPort = 1,
                OutputBuffer = [new() { Id = ItemManager.CopperOreId }] },
            new() { Kind = BuildingKind.Market, CellX = 1, CellY = 3, Rotation = 1 },
            new() { Kind = BuildingKind.Belt, CellX = 2, CellY = 1, Rotation = 1,
                BeltMotionVersion = BuildingSaveData.CurrentBeltMotionVersion, BeltOutputs = [new() { Id = ItemManager.IronOreId }] }
        ] });
        contested.AdvanceTicks(1);
        Require(contested.At(new(1, 2))!.TryGetJunctionMotion(1, contested.CurrentTick, 0, out _, out _) &&
            contested.TryGetDelivery(contested.At(new(2, 1))!, 0, out var fallback, out _) && fallback.Id == ItemManager.IronOreId,
            "An unrouted splitter item prevented same-tick side intake");

        var world = new FactoryWorld(freeBuild: true);
        var belt = Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        Place(world, BuildingKind.IronSource, Center + Vector2I.Down, 3);
        Place(world, BuildingKind.IronSource, Center + Vector2I.Up, 1);
        var arrivals = new List<int>();
        var seen = new HashSet<long>();
        for (int tick = 1; tick <= 1 + belt.Definition.HalfTransferTicks; tick++)
        {
            world.AdvanceTicks(1);
            foreach (var d in world.Serialize().InFlightDeliveries)
                if (d.ReceiverX == Center.X && d.ReceiverY == Center.Y && seen.Add(d.Sequence)) arrivals.Add(d.ReceiverInputPort);
        }
        Require(arrivals.SequenceEqual(new[] { 0, 1 }), "Stocked feeds did not rotate after the first half-cell arrival");
        Require(belt.OutputCount == 0 && belt.InputCount == 0 && belt.BeltMovingItem?.Id == ItemManager.CopperOreId, "Selected shared intake did not detach its arriving item into motion");
        var reload = FactoryWorld.Deserialize(world.Serialize());
        Require(System.Text.Json.JsonSerializer.Serialize(reload.Serialize()) == System.Text.Json.JsonSerializer.Serialize(world.Serialize()), "Reload changed intake gate or reservations");
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        var gateSave = world.Serialize();
        var gateReload = FactoryWorld.Deserialize(gateSave);
        Require(System.Text.Json.JsonSerializer.Serialize(gateReload.Serialize()) == System.Text.Json.JsonSerializer.Serialize(gateSave),
            "Reload changed intake gate cursor while cargo was in motion");
        world = gateReload;
        belt = world.At(Center)!;
        for (int tick = 0; tick < 1250; tick++)
        {
            world.AdvanceTicks(1);
            foreach (var delivery in world.Serialize().InFlightDeliveries)
                if (delivery.ReceiverX == Center.X && delivery.ReceiverY == Center.Y && seen.Add(delivery.Sequence)) arrivals.Add(delivery.ReceiverInputPort);
        }
        Require(arrivals.SequenceEqual(Enumerable.Range(0, 30).Select(i => i % 3)),
            "Continuously stocked inlets did not wrap from the last accepted slot in 0,1,2 order");
        Require(world.Earned == 60 && belt.InputCount + belt.OutputCount == 0 && !world.HasMovingItems,
            "Shared intake stalled, lost or duplicated cargo after opening its output");
    }

    private static void ReplaceOnBudget()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money =
            MachineManager.Instance.GetInfo(BuildingKind.Belt).PlacementPrice + MachineManager.Instance.GetInfo(BuildingKind.CopperSource).PlacementPrice });
        Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.CopperSource, Vector2I.One, 0);
        var plannedCell = Center + Vector2I.Right;
        Require(world.Money == 0 && world.TryPlace(BuildingKind.Crossing, plannedCell, 0) && world.At(plannedCell) is { PendingPurchase: true }, "Unfunded crossing did not reserve empty ground");
        Require(world.CanPlace(BuildingKind.Crossing, Center, 1, 2) && world.TryPlace(BuildingKind.Crossing, Center, 1, 2, mirrored: true), "Could not upgrade a belt with zero funds");
        var crossing = world.At(Center)!;
        Require(crossing.Kind == BuildingKind.Crossing && crossing.Mirrored && crossing.Rotation == 1 && crossing.Definition.Variant == 2 && world.Money == 0, "Free upgrade changed the selected layout or balance");
        Require(world.TryRemove(Vector2I.One) && world.Money == 15 && world.At(plannedCell) is { PendingPurchase: false }, "Ten wood should fund the reserved crossing for ¥5");
    }

    private static void Crossing(int variant, int rotation)
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 120 });
        var cross = Place(world, BuildingKind.Crossing, Center, rotation, variant);
        int route = variant % 3;
        int bIn = route == 2 ? 0 : 1;
        int aOut = route == 0 ? 0 : 3;
        int bOut = route == 0 ? 3 : route == 1 ? 0 : 1;
        Vector2I Side(int side) => Directions[(side + rotation) & 3];
        Place(world, BuildingKind.CopperSource, Center + Side(2), rotation);
        Place(world, BuildingKind.IronSource, Center + Side(bIn), (bIn + rotation + 2) & 3);
        var cutter = Place(world, BuildingKind.Furnace, Center + Side(aOut), (aOut + rotation) & 3);
        var furnace = Place(world, BuildingKind.Furnace, Center + Side(bOut), (bOut + rotation) & 3, recipe: RecipeManager.IronSmeltingId);
        int half = cross.Definition.HalfTransferTicks;
        world.AdvanceTicks(1 + half);
        Require(cross.InputCount == 0 && cross.TryGetJunctionMotion(0, world.CurrentTick, 0, out var movingA, out _) &&
            movingA.Id == ItemManager.CopperOreId && cross.TryGetJunctionMotion(1, world.CurrentTick, 0, out var movingB, out _) &&
            movingB.Id == ItemManager.IronOreId, "Crossing did not launch both lanes independently");
        world.AdvanceTicks(half);
        Require(world.TryGetDelivery(cross, 0, out var a, out _) && a.Id == ItemManager.CopperOreId &&
                world.TryGetDelivery(cross, 1, out var b, out _) && b.Id == ItemManager.IronOreId,
            $"Wrong dispatch at crossing variant {variant}, rotation {rotation}");
        world.AdvanceTicks(half);
        Require(cutter.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId && furnace.GetInputSlot(0).Item?.Id == ItemManager.IronOreId,
            "Crossing swapped machine inputs");
    }

    private static void CycleLoadedCrossing()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
        Require(world.TryPlace(BuildingKind.Crossing, Center, 1, 3, mirrored: true), "Could not place tier-two crossing");
        var cross = world.At(Center)!;
        var oldExit = Place(world, BuildingKind.Warehouse, cross.OutputPorts[0].Opposite.Cell, 0);
        var newExit = Place(world, BuildingKind.Warehouse, cross.OutputPorts[1].Opposite.Cell, 0);
        var copper = ItemManager.Instance.Create(ItemManager.CopperOreId, 1);
        var iron = ItemManager.Instance.Create(ItemManager.IronOreId);
        Require(world.PutStock(new(cross, cross, StockArea.Input, 1), iron, 1) == 1, "Could not prime crossing motion");
        int half = cross.Definition.HalfTransferTicks;
        world.AdvanceTicks(half);
        Require(world.PutStock(new(cross, cross, StockArea.Output, 0), copper, 1) == 1 &&
            world.PutStock(new(cross, cross, StockArea.Input, 1), iron, 1) == 1, "Could not stage crossing cargo");
        var inlet = cross.InputPorts[0].Opposite;
        var sender = Place(world, BuildingKind.Belt, inlet.Cell, Array.IndexOf(Directions, inlet.Facing), 1);
        Require(world.PutStock(new(sender, sender, StockArea.Output, 0), iron, 1) == 1, "Could not stage incoming shipment");
        world.AdvanceTicks(1);
        Require(world.TryGetDelivery(cross, 0, out _, out _) && world.TryGetDelivery(sender, 0, out _, out _) &&
            cross.TryGetJunctionMotion(1, world.CurrentTick, 0, out _, out _), "Missing crossing shipment or lane motion");
        world.SetBuildingPower(cross, false);
        cross.TryGetJunctionMotion(1, world.CurrentTick, 0, out _, out float progress);
        Require(world.TryCycleCrossingRoute(cross) && world.At(Center) == cross && cross.Definition.Variant == 4 &&
            cross.OutputPorts[0].Opposite.Cell == newExit.Cell && !world.TryGetDelivery(cross, 0, out _, out _) &&
            world.TryGetDelivery(sender, 0, out _, out _) && oldExit.InputSlots.All(slot => slot.Reserved == 0),
            "Route switch kept a stale shipment/reservation or cancelled an unchanged inlet");
        world = FactoryWorld.Deserialize(world.Serialize());
        cross = world.At(Center)!;
        Require(cross.Definition.Variant == 4 && cross.Mirrored && cross.Rotation == 1 && !cross.PoweredOn &&
            cross.CrossingOutputSlots[0]?.PackingLevel == 1 && cross.CrossingInputSlots[1]?.Id == iron.Id &&
            cross.TryGetJunctionMotion(1, world.CurrentTick, 0, out var moving, out float restored) && moving.Id == iron.Id && restored == progress &&
            world.TryGetDelivery(world.At(sender.Cell)!, 0, out _, out _), "Reload lost crossing configuration, motion or cargo");
        world.SetBuildingPower(cross, true);
        world.AdvanceTicks(half - 1);
        Require(!world.TryGetDelivery(cross, 0, out _, out _), "Route switch reset the outlet cooldown");
        world.AdvanceTicks(half * 6);
        oldExit = world.At(oldExit.Cell)!;
        newExit = world.At(newExit.Cell)!;
        Require(oldExit.InputCount == 2 && oldExit.InputSlots.Any(slot => slot.Item?.Id == iron.Id && slot.Count == 2) &&
            newExit.InputCount == 2 && newExit.InputSlots.Any(slot => slot.Item?.Id == copper.Id && slot.Item.PackingLevel == 1 && slot.Count == 1),
            "Changed exits lost, duplicated or misrouted cargo");
        Require(world.TryCycleCrossingRoute(cross) && cross.Definition.Variant == 5 &&
            world.TryCycleCrossingRoute(cross) && cross.Definition.Variant == 3, "Route wrap changed the tier");
    }

    private static void CycleBlueprintCrossing()
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var cross = Place(world, BuildingKind.Crossing, new(1, 1), 0);
        foreach (var port in cross.InputPorts)
            Place(world, BuildingKind.Belt, port.Opposite.Cell, Array.IndexOf(Directions, -port.Facing));
        foreach (var port in cross.OutputPorts)
            Place(world, BuildingKind.Belt, port.Opposite.Cell, Array.IndexOf(Directions, port.Facing));
        var preview = new BlueprintPreview(world, 1);
        Require(preview.TrySetInput(0, ItemManager.CopperOreId) && world.TryCycleCrossingRoute(cross), "Could not cycle preview crossing");
        var compiled = BlueprintCompiler.Compile(world, 1, _ => null);
        Require(compiled.Ok, compiled.Message);
        var device = new BoxRuntime(compiled.Compiled).Devices["1,1"];
        Require(device.Definition.Variant == 1 && device.OutputPorts.SequenceEqual(cross.OutputPorts), "Compile lost the rerouted crossing");
        var exit = world.At(cross.OutputPorts[0].Opposite.Cell)!;
        bool dispatched = false;
        for (int tick = 0; tick < 10 * cross.Definition.TransferTicks && !dispatched; tick++)
        {
            preview.AdvanceTicks(1);
            dispatched = world.TryGetDelivery(exit, 0, out var item, out _) && item.Id == ItemManager.CopperOreId;
        }
        Require(dispatched, "Workbench preview did not dispatch through the changed exit");

        var edgeWorld = new FactoryWorld(3, 3, freeBuild: true);
        var edge = Place(edgeWorld, BuildingKind.Crossing, new(2, 1), 0, 2);
        var edgePreview = new BlueprintPreview(edgeWorld, 1);
        var iron = ItemManager.Instance.Create(ItemManager.IronOreId);
        Require(edge.PutStock(StockArea.Input, 0, iron, 1, edgeWorld.CurrentTick) == 1 &&
            edgePreview.TrySetInput(2, ItemManager.CopperOreId), "Could not prime boundary crossing");
        edgePreview.AdvanceTicks(1);
        var feeder = edgePreview.FeederBelts[2]!;
        Require(edgeWorld.TryGetDelivery(feeder, 0, out _, out _) && edgeWorld.TryCycleCrossingRoute(edge) &&
            !edgeWorld.TryGetDelivery(feeder, 0, out _, out _) && feeder.DisplayOutput()?.Id == ItemManager.CopperOreId &&
            !edgePreview.Playing && edge.CrossingInputSlots[0]?.Id == iron.Id,
            "Closing the last preview inlet lost crossing stock or left its external shipment active");
    }

    private static void BlockedCrossing()
    {
        var world = new FactoryWorld();
        var cross = Place(world, BuildingKind.Crossing, Center, 0);
        var source = Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        Place(world, BuildingKind.IronSource, Center + Vector2I.Down, 3);
        Place(world, BuildingKind.Market, Center + Vector2I.Up, 3);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.AdvanceTicks(1 + cross.Definition.HalfTransferTicks);
        world.TryRemove(Center + Vector2I.Right); // The internal movement must still reach the now disconnected exit.
		world.AdvanceTicks(10 * cross.Definition.TransferTicks);
		Require(world.Earned == 20 && cross.CrossingOutputSlots[0]?.Id == ItemManager.CopperOreId &&
				source.RemainingStock == 8 && cross.CrossingInputSlots[0]?.Id == ItemManager.CopperOreId,
			$"Blocked crossing state: earned={world.Earned}, output={cross.CrossingOutputSlots[0]?.Id}, stock={source.RemainingStock}, input={cross.CrossingInputSlots[0]?.Id}");
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.AdvanceTicks((source.RemainingStock + cross.InputCount + cross.OutputCount) * cross.Definition.TransferTicks);
        Require(world.Earned == 40, $"Reconnected crossing duplicated or discarded cargo: income={world.Earned}");
    }

    private static void RoundRobin()
    {
        var world = new FactoryWorld();
        var splitter = Place(world, BuildingKind.Splitter, Center, 1);
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Up, 1);
        for (int port = 2; port >= 0; port--)
        {
            var facing = splitter.OutputPorts[port].Facing;
            Place(world, BuildingKind.Market, Center + facing, Array.IndexOf(Directions, facing));
        }
        var seen = new HashSet<long>();
        var ports = new List<int>();
        for (int tick = 0; tick < 10 * splitter.Definition.TransferTicks; tick++)
        {
            world.AdvanceTicks(1);
            foreach (var shipment in world.Serialize().InFlightDeliveries)
                if (shipment.SenderX == Center.X && shipment.SenderY == Center.Y && seen.Add(shipment.Sequence)) ports.Add(shipment.SenderPort);
        }
        Require(ports.SequenceEqual(Enumerable.Range(0, 10).Select(n => n % 3)) && world.Earned == 20,
            "Concurrent outputs lost round-robin order or duplicated a sale");
    }

    private static void SplitterPortStaging()
    {
        var world = StockedWarehouse();
        var splitter = Place(world, BuildingKind.Splitter, Center, 0);
        for (int port = 0; port < 3; port++)
        {
            var facing = splitter.OutputPorts[port].Facing;
            Place(world, BuildingKind.Belt, Center + facing, Array.IndexOf(Directions, facing));
        }
        int half = splitter.Definition.HalfTransferTicks;
        world.AdvanceTicks(1);
        for (int port = 0; port < 3; port++)
        {
            world.AdvanceTicks(half);
            Require(splitter.OutputCount == port && splitter.TryGetJunctionMotion(port, world.CurrentTick, 0, out var item, out float progress) &&
                item.Id == ItemManager.CopperOreId && progress == 0, $"Item {port + 1} did not claim the next connected exit");
            Require(world.TryRemove(Center + splitter.OutputPorts[port].Facing), "Could not disconnect the committed route");
        }
        world = FactoryWorld.Deserialize(world.Serialize());
        splitter = world.At(Center)!;
        world.AdvanceTicks(half);
        var source = world.At(Center + Vector2I.Left)!;
        Credits unitValue = ItemManager.Instance.Create(ItemManager.CopperOreId).LiquidationValue;
        Require(Enumerable.Range(0, 3).All(port => splitter.GetOutputSlot(port).Item?.Id == ItemManager.CopperOreId) &&
            splitter.InputCount == 1 && splitter.StoredItemValue == unitValue * 4 && source.StoredItemValue + splitter.StoredItemValue == unitValue * 100 &&
            !world.HasMovingItems, "Disconnect and reload rerouted, lost or duplicated the four committed items");
        Require(world.TryTakeStock(new(splitter, splitter, StockArea.Output, 1), ItemManager.CopperOreId, 0).Count == 1 &&
            splitter.GetOutputSlot(1).Item == null && splitter.OutputCount == 2 && splitter.InputCount == 1,
            "Taking a splitter output removed the wrong item");
    }

    private static void ReopenedSplitters()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Left * 2, 0);
        var upstream = Place(world, BuildingKind.Splitter, Center + Vector2I.Left, 0);
        var downstream = Place(world, BuildingKind.Splitter, Center, 0);
        upstream.PriorityOutputPort = 0;
        world.AdvanceTicks(80);
        // Both splitters are holding cargo. New demand opens the chain at the same deadline.
        Place(world, BuildingKind.Market, upstream.Cell + Vector2I.Up, 3);
        Place(world, BuildingKind.Market, downstream.Cell + Vector2I.Right, 0);
        world.AdvanceTicks(1);
        Require(downstream.TryGetJunctionMotion(0, world.CurrentTick, 0, out _, out _) &&
            upstream.TryGetJunctionMotion(0, world.CurrentTick, 0, out _, out _),
            "Upstream splitter bypassed its preferred route while the downstream splitter was opening it");
    }

    private static void SaturatedPriority()
    {
        var world = new FactoryWorld();
        var splitter = Place(world, BuildingKind.Splitter, Center, 0);
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        var deadEnd = Place(world, BuildingKind.Belt, Center + Vector2I.Down, 1);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Up, 3);
        splitter.PriorityOutputPort = 1;
        world.AdvanceTicks(1 + splitter.Definition.HalfTransferTicks);
        Require(splitter.TryGetJunctionMotion(1, world.CurrentTick, 0, out _, out _), "First item skipped an empty priority belt");
        var seen = new HashSet<long>();
        var fallbacks = new List<int>();
        for (int tick = 0; tick < 500; tick++)
        {
            world.AdvanceTicks(1);
            foreach (var delivery in world.Serialize().InFlightDeliveries)
                if (delivery.SenderX == Center.X && delivery.SenderY == Center.Y &&
                    delivery.SenderPort != 1 && seen.Add(delivery.Sequence)) fallbacks.Add(delivery.SenderPort);
        }
        Require(fallbacks.Count > 0, "Blocked priority never used a fallback");
        for (int i = 1; i < fallbacks.Count; i++)
            Require(fallbacks[i] != fallbacks[i - 1], "Fallback outputs did not alternate");
        Require(deadEnd.OutputCount == 1 && splitter.GetOutputSlot(1).Item?.Id == ItemManager.CopperOreId &&
            world.Earned / 2 + deadEnd.InputCount + deadEnd.OutputCount + splitter.OutputCount == 10,
            "Backpressure lost cargo across the belt and splitter buffers");
    }

    private static void SplitterPriority()
    {
        var world = new FactoryWorld();
        var splitter = Place(world, BuildingKind.Splitter, Center, 0);
        int initialStock = Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0).RemainingStock;
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        var preferred = Place(world, BuildingKind.Furnace, Center + Vector2I.Down, 1);
        splitter.PriorityOutputPort = 1;
        world.AdvanceTicks(1 + 3 * splitter.Definition.HalfTransferTicks);
        Require(world.Earned == 0 && preferred.InputCount > 0 && preferred.IsProducing,
            "Fallback used while preferred machine was open, or preferred input was not processed");
        world.TryRemove(preferred.Cell);
        var blocked = Place(world, BuildingKind.Furnace, preferred.Cell, 1, recipe: RecipeManager.IronSmeltingId);
        Credits beforeFallback = world.Earned;
        for (int i = 0; i < 2 * splitter.Definition.TransferTicks && world.Earned == beforeFallback; i++) world.AdvanceTicks(1);
        Require(!blocked.IsProducing && world.Earned > beforeFallback, "Rejected item did not fall back");
        world.TryRemove(blocked.Cell);
        preferred = Place(world, BuildingKind.Furnace, preferred.Cell, 1);
        bool preferredResumed = false;
        for (int i = 0; i < 400; i++)
        {
            world.AdvanceTicks(1);
            preferredResumed |= splitter.TryGetJunctionMotion(1, world.CurrentTick, 0, out _, out float progress) && progress == 0;
        }
        Require(preferredResumed && preferred.Machine!.OutputCount == preferred.Machine.OutputCapacity &&
            preferred.InputCount + preferred.Machine.OutputCount + world.Earned / 2 == initialStock,
            $"Preference did not recover: input={preferred.InputCount}, output={preferred.Machine!.OutputCount}, sold={world.Earned}");
    }

    private static void SplitterControls()
    {
        for (int rotation = 0; rotation < 4; rotation++)
        {
            var world = new FactoryWorld();
            var splitter = Place(world, BuildingKind.Splitter, Center, rotation);
            Place(world, BuildingKind.CopperSource, Center - Directions[rotation], rotation);
            for (int port = 0; port < splitter.OutputPorts.Count; port++)
            {
                var facing = splitter.OutputPorts[port].Facing;
                Place(world, BuildingKind.Market, Center + facing, Array.IndexOf(Directions, facing));
            }
            splitter.PriorityOutputPort = 0;
            splitter.SetOutputEnabled(0, false);
            string[] ores = [ItemManager.CopperIngotId, ItemManager.IronOreId];
            splitter.SetOutputAllowlist(1, ores);
            splitter.SetOutputAllowlist(2, [ItemManager.CopperIngotId, ItemManager.CopperOreId]);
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
            world.AdvanceTicks(1 + splitter.Definition.HalfTransferTicks);
            Require(splitter.TryGetJunctionMotion(2, world.CurrentTick, 0, out var item, out _) && item.Id == ItemManager.CopperOreId,
                $"Disabled or filtered splitter output received cargo at rotation {rotation}");
            splitter.SetOutputEnabled(0, true);
            world.AdvanceTicks(splitter.Definition.HalfTransferTicks);
            Require(splitter.TryGetJunctionMotion(0, world.CurrentTick, 0, out _, out _), "Re-enabled priority output did not resume");
        }
    }

    private static void LogisticsOnlyBelt()
    {
        var world = new FactoryWorld();
        Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        var belt = Place(world, BuildingKind.Belt, Center, 0);
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        belt.LogisticsInputOnly = true;
        Require(PlacedBuilding.Deserialize(belt.Serialize()).LogisticsInputOnly, "Belt setting did not survive serialization");
        world.AdvanceTicks(3 * BuildingManager.TicksPerSecond);
        Require(belt.InputCount == 0 && belt.OutputCount == 0 && world.Earned == 0,
            "Logistics-only belt accepted a direct source");
        belt.LogisticsInputOnly = false;
        world.AdvanceTicks(5 * BuildingManager.TicksPerSecond);
        Require(world.Earned > 0, "Reopened belt did not accept its source");

        var chain = new FactoryWorld();
        Place(chain, BuildingKind.CopperSource, new Vector2I(0, 2), 0);
        Place(chain, BuildingKind.Belt, new Vector2I(1, 2), 0);
        var restricted = Place(chain, BuildingKind.Belt, Center, 0);
        restricted.LogisticsInputOnly = true;
        Place(chain, BuildingKind.Market, Center + Vector2I.Right, 0);
        chain.AdvanceTicks(200);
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
        var source = Place(world, BuildingKind.CopperSource, Center + Vector2I.Left, 0);
        var box = Place(world, BuildingKind.BoxLv1, Center, 0);
        Require(world.AssignBoxBlueprint(box, blueprint), "Could not assign transport blueprint");
        Place(world, BuildingKind.Market, Center + Vector2I.Right, 0);
        world.AdvanceTicks(3 * BuildingManager.TicksPerSecond);
        Require(world.Earned == 0 && box.InputCount == 0, "Box boundary admitted a direct physical source");
        Require(world.TryRemove(source.Cell), "Could not replace box source");
        Place(world, BuildingKind.CopperSource, new Vector2I(0, 2), 0);
        Place(world, BuildingKind.Belt, new Vector2I(1, 2), 0);
        world.AdvanceTicks(300);
        Require(world.Earned > 0, "Box boundary lost valid logistics hops");
    }
}
