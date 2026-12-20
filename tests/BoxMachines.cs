#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class BoxMachines : Node
{
    private static int CopperIngotValue => ItemManager.Instance.GetInfo(ItemManager.CopperIngotId).Value;

    public override async void _Ready()
    {
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        try
        {
            ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
            for (int tier = 1; tier < 3; tier++) MachineManager.Instance.SetUnlocked(BuildingKind.Belt, tier, true);
			AdmissionOverrides();
            TransportGraphSnapshot();
            EntryDelays();
            JunctionEntryDelay();
            ExitDelays();
            ExitRouteIsolation();
            FilteredBoxRoutes();
            LogisticsContentionWarnings();
            DiagnosticRegistration();
            ExpandedComparison();
            SplitterBackpressure();
            CrossingAndEmptyLoop();
            NestedRoundTrip();
            NestingDepthLimits();
            LegacyBoxMigration();
            RevisionRebind();
            PreEngineTransportRevision();
            CopperPlateTransportRevision();
            PackerCatalogRevision(beforeIris: true);
            PackerCatalogRevision(beforeIris: false);
            InventorySettlement();
            InstallationPricing();
            WarehouseRoundTrip();
            TradesAndRoundTrip();
            ExposedProcessingEnds();
            InternalPipelineCooldown(ItemManager.CopperIngotId, "copper_wire", 2);
            InternalPipelineCooldown(ItemManager.IronIngotId, "iron_plate", 1);
            ForwardAndReverseComponents();
            SplitInletCoreBinding();
            await MixedAssemblyFeeds();
            SerialProduction();
            IncompatibleStagesDoNotShareCore();
            SelectedFurnaceRoutes();
            ParallelProduction();
            BoxedResearch();
            GD.Print("Box machines: boundary timing, one-sided processing, port-to-core bindings, expanded-line parity, split routes and backpressure, nested saves, trade, research, and independent cores passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void TransportGraphSnapshot()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Furnace, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var blueprint = Compile(layout, "graph-snapshot");
        var data = blueprint.Compiled;
        var graph = data.TransportGraph;
        var entry = graph.RoutesForPort(0, input: true).Single();
        var exit = graph.RoutesForPort(2, input: false).Single();
		Require(graph.RoutesBetween(0, entry.CoreId, input: true).Single().ResourceId == ItemManager.CopperOreId &&
			graph.RoutesForCore(exit.CoreId, input: false).Single().ResourceId == ItemManager.CopperIngotId &&
			graph.RoutesForPort(0, input: false).Count == 0 && graph.RoutesForPort(2, input: true).Count == 0,
			"Sparse graph mixed resource routes or boundary direction");
        string saved = JsonSerializer.Serialize(data);
        var restored = JsonSerializer.Deserialize<CompiledBoxData>(saved)!.TransportGraph;
        Require(restored.EntryRoutes.Single().ResourceId == ItemManager.CopperOreId &&
            restored.ExitRoutes.Single().ResourceId == ItemManager.CopperIngotId && restored.OutgoingHops.Count == 2,
            "A deserialized blueprint did not rebuild its typed transport matrix");

        // Once published, graph routing must not retain mutable DTO lists or read those lists
        // during topology construction. The mutated DTO is deliberately not saved or recompiled.
        data.Inputs.Single().ResourceIds.Clear();
        data.Outputs.Single().ResourceIds.Clear();
        data.Edges.Clear();
        data.EntryRoutes.Clear();
        data.ExitRoutes.Clear();
        var world = new FactoryWorld(4, 3, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 0, 1);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Require(world.AssignBoxBlueprint(box, blueprint), "Could not install the graph-backed box");
        Place(world, BuildingKind.Market, 2, 1);
        int arrival = 1 + entry.DelayTicks;
        var stage = box.Box!.Devices[entry.StageId];
        world.AdvanceTicks(arrival - 1);
        Require(!stage.IsProducing && stage.InputCount == 0, "Graph transport bypassed a physical hop");
        world.AdvanceTicks(1);
        Require(stage.IsProducing && stage.ProcessingElapsedTicks == 0,
            "Dispatch did not follow immutable graph adjacency at the physical arrival deadline");
        world.AdvanceTicks(200);
        Require(world.Earned > 0, "Graph-backed boundary output failed to deliver production");

        var live = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100, Inventory = ResearchSystem.EngineBag(1) });
        var liveBox = Place(live, BuildingKind.BoxLv1, 1, 1);
        Require(live.AssignBoxBlueprint(liveBox, blueprint), "Could not install transfer fixture");
        var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
        var packed = ItemManager.Instance.Create(ore.Id, 1);
        var inlet = liveBox.ResolveMachinePort(0, input: true)!;
        Require(live.FeedMachine(liveBox, ItemManager.Instance.Create(ItemManager.IronOreId), 1) == 0 &&
            live.FeedMachine(liveBox, packed, 10) == 1 && inlet.Device.InputCount == 1,
            "Box feed bypassed its boundary filter or the physical entry belt");
        var location = new StockLocation(liveBox, inlet.Device, StockArea.Input, inlet.Device.DirectionalPort(inlet.Port));
        Require(live.TryTakeStock(location, ore.Id, 1).Item?.PackingLevel == 1 && live.PutStock(location, ore, 1) == 1 &&
            live.AssignBoxBlueprint(liveBox, null) && live.TryTakeStock(location, ore.Id, 0).Count == 0 &&
            live.PutStock(location, ore, 1) == 0, "Transfer failed to bind to the current box instance");
    }

    private static void EntryDelays()
    {
        foreach (int tier in new[] { 0, 1, 2, 3 }) // 3 mixes all tiers along the route.
        foreach (int hops in new[] { 0, 1, 3 })
        {
            int level = hops == 3 ? 2 : 1;
            int size = BoxGeometry.InteriorSize(level);
            var layout = new FactoryWorld(size, size, freeBuild: true);
            int inletDelay = 0;
            for (int x = 0; x < size; x++)
            {
                int variant = tier == 3 ? x % 3 : tier;
                Require(layout.TryPlace(x == hops ? BuildingKind.Furnace : BuildingKind.Belt, new(x, 1), 0,
                    x == hops ? 0 : variant), "Could not place tiered inlet");
                if (x == hops) Require(layout.At(new(x, 1))!.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not configure processor");
                int ticks = variant switch { 0 => 20, 1 => 10, _ => 4 };
                if (x < hops) inletDelay += ticks + (x == 0 ? ticks / 2 : 0);
            }
            var blueprint = Compile(layout, $"latency-{hops}", level);
            var route = blueprint.Compiled.EntryRoutes.Single();
            Require(route.PortIndex == 0 && route.SlotIndex == 0 && route.ResourceId == ItemManager.CopperOreId &&
                route.TransportUnits == hops && route.DelayTicks == inletDelay, $"Wrong compiled inlet for {hops} hops at tier {tier}");

            var world = new FactoryWorld(5, 5, freeBuild: true);
            Place(world, BuildingKind.CopperSource, 0, 1);
            var outer = Place(world, level == 1 ? BuildingKind.BoxLv1 : BuildingKind.BoxLv2, 1, 1);
            world.AssignBoxBlueprint(outer, blueprint);
            var stage = outer.Box!.Devices[route.StageId];
            int arrival = 1 + (hops == 0 ? 1 : inletDelay);
            world.AdvanceTicks(arrival - 1);
            Require(!outer.IsProducing, "Internal transport before the first job must not signal production");
            Require(!stage.IsProducing && stage.InputCount == 0, $"{hops} hops arrived before their deadline");
            world.AdvanceTicks(1);
            Require(stage.IsProducing && stage.InputCount == 1 && stage.ProcessingElapsedTicks == 0,
                $"{hops} hops did not enter and start at the deadline");
        }
    }

    private static void JunctionEntryDelay()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Splitter, 0, 1);
        Require(layout.TryPlace(BuildingKind.Belt, new(1, 1), 0, 2), "Could not place fast junction feeder");
        Place(layout, BuildingKind.Crossing, 2, 1);
        Place(layout, BuildingKind.Furnace, 3, 1);
        Place(layout, BuildingKind.Belt, 4, 1);
        var result = BlueprintCompiler.Compile(layout, 2, _ => null);
        Require(result.Ok, result.Message);
        var restored = JsonSerializer.Deserialize<CompiledBoxData>(JsonSerializer.Serialize(result.Compiled))!;
        // Inlet → splitter center (10), splitter → fast belt center (10+10),
        // belt → slow crossing center (2+10), crossing → furnace (10+10).
        foreach (var data in new[] { result.Compiled, restored })
            Require(data.TransportGraph.EntryRoutes.Single(route => route.PortIndex == 0).DelayTicks == 62,
                "Junction inlet route must count each edge-to-center leg exactly once, including after reload");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 0, 1);
        var box = Place(world, BuildingKind.BoxLv2, 1, 1);
        var blueprint = new BoxBlueprint { Id = "junction-entry", Level = 2, Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = restored };
        Require(world.AssignBoxBlueprint(box, blueprint), "Could not install junction entry fixture");
        var stage = box.Box!.Devices["3,1"];
        world.AdvanceTicks(62); // First dispatch is at tick 1.
        Require(!stage.IsProducing && stage.InputCount == 0, "Physical route beat the compiled junction deadline");
        world.AdvanceTicks(1);
        Require(stage.IsProducing && stage.ProcessingElapsedTicks == 0, "Physical route missed the compiled junction deadline");
    }

    private static void ExitDelays()
    {
        foreach (int tier in new[] { 0, 1, 2, 3 })
        foreach (int hops in new[] { 0, 1, 3 })
        {
            int level = hops == 3 ? 2 : 1;
            int size = BoxGeometry.InteriorSize(level);
            int stageX = size - 1 - hops;
            var layout = new FactoryWorld(size, size, freeBuild: true);
            int inletDelay = 0;
            int outletDelay = 0;
            for (int x = 0; x < size; x++)
            {
                int variant = tier == 3 ? x % 3 : tier;
                Require(layout.TryPlace(x == stageX ? BuildingKind.Furnace : BuildingKind.Belt, new(x, 1), 0,
                    x == stageX ? 0 : variant), "Could not place tiered outlet");
                if (x == stageX) Require(layout.At(new(x, 1))!.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not configure processor");
                int ticks = variant switch { 0 => 20, 1 => 10, _ => 4 };
                if (x < stageX) inletDelay += ticks + (x == 0 ? ticks / 2 : 0);
                if (x > stageX) outletDelay += ticks + (x == stageX + 1 ? ticks / 2 : 0) - (x == size - 1 ? ticks / 2 : 0);
            }
            var blueprint = Compile(layout, $"exit-latency-{hops}", level);

            var world = new FactoryWorld(5, 5, freeBuild: true);
            Place(world, BuildingKind.CopperSource, 0, 1);
            var box = Place(world, level == 1 ? BuildingKind.BoxLv1 : BuildingKind.BoxLv2, 1, 1);
            world.AssignBoxBlueprint(box, blueprint);
            Place(world, BuildingKind.Market, 1 + level, 1);
            var core = box.Box!.Cores.Single();
            var route = core.ExitRoutes.Single();
            Require(route.PortIndex == 2 * level && route.CoreId == core.Id && route.StageId == $"{stageX},1" &&
                route.SlotIndex == 0 && route.ResourceId == ItemManager.CopperIngotId && route.TransportUnits == hops &&
                route.DelayTicks == outletDelay,
                $"Wrong compiled outlet for {hops} hops");

            int finished = 1 + (stageX == 0 ? 1 : inletDelay) + RecipeManager.Instance.GetInfo(RecipeManager.CopperSmeltingId).DurationTicks;
            int boundary = finished + route.DelayTicks;
            world.AdvanceTicks(boundary - 1);
            Require(!world.TryGetDelivery(box, route.PortIndex, out _, out _), $"{hops}-hop outlet sent before its deadline");
            world.AdvanceTicks(1);
            Require(world.TryGetDelivery(box, route.PortIndex, out var item, out _) && item.Id == ItemManager.CopperIngotId,
                $"{hops}-hop product did not reach the external interface at its deadline");
        }
    }

    private static void ExitRouteIsolation()
    {
        var split = new FactoryWorld(3, 3, freeBuild: true);
        Place(split, BuildingKind.Furnace, 0, 1);
        Place(split, BuildingKind.Splitter, 1, 1).PriorityOutputPort = 1;
        Place(split, BuildingKind.Belt, 2, 1);
        Place(split, BuildingKind.Belt, 1, 2, rotation: 1);
        Place(split, BuildingKind.Market, 1, 0, rotation: 3);
        var routes = Compile(split, "split-exits").Compiled.ExitRoutes;
        Require(routes.Select(route => (route.PortIndex, route.TransportUnits, route.Edges[1].From.Port))
            .SequenceEqual(new[] { (2, 2, 0), (3, 2, 1) }), "Exit routes lost a splitter branch or included internal sales");
        Require(routes.All(route => route.DelayTicks == 40), "Machine-to-splitter receipt must use the receiving half period");

        var crossing = new FactoryWorld(3, 3, freeBuild: true);
        Place(crossing, BuildingKind.Furnace, 0, 1);
        Place(crossing, BuildingKind.Furnace, 1, 2, rotation: 3);
        Place(crossing, BuildingKind.Crossing, 1, 1);
        Place(crossing, BuildingKind.Belt, 2, 1);
        Place(crossing, BuildingKind.Belt, 1, 0, rotation: 3);
        routes = Compile(crossing, "crossed-exits").Compiled.ExitRoutes;
        Require(routes.Select(route => (route.PortIndex, route.StageId)).SequenceEqual(new[] { (1, "1,2"), (2, "0,1") }),
            "Same-item outputs crossed between independent lanes");
    }

    private static void AdmissionOverrides()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Furnace, 1, 1);
        Require(Compile(layout, "automatic").Compiled.Inputs.Single().ResourceIds.SequenceEqual([ItemManager.CopperOreId]),
            "Cutter intake did not infer wood");
        var policy = new Dictionary<int, string[]> { [0] = [ItemManager.IronOreId] };
        var compiled = BlueprintCompiler.Compile(layout, 1, null, admissionOverrides: policy);
        Require(compiled.Ok && compiled.Compiled.Inputs.Single().ResourceIds.SequenceEqual(policy[0]),
            "Explicit copper intake was intersected with the cutter's inferred wood intake");

        var nested = new FactoryWorld(3, 3, freeBuild: true);
        var child = new BoxBlueprint { Id = "explicit-copper", Compiled = compiled.Compiled, AdmissionOverrides = policy };
        Require(nested.AssignBoxBlueprint(Place(nested, BuildingKind.BoxLv1, 0, 1), child), "Could not install nested intake");
        Require(Compile(nested, "inherited").Compiled.Inputs.Single().ResourceIds.SequenceEqual(policy[0]),
            "An outer blueprint discarded its nested inlet's explicit policy");
        var blocked = BlueprintCompiler.Compile(nested, 1, null, admissionOverrides: new Dictionary<int, string[]> { [0] = [] });
        Require(blocked.Ok && blocked.Compiled.Inputs.Single().ResourceIds.Count == 0,
            "Explicit deny-all did not override the nested intake");
    }

    private static void FilteredBoxRoutes()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1).LogisticsInputOnly = true;
        var splitter = Place(layout, BuildingKind.Splitter, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Belt, 1, 2, rotation: 1);
        string[] ores = [ItemManager.CopperOreId, ItemManager.IronOreId];
        splitter.SetOutputAllowlist(0, ores);
        splitter.SetOutputEnabled(1, false);
        splitter.PriorityOutputPort = 1;
        var child = Compile(layout, "restricted-junction");
        var data = child.Compiled;
        Require(!data.Edges.Any(edge => edge.From == new CompiledEndpoint("1,1", 1)) &&
            data.Edges.Single(edge => edge.From == new CompiledEndpoint("1,1", 0)).ResourceIds!.ToHashSet().SetEquals(ores),
            "A closed or filtered splitter port compiled as an unrestricted link");
        Require(data.Inputs.Single().ResourceIds.ToHashSet().SetEquals(ores) &&
            data.Outputs.Single() is { PortIndex: 2 } right && right.ResourceIds.ToHashSet().SetEquals(ores),
            "Exposed belts advertised cargo that could not traverse a filtered or closed splitter outlet");
        var runtime = new BoxRuntime(data);
        var saved = JsonSerializer.Deserialize<BoxInstanceSaveData>(JsonSerializer.Serialize(runtime.Serialize()))!;
        var resumedSplitter = new BoxRuntime(data, saved).Devices["1,1"];
        Require(resumedSplitter.GetOutputAllowlist(0)!.SequenceEqual(ores) && !resumedSplitter.IsOutputEnabled(1),
            "Compiled splitter lost an allowlist or disabled outlet on reload");

        // Connect to the native endpoint through a transformed shell. Its belt accepts
        // a splitter but not the adjacent furnace; the shell itself is neither sender.
        var parent = new FactoryWorld(5, 5, freeBuild: true);
        Place(parent, BuildingKind.Furnace, 1, 3, rotation: 3, smeltingRecipe: RecipeManager.IronSmeltingId);
        var shell = Place(parent, BuildingKind.BoxLv1, 1, 2, rotation: 3);
        Require(parent.AssignBoxBlueprint(shell, child), "Could not install a restricted child layout");
        var parentExit = Place(parent, BuildingKind.Belt, 1, 1, rotation: 3);
        Place(parent, BuildingKind.Belt, 1, 0, rotation: 3);
        Place(parent, BuildingKind.Belt, 0, 3); // Independent inlet keeps the intentionally blocked graph inspectable.
        parentExit.LogisticsInputOnly = true;
        var parentGraph = Compile(parent, "restricted-child", 2).Compiled;
        Require(!parentGraph.Edges.Any(edge => edge.From.DeviceId == "1,3" && edge.To.DeviceId.StartsWith("1,2/")) &&
            parentGraph.Edges.Any(edge => edge.From.DeviceId == "1,2/2,1" && edge.To.DeviceId == "1,1"),
            "Logistics-only policy used shell kind instead of the physical sender");
        var filtered = new FactoryWorld(3, 3, freeBuild: true);
        var edgeSplitter = Place(filtered, BuildingKind.Splitter, 2, 1, rotation: 1, mirrored: true);
        int edgePort = Enumerable.Range(0, edgeSplitter.OutputPorts.Count).Single(i => edgeSplitter.OutputPorts[i].Facing == Vector2I.Right);
        edgeSplitter.SetOutputAllowlist(edgePort, [ItemManager.IronOreId]);
        var filteredBinding = Compile(filtered, "rotated-splitter").Compiled.Outputs.Single();
        Require(filteredBinding.ResourceIds.SequenceEqual([ItemManager.IronOreId]) && filteredBinding.Endpoint.Port == edgePort,
            "A rotated splitter lost its local-port filter at the blueprint boundary");
        var legacyLayout = new BlueprintBuildingData { Kind = BuildingKind.Splitter, SplitterFilters = [null, ItemManager.CopperOreId, null] };
        var migrated = legacyLayout.Instantiate();
        Require(migrated.GetOutputAllowlist(0) == null && migrated.GetOutputAllowlist(1)!.SequenceEqual([ItemManager.CopperOreId]),
            "Legacy blueprint singleton filter was not migrated");
        edgeSplitter.SetOutputAllowlist(edgePort, []);
        Require(!BlueprintCompiler.Compile(filtered, 1, null).Ok, "An empty allowlist advertised an exterior output");
        edgeSplitter.SetOutputAllowlist(edgePort, null);
        edgeSplitter.SetOutputEnabled(edgePort, false);
        Require(!BlueprintCompiler.Compile(filtered, 1, null).Ok, "Closing the only exterior port still produced a usable blueprint");
    }

    private static void LogisticsContentionWarnings()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        var upper = Place(layout, BuildingKind.Splitter, 0, 1);
        var lower = Place(layout, BuildingKind.Splitter, 0, 3);
        Place(layout, BuildingKind.Furnace, 1, 1, smeltingRecipe: RecipeManager.IronSmeltingId);
        Place(layout, BuildingKind.Belt, 0, 2);
        Place(layout, BuildingKind.Furnace, 1, 2, smeltingRecipe: RecipeManager.IronSmeltingId);
        Place(layout, BuildingKind.Furnace, 1, 3);
        var mixed = BlueprintCompiler.Compile(layout, 2, null);
        Require(mixed.Ok && mixed.Diagnostics.Any(d => d.Severity == BlueprintDiagnosticSeverity.Warning &&
            d.Cells.Count > 0 && d.Cells[0] == new Vector2I(0, 2) && d.Cells.Contains(new Vector2I(0, 3)) && d.Cells.Contains(new Vector2I(1, 2))),
            "Wood from the second inlet could block the shared furnace belt without warning");
        var unbound = Place(layout, BuildingKind.BoxLv1, 4, 4);
        var partial = BlueprintCompiler.Compile(layout, 2, null);
        Require(!partial.Ok && partial.Compiled.Devices.Count == 0 &&
            partial.Diagnostics.Any(d => d.Severity == BlueprintDiagnosticSeverity.Warning && d.Cells.Contains(new Vector2I(0, 2))) &&
            partial.Diagnostics.Any(d => d.Severity == BlueprintDiagnosticSeverity.Error && d.Cells.SequenceEqual(new[] { unbound.Cell })),
            "An unrelated unbound box suppressed an otherwise diagnosable logistics conflict");
        Require(layout.TryRemove(unbound.Cell), "Could not remove the unbound box");
        lower.SetOutputEnabled(2, false);
        var closed = BlueprintCompiler.Compile(layout, 2, null);
        Require(closed.Ok && !closed.Diagnostics.Any(d => d.Cells.Contains(new Vector2I(0, 2))) &&
            !closed.Compiled.EntryRoutes.Any(route => route.PortIndex == 1 && route.StageId == "1,2"),
            "Closing the upper outlet did not isolate the left merge");
        lower.SetOutputEnabled(2, true);
        lower.SetOutputAllowlist(2, [ItemManager.IronOreId]);
        var sorted = BlueprintCompiler.Compile(layout, 2, null);
        Require(sorted.Ok && !sorted.Diagnostics.Any(d => d.Cells.Contains(new Vector2I(0, 2))) && sorted.Compiled.EntryRoutes
            .Where(route => route.PortIndex == 1 && route.StageId == "1,2").Select(route => route.ResourceId).SequenceEqual([ItemManager.IronOreId]),
            "A filtered ore-only branch was still treated as an unrestricted wood path");
        var recovered = Compile(layout, "sorted-furnace", level: 2);
        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 0, 2);
        var installed = Place(world, BuildingKind.BoxLv2, 1, 1);
        Require(world.AssignBoxBlueprint(installed, recovered), "Could not bind the sorted blueprint");
        world.AdvanceTicks(10 * BuildingManager.TicksPerSecond); // Feed only wood through 左2 before introducing iron through 左1.
        Require(installed.Box!.Devices["1,3"].DisplayOutput()?.Id == ItemManager.CopperIngotId &&
            installed.Box.Devices["0,2"].InputCount == 0 && installed.Box.Devices["0,2"].OutputCount == 0,
            "Wood from the second inlet still got diverted onto the shared belt");
        Place(world, BuildingKind.IronSource, 0, 1);
        world.AdvanceTicks(15 * BuildingManager.TicksPerSecond);
        Require(installed.Box.Devices["1,2"].DisplayOutput()?.Id == ItemManager.IronIngotId,
            "The lower furnace failed to receive iron after the sorted wood inlet filled");
        // Independent mirrored copy: closing the left conflict must not silence the right one.
        Place(layout, BuildingKind.Splitter, 4, 1, mirrored: true);
        Place(layout, BuildingKind.Splitter, 4, 3, mirrored: true);
        Place(layout, BuildingKind.Belt, 4, 2, mirrored: true);
        Place(layout, BuildingKind.Furnace, 3, 1, mirrored: true, smeltingRecipe: RecipeManager.IronSmeltingId);
        Place(layout, BuildingKind.Furnace, 3, 2, mirrored: true, smeltingRecipe: RecipeManager.IronSmeltingId);
        Place(layout, BuildingKind.Furnace, 3, 3, mirrored: true);
        lower.SetOutputAllowlist(2, null);
        var both = BlueprintCompiler.Compile(layout, 2, null);
        Require(both.Ok && both.Diagnostics.Count == 2 && both.Diagnostics.Any(d => d.Cells[0] == new Vector2I(0, 2)) &&
            both.Diagnostics.Any(d => d.Cells[0] == new Vector2I(4, 2)), "Separate merge hazards were missing or duplicated");
        upper.SetOutputEnabled(1, false);
        lower.SetOutputEnabled(2, false);
        Require(BlueprintCompiler.Compile(layout, 2, null).Diagnostics.Single().Cells[0] == new Vector2I(4, 2),
            "Resolving one merge did not isolate the other warning");

        var adjacent = new FactoryWorld(5, 5, freeBuild: true);
        Place(adjacent, BuildingKind.Belt, 0, 1);
        Place(adjacent, BuildingKind.Furnace, 1, 1, rotation: 1);
        Place(adjacent, BuildingKind.Belt, 1, 0, rotation: 1);
        var merge = Place(adjacent, BuildingKind.Belt, 1, 2);
        Place(adjacent, BuildingKind.Furnace, 2, 2, smeltingRecipe: RecipeManager.IronSmeltingId);
        Place(adjacent, BuildingKind.Belt, 1, 3, rotation: 3);
        Place(adjacent, BuildingKind.Belt, 0, 3);
        Require(BlueprintCompiler.Compile(adjacent, 2, null).Diagnostics.Any(d => d.Cells[0] == merge.Cell),
            "Incompatible saw outputs spilling into the furnace's logistics lane were not detected");
        merge.LogisticsInputOnly = true;
        Require(BlueprintCompiler.Compile(adjacent, 2, null).Diagnostics.Count == 0,
            "A logistics-only belt still reported spilling from a machine output");
    }

    private sealed class RejectBuyers : IBlueprintDiagnosticRule
    {
        public IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context)
        {
            foreach (var building in context.World.Buildings)
                if (building.Kind == BuildingKind.Buyer) yield return new(BlueprintDiagnosticSeverity.Error, $"Rejected buyer at {building.Cell}");
        }
    }

    private static void NestingDepthLimits()
    {
        var library = new BlueprintManager(); // Isolated library; never writes a file or replaces the autoload.
        try
        {
            var leafWorld = new FactoryWorld(3, 3, freeBuild: true);
            Place(leafWorld, BuildingKind.Belt, 0, 1);
            var leaf = Save(leafWorld, 1);
            Require(leaf.Compiled.NestingDepth == 0, "A blueprint with no loaded child box must have depth zero");
            var branch = Save(Wrap(1, leaf), 1);
            var siblings = Wrap(1, branch);
            siblings.AssignBoxBlueprint(Place(siblings, BuildingKind.BoxLv1, 2, 2), leaf);
            var basic = Save(siblings, 1);
            Require(basic.Compiled.NestingDepth == 2, "The basic limit should admit the deepest branch without adding sibling depths");
            Reject(Wrap(1, basic), 1, 3);

            var replacement = Save(leafWorld, 1);
            var edit = library.SaveFromWorld(leaf.Id, "deepen leaf", 1, Wrap(1, replacement), out _, savePath: null);
            Require(!edit.Ok && library.Get(leaf.Id) == leaf && basic.CanInstall && basic.Compiled.NestingDepth == 2 && branch.Compiled.NestingDepth == 1,
                "Editing a shared child bypassed its grandparent's limit or damaged the previous library");

            var advanced = basic;
            for (int depth = 3; depth <= 5; depth++)
            {
                advanced = Save(Wrap(2, advanced), 2);
                Require(advanced.Compiled.NestingDepth == depth, $"Wrong advanced depth at {depth}");
            }
            library.DeserializeFromJson(library.SerializeToJson());
            advanced = library.Get(advanced.Id)!;
            Require(advanced.CanInstall && advanced.Compiled.NestingDepth == 5, "Reload lost the maximum-depth blueprint");
            Reject(Wrap(2, advanced), 2, 6);
        }
        finally { library.Free(); }

        static FactoryWorld Wrap(int level, BoxBlueprint child)
        {
            int size = BoxGeometry.InteriorSize(level);
            var world = new FactoryWorld(size, size, freeBuild: true);
            Require(world.AssignBoxBlueprint(Place(world, child.BoxKind, 0, 1), child), "Could not load nested blueprint");
            return world;
        }

        BoxBlueprint Save(FactoryWorld world, int tier)
        {
            var result = library.SaveFromWorld(null, "nest", tier, world, out var saved, savePath: null);
            Require(result.Ok, result.Message);
            return saved!;
        }

        void Reject(FactoryWorld world, int tier, int depth)
        {
            var result = library.SaveFromWorld(null, "too deep", tier, world, out var saved, savePath: null);
            Require(!result.Ok && saved == null && result.Compiled.NestingDepth == depth &&
                result.Diagnostics.Any(d => d.Severity == BlueprintDiagnosticSeverity.Error && d.Cells.Contains(new Vector2I(0, 1))),
                $"Lv.{tier} did not report and reject depth {depth} at the responsible box");
        }
    }

    private static void DiagnosticRegistration()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Buyer, 0, 0);
        Place(layout, BuildingKind.Buyer, 2, 2);
        var invalid = BlueprintCompiler.Compile(layout, 1, null);
        Require(!invalid.Ok && invalid.Diagnostics.Count(d => d.Severity == BlueprintDiagnosticSeverity.Warning) == 2 &&
            invalid.Diagnostics.Count(d => d.Severity == BlueprintDiagnosticSeverity.Error) == 1,
            "Structural failure hid individual unconfigured buyer warnings");
        Place(layout, BuildingKind.Belt, 0, 1);
        var child = Compile(layout, "two-buyers");
        var parent = new FactoryWorld(5, 5, freeBuild: true);
        Require(parent.AssignBoxBlueprint(Place(parent, BuildingKind.BoxLv1, 0, 1), child), "Could not install warning-only child");
        var nested = BlueprintCompiler.Compile(parent, 2, null);
        Require(nested.Ok && nested.Diagnostics.Count == 2 && nested.Diagnostics.All(d => d.Cells.SequenceEqual(new[] { new Vector2I(0, 1) })) &&
            nested.Diagnostics.Select(d => d.Message).ToHashSet().SetEquals(new[] {
                L10n.Format("game.buyer_at_has_no_purchase_item_selected", "(-2, 1)/(-1, 1)"),
                L10n.Format("game.buyer_at_has_no_purchase_item_selected", "(-2, 1)/(1, -1)") }),
            "Nested diagnostics did not identify every instance-relative buyer location");
        var rule = new RejectBuyers();
        Require(BlueprintDiagnostics.Register(rule) && !BlueprintDiagnostics.Register(rule), "Registered the same rule twice");
        try
        {
            var blocked = BlueprintManager.Instance.SaveFromWorld(null, "rejected", 1, layout, out var saved, savePath: null);
            Require(!blocked.Ok && saved == null && blocked.Diagnostics.Count(d => d.Severity == BlueprintDiagnosticSeverity.Error) == 2 &&
                blocked.Diagnostics.Count(d => d.Severity == BlueprintDiagnosticSeverity.Warning) == 2,
                "Registered errors did not preserve all findings and gate saving");
        }
        finally { BlueprintDiagnostics.Unregister(rule); }
        Require(BlueprintCompiler.Compile(layout, 1, null).Ok, "Unregistering the error rule did not clear the save gate");
        Place(layout, BuildingKind.BoxLv1, 0, 2);
        Place(layout, BuildingKind.BoxLv1, 2, 0);
        Require(BlueprintCompiler.Compile(layout, 1, null).Diagnostics.Count(d => d.Severity == BlueprintDiagnosticSeverity.Error) == 2,
            "Multiple unbound boxes were collapsed into a single error");
    }

    private static void ExpandedComparison()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Furnace, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var blueprint = Compile(layout, "compared-line");

        var expanded = new FactoryWorld(5, 3, freeBuild: true);
        var packed = new FactoryWorld(3, 3, freeBuild: true);
        var expandedBuyer = Place(expanded, BuildingKind.Buyer, 0, 1);
        var packedBuyer = Place(packed, BuildingKind.Buyer, 0, 1);
        expandedBuyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
        packedBuyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
        var saw = Place(expanded, BuildingKind.Furnace, 1, 1);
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
                Require(saw.InputCount == MachineManager.Instance.Create(BuildingKind.Furnace).InputStackLimit, "Output blockage did not fill the processing inlet");
                Place(expanded, BuildingKind.Market, 4, 1);
                Place(packed, BuildingKind.Market, 2, 1);
            }

            expanded.AdvanceTicks(1);
            packed.AdvanceTicks(1);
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
        Require(packed.Earned > 10 * CopperIngotValue, "The line did not recover sustained sales after reconnecting");
    }

    private static void SplitterBackpressure()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Splitter, 1, 1).PriorityOutputPort = 1;
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Furnace, 1, 2, rotation: 1);
        var blueprint = Compile(layout, "split-to-saw-or-export");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.Buyer, 1, 2).SetInputSlotFilter(0, ItemManager.CopperOreId);
        var box = Place(world, BuildingKind.BoxLv1, 2, 2);
        world.AssignBoxBlueprint(box, blueprint);
        var saw = box.Box!.Devices["1,2"];
        var sorter = box.Box.Devices["1,1"];
        var inlet = box.Box.Devices["0,1"].Definition;
        world.AdvanceTicks(1 + inlet.TransferTicks + inlet.HalfTransferTicks + sorter.Definition.HalfTransferTicks);
        var shipment = world.Serialize().InFlightDeliveries.Single(d => d.SenderDevice == "1,1");
        Require(shipment.SenderPort == 1 && shipment.ReceiverDevice == "1,2" &&
            saw.GetInputSlot(0).Reserved == 1 && saw.InputCount == 0, "Preferred branch did not reserve the saw without delivering early");

        world.AdvanceTicks(800);
        Require(!world.HasMovingItems && saw.InputCount == 10 && saw.OutputCount == 1 && sorter.OutputCount == 1,
            "Fully blocked branches did not retain their cargo and propagate backpressure");
        int cursor = sorter.NextSplitterOutputPort;
        Credits balance = world.Money;
        world.AdvanceTicks(40);
        Require(sorter.NextSplitterOutputPort == cursor && world.Money == balance, "A blocked splitter consumed its turn or pulled more supply");

        Place(world, BuildingKind.Market, 3, 2);
        world.AdvanceTicks(100);
        Require(world.Earned > 0 && saw.InputCount == 10, "Blocked priority did not fall back to external wood sales");
        Place(world, BuildingKind.Market, 2, 3, rotation: 1);
        bool routedToSaw = false;
        bool exportedPlanks = false;
        for (int i = 0; i < 160 && !(routedToSaw && exportedPlanks); i++)
        {
            world.AdvanceTicks(1);
            routedToSaw |= world.TryGetDelivery(sorter, 1, out var wood, out _) && wood.Id == ItemManager.CopperOreId;
            exportedPlanks |= world.TryGetDelivery(box, 3, out var plank, out _) && plank.Id == ItemManager.CopperIngotId;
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
        Place(world, BuildingKind.CopperSource, 1, 2);
        var box = Place(world, BuildingKind.BoxLv1, 2, 2);
        world.AssignBoxBlueprint(box, blueprint);
        Require(!new GameSettingsData().ShowsProductionLight(box), "A box containing only logistics must not show a production light");
        Place(world, BuildingKind.Market, 2, 1, rotation: 3);
        world.AdvanceTicks(240);
        Require(world.Earned == 0 && !world.HasMovingItems, "Wood escaped through the crossing's unrelated output");
        Place(world, BuildingKind.Market, 3, 2);
        world.AdvanceTicks(400);
        Require(world.Earned == 20, "Reopening the correct crossing lane lost or duplicated wood");

        var withLoop = new FactoryWorld(5, 5, freeBuild: true);
        for (int x = 0; x < 5; x++) Place(withLoop, BuildingKind.Belt, x, 3);
        Place(withLoop, BuildingKind.Belt, 1, 0);
        Place(withLoop, BuildingKind.Belt, 2, 0, rotation: 1);
        Place(withLoop, BuildingKind.Belt, 2, 1, rotation: 2);
        Place(withLoop, BuildingKind.Belt, 1, 1, rotation: 3);
        var tunnel = Compile(withLoop, "empty-loop", level: 2);
        var withCargo = new FactoryWorld(5, 5, freeBuild: true);
        Place(withCargo, BuildingKind.CopperSource, 0, 2);
        withCargo.AssignBoxBlueprint(Place(withCargo, BuildingKind.BoxLv2, 1, 1), tunnel);
        Place(withCargo, BuildingKind.Market, 3, 2);
        withCargo.AdvanceTicks(800);
        Require(withCargo.Earned == 20 && !withCargo.HasMovingItems, "An empty logistics loop created or obstructed tunnel cargo");
    }

    private static void NestedRoundTrip()
    {
        var childLayout = new FactoryWorld(3, 3, freeBuild: true);
        var splitter = Place(childLayout, BuildingKind.Splitter, 1, 1);
        Place(childLayout, BuildingKind.Belt, 0, 1);
        Place(childLayout, BuildingKind.Furnace, 2, 1);
        Place(childLayout, BuildingKind.Market, 1, 2, rotation: 1);
        Place(childLayout, BuildingKind.Market, 1, 0, rotation: 3);
        var child = Compile(childLayout, "nested-child");

        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Buyer, 0, 1).SetInputSlotFilter(0, ItemManager.CopperOreId);
        layout.AssignBoxBlueprint(Place(layout, BuildingKind.BoxLv1, 1, 1), child);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Belt, 3, 1);
        Place(layout, BuildingKind.Belt, 4, 1);
        var parent = Compile(layout, "nested-parent", level: 2);
        Require(parent.Compiled.Cores.Any(core => core.StageIds.Contains("1,1/2,1")), "Nested stage did not retain its instance path");
        var exit = parent.Compiled.ExitRoutes.Single(route => route.StageId == "1,1/2,1" && route.ResourceId == ItemManager.CopperIngotId);
        Require(exit.StageId == "1,1/2,1" && exit.PortIndex == 4 && exit.TransportUnits == 3 && exit.DelayTicks == 60 &&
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
            world.AdvanceTicks(1);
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
            world.AdvanceTicks(1);
            resumed.AdvanceTicks(1);
            Require(world.Money == resumed.Money && world.Earned == resumed.Earned &&
                stage.GetInputSlot(0) == resumedStage.GetInputSlot(0) && stage.GetOutputSlot(0) == resumedStage.GetOutputSlot(0) &&
                stage.ProcessingElapsedTicks == resumedStage.ProcessingElapsedTicks &&
                junction.NextSplitterOutputPort == resumedJunction.NextSplitterOutputPort, $"Resumed nested line diverged at step {i}");
            var expected = world.Serialize().InFlightDeliveries;
            var actual = resumed.Serialize().InFlightDeliveries;
            Require(expected.Count == actual.Count, $"Resumed line changed shipment count at step {i}");
            for (int j = 0; j < expected.Count; j++)
                Require(expected[j].SenderDevice == actual[j].SenderDevice && expected[j].SenderPort == actual[j].SenderPort &&
                    expected[j].ReceiverDevice == actual[j].ReceiverDevice && expected[j].ReceiverInputPort == actual[j].ReceiverInputPort &&
                    expected[j].Item.Id == actual[j].Item.Id &&
                    expected[j].RemainingArrivalTicks == actual[j].RemainingArrivalTicks,
                    $"Restoring the nested line changed shipment order, routing or timing at step {i}");
        }
        int cycleProceeds = 2 * ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value + CopperIngotValue;
        Require(resumed.Earned >= 2 * cycleProceeds && resumed.Earned > saved.Earned, "Restored nested line did not continue trading");
    }

    private static void RevisionRebind()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Furnace, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var original = Compile(layout, "rebinding");
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var source = Place(world, BuildingKind.CopperSource, 0, 1);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Place(world, BuildingKind.Market, 2, 1);
        world.AssignBoxBlueprint(box, original);
        world.AdvanceTicks(1);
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
        world.AdvanceTicks(800);
        loaded.AdvanceTicks(800);
        Require(world.Earned == 20 && loaded.Earned == 20, "The replacement graph lost or duplicated cancelled cargo");
    }

    private static void PreEngineTransportRevision()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        for (int x = 0; x < 3; x++) Place(layout, BuildingKind.Belt, x, 1);
        var current = Compile(layout, "transport-upgrade");
        var legacy = JsonSerializer.Deserialize<BoxBlueprint>(JsonSerializer.Serialize(current))!;
        var old = legacy.Compiled;
        foreach (var port in old.Inputs.Concat(old.Outputs))
            port.ResourceIds.RemoveAll(id => id is "folding_engine" or "folding_engine_mk2" or "industrial_diamond" or "array_tuner" or
                "folding_iris" or "opposed_crystal_core" or InstallationParts.SmallEngineId);
        string legacyPayload = JsonSerializer.Serialize(new
        {
            old.Version, old.Devices, old.Edges, old.Inputs, old.Outputs, old.Cores, old.EntryRoutes,
        });
        old.Revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(legacyPayload)));
        Require(old.Revision != current.Compiled.Revision, "The legacy line needs a different admission catalog");
        var world = new FactoryWorld(5, 3, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 0, 1);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Require(world.AssignBoxBlueprint(box, legacy), "Could not start the legacy line");
        var market = Place(world, BuildingKind.Market, 2, 1);
        world.AdvanceTicks(30);
        var save = world.Serialize();
        var loaded = FactoryWorld.Deserialize(save, blueprintResolver: _ => current);
        Require(loaded.LoadWarnings.Count == 0 && loaded.HasMovingItems, "Widening the cargo catalog dropped the old box state");
        world.AdvanceTicks(400);
        loaded.AdvanceTicks(400);
        Require(world.Earned == 20 && loaded.Earned == world.Earned && loaded.At(market.Cell) != null,
            "Old cargo was lost or duplicated after loading the expanded admission catalog");
    }

    private static void CopperPlateTransportRevision()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Require(Place(layout, BuildingKind.Processor, 1, 1).TrySelectRecipe("copper_wire"), "Could not configure the wire processor");
        var blueprint = Compile(layout, "plate-revision");
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Require(world.AssignBoxBlueprint(box, blueprint) && box.Box!.Devices["1,1"].Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperIngotId)),
            "Could not seed the bound processor");
        var saved = world.Serialize();
        var binding = saved.Buildings.Single().Box!;
        binding.Definition = null;
        var data = blueprint.Compiled;
        string payload = JsonSerializer.Serialize(new { data.Version, data.Devices, data.Edges, data.Inputs, data.Outputs, data.Cores, data.EntryRoutes });
        string platePayload = payload.Replace("copper_wire", "copper_plate", StringComparison.Ordinal);
        Require(platePayload != payload, "The v19 binding must include the copper plate recipe");
        binding.Revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(platePayload)));
        var loaded = FactoryWorld.Deserialize(saved, blueprintResolver: _ => blueprint);
        Require(loaded.LoadWarnings.Count == 0 && loaded.At(box.Cell)!.Box!.Devices["1,1"].InputCount == 1,
            "Loading a v19 copper plate binding discarded the processor's ingot");
    }

    private static void PackerCatalogRevision(bool beforeIris)
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Require(layout.TryPlace(BuildingKind.Warehouse, new(0, 1), 0), "Could not place legacy transport storage");
        layout.At(new(0, 1))!.SetOutputFilter(1, ItemManager.CopperOreId);
        Require(layout.TryPlace(BuildingKind.Packer, new(2, 1), 0), "Could not place legacy transport packer");
        var current = Compile(layout, "packer-catalog-upgrade");
        static bool CargoPart(string id) => id is "opposed_crystal_core" or InstallationParts.SmallEngineId;
        bool AddedLater(string id) => CargoPart(id) || beforeIris && id == "folding_iris";
        foreach (var id in new[] { "folding_iris", "opposed_crystal_core", InstallationParts.SmallEngineId })
            Require(current.Compiled.Inputs.Any(port => port.ResourceIds.Contains(id)) &&
                current.Compiled.EntryRoutes.Any(route => route.ResourceId == id), $"Missing packer boundary admission or route for {id}");
        var legacy = JsonSerializer.Deserialize<BoxBlueprint>(JsonSerializer.Serialize(current))!;
        var old = legacy.Compiled;
        foreach (var port in old.Inputs.Concat(old.Outputs)) port.ResourceIds.RemoveAll(AddedLater);
        old.EntryRoutes.RemoveAll(route => AddedLater(route.ResourceId));
        old.Revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            old.Version, old.Devices, old.Edges, old.Inputs, old.Outputs, old.Cores, old.EntryRoutes,
        })));
        Require(old.Revision != current.Compiled.Revision, "Catalog compatibility fixture did not change the revision");
        var world = new FactoryWorld(3, 3, freeBuild: true);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Require(world.AssignBoxBlueprint(box, legacy), "Could not install old transport layout");
        Require(box.Box!.Devices["2,1"].Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId), 37),
            "Could not seed legacy packer stock");
        var saved = world.Serialize();
        saved.Buildings.Single().Box!.Definition = null;
        var loaded = FactoryWorld.Deserialize(saved, blueprintResolver: _ => current);
        var restored = loaded.At(box.Cell)!.Box!;
        Require(loaded.LoadWarnings.Count == 0 && restored.Definition.Revision == current.Compiled.Revision &&
            restored.Devices["2,1"].InputCount == 37 && loaded.Inventory.BagEngines.Total == 0 && loaded.Money == world.Money,
            "Catalog upgrade lost legacy packer state, left stale admissions or charged for reinstallation");
    }

    private static void InventorySettlement()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.CopperSource, 2, 1);
        var original = Compile(layout, "wood");
        var copy = Compile(layout, "wood-copy");
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 40, Inventory = ResearchSystem.EngineBag(1) });
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        var market = Place(world, BuildingKind.Market, 2, 1);
        Credits proceeds = 0;
        Credits marketProceeds = 0;
        world.FundsGained += (owner, value) =>
        {
            if (owner == box) proceeds += value;
            else if (owner == market) marketProceeds += value;
            else throw new InvalidOperationException("Receipt appeared over an unrelated building");
        };
        Require(world.AssignBoxBlueprint(box, original) && world.Money == 5, "Initial blueprint stock was not charged");
        world.AdvanceTicks(1);
        Require(world.HasMovingItems && world.RemovalRefund(box) == 20 && world.RemovalRefund(market) == 7,
            "In-flight wood must count exactly once, at its sender");
        var runtime = box.Box;
        world.AssignBoxBlueprint(box, original);
        Require(world.HasMovingItems && box.Box == runtime && proceeds == 0, "Re-selecting the current blueprint sold its stock");
        Place(layout, BuildingKind.CopperSource, 0, 0);
        Place(layout, BuildingKind.CopperSource, 1, 0);
        var larger = Compile(layout, "three-crates");
        Require(!world.AssignBoxBlueprint(box, larger) && world.HasMovingItems && box.Box == runtime &&
            proceeds == 0 && world.Money == 5, "An unaffordable switch altered the current shipment or balance");
        Require(world.AssignBoxBlueprint(box, copy) && box.Box != runtime && !world.HasMovingItems &&
            proceeds == 20 && world.Money == 5, "Switching between identical layouts lost or duplicated cargo");
        world.AdvanceTicks(2);
        Require(world.RemovalRefund(box) == 18 && world.RemovalRefund(market) == 7 && marketProceeds == 2,
            "The delivered wood must pay the market immediately and leave only its body refund");
        Require(world.AssignBoxBlueprint(box, null) && proceeds == 38 && world.Money == 25,
            "Clearing a blueprint did not immediately sell remaining contents");
        Require(world.TryRemove(box.Cell) && world.Money == 25 && world.Inventory.BagEngines.Total == 0, "Removing an empty box refunded its shell");
        Require(world.TryRemove(market.Cell) && world.Money == 32 && marketProceeds == 9,
            "Market demolition must refund the building without paying again for sold cargo");
    }

    private static void InstallationPricing()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Furnace, 0, 0);
        Place(layout, BuildingKind.CopperSource, 2, 0);
        var child = Compile(layout, "priced-child");
        Credits childCost = MachineManager.Instance.Create(BuildingKind.Belt).PlacementPrice * 3 +
            MachineManager.Instance.Create(BuildingKind.Furnace).PlacementPrice + MachineManager.Instance.Create(BuildingKind.CopperSource).PlacementPrice;
        Require(child.Compiled.ConnectedBuildingCount < child.Compiled.TotalBuildingCount && child.Compiled.InstallationCost == childCost,
            "The scanner omitted disconnected buildings or charged source stock twice");

        var parentLayout = new FactoryWorld(5, 5, freeBuild: true);
        var nested = Place(parentLayout, BuildingKind.BoxLv1, 0, 1);
        Require(parentLayout.AssignBoxBlueprint(nested, child), "Could not bind the nested pricing blueprint");
        for (int x = 1; x < 5; x++) Place(parentLayout, BuildingKind.Belt, x, 1);
        var parent = Compile(parentLayout, "priced-parent", level: 2);
        var preview = new FactoryWorld(freeBuild: true);
        var previewBox = Place(preview, BuildingKind.BoxLv2, 0, 0);
        Require(preview.AssignBoxBlueprint(previewBox, parent), "Could not preview nested deployment");
        var stamp = BlueprintBuildingData.Snapshot(previewBox);
        var missingChild = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 300, Inventory = ResearchSystem.EngineBag(0, 1) });
        Require(missingChild.EditPlace(stamp, Vector2I.Zero) && missingChild.At(Vector2I.Zero) is { PendingPurchase: true } &&
            missingChild.Inventory.BagEngines == new EngineStock(0, 1) && missingChild.Money == 300,
            "Nested deployment consumed partial payment without a child engine");
        Credits parentCost = childCost + MachineManager.Instance.Create(BuildingKind.Belt).PlacementPrice * 4;
        Require(parent.Compiled.InstallationCost == parentCost, "Nested installation did not charge exactly the child devices");

        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = parentCost - 1, Inventory = ResearchSystem.EngineBag(1, 1) });
        var box = Place(world, BuildingKind.BoxLv2, 1, 1);
        Require(!world.AssignBoxBlueprint(box, parent) && box.Blueprint == null && box.Box == null && world.Money == parentCost - 1,
            "An unaffordable installation changed the empty box or its balance");
        world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = parentCost, Inventory = ResearchSystem.EngineBag(1, 1) });
        box = Place(world, BuildingKind.BoxLv2, 1, 1);
        Require(world.AssignBoxBlueprint(box, parent) && box.Box != null && world.Money == 0,
            "Exact-balance installation did not charge the scanned price");
        Require(world.Inventory.BagEngines.Total == 0 && world.TryPlace(BuildingKind.BoxLv2, box.Cell, 1),
            "Nested deployment did not consume both engines or charged again for rotation");
        var runtime = box.Box;
        Require(world.AssignBoxBlueprint(box, parent) && box.Box == runtime && world.Money == 0,
            "Re-selecting an installed blueprint charged it again");
        var loaded = FactoryWorld.Deserialize(world.Serialize(), blueprintResolver: _ => parent);
        Require(loaded.Money == 0 && loaded.At(box.Cell)!.Box != null, "Loading an installed blueprint charged its price again");
        Require(world.AssignBoxBlueprint(box, null) && world.Money == 20 && world.Earned == 20,
            "Clearing an unused blueprint did not settle its source contents");
    }

    private static void LegacyBoxMigration()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Furnace, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var blueprint = Compile(layout, "legacy-saw");
        var save = new FactoryWorldSaveData
        {
            Money = 70, Earned = 8,
            Buildings =
            [
                new() { Kind = BuildingKind.CopperSource, CellX = 0, CellY = 1, RemainingStock = 7,
                    OutputBuffer = [new() { Id = ItemManager.CopperOreId }] },
                new() { Kind = BuildingKind.BoxLv1, CellX = 1, CellY = 1, BlueprintId = blueprint.Id,
                    InputBuffer = [new() { Id = ItemManager.CopperOreId }] },
                new() { Kind = BuildingKind.Market, CellX = 2, CellY = 1 }
            ],
            InFlightDeliveries =
            [
                new() { SenderX = 0, SenderY = 1, ReceiverX = 1, ReceiverY = 1,
                    RemainingArrivalSeconds = 0.25, Item = new() { Id = ItemManager.CopperOreId } }
            ]
        };
        var migrated = FactoryWorld.Deserialize(save, blueprintResolver: _ => blueprint);
        var boxCell = new Vector2I(1, 1);
        Require(migrated.LoadWarnings.Count == 1 && !migrated.HasMovingItems &&
            migrated.At(boxCell)!.Box!.Devices["0,1"].InputCount == 0 &&
            migrated.At(new Vector2I(0, 1))!.RemainingStock == 7 && migrated.Money == 70 && migrated.Earned == 8,
            "Unattributable shared stock did not reset only the affected box and cancel its delivery");
        migrated.AdvanceTicks(800);
        Require(migrated.Earned == save.Earned + 7 * CopperIngotValue, "Reset did not retain the cancelled source shipment exactly once");

        save.Buildings[1].InputBuffer.Clear();
        save.Buildings[1].Machine = new MachineState
        {
            Inputs = new() { [ItemManager.CopperOreId] = 1 },
            Jobs = [new() { RecipeId = RecipeManager.CopperSmeltingId, ElapsedSeconds = 1.5 }]
        };
        var recovered = FactoryWorld.Deserialize(save, blueprintResolver: _ => blueprint);
        var saw = recovered.At(boxCell)!.Box!.Devices["0,1"];
        Require(recovered.LoadWarnings.Count == 0 && recovered.HasMovingItems && saw.InputCount == 2 && saw.IsProducing,
            "Uniquely owned pooled inputs and the in-flight delivery were not recovered");
        recovered.AdvanceTicks(9);
        Require(saw.OutputCount == 0, "The recovered job finished ahead of its saved deadline");
        recovered.AdvanceTicks(1);
        Require(saw.InputCount == 2 && recovered.Serialize().InFlightDeliveries.Any(delivery =>
            delivery.SenderDevice == "0,1" && delivery.Item.Id == ItemManager.CopperIngotId),
            "The recovered job did not finish once at its saved deadline");
        recovered.AdvanceTicks(800);
        Require(recovered.Earned == save.Earned + 9 * CopperIngotValue, "Pooled stock, the active job, or the original source shipment was lost or duplicated");
    }

    private static void TradesAndRoundTrip()
    {
        var isolated = new FactoryWorld(3, 3, freeBuild: true);
        Place(isolated, BuildingKind.Market, 1, 1);
        Require(!BlueprintCompiler.Compile(isolated, 1, _ => null).Ok, "An enclosed machine was accepted without any boundary port");

        var purchaseLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(purchaseLayout, BuildingKind.Buyer, 2, 1).SetInputSlotFilter(0, ItemManager.CopperOreId);
        var saleLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(saleLayout, BuildingKind.Market, 0, 1);
        var buyer = Compile(purchaseLayout, "buyer");
        var seller = Compile(saleLayout, "seller");
        Require(buyer.Compiled.ActiveInputPorts.Count == 0 && buyer.Compiled.ActiveOutputPorts.SequenceEqual(new[] { 2 }),
            "An output-only buyer had incorrect ports");
        Require(seller.Compiled.ActiveOutputPorts.Count == 0 && seller.Compiled.ActiveInputPorts.SequenceEqual(new[] { 0 }),
            "An input-only seller had incorrect ports");
        var oneSidedWorld = new FactoryWorld(5, 5, freeBuild: true);
        var buyerBox = Place(oneSidedWorld, BuildingKind.BoxLv1, 1, 2);
        oneSidedWorld.AssignBoxBlueprint(buyerBox, buyer);
        Place(oneSidedWorld, BuildingKind.Market, 2, 2);
        oneSidedWorld.AdvanceTicks(1);
        Require(oneSidedWorld.Earned == 0 && oneSidedWorld.HasMovingItems, "Sale settled before the purchase arrived");
        oneSidedWorld.AdvanceTicks(1);
        Require(oneSidedWorld.Earned == 2,
            "An output-only buyer failed to sell through its active output port");

        var sellerWorld = new FactoryWorld(5, 5, freeBuild: true);
        var sellerBox = Place(sellerWorld, BuildingKind.BoxLv1, 1, 2);
        sellerWorld.AssignBoxBlueprint(sellerBox, seller);
        int stock = Place(sellerWorld, BuildingKind.CopperSource, 0, 2).RemainingStock;
        sellerWorld.AdvanceTicks(1 + stock);
        Require(sellerWorld.Earned == stock * ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value && !sellerWorld.HasMovingItems,
            "An input-only seller failed to sell each supplied item exactly once");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 1, 2), buyer);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 2, 2), seller);
        world.AdvanceTicks(1);
        var saved = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(world.Serialize()))!;
        var restored = FactoryWorld.Deserialize(saved, blueprintResolver: id => id == buyer.Id ? buyer : seller);
        Require(restored.Money == FactoryWorld.StartingMoney - 2 && restored.Earned == 0, "Purchase did not debit its recipe before completion, or double-charged at load");
        Credits receipt = 0;
        restored.FundsGained += (owner, value) =>
        {
            Require(owner == restored.At(new Vector2I(2, 2)), "Internal sale receipt was not attributed to its factory box");
            receipt += value;
        };
        Require(restored.Earned == 0 && restored.HasMovingItems, "Reload lost the shipment or sold it before arrival");
        var inFlight = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(restored.Serialize()))!;
        var resumed = FactoryWorld.Deserialize(inFlight, blueprintResolver: id => id == buyer.Id ? buyer : seller);
        restored.AdvanceTicks(1);
        resumed.AdvanceTicks(1);
        Require(restored.Earned == 2 && receipt == 2 && resumed.Earned == 2,
            "Restored buyer did not produce exactly one settled sale");
        restored.AdvanceTicks(100);
        resumed.AdvanceTicks(100);
        Require(resumed.Earned == restored.Earned && resumed.Money == restored.Money, "Save and load changed subsequent trade results");
        Require(resumed.Earned > 0, "Restored buyer never settled its completed purchases");
        var nestedLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(nestedLayout, BuildingKind.Buyer, 2, 1).SetInputSlotFilter(0, ItemManager.CopperOreId);
        var nestedBuyer = Compile(nestedLayout, "legacy-nested-buyer");
        var nestedWorld = new FactoryWorld(3, 3, freeBuild: true);
        var nestedBox = Place(nestedWorld, BuildingKind.BoxLv1, 1, 1);
        nestedWorld.AssignBoxBlueprint(nestedBox, nestedBuyer);
        nestedWorld.AdvanceTicks(1);
        var nestedSave = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(nestedWorld.Serialize()))!;
        var nestedDevice = nestedSave.Buildings.Single(building => building.Kind == BuildingKind.BoxLv1).Box!.Devices["2,1"];
        nestedDevice.Processing = null;
        nestedDevice.Machine = new MachineState
        {
            Inputs = new(),
            Outputs = new(),
            ReservedOutputs = new(),
            Jobs = new() { new MachineJobState { RecipeId = RecipeManager.PurchaseId(ItemManager.CopperOreId), ElapsedSeconds = 0.2 } },
            KeepsActiveInputs = true,
        };
        var nestedRestored = FactoryWorld.Deserialize(nestedSave, blueprintResolver: id => id == nestedBuyer.Id ? nestedBuyer : null);
        var restoredNestedBox = nestedRestored.At(nestedBox.Cell)!.Box!;
        Require(nestedRestored.LoadWarnings.Count == 0, "Legacy nested buyer job was not restored");
        nestedRestored.AdvanceTicks(1);
        Require(restoredNestedBox.Devices["2,1"].DisplayOutput()?.Id == ItemManager.CopperOreId,
            "Legacy nested buyer purchase did not complete");
    }

    private static void ExposedProcessingEnds()
    {
        var inputLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(inputLayout, BuildingKind.Furnace, 0, 1);
        var inputOnly = Compile(inputLayout, "unsunk-saw");
        Require(inputOnly.Compiled.ActiveInputPorts.SequenceEqual(new[] { 0 }) &&
            inputOnly.Compiled.ActiveOutputPorts.Count == 0 && inputOnly.Compiled.ConnectedBuildingCount == 1,
            "An inlet-only processing line without a sink was omitted");
        var entry = inputOnly.Compiled.EntryRoutes.Single();
        Require(entry.PortIndex == 0 && entry.CoreId == "0,1" && entry.StageId == "0,1" &&
            entry.ResourceId == ItemManager.CopperOreId && entry.TransportUnits == 0,
            "The unsunk saw lost its inlet-to-core route");

        var inputWorld = new FactoryWorld(4, 3, freeBuild: true);
        Place(inputWorld, BuildingKind.Buyer, 0, 1).SetInputSlotFilter(0, ItemManager.CopperOreId);
        var inputBox = Place(inputWorld, BuildingKind.BoxLv1, 1, 1);
        inputWorld.AssignBoxBlueprint(inputBox, inputOnly);
        Require(inputBox.ResolveMachinePort(0, input: true)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "0,1" }) == true &&
            inputBox.ResolveMachinePort(2, input: false) == null, "The inlet-only box exposed incorrect core bindings");
        inputWorld.AdvanceTicks(800);
        var blocked = inputBox.Box!.Devices["0,1"];
        Require(blocked.DisplayOutput()?.Id == ItemManager.CopperIngotId &&
            blocked.InputCount == MachineManager.Instance.Create(BuildingKind.Furnace).InputStackLimit && !blocked.IsProducing && inputWorld.Earned == 0,
            "An inlet-only saw failed to dispatch its input or preserve output backpressure");

        var outputLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(outputLayout, BuildingKind.Furnace, 2, 1);
        var outputOnly = Compile(outputLayout, "unfed-saw");
        Require(outputOnly.Compiled.ActiveInputPorts.Count == 0 &&
            outputOnly.Compiled.ActiveOutputPorts.SequenceEqual(new[] { 2 }) && outputOnly.Compiled.ConnectedBuildingCount == 1,
            "An outlet-only processing line without a supply was omitted");
        var exit = outputOnly.Compiled.ExitRoutes.Single();
        Require(exit.PortIndex == 2 && exit.CoreId == "2,1" && exit.StageId == "2,1" &&
            exit.ResourceId == ItemManager.CopperIngotId && exit.TransportUnits == 0,
            "The unfed saw lost its core-to-outlet route");
        var outputWorld = new FactoryWorld(4, 3, freeBuild: true);
        var outputBox = Place(outputWorld, BuildingKind.BoxLv1, 1, 1);
        outputWorld.AssignBoxBlueprint(outputBox, outputOnly);
        Place(outputWorld, BuildingKind.Market, 2, 1);
        Require(outputBox.ResolveMachinePort(2, input: false)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "2,1" }) == true &&
            outputBox.ResolveMachinePort(0, input: true) == null, "The outlet-only box exposed incorrect core bindings");
        outputWorld.AdvanceTicks(100);
        Require(outputWorld.Earned == 0 && !outputBox.Box!.Devices["2,1"].IsProducing,
            "An outlet-only saw produced without ingredients");
        outputBox.Box!.Devices["2,1"].Machine!.Restore(new ProcessingStageSaveData
        {
            Inputs = [new() { ItemId = ItemManager.CopperOreId, Count = 1 }]
        });
        outputWorld.AdvanceTicks(200);
        Require(outputWorld.Earned == CopperIngotValue && outputBox.Box!.Devices["2,1"].InputCount == 0 &&
            outputBox.Box.Devices["2,1"].OutputCount == 0, "An outlet-only saw failed to ship its existing stock exactly once");

        var standalone = Place(outputWorld, BuildingKind.Furnace, 0, 0);
        var nativeInput = standalone.ResolveMachinePort(0, input: true);
        var nativeOutput = standalone.ResolveMachinePort(0, input: false);
        Require(nativeInput?.Cores.Select(core => core.Id).SequenceEqual(new[] { "0" }) == true &&
            nativeOutput?.Cores.Select(core => core.Id).SequenceEqual(new[] { "0" }) == true &&
            ReferenceEquals(nativeInput.Cores.Single(), nativeOutput.Cores.Single()),
            "A standalone machine did not bind both ports to its unique native core");
    }

    private static void ForwardAndReverseComponents()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Belt, 4, 3);
        Place(layout, BuildingKind.Furnace, 3, 3);
        Place(layout, BuildingKind.Furnace, 1, 1);
        Place(layout, BuildingKind.Belt, 0, 1);
        var blueprint = Compile(layout, "forward-reverse-components", level: 2);
        var data = blueprint.Compiled;
        Require(data.ActiveInputPorts.SequenceEqual(new[] { 0 }) && data.ActiveOutputPorts.SequenceEqual(new[] { 5 }) &&
            data.ConnectedBuildingCount == 4, "Forward and reverse scans lost a distinct processing component");
        Require(data.Cores.Select(core => core.Id).SequenceEqual(new[] { "1,1", "3,3" }) &&
            data.Cores.SelectMany(core => core.StageIds).OrderBy(id => id).SequenceEqual(new[] { "1,1", "3,3" }),
            "Forward and reverse scans duplicated or merged distinct cores");
        Require(data.EntryRoutes.Single() is { PortIndex: 0, CoreId: "1,1", StageId: "1,1", TransportUnits: 1 } &&
            data.ExitRoutes.Single() is { PortIndex: 5, CoreId: "3,3", StageId: "3,3", TransportUnits: 1 },
            "Distinct processing components were bound across their boundary ports");
        var world = new FactoryWorld(6, 5, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 0, 1);
        var box = Place(world, BuildingKind.BoxLv2, 1, 1);
        world.AssignBoxBlueprint(box, blueprint);
        Place(world, BuildingKind.Market, 3, 2);
        box.Box!.Devices["3,3"].Machine!.Restore(new ProcessingStageSaveData
        {
            Inputs = [new() { ItemId = ItemManager.CopperOreId, Count = 1 }]
        });
        Require(box.ResolveMachinePort(0, input: true)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "1,1" }) == true &&
            box.ResolveMachinePort(5, input: false)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "3,3" }) == true,
            "Forward and reverse runtime bindings selected a sibling core");
        world.AdvanceTicks(800);
        Require(world.Earned == CopperIngotValue && box.Box.Devices["1,1"].DisplayOutput()?.Id == ItemManager.CopperIngotId &&
            box.Box.Devices["3,3"].InputCount == 0 && box.Box.Devices["3,3"].OutputCount == 0,
            "Forward and reverse components shared stock or duplicated production");
    }

    private static void SplitInletCoreBinding()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Splitter, 1, 1);
        Place(layout, BuildingKind.Furnace, 2, 1);
        Place(layout, BuildingKind.Furnace, 1, 2, rotation: 1);
        Require(BlueprintCompiler.Compile(layout, 1, null).Diagnostics.Count == 0,
            "Two compatible cores sharing a splitter were flagged as a blockage");
        var blueprint = Compile(layout, "split-inlet-cores");
        var data = blueprint.Compiled;
        Require(data.ActiveInputPorts.SequenceEqual(new[] { 0 }) && data.ActiveOutputPorts.SequenceEqual(new[] { 2, 3 }) &&
            data.Cores.Select(core => core.Id).SequenceEqual(new[] { "1,2", "2,1" }) &&
            data.Cores.SelectMany(core => core.StageIds).Distinct().Count() == 2,
            "Forward and reverse traversal duplicated a core reached through both ends");
        Require(data.EntryRoutes.Count == 2 && data.EntryRoutes.All(route => route.PortIndex == 0 && route.ResourceId == ItemManager.CopperOreId) &&
            data.EntryRoutes.Select(route => route.CoreId).OrderBy(id => id).SequenceEqual(new[] { "1,2", "2,1" }) &&
            data.ExitRoutes.Select(route => (route.PortIndex, route.CoreId, route.ResourceId))
                .SequenceEqual(new[] { (2, "2,1", ItemManager.CopperIngotId), (3, "1,2", ItemManager.CopperIngotId) }),
            "Same-item splitter routes lost their port-specific core bindings");
        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 1, 2);
        var box = Place(world, BuildingKind.BoxLv1, 2, 2);
        world.AssignBoxBlueprint(box, blueprint);
        Place(world, BuildingKind.Market, 3, 2);
        Place(world, BuildingKind.Market, 2, 3, rotation: 1);
        Require(box.ResolveMachinePort(0, input: true)?.Cores.Select(core => core.Id).OrderBy(id => id)
                .SequenceEqual(new[] { "1,2", "2,1" }) == true &&
            box.ResolveMachinePort(2, input: false)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "2,1" }) == true &&
            box.ResolveMachinePort(3, input: false)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "1,2" }) == true,
            "Runtime splitter ports selected cores by item instead of physical route");
        bool rightSent = false;
        bool downSent = false;
        for (int i = 0; i < 1600; i++)
        {
            world.AdvanceTicks(1);
            rightSent |= world.TryGetDelivery(box, 2, out var right, out _) && right.Id == ItemManager.CopperIngotId;
            downSent |= world.TryGetDelivery(box, 3, out var down, out _) && down.Id == ItemManager.CopperIngotId;
        }
        Require(rightSent && downSent && world.Earned == 10 * CopperIngotValue && !world.HasMovingItems,
            "A split inlet lost cargo, duplicated a core's work, or failed to dispatch both same-item outlets");
    }

    private async System.Threading.Tasks.Task MixedAssemblyFeeds()
    {
        const string wafer = "singularity_wafer", graphite = "graphite", foil = "copper_foil", battery = "singularity_battery";
        const string furnace = "1,0", processor = "1,2", assembler = "2,1";
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        // All three feeds share the center belt. Only wafers can enter it from the left inlet.
        Place(layout, BuildingKind.Splitter, 0, 1).SetOutputAllowlist(0, [wafer]);
        Place(layout, BuildingKind.Furnace, 1, 0, rotation: 1, smeltingRecipe: graphite);
        Require(Place(layout, BuildingKind.Processor, 1, 2, rotation: 3).TrySelectRecipe(foil), "Could not select copper foil");
        Place(layout, BuildingKind.Belt, 1, 1);
        Require(Place(layout, BuildingKind.Assembler, 2, 1).TrySelectRecipe(battery), "Could not select the battery recipe");
        var blueprint = Compile(layout, "mixed-assembly-feeds");
        var data = blueprint.Compiled;
        var entries = data.EntryRoutes.Select(r => (r.PortIndex, r.CoreId, r.StageId, r.ResourceId)).ToArray();
        Require(entries.Length == 3 && entries.ToHashSet().SetEquals([
            (0, assembler, assembler, wafer), (1, furnace, furnace, "carbon_ore"), (3, processor, processor, ItemManager.CopperIngotId)]),
            "Assembly inlets must stop at the first machine that consumes each ingredient");
        Require(data.ExitRoutes.Single() is { PortIndex: 2, CoreId: assembler, StageId: assembler, ResourceId: battery },
            "Only the assembled battery should be bound to the outlet");
        var links = data.CoreLinks.Select(link => (link.FromCoreId, link.ToCoreId, link.ResourceId)).ToArray();
        Require(links.Length == 2 && links.ToHashSet().SetEquals([(furnace, assembler, graphite), (processor, assembler, foil)]),
            "The shared belt must deliver graphite and foil from their respective cores to the assembler exactly once");

        var world = new FactoryWorld(3, 3, freeBuild: true);
        var box = Place(world, BuildingKind.BoxLv1, 1, 1);
        Require(world.AssignBoxBlueprint(box, blueprint), "Could not install the assembly line");
        var hud = WorkshopHud.Create();
        AddChild(hud);
        try
        {
            hud.Show();
            hud.SetHudMode(HudMode.Inspect, animate: false);
            hud.SetInspection(box, 0);
            var main = (Control)hud.FindChild("BuildingInspector", owned: false)!;
            var side = (TabContainer)hud.FindChild("SubInfoPanel", owned: false)!;
            Require(main.IsVisibleInTree() && !side.IsVisibleInTree(), "Inspecting a box must initially show only the main panel");
            void OpenOutlet() => main.FindChild("BoxPort2", owned: false)!.EmitSignal(BaseButton.SignalName.Pressed);
            OpenOutlet();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var graph = (BoxRouteGraph)side.FindChild("BoxRouteGraph", owned: false)!;
            var scroll = (ScrollContainer)side.FindChild("BoxGraphScroll", owned: false)!;
            Require(!main.IsAncestorOf(side) && !side.IsAncestorOf(main) && side.Size.X > 0 &&
                side.GetGlobalRect().End.X <= main.GetGlobalRect().Position.X + 1,
                "The graph tab must occupy a separate panel to the left of the building inspector");
            Require(scroll.IsAncestorOf(graph) && scroll.HorizontalScrollMode != ScrollContainer.ScrollMode.Disabled &&
                scroll.VerticalScrollMode == ScrollContainer.ScrollMode.Disabled && !scroll.GetVScrollBar().IsVisibleInTree(),
                "The route graph must allow only horizontal scrolling");
            string CoreNode(string id) => $"GraphCore{data.Cores.FindIndex(core => core.Id == id)}";
            var arrows = graph.GetChildren().OfType<BoxRouteEdge>().Select(edge => (edge.From.Name.ToString(), edge.To.Name.ToString())).ToArray();
            Require(graph.IsVisibleInTree() && arrows.Length == 6 && arrows.ToHashSet().SetEquals([
                ("GraphInput0", CoreNode(assembler)), ("GraphInput1", CoreNode(furnace)), ("GraphInput3", CoreNode(processor)),
                (CoreNode(furnace), CoreNode(assembler)), (CoreNode(processor), CoreNode(assembler)), (CoreNode(assembler), "GraphOutput2")]),
                "Selecting the battery outlet must show each ingredient's actual supplier and the assembled product's destination");
            void CheckMixedLayout(string layoutName)
            {
                CheckRouteGeometry(graph, layoutName);
                var furnaceNode = graph.GetNode<BoxGraphNode>(CoreNode(furnace));
                var processorNode = graph.GetNode<BoxGraphNode>(CoreNode(processor));
                var assemblerNode = graph.GetNode<BoxGraphNode>(CoreNode(assembler));
                Require(furnaceNode.GetRect().End.X < assemblerNode.Position.X &&
                    processorNode.GetRect().End.X < assemblerNode.Position.X,
                    $"{layoutName}: both suppliers must be in columns to the left of the assembler");
                var waferEdge = graph.GetChildren().OfType<BoxRouteEdge>().Single(edge => edge.From.Name == "GraphInput0");
                Require(waferEdge.Points[0].X < Mathf.Max(furnaceNode.Position.X, processorNode.Position.X),
                    $"{layoutName}: the wafer route must span the supplier columns without going through their nodes");
            }
            CheckMixedLayout("normal assembly graph");
            float normalBudget = graph.HeightBudget;
            graph.HeightBudget = 100;
            CheckMixedLayout("short assembly graph");
            graph.HeightBudget = normalBudget;
            graph.GetNode<BaseButton>(CoreNode(assembler)).EmitSignal(BaseButton.SignalName.Pressed);
            Require(main.FindChild("ProductionStock", owned: false) is Control stock && stock.IsVisibleInTree() &&
                hud.FindChild("ProductionRecipes", owned: false) == null,
                "Selecting the assembler must show its production in the main inspector without a recipe catalog");

            // Keep the installed box and its boundary routes, but feed a back link to the displayed graph.
            OpenOutlet();
            var cyclicData = new CompiledBoxData
            {
                Cores = data.Cores, Devices = data.Devices, Edges = data.Edges,
                Inputs = data.Inputs, Outputs = data.Outputs,
                ActiveInputPorts = data.ActiveInputPorts, ActiveOutputPorts = data.ActiveOutputPorts,
                EntryRoutes = data.EntryRoutes, ExitRoutes = data.ExitRoutes,
                CoreLinks = [.. data.CoreLinks, new CoreLink(assembler, furnace, battery)]
            };
            Require(graph.ShowRoutes(box, cyclicData, new HashSet<string> { assembler }, 2, port => port.ToString()) == 3 &&
                graph.IsVisibleInTree(), "The displayed cyclic graph must include all three real cores");
            CheckRouteGeometry(graph, "cyclic assembly graph");
            var displayedNodes = graph.GetChildren().OfType<BoxGraphNode>().ToArray();
            var reference = displayedNodes.Single(node => node.Name.ToString().StartsWith("GraphCoreRef", StringComparison.Ordinal));
            Require(int.TryParse(reference.Caption, out int coreNumber) && coreNumber >= 1 && coreNumber <= data.Cores.Count,
                "The reference must display a valid core number");
            var realCore = graph.GetNode<BoxGraphNode>(CoreNode(data.Cores[coreNumber - 1].Id));
            Require(realCore.Caption == reference.Caption && realCore.GetNode<Label>("Caption").IsVisibleInTree() &&
                reference.GetNode<Label>("Caption").IsVisibleInTree(), "The reference and its real core must display the same number");
            bool ShowsCategory(BoxGraphNode node, string key)
            {
                var category = node.GetNode<Label>("Category");
                return category.IsVisibleInTree() && category.Atr(category.Text) == L10n.Text(key);
            }
            Require(ShowsCategory(realCore, "ui.core") && ShowsCategory(reference, "ui.back_to_core"),
                "The graph must visibly distinguish a real core from its cycle reference");
            string LogicalTarget(Control node) => node == reference ? realCore.Name.ToString() : node.Name.ToString();
            var cyclicArrows = graph.GetChildren().OfType<BoxRouteEdge>().ToArray();
            Require(cyclicArrows.Length == arrows.Length + 1 &&
                cyclicArrows.Select(edge => (edge.From.Name.ToString(), LogicalTarget(edge.To))).ToHashSet()
                    .SetEquals(arrows.Append((CoreNode(assembler), CoreNode(furnace)))) &&
                cyclicArrows.Count(edge => edge.To == reference) == 1 && !cyclicArrows.Any(edge => edge.From == reference),
                "The cycle must preserve both link directions and all boundary routes, using the reference only as a target");
            Require(reference.IsVisibleInTree() && !reference.Disabled, "The core reference must be a visible, enabled button");
            reference.EmitSignal(BaseButton.SignalName.Pressed);
            Require(realCore.Active && reference.Active && main.FindChild("ProductionStock", owned: false) is Control production &&
                production.IsVisibleInTree() && main.FindChild("SelectedCoreHeading", owned: false) is Label heading &&
                heading.IsVisibleInTree() && heading.Text == L10n.Format("ui.core_production", coreNumber),
                "Clicking the core reference must select the referenced core in the main inspector");
            hud.SetInspection(Place(world, BuildingKind.Belt, 0, 0), 0);
            Require(main.IsVisibleInTree() && !side.IsVisibleInTree(), "Switching buildings must hide the old box graph");
            hud.SetInspection(box, 0);
            OpenOutlet();
            Require(side.IsVisibleInTree(), "The graph must reopen for a newly inspected box");
            hud.SetInspection(null, 0);
            Require(!side.IsVisibleInTree(), "Clearing inspection must hide the box graph");
        }
        finally { hud.Free(); }

        var waferSupplier = Place(world, BuildingKind.Processor, 0, 1);
        Require(waferSupplier.TrySelectRecipe(wafer), "Could not configure the external wafer supplier");
        for (int i = 0; i < 2; i++)
            Require(waferSupplier.Machine!.Accept(ItemManager.Instance.Create("refined_singularity_crystal")),
                "Could not supply the four external wafers");
        Place(world, BuildingKind.CarbonSource, 1, 0, rotation: 1);
        var copperSupplier = Place(world, BuildingKind.Furnace, 1, 2, rotation: 3);
        Require(copperSupplier.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Could not supply one copper ingot");
        var warehouse = Place(world, BuildingKind.Warehouse, 2, 1);
        world.AdvanceTicks(800);
        Require(warehouse.InputCount == 4 && warehouse.GetInputSlot(0).Item?.Id == battery,
            "The boxed assembly line did not deliver four batteries from one copper ingot");
    }

    private static void CheckRouteGeometry(BoxRouteGraph graph, string layoutName)
    {
        const float tolerance = 0.01f;
        var nodes = graph.GetChildren().OfType<BoxGraphNode>().ToArray();
        foreach (var edge in graph.GetChildren().OfType<BoxRouteEdge>())
        {
            string route = $"{layoutName}: {edge.From.Name} → {edge.To.Name}";
            var points = edge.Points;
            var source = edge.From.GetRect();
            var target = edge.To.GetRect();
            Require(edge.IsVisibleInTree() && points.Length >= 2 && source.End.X < target.Position.X,
                $"{route} must be displayed and advance to a later column");
            Require(Mathf.Abs(points[0].X - source.End.X) < tolerance &&
                points[0].Y >= source.Position.Y && points[0].Y <= source.End.Y &&
                Mathf.Abs(points[^1].X - target.Position.X) < tolerance &&
                points[^1].Y >= target.Position.Y && points[^1].Y <= target.End.Y,
                $"{route} must connect the right face of its source to the left face of its target");
            for (int i = 1; i < points.Length; i++)
            {
                var start = points[i - 1];
                var end = points[i];
                Require(end.X >= start.X - tolerance &&
                    (Mathf.Abs(end.X - start.X) < tolerance || Mathf.Abs(end.Y - start.Y) < tolerance),
                    $"{route} segment {i} must be orthogonal and never turn left");
                foreach (var node in nodes)
                {
                    if (node == edge.From || node == edge.To) continue;
                    var rect = node.GetRect().Grow(-tolerance);
                    var low = start.Min(end);
                    var high = start.Max(end);
                    Require(high.X < rect.Position.X || low.X > rect.End.X ||
                        high.Y < rect.Position.Y || low.Y > rect.End.Y,
                        $"{route} segment {i} must not run over unrelated node {node.Name}");
                }
            }
        }
    }

    private static void SerialProduction()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.CopperSource, 0, 1);
        Place(layout, BuildingKind.Furnace, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.IronSource, 1, 0);
        var blueprint = Compile(layout, "source-saw");
        Require(blueprint.Compiled.ActiveInputPorts.Count == 0 && blueprint.Compiled.ActiveOutputPorts.SequenceEqual(new[] { 2 }),
            "Source and saw did not form an output-only production line");
        Require(blueprint.Compiled.Cores.Count == 1 &&
            blueprint.Compiled.Outputs.Single().ResourceIds.SequenceEqual(new[] { ItemManager.CopperIngotId }),
            "Serial machines were scheduled independently or exposed a disconnected product");
        var world = new FactoryWorld(5, 5, freeBuild: true);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 1, 2), blueprint);
        Place(world, BuildingKind.Market, 2, 2);
        world.AdvanceTicks(1600);
        Require(world.Earned == 10 * CopperIngotValue, "A compiled finite source produced the wrong total of copper ingots");
    }

    private static void InternalPipelineCooldown(string ingot, string product, int batchSize)
    {
        const string sourceId = "1,1/1,0", destinationId = "4,1";
        const int travel = 7 * 10, interval = 20, firstDispatch = 41; // Three belts: four handoffs and three center-to-outlet moves.
        const int firstArrival = firstDispatch + travel, saveTick = firstDispatch + interval;

        var childLayout = new FactoryWorld(3, 3, freeBuild: true);
        Place(childLayout, BuildingKind.Unpacker, 1, 0);
        Place(childLayout, BuildingKind.Belt, 1, 2, rotation: 3);
        Place(childLayout, BuildingKind.Belt, 2, 1);
        var child = Compile(childLayout, "pipeline-unpacker");

        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Require(layout.AssignBoxBlueprint(Place(layout, BuildingKind.BoxLv1, 1, 1), child), "Could not nest the unpacker");
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Belt, 3, 1);
        Require(Place(layout, BuildingKind.Processor, 4, 1).TrySelectRecipe(product), "Could not configure the processor");
        var blueprint = Compile(layout, $"pipeline-{product}", level: 2);
        var world = new FactoryWorld(5, 5, freeBuild: true);
        var box = Place(world, BuildingKind.BoxLv2, 1, 1);
        Require(world.AssignBoxBlueprint(box, blueprint), "Could not install the pipeline");
        var source = box.Box!.Devices[sourceId];
        var destination = box.Box.Devices[destinationId];
        Require(source.Machine!.Accept(ItemManager.Instance.Create(ingot, 1)), "Could not prime the unpacker with a packed ingot");

        world.AdvanceTicks(firstDispatch - 1);
        Require(world.Serialize().InFlightDeliveries.Count == 0, "Unpacker dispatched before completing its batch");
        world.AdvanceTicks(1);
        var first = world.Serialize().InFlightDeliveries.Single();
        CheckShipment(first, travel);
        world.AdvanceTicks(interval - 1);
        CheckShipment(world.Serialize().InFlightDeliveries.Single(), travel - interval + 1);
        world.AdvanceTicks(1);
        var saved = world.Serialize();
        Require(saved.InFlightDeliveries.Count == 2 && destination.GetInputSlot(0).Reserved == 2,
            "A busy route prevented the second dispatch at the slot cooldown deadline");
        CheckShipment(saved.InFlightDeliveries[0], travel - interval);
        CheckShipment(saved.InFlightDeliveries[1], travel);
        Require(saved.InFlightDeliveries[0].Sequence == first.Sequence && saved.InFlightDeliveries[1].Sequence > first.Sequence,
            "Overlapping shipments did not retain their dispatch sequence");

        // Stop with two reserved process arrivals; wall time must not consume either deadline.
        world.SetBuildingPower(box, false);
        world.AdvanceTicks(travel + interval);
        var paused = world.Serialize();
        Require(destination.InputCount == 0 && destination.GetInputSlot(0).Reserved == 2 &&
            JsonSerializer.Serialize(saved.InFlightDeliveries) == JsonSerializer.Serialize(paused.InFlightDeliveries),
            "A stopped box advanced an internal shipment or released a reserved inlet");
        var resumed = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(paused))!,
            blueprintResolver: id => id == blueprint.Id ? blueprint : null);
        Require(resumed.LoadWarnings.Count == 0, string.Join("; ", resumed.LoadWarnings));
        Require(!resumed.At(box.Cell)!.PoweredOn, "Reload restarted a stopped box");
        resumed.AdvanceTicks(travel);
        world.SetBuildingPower(box, true);
        resumed.SetBuildingPower(resumed.At(box.Cell)!, true);
        var resumedBox = resumed.At(box.Cell)!.Box!;
        var resumedSource = resumedBox.Devices[sourceId];
        var resumedDestination = resumedBox.Devices[destinationId];
        CheckResume(saveTick);

        // Without an exterior receiver completed batches fill the output, then ingots fill the inlet.
        int batchLimit = 4 / batchSize;
        int batchTicks = RecipeManager.Instance.GetInfo(product).DurationTicks;
        int shipmentLimit = batchLimit + destination.Definition.InputStackLimit;
        int lastArrival = firstArrival + (shipmentLimit - 1) * interval;
        for (int tick = saveTick + 1; tick <= lastArrival + travel + interval; tick++)
        {
            world.AdvanceTicks(1);
            resumed.AdvanceTicks(1);
            int dispatched = Math.Min(shipmentLimit, 1 + (tick - firstDispatch) / interval);
            int arrived = tick < firstArrival ? 0 : Math.Min(shipmentLimit, 1 + (tick - firstArrival) / interval);
            int finished = tick < firstArrival ? 0 : Math.Min(batchLimit, (tick - firstArrival) / batchTicks);
            var deliveries = world.Serialize().InFlightDeliveries;
            Require(deliveries.Count == dispatched - arrived && source.OutputCount == 100 - dispatched &&
                destination.GetInputSlot(0).Reserved == dispatched - arrived,
                $"Wrong dispatch count or reservations at tick {tick}");
            for (int i = 0; i < deliveries.Count; i++)
            {
                CheckShipment(deliveries[i], firstArrival + (arrived + i) * interval - tick);
                Require(deliveries[i].Sequence == first.Sequence + arrived + i, $"Shipment order changed at tick {tick}");
            }
            Require(destination.InputCount == arrived - finished && destination.OutputCount == finished * batchSize &&
                (finished == 0 || destination.DisplayOutput()?.Id == product) && destination.IsProducing == (arrived > finished && finished < batchLimit),
                $"Processor received or consumed stock at the wrong tick ({tick})");
            CheckResume(tick);
        }

        void CheckShipment(InFlightDeliverySaveData delivery, int remaining)
        {
            Require(delivery.SenderDevice == sourceId && delivery.SenderPort == 3 &&
                delivery.ReceiverDevice == destinationId && delivery.ReceiverInputPort == 0 &&
                delivery.Item.Id == ingot && delivery.Item.PackingLevel == 0 &&
                delivery.TravelTicks == travel && delivery.RemainingArrivalTicks == remaining,
                $"Expected nested shipment with {remaining} ticks remaining; got {JsonSerializer.Serialize(delivery)}");
        }

        void CheckResume(int tick)
        {
            Require(source.GetOutputSlot(0) == resumedSource.GetOutputSlot(0) &&
                destination.GetInputSlot(0) == resumedDestination.GetInputSlot(0) &&
                destination.GetOutputSlot(0) == resumedDestination.GetOutputSlot(0) &&
                destination.ProcessingElapsedTicks == resumedDestination.ProcessingElapsedTicks &&
                JsonSerializer.Serialize(world.Serialize().InFlightDeliveries) == JsonSerializer.Serialize(resumed.Serialize().InFlightDeliveries),
                $"The resumed pipeline diverged at tick {tick}");
        }
    }

    private static void IncompatibleStagesDoNotShareCore()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Furnace, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Furnace, 2, 1, smeltingRecipe: RecipeManager.IronSmeltingId);
        for (int x = 0; x < 5; x++) Place(layout, BuildingKind.Belt, x, 3);
        var blueprint = Compile(layout, "incompatible-stages", level: 2);
        Require(!blueprint.Compiled.Cores.Any(core => core.StageIds.Contains("0,1") && core.StageIds.Contains("2,1")),
            "A saw and a furnace with no admissible intermediate product shared a serial core");
    }

    private static void SelectedFurnaceRoutes()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        var cell = new Vector2I(2, 1);
        Require(layout.TryPlace(BuildingKind.Furnace, cell, 0), "Could not place furnace");
        var furnace = layout.At(cell)!;
        var unset = BlueprintCompiler.Compile(layout, 1, null);
        Require(!unset.Ok && unset.Diagnostics.Any(d => d.Severity == BlueprintDiagnosticSeverity.Error &&
            d.Cells.Contains(cell) && d.Message == L10n.Format("game.choose_a_recipe_for_the_at", layout.MapCoordinate(cell), furnace.Definition.Name)),
            "Unconfigured furnace did not block compilation at its cell");
        Require(!furnace.TrySelectRecipe("iron_plate") && furnace.SelectedRecipeId == null,
            "Furnace accepted another machine's recipe");
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select copper");
        var copper = Compile(layout, "selected-furnace");
        Require(copper.Compiled.EntryRoutes.Single().ResourceId == ItemManager.CopperOreId &&
            copper.Compiled.ExitRoutes.Single().ResourceId == ItemManager.CopperIngotId, "Furnace exposed an unselected recipe");
        Require(furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "Could not switch empty furnace");
        var iron = Compile(layout, copper.Id);
        Require(iron.Compiled.Revision != copper.Compiled.Revision && iron.Compiled.EntryRoutes.Single().ResourceId == ItemManager.IronOreId,
            "Switching recipes retained stale compiled routes");
        var runtime = new BoxRuntime(copper.Compiled);
        var device = runtime.Devices["2,1"];
        Require(device.SelectedRecipeId == RecipeManager.CopperSmeltingId && !device.Machine!.Accept(ItemManager.Instance.Create(ItemManager.IronOreId)) &&
            device.Machine.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Box instance did not retain its own recipe");
        Credits funds = 0;
        device.Machine!.Start(ref funds);
        device.Machine.AdvanceTicks(5);
        var restored = new BoxRuntime(copper.Compiled, runtime.Serialize()).Devices["2,1"];
        Require(restored.SelectedRecipeId == RecipeManager.CopperSmeltingId && restored.IsProducing && restored.ProcessingElapsedTicks == 5,
            "Restoring box stock lost the active recipe or its progress");
    }

    private static void WarehouseRoundTrip()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.Warehouse, 0, 1).SetOutputFilter(1, ItemManager.CopperOreId);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        var blueprint = Compile(layout, "warehouse-round-trip");

        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.CopperSource, 0, 1);
        world.AssignBoxBlueprint(Place(world, BuildingKind.BoxLv1, 1, 1), blueprint);
        Place(world, BuildingKind.Market, 2, 1);
        world.AdvanceTicks(1);
        var inbound = world.Serialize().InFlightDeliveries!.Single();
        Require(inbound.ReceiverDevice == "0,1" && inbound.WarehouseDestinationSlot == 0,
            "Shipment into the box did not reserve the warehouse stock slot");
        var resumed = RoundTrip(world);

        resumed.AdvanceTicks(1);
        var outbound = resumed.Serialize().InFlightDeliveries!.Single(shipment => shipment.SenderDevice == "0,1");
        Require(outbound.WarehouseSourceSlot == 0,
            "Restored input did not reach the warehouse and ship from its stock slot");
        resumed = RoundTrip(resumed);
        resumed.AdvanceTicks(600);
        Require(resumed.Earned == 20 && !resumed.HasMovingItems && resumed.LoadWarnings.Count == 0,
            "Boxed warehouse save lost or duplicated a load");

        FactoryWorld RoundTrip(FactoryWorld state) => FactoryWorld.Deserialize(
            JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(state.Serialize()))!,
            blueprintResolver: id => id == blueprint.Id ? blueprint : null);
    }

    private static void BoxedResearch()
    {
        var research = ResearchManager.Instance;
        research.Reset();
        const string itemId = ItemManager.CopperOreId;
        research.ImportUnlocks(ResearchSystem.AllMachineTechnologies.Where(id => id != "L04").ToArray());
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Place(layout, BuildingKind.ResearchLab, 0, 1);
        var child = Compile(layout, "boxed-lab");
        var outer = new FactoryWorld(5, 5, freeBuild: true);
        Require(outer.AssignBoxBlueprint(Place(outer, BuildingKind.BoxLv1, 0, 1), child), "Could not nest the station blueprint");
        var blueprint = Compile(outer, "nested-boxed-lab", level: 2);
        const string stationPath = "0,1/0,1";
        Require(blueprint.Compiled.EntryRoutes.Where(r => r.PortIndex == 0).Select(r => r.ResourceId).ToHashSet().SetEquals(ItemManager.Instance.ItemIds) &&
            blueprint.Compiled.ActiveOutputPorts.Count == 0 && blueprint.Compiled.ExitRoutes.Count == 0,
            "Compiled study must expose its item inlet and retain research data internally");
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 500, UploadedEnginesLv1 = 1, UploadedEnginesLv2 = 1,
            Inventory = new() { Slots = [new() { ItemId = ResearchManager.TransceiverId, Count = 1 }] } });
        GameManager.Instance.AttachSession(1, "boxed study", 0, world);
        try
        {
            var box = Place(world, BuildingKind.BoxLv2, 1, 1);
            Require(world.AssignBoxBlueprint(box, blueprint), "Could not install boxed research fixture");
            var lab = box.Box!.Devices[stationPath];
            var packedOre = ItemManager.Instance.Create(itemId, 1);
            Require(world.FeedMachine(box, packedOre, 1) == 1 && research.TryEnqueue("M29"), "Could not stage packed research and expansion");
            world.AdvanceTicks(1);
            Require(lab.IsProducing && lab.ProcessingDurationTicks == 5000, "Boxed packed duration must equal 100 times the unit value");
            world.AdvanceTicks(7);
            Require(research.CurrentProgress == 7 && research.StoredData == 0 && lab.ProcessingElapsedTicks == 7, "Boxed data must stream into paced research");
            world = FactoryWorld.Deserialize(world.Serialize(), blueprintResolver: id => id == blueprint.Id ? blueprint : null);
            GameManager.Instance.AttachSession(1, "restored boxed study", 0, world);
            box = world.At(box.Cell)!;
            lab = box.Box!.Devices[stationPath];
            Require(world.LoadWarnings.Count == 0 && lab.ProcessingElapsedTicks == 7 && lab.ProcessingDurationTicks == 5000 &&
                lab.GetInputSlot(0) is { Count: 1, Occupied: 1, Item.PackingLevel: 1 }, "Reload lost boxed stream progress or its claim");
            world.AdvanceTicks(4992);
            Require(research.StoredDataCapacity == 3000 && research.StoredData == 3000 && lab.ProcessingElapsedTicks == 4000 &&
                lab.Machine!.StudyPausedForStorage && lab.GetInputSlot(0).Occupied == 1 && research.GetResearchValue(itemId) == 50,
                "Tier-I storage did not pause the boxed stream while retaining its packed sample");
            Require(research.TryEnqueue("L04"), "Could not queue research to make room for the rest of the package");
            ResearchSystem.SpendBank(1000);
            Require(research.TryWithdraw("L04"), "Could not pause research after making room for the package");
            world.AdvanceTicks(999);
            Require(lab.IsProducing && lab.ProcessingElapsedTicks == 4999 && research.StoredData == 2999 && research.GetResearchValue(itemId) == 50,
                "Boxed stream emitted data early or decayed before completion");
            world.AdvanceTicks(1);
            Require(research.IsUnlocked(ResearchManager.GetNode("M29")) && research.StoredDataCapacity == 3000 && research.StoredData == 3000 &&
                lab.InputCount == 0 && lab.OutputCount == 0 && research.GetResearchValue(itemId) == 40, "Boxed stream did not complete its exact data budget");
            Require(world.FeedMachine(box, ItemManager.Instance.Create(ResearchManager.TransceiverId), 1) == 1, "Boxed station refused acceleration fuel");
            world.AdvanceTicks(401);
            Require(lab.GetInputSlot(0) is { Count: 1, Occupied: 0 } && !lab.IsProducing && research.SpeedPerTick == 1,
                "A boxed accelerator must preserve unclaimed fuel with no project");
            Require(research.TryEnqueue("L04") && research.TryEnqueue("L09"), "Could not queue work for the boxed accelerator");
            world.AdvanceTicks(1);
            Require(lab.Machine!.IsAccelerating && research.SpeedPerTick == 2, "A boxed accelerator must contribute to global speed");
            world.AdvanceTicks(17);
            Require(research.TryWithdraw("L09") && research.TryWithdraw("L04"), "Could not pause the boxed accelerator");
            world = FactoryWorld.Deserialize(world.Serialize(), blueprintResolver: id => id == blueprint.Id ? blueprint : null);
            GameManager.Instance.AttachSession(1, "restored boxed accelerator", 0, world);
            lab = world.At(box.Cell)!.Box!.Devices[stationPath];
            world.AdvanceTicks(401);
            Require(lab.ProcessingElapsedTicks == 17 && lab.GetInputSlot(0) is { Count: 1, Occupied: 1 } && research.SpeedPerTick == 1 && research.StoredData == 2965,
                "Reload lost the paused accelerator's claim or burned fuel while idle");
            Require(research.TryEnqueue("L04") && research.TryEnqueue("L09") && research.SpeedPerTick == 2, "Boxed acceleration did not resume");
            world.AdvanceTicks(383);
            Require(lab.InputCount == 0 && research.SpeedPerTick == 1 && research.StoredData == 2199,
                "Restored boxed acceleration must expire after its remaining fuel ticks");
        }
        finally { GameManager.Instance.EndSession(); research.Reset(); }
    }

    private static void ParallelProduction()
    {
        var layout = new FactoryWorld(5, 5, freeBuild: true);
        Place(layout, BuildingKind.Belt, 0, 1);
        Place(layout, BuildingKind.Belt, 1, 1);
        Place(layout, BuildingKind.Belt, 2, 1);
        Place(layout, BuildingKind.Furnace, 3, 1);
        Place(layout, BuildingKind.Belt, 4, 1);
        Place(layout, BuildingKind.Belt, 0, 3);
        Place(layout, BuildingKind.Belt, 1, 3);
        Place(layout, BuildingKind.Belt, 2, 3);
        Place(layout, BuildingKind.Furnace, 3, 3);
        Place(layout, BuildingKind.Belt, 4, 3);
        Require(BlueprintCompiler.Compile(layout, 2, null).Diagnostics.Count == 0,
            "Independent parallel production lanes were flagged as a blockage");

        var blueprint = Compile(layout, "parallel", level: 2);
        var world = new FactoryWorld(5, 5, freeBuild: true);
        Place(world, BuildingKind.Buyer, 0, 2).SetInputSlotFilter(0, ItemManager.CopperOreId);
        var packed = Place(world, BuildingKind.BoxLv2, 1, 1);
        world.AssignBoxBlueprint(packed, blueprint);
        Place(world, BuildingKind.Market, 3, 1);
        Require(blueprint.Compiled.Cores.Count == 2, "Parallel saws were merged into one core");
        Require(packed.ResolveMachinePort(0, input: true)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "3,1" }) == true &&
            packed.ResolveMachinePort(1, input: true)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "3,3" }) == true &&
            packed.ResolveMachinePort(4, input: false)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "3,1" }) == true &&
            packed.ResolveMachinePort(5, input: false)?.Cores.Select(core => core.Id).SequenceEqual(new[] { "3,3" }) == true,
            "Parallel same-item inlet or outlet ports did not bind their distinct cores");
        var first = packed.Box!.Devices["3,1"];
        var second = packed.Box.Devices["3,3"];
        Require(new GameSettingsData().ShowsProductionLight(packed) && !packed.IsProducing, "An idle multicore box should show an idle production light");
        int elapsed = 0;
        while (!second.IsProducing && elapsed < 200) { world.AdvanceTicks(1); elapsed++; }
        Require(!first.IsProducing && second.IsProducing && packed.IsProducing, "The box must signal production even when only its second core runs");
        world.AdvanceTicks(1200 - elapsed);
        Require(second.GetInputSlot(0).Count == second.Definition.InputStackLimit && !world.HasMovingItems &&
            first.InputCount == 0 && first.OutputCount == 0 && world.Earned == 0,
            "A full wood slot consumed capacity or leaked cargo into the disconnected sibling slot");

        Place(world, BuildingKind.CopperSource, 0, 1);
        Place(world, BuildingKind.Market, 3, 2);
        for (int i = 0; i < 300 && !(first.IsProducing && second.IsProducing); i++) world.AdvanceTicks(1);
        Require(first.IsProducing && second.IsProducing, "Independent cores could not run the same recipe concurrently");
        world.AdvanceTicks(800);
        Require(world.Earned > 10 * CopperIngotValue, "The two branches did not recover sustained sales");
    }

    private static BoxBlueprint Compile(FactoryWorld layout, string id, int level = 1)
    {
        var result = BlueprintCompiler.Compile(layout, level, _ => null);
        Require(result.Ok, result.Message);
        var blueprint = new BoxBlueprint { Id = id, Level = level, Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = result.Compiled };
        return JsonSerializer.Deserialize<BoxBlueprint>(JsonSerializer.Serialize(blueprint))!;
    }

    private static PlacedBuilding Place(FactoryWorld world, BuildingKind kind, int x, int y, int rotation = 0, bool mirrored = false, string smeltingRecipe = RecipeManager.CopperSmeltingId)
    {
        var cell = new Vector2I(x, y);
        Require(world.TryPlace(kind, cell, rotation, mirrored: mirrored), $"Could not place {kind} at {cell}");
        var building = world.At(cell)!;
        if (kind == BuildingKind.Furnace) Require(building.TrySelectRecipe(smeltingRecipe), "Cannot configure furnace");
        return building;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
