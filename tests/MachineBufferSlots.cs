using System;
using Godot;

public partial class MachineBufferSlots : Node
{
    private static readonly Vector2I FurnaceCell = new(2, 2);
    private static readonly Vector2I WarehouseCell = FurnaceCell + Vector2I.Left;

    public override void _Ready()
    {
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        try
        {
            ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
            NativeArrivalDeadline();
            HandTransfers();
            HandJunctionIntake();
            PrimitiveRecipeSelection();
            RestoreActiveFurnace();
            OutputBlockage();
            NullableInputFilter();
            AssemblerRecipeSlots();
            BuyerInputSlotSelection();
            FullSpeedTrade();
            IndependentInputSlots();
            SourceOutputConnections();
            ResearchEngineStudy();
            GD.Print("Machine logistics: exact 20-tick spacing, independent slots, reload and production during cooldown passed.");
            GD.Print("Machine buffers: explicit recipe selection, reservation safety, scalar filters, assembly slots and active restoration passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void HandTransfers()
    {
        var world = new FactoryWorld();
        Require(world.TryPlace(BuildingKind.Furnace, FurnaceCell, 0), "Could not place hand transfer fixture");
        var furnace = world.At(FurnaceCell)!;
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not configure furnace");
        var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
        var product = ItemManager.Instance.Create(ItemManager.CopperIngotId);
        var input = new StockLocation(furnace, furnace, StockArea.Input, 0);
        var output = new StockLocation(furnace, furnace, StockArea.Output, 0);
        Credits funds = world.Money;
        furnace.ReserveInput(0, ore);
        Require(world.FeedMachine(furnace, product, 2) == 0 && world.FeedMachine(furnace, ore, 10) == 1 &&
            world.PutStock(input, ore, 1) == 0, "Hand feed ignored the recipe filter or inbound reservation");
        furnace.CancelInput(0);
        Require(world.FeedMachine(furnace, ore, 10) == 1, "Cancelling the reservation did not release one input space");
        world.AdvanceTicks(1);
        Require(world.TryTakeStock(input, ore.Id, 0, 10).Count == 1 &&
            furnace.GetInputSlot(0) is { Count: 1, Occupied: 1 } && world.PutStock(output, product, 10) == 1,
            "Hand transfer stole an active job's input or output claim");
        world.AdvanceTicks(furnace.ProcessingDurationTicks);
        Require(world.TryTakeStock(output, product.Id, 0, 10).Count == 2 && world.PutStock(output, ore, 1) == 0 &&
            world.PutStock(output, product, 10) == 2, "Empty output return did not respect its product and stack limit");
        Require(world.Money == funds && world.Earned == 0, "Physical transfers changed funds");

        Require(world.TryPlace(BuildingKind.Crossing, Vector2I.Zero, 0), "Could not place crossing fixture");
        var crossing = world.At(Vector2I.Zero)!;
        var packed = ItemManager.Instance.Create(ore.Id, 2);
        var lane = new StockLocation(crossing, crossing, StockArea.Input, 1);
        crossing.ReserveInput(0, ore);
        Require(world.FeedMachine(crossing, packed, 10) == 1 && crossing.GetInputSlot(0).Item == null &&
            world.TryTakeStock(lane, ore.Id, 0).Count == 0 && world.TryTakeStock(lane, ore.Id, 2, 10) is { Count: 1, Item.PackingLevel: 2 },
            "Crossing feed bypassed the busy lane or lost packing identity");
        crossing.CancelInput(0);
        Require(world.TryRemove(crossing.Cell) && world.PutStock(lane, ore, 1) == 0 && world.FeedMachine(crossing, ore, 1) == 0,
            "A stale building still accepted stock");

        var preview = new FactoryWorld(freeBuild: true);
        Require(preview.TryPlace(BuildingKind.CopperSource, Vector2I.Zero, 0), "Could not place preview fixture");
        var source = preview.At(Vector2I.Zero)!;
        Require(preview.TryTakeStock(new(source, source, StockArea.Input, 0), ore.Id, 0).Count == 0 &&
            preview.PutStock(new(source, source, StockArea.Output, 0), ore, 1) == 0, "Transferred preview inventory");
    }

    private static void HandJunctionIntake()
    {
        var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
        foreach (var kind in new[] { BuildingKind.Splitter, BuildingKind.Crossing })
        {
            var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100 });
            Require(world.TryPlace(kind, FurnaceCell, 0), "Could not place the disconnected hand-feed fixture");
            var junction = world.At(FurnaceCell)!;
            int port = kind == BuildingKind.Crossing ? 1 : 0;
            int half = junction.Definition.HalfTransferTicks;
            world.AdvanceTicks(17); // Insertion is timed from the hand transfer, not from placement or tick zero.
            int accepted = kind == BuildingKind.Splitter ? world.FeedMachine(junction, ore, 2) :
                world.PutStock(new(junction, junction, StockArea.Input, port), ore, 2);
            Require(accepted == 1 && junction.GetInputSlot(port).Item?.Id == ore.Id && junction.JunctionInputProgress(port, world.CurrentTick, 0) == 0,
                "Hand transfer did not start at the disconnected inlet edge");
            world.AdvanceTicks(3);
            Require(Math.Abs(junction.JunctionInputProgress(port, world.CurrentTick, 0.5) - 3.5 / half) < 0.0001,
                "Hand intake did not interpolate linearly");
            world.SetBuildingPower(junction, false);
            world.AdvanceTicks(2 * half);
            world = FactoryWorld.Deserialize(world.Serialize());
            junction = world.At(FurnaceCell)!;
            Require(!world.HasMovingItems && Math.Abs(junction.JunctionInputProgress(port, world.CurrentTick, 0.9) - 3.0 / half) < 0.0001,
                "Power-off or reload advanced the hand-fed item");
            var sink = FurnaceCell + junction.OutputPorts[port].Facing;
            Require(world.TryPlace(BuildingKind.Warehouse, sink, 0), "Could not connect hand-fed junction");
            world.SetBuildingPower(junction, true);
            world.AdvanceTicks(half - 4);
            Require(junction.GetInputSlot(port).Item?.Id == ore.Id && !junction.TryGetJunctionMotion(port, world.CurrentTick, 0, out _, out _),
                "New demand routed a paused hand-fed item before it reached center");
            world.AdvanceTicks(1);
            Require(junction.InputCount == 0 && junction.TryGetJunctionMotion(port, world.CurrentTick, 0, out var item, out float progress) &&
                item.Id == ore.Id && progress == 0, "Hand-fed cargo did not start its exit half on the resumed center deadline");
            world.AdvanceTicks(2 * half);
            Require(world.At(sink)!.InputCount == 1 && !world.HasMovingItems, "Hand-fed cargo did not arrive exactly once");
        }
    }

    private static void NativeArrivalDeadline()
    {
        var world = new FactoryWorld(freeBuild: true);
        Require(world.TryPlace(BuildingKind.CopperSource, WarehouseCell, 0) && world.TryPlace(BuildingKind.Furnace, FurnaceCell, 0),
            "Could not place the direct saw line");
        var saw = world.At(FurnaceCell)!;
        Require(saw.Machine == null && !saw.IsProducing && saw.InputSlotCount == 0, "New primitive was already configured");
        world.AdvanceTicks(1);
        Require(saw.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select sawing after topology was built");
        world.AdvanceTicks(1);
        Require(saw.GetInputSlot(0) is { Count: 0, Reserved: 1 } && !saw.IsProducing,
            "The saw received wood before its upstream shipment arrived");
        Require(!saw.TrySelectRecipe(null), "An incoming reservation allowed recipe clearing");
        world.AdvanceTicks(1);
        Require(saw.GetInputSlot(0) is { Count: 1, Occupied: 1 } && saw.IsProducing && saw.ProcessingElapsedTicks == 0,
            "The saw did not start at the upstream arrival deadline");
    }

    private static void PrimitiveRecipeSelection()
    {
        var definition = MachineManager.Instance.Create(BuildingKind.Furnace);
        var furnace = new PlacedBuilding(definition, FurnaceCell, 0, false);
        Require(!furnace.TrySelectRecipe("unknown") && !furnace.TrySelectRecipe("iron_plate") && furnace.SelectedRecipeId == null,
            "An unsupported recipe configured the furnace");
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select copper smelting");
        var stage = furnace.Machine!;
        Require(stage.Recipes.Count == 1 && stage.Recipes[0].Recipe.Id == RecipeManager.CopperSmeltingId &&
            stage.GetInputSlotFilter(0) == ItemManager.CopperOreId && stage.GetOutputSlotFilter(0) == ItemManager.CopperIngotId,
            "Selected recipe did not define the primitive's only process and slots");
        stage.ReserveInput(ItemManager.Instance.Create(ItemManager.CopperOreId));
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "An incoming item allowed a recipe change");
        stage.ReleaseInput(ItemManager.Instance.Create(ItemManager.CopperOreId), arrived: true);
        Require(!furnace.TrySelectRecipe(null), "Buffered ingredients allowed recipe clearing");
        Credits funds = 0;
        stage.Start(ref funds);
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "Active work allowed a recipe change");
        stage.AdvanceTicks(stage.FirstActive!.DurationTicks);
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "Buffered products allowed a recipe change");
        var product = stage.GetOutputSlot(0).Item!;
        stage.TakeOutput(product);
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "An outgoing shipment allowed a recipe change");
        stage.CompleteOutput(product);
        Require(furnace.TrySelectRecipe(RecipeManager.IronSmeltingId) && furnace.TrySelectRecipe(null) && furnace.Machine == null,
            "An empty primitive could not switch or clear its recipe");
        var world = new FactoryWorld(freeBuild: true);
        Require(world.TryPlace(BuildingKind.Furnace, FurnaceCell, 0), "Could not place save fixture");
        furnace = world.At(FurnaceCell)!;
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId) && furnace.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)),
            "Could not stage selected stock");
        var restored = FactoryWorld.Deserialize(world.Serialize()).At(FurnaceCell)!;
        Require(restored.SelectedRecipeId == RecipeManager.CopperSmeltingId && restored.GetInputSlot(0).Count == 1,
            "Reload lost the selected recipe or stock");
    }

    private static void ResearchEngineStudy()
    {
        var research = ResearchManager.Instance;
        // Leave room for the 1,500-point engine after the deliberate storage pause.
        research.ImportUnlocks([.. ResearchSystem.AllMachineTechnologies, ResearchManager.DataStorageTechnology]);
        research.ImportQueue(null, 0);
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100 });
        var lab = ResearchSystem.BuildStation(world, FurnaceCell);
        var engine = ItemManager.Instance.Create(FoldingEngines.Level1Id);
        int value = research.GetResearchValue(engine);
        Require(world.FeedMachine(lab, engine, 1) == 1, "Research lab refused an engine");
        world.AdvanceTicks(1);
        Require(lab.IsProducing && lab.GetInputSlot(0).Occupied == 1,
            "Research did not claim its engine sample");
        world.AdvanceTicks(7);
        research.ApplyData(research.StoredDataCapacity);
        world.AdvanceTicks(lab.ProcessingDurationTicks);
        Require(lab.Machine!.StudyPausedForStorage && !lab.IsProducing && lab.ProcessingElapsedTicks == 7 &&
            lab.GetInputSlot(0) is { Count: 1, Occupied: 1 } && research.GetResearchValue(engine) == value &&
            world.TryTakeStock(new(lab, lab, StockArea.Input, 0), engine.Id, 0).Count == 0,
            "A paused study released its claimed engine");
        research.ImportQueue(null, 0);
        world.AdvanceTicks(lab.ProcessingDurationTicks - 7);
        Require(lab.InputCount == 0 && research.StoredData == value - 7 &&
            research.GetResearchValue(engine) == value - 10, "Engine study failed to consume and settle one engine");
    }

    private static void OutputBlockage()
    {
        var world = new FactoryWorld(freeBuild: true);
        Require(world.TryPlace(BuildingKind.Furnace, FurnaceCell, 0), "Could not place the output blockage fixture");
        var furnace = world.At(FurnaceCell)!;
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select the output blockage recipe");
        var stage = furnace.Machine!;
        world.AdvanceTicks(1);
        var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
        Require(stage.Accept(ore) && world.StartMachines() && stage.IsProducing, "The supplied furnace did not start");
        int duration = stage.FirstActive!.DurationTicks;
        Require(stage.AdvanceTicks(duration) && stage.Accept(ore) && world.StartMachines() && stage.IsProducing &&
            stage.AdvanceTicks(duration) && stage.OutputCount == 2 && stage.Accept(ore),
            "The furnace did not buffer two complete batches");
        Require(world.StartMachines() && stage.IsOutputBlocked && !stage.IsProducing && stage.InputCount == 1,
            "A full output did not report blockage while preserving the next batch's ingredient");
        Require(!world.StartMachines() && stage.IsOutputBlocked, "An unchanged blocked stage reported another state change");
        var product = stage.GetOutputSlot(0).Item!;
        stage.TakeOutput(product);
        Require(world.StartMachines() && stage.IsProducing && !stage.IsOutputBlocked,
            "Dispatching buffered output did not restart processing or clear the blocked status");
        Require(!stage.AdvanceTicks(duration) && stage.IsOutputBlocked && !stage.IsProducing &&
            stage.FirstActive!.ElapsedTicks == duration, "An in-flight output did not hold the completed job at full progress");
        stage.CompleteOutput(product);
        Require(stage.AdvanceTicks(1) && !stage.IsOutputBlocked && stage.InputCount == 0 && stage.OutputCount == 2,
            "The completed job did not settle after the output shipment arrived");
    }

    private static void RestoreActiveFurnace()
    {
        var furnace = PlacedBuilding.Deserialize(new BuildingSaveData
        {
            Kind = BuildingKind.Furnace, CellX = FurnaceCell.X, CellY = FurnaceCell.Y,
            SelectedRecipeId = RecipeManager.IronSmeltingId,
            Processing = new()
            {
                Inputs = [new() { ItemId = ItemManager.IronOreId, Count = 2 }],
                Jobs = [new() { RecipeId = RecipeManager.IronSmeltingId, ItemId = ItemManager.IronOreId, InputAmounts = [2], ElapsedTicks = 25, DurationTicks = 40 }],
            },
        });
        Require(furnace.SelectedRecipeId == RecipeManager.IronSmeltingId && furnace.ProcessingElapsedTicks == 25 &&
            furnace.GetInputSlot(0) is { Count: 2, Occupied: 2 }, "Restored active work lost its recipe, stock or progress");
        bool rejected = false;
        var unidentified = furnace.Serialize();
        unidentified.SelectedRecipeId = null;
        try { PlacedBuilding.Deserialize(unidentified); }
        catch (ArgumentException) { rejected = true; }
        Require(rejected, "Saved job without a selected recipe was accepted");
        var malformed = furnace.Serialize();
        malformed.Processing!.Inputs.Add(new() { ItemId = ItemManager.CopperOreId, Count = 1 });
        rejected = false;
        try { PlacedBuilding.Deserialize(malformed); }
        catch (ArgumentException) { rejected = true; }
        Require(rejected, "Incompatible saved stock was silently discarded");
    }

    private static void NullableInputFilter()
    {
        var furnace = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Furnace), FurnaceCell, 0, false);
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select filter fixture recipe");
        furnace.SetInputSlotFilter(0, null);
        Require(furnace.GetInputSlotFilter(0) == null && furnace.Machine!.CanAccept(ItemManager.Instance.Create(ItemManager.IronOreId)),
            "An unrestricted filter rejected a supported item");
        furnace.SetInputSlotFilter(0, ItemManager.CopperOreId);
        Require(!furnace.Machine!.CanAccept(ItemManager.Instance.Create(ItemManager.IronOreId)), "Scalar filter accepted a different item");
        furnace.SetInputSlotFilter(0, null);
        var restored = PlacedBuilding.Deserialize(furnace.Serialize());
        Require(restored.SelectedRecipeId == RecipeManager.CopperSmeltingId && restored.GetInputSlotFilter(0) == null,
            "Saving reset the unrestricted filter");
        Require(restored.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Unrestricted input refused the ingredient");
        bool rejected = false;
        try { restored.SetInputSlotFilter(0, ItemManager.IronOreId); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && restored.GetInputSlot(0).Count == 1, "Changing a stocked physical filter lost inventory");
    }

    private static void AssemblerRecipeSlots()
    {
        var assembler = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Assembler), FurnaceCell, 0, false);
        Require(assembler.Definition.Size == Vector2I.One, "Demo assembler must occupy a single cell");
        Require(assembler.TrySelectRecipe("opposed_crystal_core"), "Could not select unequal ingredient quantities");
        var core = assembler.Machine!;
        var wafer = ItemManager.Instance.Create("singularity_wafer");
        var ingot = ItemManager.Instance.Create("copper_ingot");
        Require(core.InputCapacity == 6 && core.Accept(wafer, 4) && !core.CanAccept(wafer) && core.CanReceive &&
            core.Accept(ingot, 2) && !core.CanAccept(ingot) && !core.CanReceive,
            "Each ingredient must have room for exactly two batches regardless of free space in other slots");
        core.ClearItems();
        Require(assembler.TrySelectRecipe("singularity_battery"), "Could not select the three-input assembly recipe");
        var stage = assembler.Machine!;
        var recipe = stage.Recipes[0].Recipe;
        Require(stage.InputSlotCount == 3 && stage.OutputSlotCount == 1, "Assembly slots did not follow the selected recipe");
        for (int i = 0; i < recipe.Inputs.Count; i++)
        {
            Require(stage.GetInputSlotFilter(i) == recipe.Inputs[i].ResourceId, "Assembly filter did not match the ingredient");
            assembler.SetInputSlotFilter(i, null);
        }
        for (int i = 0; i < recipe.Inputs.Count; i++)
            Require(stage.Accept(ItemManager.Instance.Create(recipe.Inputs[i].ResourceId), recipe.Inputs[i].Amount),
                "An unrestricted assembly slot refused its ingredient quantity");
        assembler = PlacedBuilding.Deserialize(assembler.Serialize());
        stage = assembler.Machine!;
        for (int i = 0; i < recipe.Inputs.Count; i++)
            Require(stage.GetInputSlotFilter(i) == null && stage.GetInputSlot(i).Item?.Id == recipe.Inputs[i].ResourceId &&
                stage.GetInputSlot(i).Count == recipe.Inputs[i].Amount,
                "Saving unrestricted assembly filters merged or moved its input stock");
        Credits funds = 0;
        stage.Start(ref funds);
        Require(stage.IsProducing && stage.AdvanceTicks(recipe.DurationTicks) && stage.GetOutputSlot(0).Item?.Id == "singularity_battery",
            "Three-input assembly failed to produce the selected output");

        var processor = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Processor), FurnaceCell, 0, false);
        Require(processor.TrySelectRecipe("copper_foil"), "Could not select foil production");
        var foil = ItemManager.Instance.Create("copper_foil");
        stage = processor.Machine!;
        Require(stage.InputCapacity == 2 && stage.OutputCapacity == 8 && stage.PutStock(false, 0, foil, 9) == 8 &&
            PlacedBuilding.Deserialize(processor.Serialize()).OutputCount == 8,
            "A four-item batch did not allow eight products through hand transfer and reload");
    }

    private static void BuyerInputSlotSelection()
    {
        var world = new FactoryWorld(4, 2, freeBuild: true);
        Require(world.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0) &&
            world.TryPlace(BuildingKind.Buyer, new Vector2I(2, 0), 0), "Could not place independent buyers");
        var buyer = world.At(Vector2I.Zero)!;
        var other = world.At(new Vector2I(2, 0))!;
        Require(buyer.Machine!.InputSlotCount == 4 && buyer.Machine.OutputSlotCount == 4 && other.Machine!.InputSlotCount == 4,
            $"Buyer cache counts are {buyer.Machine.InputSlotCount} input/{buyer.Machine.OutputSlotCount} output; other input {other.Machine!.InputSlotCount}");
        Require(buyer.GetInputSlotFilter(0) == null && other.GetInputSlotFilter(0) == null, "Buyer selection must start empty");
        buyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
        Require(other.GetInputSlotFilter(0) == null, "Buyer selection was shared across instances");
        var restored = FactoryWorld.Deserialize(world.Serialize()).At(Vector2I.Zero)!;
        Require(restored.GetInputSlotFilter(0) == ItemManager.CopperOreId, "Saving a buyer lost its scalar filter");
        var layout = BlueprintBuildingData.Snapshot(buyer);
        Require(layout.Instantiate().GetInputSlotFilter(0) == ItemManager.CopperOreId, "Blueprint restoration lost the buyer filter");
        var stage = buyer.Machine!;
        int enabled = 0;
        foreach (var option in stage.Recipes) if (option.Enabled) enabled++;
        Require(enabled == 1, "A scalar purchase filter enabled more than one recipe");
        Credits funds = 100;
        stage.Start(ref funds);
        int itemPrice = ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value;
        Require(stage.OutputCount == 4 && funds == 100 - itemPrice * 4, "Selected purchase did not buy four items immediately");
        for (int i = 0; i < 4; i++)
            Require(stage.GetOutputSlot(i).Item?.Id == ItemManager.CopperOreId && stage.GetOutputSlot(i).Count == 1,
                $"Purchase output slot {i} did not contain one purchased item");
        buyer.SetOutputEnabled(2, false);
        Require(stage.GetOutputSlot(2).Count == 0 && !buyer.IsOutputEnabled(2), "Disabling a buyer outlet did not block its stock");
        buyer.SetInputSlotFilter(0, null);
        foreach (var option in stage.Recipes) Require(!option.Enabled, "Clearing the purchase filter left a recipe enabled");
        Require(stage.OutputCount == 3 && stage.GetOutputSlot(0).Item?.Id == ItemManager.CopperOreId,
            "Clearing selection discarded paid products");
    }

    private static void FullSpeedTrade()
    {
        const string ore = ItemManager.CopperOreId;
        Credits price = ItemManager.Instance.GetInfo(ore).Value;
        var world = new FactoryWorld(3, 1, freeBuild: true);
        Require(world.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0) &&
            world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0, variant: 2) &&
            world.TryPlace(BuildingKind.Market, new(2, 0), 0), "Could not connect the level-three trade line");
        var buyer = world.At(Vector2I.Zero)!;
		buyer.SetInputSlotFilter(0, ore);
		for (int port = 1; port < 4; port++) buyer.SetOutputEnabled(port, false);
		var market = world.At(new(2, 0))!.Machine!;
        Require(market.Accept(ItemManager.Instance.Create(ore), amount: 8), "Could not stock the sale queue");
        world.AdvanceTicks(1);
        Require(world.Earned == price * 8 && market.InputCount == 0, "The market left sellable stock for another tick");
        world.AdvanceTicks(10);
		Credits earned = world.Earned;
		world.AdvanceTicks(200);
		Require(world.Earned - earned == price * 100, "The trade line did not sustain 100 actual sales in 200 ticks on a level-three belt");
    }

    private static void IndependentInputSlots()
    {
        var recipe = RecipeManager.Instance.GetInfo("singularity_battery");
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = BuildingKind.Warehouse, CellX = 1, CellY = 1,
                    InputSlots = [new() { ItemId = recipe.Inputs[0].ResourceId, Count = 10 }] },
                new() { Kind = BuildingKind.Warehouse, CellX = 2, CellY = 0,
                    InputSlots = [new() { ItemId = recipe.Inputs[1].ResourceId, Count = 10 }] },
                new() { Kind = BuildingKind.Warehouse, CellX = 2, CellY = 2,
                    InputSlots = [new() { ItemId = recipe.Inputs[0].ResourceId, Count = 10 }] },
                new() { Kind = BuildingKind.Assembler, CellX = 2, CellY = 1, SelectedRecipeId = recipe.Id },
            ],
        });
        world.At(new(1, 1))!.SetOutputFilter(1, recipe.Inputs[0].ResourceId);
        world.At(new(2, 0))!.SetOutputFilter(2, recipe.Inputs[1].ResourceId);
        world.At(new(2, 2))!.SetOutputFilter(0, recipe.Inputs[0].ResourceId);
        var assembler = world.At(new(2, 1))!;
        world.AdvanceTicks(2);
        Require(assembler.GetInputSlot(0).Count == 1 && assembler.GetInputSlot(1).Count == 1,
            "Different input slots could not receive together, or two ports filled the same slot at once");
        world.AdvanceTicks(19);
        Require(assembler.InputCount == 2, "An alternate inlet bypassed an input slot's cooldown");
        world.AdvanceTicks(1);
        Require(assembler.GetInputSlot(0).Count == 2 && assembler.GetInputSlot(1).Count == 2,
            "Independent input slots did not reopen together");
    }

    private static void SourceOutputConnections()
    {
        var world = new FactoryWorld(4, 3, freeBuild: true);
        Require(world.TryPlace(BuildingKind.CopperSource, new Vector2I(1, 1), 0) &&
            world.TryPlace(BuildingKind.Furnace, new Vector2I(2, 1), 0), "Could not place source output fixture");
        var source = world.At(new Vector2I(1, 1))!;
        var receiver = world.At(new Vector2I(2, 1))!;
        int right = -1;
        for (int port = 0; port < source.OutputPorts.Count; port++)
            if (source.OutputPorts[port].Facing == Vector2I.Right) right = port;
        Require(right >= 0, "Source has no right output port");
        int stock = source.RemainingStock;
        world.AdvanceTicks(1);
        Require(source.IsOutputEnabled(right) && source.IsOutputConnected(right) &&
            source.GetOutputSlot(right) is { Count: 1 }, "Connected source outlet did not stage an item");
        for (int port = 0; port < source.OutputPorts.Count; port++)
            Require(port == right || !source.IsOutputEnabled(port) && !source.IsOutputConnected(port) &&
                source.GetOutputSlot(port).Count == 0, $"Unconnected source outlet {port} stayed open or staged stock");
        source.SetOutputEnabled(right, false);
        world.AdvanceTicks(1);
        Require(!source.IsOutputEnabled(right) && source.OutputCount == 0 && source.RemainingStock == stock,
            "Closing a source outlet did not return its staged item to the input buffer");
        source.SetOutputEnabled(right, true);
        world.AdvanceTicks(1);
        Require(source.GetOutputSlot(right) is { Count: 1 }, "Reopened source outlet did not restage stock");
        var loaded = FactoryWorld.Deserialize(world.Serialize());
        var loadedSource = loaded.At(source.Cell)!;
        Require(loadedSource.RemainingStock == stock && loadedSource.GetOutputSlot(right) is { Count: 1 },
            "Reloading dropped the staged source outlet stock");
        Require(world.TryRemove(receiver.Cell), "Could not remove the connected receiver");
        world.AdvanceTicks(1);
        Require(!source.IsOutputConnected(right) && !source.IsOutputEnabled(right) &&
            source.OutputCount == 0 && source.RemainingStock == stock,
            "Cutting a source connection did not return the staged item to the input buffer");
        Require(world.TryPlace(BuildingKind.Furnace, new Vector2I(2, 1), 0), "Could not restore the receiver");
        world.AdvanceTicks(1);
        Require(source.IsOutputConnected(right) && source.IsOutputEnabled(right) &&
            source.GetOutputSlot(right) is { Count: 1 } && source.RemainingStock == stock,
            "Reconnected source outlet did not reopen and restage stock");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
