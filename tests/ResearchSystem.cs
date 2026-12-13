using System;
using System.Linq;
using Godot;

public partial class ResearchSystem : Node
{
	public override async void _Ready()
	{
		try
		{
			TestItemResearchValuesAndManager();
			TestFootprintPortsAndSingleSlotBuffer();
			TestSharedLabSettlement();
			TestHigherLevelStudy();
			TestPausedStudyAndFloor();
			TestBlueprintTechnologyGate();
			await TestBlueprintGateUi();
			await TestWorkbenchUiIntegration();
			await TestResearchSaveRoundTrip();
			GD.Print("Research system: item values, research labs, technology tree input, construction gating, blueprint technology gates and save migration passed.");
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

	private static PlacedBuilding Place(FactoryWorld world, BuildingKind kind, Vector2I cell, int rotation = 0, bool mirrored = false)
	{
		Require(world.TryPlace(kind, cell, rotation, 0, mirrored), $"Cannot place {kind} at {cell} rot={rotation} mir={mirrored}");
		var building = world.At(cell)!;
		if (kind == BuildingKind.Furnace) Require(building.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Cannot configure furnace");
		return building;
	}

	private static void TestItemResearchValuesAndManager()
	{
		ResearchManager.Instance.Reset();
		foreach (string id in ItemManager.Instance.ItemIds)
		{
			var def = ItemManager.Instance.GetInfo(id);
			bool studyable = MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).Recipes.Any(r => r.StudyItemId == id);
			Require((def.ResearchValue > 0) == studyable, $"Unexpected initial research yield on {id}");
			Require(ResearchManager.Instance.GetResearchValue(id) == def.ResearchValue, $"Manager mismatch on {id}");
			if (!studyable) continue;
			var study = RecipeManager.Instance.GetInfo(RecipeManager.StudyId(id));
			Require(study.Outputs.Count == 1 && study.Outputs[0].ResourceId == RecipeManager.ResearchDataId,
				$"Study recipe for {id} must yield research data");
		}
		Require(!ItemManager.Instance.TryGetInfo(RecipeManager.ResearchDataId, out _), "Research data must not be an inventory item");

		int initialOre = ResearchManager.Instance.GetResearchValue(ItemManager.CopperOreId);
		Require(ResearchManager.Instance.AdjustResearchValue(ItemManager.CopperOreId, -10) == initialOre - 10, "AdjustResearchValue failed");
		ResearchManager.Instance.SetResearchValue(ItemManager.CopperOreId, 5000);
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.CopperOreId) == 5000, "SetResearchValue failed");
		ResearchManager.Instance.Reset();
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.CopperOreId) == initialOre, "Reset failed");
	}

	private static void TestHigherLevelStudy()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.TryEnqueue(ResearchManager.Smelting);
		research.SetResearchValue(ItemManager.CopperOreId, 1);
		var world = new FactoryWorld(freeBuild: true);
		Place(world, BuildingKind.CopperSource, Vector2I.Zero);
		var lab = Place(world, BuildingKind.ResearchLab, Vector2I.Right);
		world.AdvanceTicks(14 + 79);
		Require(lab.ProcessingElapsedTicks == 79 && research.CurrentData == 0, "Level-two ore finished before its 80th study tick");
		world.AdvanceTicks(1);
		Require(research.CurrentData == 1 && lab.InputCount == 0, "Level-two ore did not finish on tick 80 at minimum research value");
	}

	private static void TestFootprintPortsAndSingleSlotBuffer()
	{
		ResearchManager.Instance.Reset();
		ResearchManager.Instance.SetResearchValue(ItemManager.CopperOreId, 10000);
		Require(ResearchManager.Instance.TryEnqueue(ResearchManager.Smelting), "Cannot start footprint test research");
		// Verify 1x2 footprint and short-edge input port across all 4 rotations + mirroring
		var world = new FactoryWorld();
		// Default rotation 0: size (2, 1) occupying (2, 2) and (3, 2). Short-edge input on left cell (2, 2) facing Left -> fed by Belt at (1, 2) from Source at (0, 2).
		Place(world, BuildingKind.CopperSource, new Vector2I(0, 2), 0);
		var belt = Place(world, BuildingKind.Belt, new Vector2I(1, 2), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 2), 0);
		Require(lab.Size == new Vector2I(2, 1), $"Expected 2x1 size, got {lab.Size}");
		Require(world.At(new Vector2I(2, 2)) == lab && world.At(new Vector2I(3, 2)) == lab, "Lab should occupy 2 cells");
		Require(lab.InputPorts.Count == 1 && lab.OutputPorts.Count == 0, "Lab should have 1 input port and 0 output ports");
		Require(lab.InputPorts[0] == new BuildingPort(new Vector2I(2, 2), Vector2I.Left), $"Unexpected input port {lab.InputPorts[0]}");

		// Rotation 1: size (1, 2), short-edge input on top cell (3, 2) facing Up -> fed by Belt at (3, 1) from Source at (3, 0).
		var rotWorld = new FactoryWorld();
		Place(rotWorld, BuildingKind.CopperSource, new Vector2I(3, 0), 1);
		Place(rotWorld, BuildingKind.Belt, new Vector2I(3, 1), 1);
		var verticalLab = Place(rotWorld, BuildingKind.ResearchLab, new Vector2I(3, 2), 1);
		Require(verticalLab.Size == new Vector2I(1, 2), $"Expected 1x2 size when rotated, got {verticalLab.Size}");
		Require(verticalLab.InputPorts[0] == new BuildingPort(new Vector2I(3, 2), Vector2I.Up), $"Unexpected rotated input port {verticalLab.InputPorts[0]}");
		int firstArrival = RecipeManager.Instance.GetInfo(RecipeManager.SourceId(ItemManager.CopperOreId)).DurationTicks + 3 * belt.Definition.HalfTransferTicks;
		rotWorld.AdvanceTicks(firstArrival);
		Require(verticalLab.InputCount == 1 && verticalLab.IsProducing, "Rotated 1x2 lab should accept item through top short-edge port");

		// Mirrored rotation 0: size (2, 1), short-edge input flips to right cell (2, 2) facing Right -> fed from (3, 2) facing Left.
		var mirWorld = new FactoryWorld();
		var mirLab = Place(mirWorld, BuildingKind.ResearchLab, new Vector2I(1, 2), 0, mirrored: true);
		Require(mirLab.InputPorts[0] == new BuildingPort(new Vector2I(2, 2), Vector2I.Right), $"Unexpected mirrored input port {mirLab.InputPorts[0]}");

		// Source to belt, A to B and B to lab are three half-cell legs.
		world.AdvanceTicks(firstArrival);
		Require(lab.InputCount == 1 && lab.IsProducing, "Lab should hold 1 item in its buffer while studying");
		world.AdvanceTicks(belt.Definition.HalfTransferTicks + 1);
		Require(lab.InputCount == 1 && belt.InputCount == 1 && belt.OutputCount == 1 && !world.TryGetDelivery(belt, 0, out _, out _),
			"Belt retained A/B while the lab input stayed occupied");
	}

	private static void TestSharedLabSettlement()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		Require(!research.TryEnqueue(ResearchManager.BasicTrade) && !research.TryEnqueue("invalid"),
			"A starting or unknown technology was admitted");
		Require(research.TryEnqueue(ResearchManager.Smelting) && !research.TryEnqueue(ResearchManager.Assembly) &&
			!research.TryEnqueue(ResearchManager.Smelting) && research.TryEnqueue(ResearchManager.AutoPurchase),
			"Queue accepted a duplicate or treated a queued prerequisite as completed");
		research.SetResearchValue(ItemManager.CopperOreId, 400);
		var world = new FactoryWorld(freeBuild: true);
		for (int row = 0; row < 2; row++)
		{
			Place(world, BuildingKind.CopperSource, new Vector2I(0, row));
			Place(world, BuildingKind.ResearchLab, new Vector2I(1, row));
		}
		world.AdvanceTicks(14);
		foreach (var lab in world.Buildings.Where(b => b.Kind == BuildingKind.ResearchLab))
			Require(lab.IsProducing && lab.ProcessingDurationTicks == 80 && lab.OutputSlotCount == 0,
				"Lab failed to snapshot start duration, or provides a transportable data output");
		research.SetResearchValue(ItemManager.CopperOreId, 3000);
		world.AdvanceTicks(79);
		Require(research.CurrentData == 0, "Updating item value changed an in-flight deadline");
		world.AdvanceTicks(1);
		Require(!MachineManager.Instance.Create(BuildingKind.Furnace).Locked && research.CurrentProject?.Id == ResearchManager.AutoPurchase &&
			research.CurrentData == 999 && research.GetResearchValue(ItemManager.CopperOreId) == 2998,
			"Simultaneous completions must yield 3000 and 2999 globally and spill 999 to the next project");
		research.ApplyData(6000);
		Require(research.CurrentProject == null && research.Queue.Count == 0 && research.CurrentData == 0 &&
			!MachineManager.Instance.Create(BuildingKind.Buyer).Locked && research.TryEnqueue(ResearchManager.Assembly) &&
			research.CurrentProject?.RequiredData == 10000 && research.CurrentData == 0,
			"Completed queue retained data or failed to unlock the prerequisite");
	}

	private static void TestPausedStudyAndFloor()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.SetResearchValue(ItemManager.CopperOreId, 100);
		var world = new FactoryWorld();
		Place(world, BuildingKind.CopperSource, Vector2I.Zero);
		var lab = Place(world, BuildingKind.ResearchLab, Vector2I.Right);
		world.AdvanceTicks(130);
		Require(!lab.IsProducing && lab.InputCount == 1 && research.GetResearchValue(ItemManager.CopperOreId) == 100,
			"Empty queue must buffer one item without studying it");
		Require(research.TryEnqueue(ResearchManager.Smelting), "Could not start buffered study");
		world.AdvanceTicks(1);
		Require(lab.IsProducing, "Enqueue did not immediately wake a buffered lab");
		world.AdvanceTicks(4);
		int elapsed = lab.ProcessingElapsedTicks;
		Require(elapsed > 0 && elapsed < 20, "Pause fixture has no partial study");
		research.ApplyData(5000);
		world.AdvanceTicks(40);
		Require(lab.InputCount == 1 && lab.ProcessingElapsedTicks == elapsed &&
			research.GetResearchValue(ItemManager.CopperOreId) == 100, "Active lab consumed or advanced without a queue");
		research.SetResearchValue(ItemManager.CopperOreId, 1);
		Require(research.TryEnqueue(ResearchManager.AutoPurchase), "Could not resume paused study");
		world.AdvanceTicks(80 - elapsed);
		Require(research.CurrentData == 1 && research.GetResearchValue(ItemManager.CopperOreId) == 1, "Paused study did not settle at the floor");
		AdvanceUntilStudying(world, lab);
		Require(lab.ProcessingDurationTicks == 80, "Minimum research difficulty must use 80 ticks");
		world.AdvanceTicks(80);
		Require(research.CurrentData == 2 && research.GetResearchValue(ItemManager.CopperOreId) == 1 && lab.OutputCount == 0,
			"Minimum-value study must yield one non-storable datum without further decay");
	}

	private static void AdvanceUntilStudying(FactoryWorld world, PlacedBuilding lab)
	{
		for (int step = 0; step < 200 && !lab.IsProducing; step++) world.AdvanceTicks(1);
		Require(lab.IsProducing, "Buffered lab did not start studying");
	}

	private static void TestBlueprintTechnologyGate()
	{
		ResearchManager.Instance.Reset();
		var smelting = new FactoryWorld(3, 3, freeBuild: true);
		Place(smelting, BuildingKind.Belt, new Vector2I(0, 1), 0);
		Place(smelting, BuildingKind.Belt, new Vector2I(1, 1), 0);
		Place(smelting, BuildingKind.Furnace, new Vector2I(2, 1), 0);
		var blueprints = BlueprintManager.Instance;
		string? furnaceId = null;
		string? buyerId = null;
		var manager = GameManager.Instance;
		try
		{
			Require(blueprints.SaveFromWorld(null, "gated furnace", 1, smelting, out var furnace, savePath: null).Ok,
				"Could not save the furnace blueprint");
			furnaceId = (furnace ?? throw new InvalidOperationException("The saved furnace blueprint is missing")).Id;
			Require(ResearchManager.Instance.MissingBlueprintResearch(furnace) == "熔炼",
				"A blueprint with a furnace did not require smelting");

			var parent = new FactoryWorld(5, 5, freeBuild: true);
			Place(parent, BuildingKind.Belt, new Vector2I(0, 1), 0);
			Place(parent, BuildingKind.Belt, new Vector2I(1, 1), 0);
			parent.AssignBoxBlueprint(Place(parent, BuildingKind.BoxLv1, new Vector2I(2, 1)), furnace);
			Place(parent, BuildingKind.Belt, new Vector2I(3, 1), 0);
			Place(parent, BuildingKind.Belt, new Vector2I(4, 1), 0);
			var nested = BlueprintCompiler.Compile(parent, 2, blueprints.Get);
			Require(nested.Ok && ResearchManager.Instance.MissingBlueprintResearch(new BoxBlueprint { Compiled = nested.Compiled }) == "熔炼",
				"A nested locked building was not reported: " + nested.Message);

			var sandbox = new FactoryWorld(3, 3, freeBuild: true);
			sandbox.AssignBoxBlueprint(Place(sandbox, BuildingKind.BoxLv1, new Vector2I(1, 1)), furnace);
			Require(sandbox.At(new Vector2I(1, 1))!.Box != null, "The workbench could not design with a locked building");

			var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 200 });
			manager.AttachSession(1, "blueprint technology gate", 0, world);
			var box = Place(world, BuildingKind.BoxLv1, new Vector2I(2, 2));
			world.AssignBoxBlueprint(box, furnace);
			Require(box.Box == null && box.Blueprint == furnace && box.BlueprintLocked,
				"A factory box ran a blueprint with locked buildings");
			world.AdvanceTicks(100);
			Require(box.Box == null && !world.HasMovingItems && world.Earned == 0, "A locked blueprint processed items");
			Require(ResearchManager.Instance.TryEnqueue(ResearchManager.Smelting), "Could not queue smelting");
			ResearchManager.Instance.ApplyData(ResearchManager.GetNode(ResearchManager.Smelting).RequiredData - 1);
			Require(box.Box == null && box.BlueprintLocked, "Partial research started the waiting box");
			ResearchManager.Instance.ApplyData(1);
			Require(box.Box != null && !box.BlueprintLocked,
				"Completing the blueprint's technology did not start the waiting box");
			Place(world, BuildingKind.CopperSource, new Vector2I(1, 2), 0);
			Place(world, BuildingKind.Market, new Vector2I(3, 2), 0);
			world.AdvanceTicks(1200);
			Require(world.Earned == 40, $"The unlocked box did not smelt and sell its shipment: {world.Earned}");

			var purchasing = new FactoryWorld(3, 3, freeBuild: true);
			var buyerBuilding = Place(purchasing, BuildingKind.Buyer, new Vector2I(2, 1), 0);
			buyerBuilding.SetInputSlotFilter(0, ItemManager.CopperOreId);
			var selling = new FactoryWorld(3, 3, freeBuild: true);
			Place(selling, BuildingKind.Market, new Vector2I(0, 1), 0);
			Require(blueprints.SaveFromWorld(null, "gated buyer", 1, purchasing, out var buyer, savePath: null).Ok,
				"Could not save the buyer blueprint");
			buyerId = (buyer ?? throw new InvalidOperationException("The saved buyer blueprint is missing")).Id;
			var trading = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 300 });
			manager.AttachSession(1, "blueprint technology gate", 0, trading);
			var trader = Place(trading, BuildingKind.BoxLv1, new Vector2I(0, 0));
			trading.AssignBoxBlueprint(trader, buyer);
			Require(trader.Box == null && trader.BlueprintLocked, "A factory box ran a blueprint with a locked buyer");
			Require(blueprints.SaveFromWorld(buyer.Id, "gated market", 1, selling, out var market, savePath: null).Ok &&
				trader.Box != null && trader.Blueprint == market && !trader.BlueprintLocked,
				"Editing the bound blueprint did not start its box");
			Require(blueprints.SaveFromWorld(buyer.Id, "gated buyer again", 1, purchasing, out var locked, savePath: null).Ok &&
				trader.Box == null && trader.Blueprint == locked && trader.BlueprintLocked,
				"Editing the bound blueprint did not stop its box");

			var saved = System.Text.Json.JsonSerializer.Deserialize<FactoryWorldSaveData>(System.Text.Json.JsonSerializer.Serialize(trading.Serialize()))!;
			var loaded = FactoryWorld.Deserialize(saved);
			var loadedTrader = loaded.At(trader.Cell)!;
			Require(loadedTrader.Box == null && loadedTrader.BlueprintLocked && loaded.LoadWarnings.Count == 1 &&
				loaded.LoadWarnings[0].Contains("未解锁科技", StringComparison.Ordinal),
				"Loading did not report a box waiting for technology: " + string.Join("; ", loaded.LoadWarnings));
			Require(ResearchManager.Instance.TryEnqueue(ResearchManager.AutoPurchase), "Could not queue automatic purchasing");
			ResearchManager.Instance.SetResearchValue(ItemManager.CopperOreId, ResearchManager.GetNode(ResearchManager.AutoPurchase).RequiredData);
			Place(loaded, BuildingKind.CopperSource, new Vector2I(0, 2));
			Place(loaded, BuildingKind.ResearchLab, new Vector2I(1, 2));
			loaded.AdvanceTicks(200);
			bool buyerRuns = false;
			if (loadedTrader.Box is { } resumedTrader)
				foreach (var device in resumedTrader.Devices.Values)
					buyerRuns |= device.Kind == BuildingKind.Buyer;
			Require(buyerRuns, "The loaded box did not start once its technology was unlocked");

			string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-gate-{Guid.NewGuid():N}");
			var saves = SaveManager.Instance;
			string previousDirectory = saves.SaveDirectoryPath;
			try
			{
				saves.SaveDirectoryPath = directory;
				Require(ResearchManager.Instance.TryEnqueue(ResearchManager.Assembly), "Could not queue advanced smelting");
				ResearchManager.Instance.ApplyData(123);
				Require(saves.SaveWorld(1, trading, "technology gate", GameManager.Instance.PlayTimeTicks), "SaveWorld failed");
				ResearchManager.Instance.Reset();
				Require(saves.TryLoadGame(1, out var resumed) && resumed!.At(trader.Cell)!.Box != null && resumed.LoadWarnings.Count == 0 &&
					ResearchManager.Instance.CurrentProject?.Id == ResearchManager.Assembly && ResearchManager.Instance.CurrentData == 123,
					"Loading did not restore technology before its boxes and preserve queued research");
			}
			finally
			{
				saves.SaveDirectoryPath = previousDirectory;
				if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
			}
		}
		finally
		{
			if (buyerId != null) blueprints.Delete(buyerId, savePath: null);
			if (furnaceId != null) blueprints.Delete(furnaceId, savePath: null);
			manager.EndSession();
			ResearchManager.Instance.Reset();
		}
	}

	private async System.Threading.Tasks.Task TestBlueprintGateUi()
	{
		ResearchManager.Instance.Reset();
		var manager = GameManager.Instance;
		var world = new FactoryWorld();
		manager.AttachSession(1, "blueprint gate test", 0, world);
		var layout = new FactoryWorld(3, 3, freeBuild: true);
		Place(layout, BuildingKind.Belt, new Vector2I(0, 1), 0);
		Place(layout, BuildingKind.Belt, new Vector2I(1, 1), 0);
		Place(layout, BuildingKind.Furnace, new Vector2I(2, 1), 0);
		var blueprints = BlueprintManager.Instance;
		Require(blueprints.SaveFromWorld(null, "locked furnace", 1, layout, out var blueprint, savePath: null).Ok,
			"Could not save the furnace blueprint");
		var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
		main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		var viewport = new SubViewport { Size = new Vector2I(1080, 720) };
		AddChild(viewport);
		try
		{
			viewport.AddChild(main);
			var workshop = (Workshop)main.GetNode<Node>("SceneContent").GetChild(0);
			workshop.SetTimePaused(true);
			var hud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
			var box = Place(world, BuildingKind.BoxLv1, new Vector2I(2, 2));
			var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(2.5f, 2.5f) * FactoryBoard.CellSize));
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			// Hit-test after the inspector's entrance animation and container layout finish.
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			string optionName = "Bp_" + blueprint!.Id;
			var option = hud.FindChild(optionName, true, false) as Button
				?? throw new InvalidOperationException("The inspector did not offer the saved blueprint");
			Require(option.Disabled && box.Box == null, "The factory offered a blueprint with locked buildings");
			Click(viewport, option);
			Require(box.Box == null, "Clicking a locked blueprint started the box");
			var workbench = workshop.GetNode<WorkshopHud>("BlueprintWorkbench/UI/WorkshopHud");
			CheckCategory(workbench, 0, BuildingKind.CopperSource, BuildingKind.IronSource, BuildingKind.SingularityOreSource, BuildingKind.Market, BuildingKind.Buyer);
			CheckCategory(workbench, 1, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			CheckCategory(workbench, 2, BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Warehouse, BuildingKind.Packer, BuildingKind.Unpacker);
			CheckCategory(workbench, 3, BuildingKind.ResearchLab);

			Require(ResearchManager.Instance.TryEnqueue(ResearchManager.Smelting), "Could not queue smelting");
			ResearchManager.Instance.ApplyData(ResearchManager.GetNode(ResearchManager.Smelting).RequiredData);
			workshop.ResumeFromResearch();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			option = hud.FindChild(optionName, true, false) as Button
				?? throw new InvalidOperationException("The inspector lost the saved blueprint after research");
			Require(!option.Disabled,
				"Unlocking the technology did not offer the blueprint");
			Click(viewport, option);
			Require(box.Box != null, "Selecting an unlocked blueprint did not start the box");
		}
		finally
		{
			if (blueprint != null) blueprints.Delete(blueprint.Id, savePath: null);
			viewport.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			manager.EndSession();
			ResearchManager.Instance.Reset();
		}
	}


	private async System.Threading.Tasks.Task TestWorkbenchUiIntegration()
	{
		var manager = GameManager.Instance;
		ResearchManager.Instance.Reset();
		var research = ResearchManager.Instance;
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = manager.StartingFunds });
		manager.AttachSession(1, "technology tree test", 0, world);
		var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
		main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		var viewport = new SubViewport { Size = new Vector2I(1080, 720) };
		AddChild(viewport);
		viewport.AddChild(main);
		var host = main.GetNode<Node>("SceneContent");
		var workshop = (Workshop)host.GetChild(0);
		try
		{
			workshop.SetTimePaused(true);
			workshop.SetMode(1);
			var hud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
			var factoryTab = (TactileTabButton)main.FindChild("FactoryTab", recursive: true, owned: false);
			var blueprintTab = (TactileTabButton)main.FindChild("BlueprintTab", recursive: true, owned: false);
			var researchTab = (TactileTabButton)main.FindChild("ResearchTab", recursive: true, owned: false);
			Require(factoryTab.Active && !blueprintTab.Active && !researchTab.Active,
				"Entering the workshop must highlight the factory workspace tab");
			CheckCategory(hud, 0, BuildingKind.CopperSource, BuildingKind.Market);
			CheckCategory(hud, 1, BuildingKind.Processor, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			CheckCategory(hud, 2, BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Packer, BuildingKind.Unpacker);
			CheckCategory(hud, 3, BuildingKind.ResearchLab);
			Require(!world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0), "Placement bypassed research");
			var cameraPosition = workshop.GetCameraPosition();
			var zoom = workshop.GetZoom();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Click(viewport, researchTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChildCount() == 1 && host.GetChild(0) is ResearchTree && !workshop.IsInsideTree(),
				"The research tree tab did not switch to a standalone research scene");
			Require(researchTab.Active && !factoryTab.Active && !blueprintTab.Active,
				"Opening the research tree must highlight its workspace tab");
			var tree = (ResearchTree)host.GetChild(0);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var map = tree.GetNode<Control>("MapViewport/ResearchMap");
			var mapZoom = map.Scale;
			var pointer = tree.GetNode<Control>("MapViewport").GetGlobalRect().GetCenter();
			void Scroll(MouseButton button) => viewport.PushInput(new InputEventMouseButton
				{ Position = pointer, ButtonIndex = button, Pressed = true }, inLocalCoords: true);
			Scroll(MouseButton.WheelUp);
			Require(map.Scale.X > mapZoom.X, "Mouse wheel did not zoom the research map");
			Scroll(MouseButton.WheelDown);
			var overlayQueue = main.GetNode<GlobalResearchQueue>("GlobalUI/SessionOverlay/ResearchQueue");
			var enqueue = (Button)tree.FindChild("Enqueue", true, false);
			var mapViewport = tree.GetNode<Control>("MapViewport");
			float emptyMapTop = mapViewport.OffsetTop;
			Require(!overlayQueue.IsVisibleInTree() && mapViewport.OffsetTop < overlayQueue.OffsetTop + GlobalResearchQueue.TileHeight,
				"Empty queue reserved the full icon strip");
			var requiredLabel = (Label)tree.FindChild("RequiredData", true, false);
			async System.Threading.Tasks.Task Pick(string id)
			{
				Click(viewport, (Button)tree.FindChild(id, true, false));
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(enqueue.IsVisibleInTree(), $"Clicking {id} did not open research details");
			}

			await Pick(ResearchManager.Assembly);
			Require(tree.FindChild(nameof(BuildingKind.Assembler), true, false) is MachineThumbControl &&
				requiredLabel.Text.Contains(ResearchManager.GetNode(ResearchManager.Assembly).RequiredData.ToString()),
				"Assembly details did not show its unlock and data requirement");
			Require(enqueue.Disabled, "Missing prerequisite did not disable research");
			Click(viewport, (Button)tree.FindChild(ResearchManager.Assembly, true, false), doubleClick: true);
			Click(viewport, enqueue);
			Require(research.Queue.Count == 0, "Blocked research entered the queue");
			await Pick(ResearchManager.Smelting);
			Require(!enqueue.Disabled && research.Queue.Count == 0, "Single click must open available research without queuing it");
			var furnace = (Control)tree.FindChild(nameof(BuildingKind.Furnace), true, false);
			var tip = main.GetNode<Control>("UI/info_canvas/HoverInfo");
			viewport.PushInput(new InputEventMouseMotion { Position = furnace.GetGlobalRect().GetCenter() }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var body = tip.GetNode<Label>("Body");
			Require(tip.Visible && tip.GetNode<Control>("Divider").IsVisibleInTree(),
				"Building hover did not show in info_canvas");
			Require(body.Size.Y <= body.GetMinimumSize().Y + 1 && body.GetRect().End.Y <= tip.Size.Y,
				"Hover kept the height for a previous width or clipped the wrapped body");
			var mapPosition = map.Position;
			var detailPosition = enqueue.GetGlobalRect().Position;
			Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.D, Pressed = true });
			try
			{
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(map.Position.X < mapPosition.X && enqueue.GetGlobalRect().Position == detailPosition,
					"WASD must move the map without moving the detail panel");
			}
			finally
			{
				Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.D, Pressed = false });
			}
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == ResearchManager.Smelting && enqueue.Disabled && MachineManager.Instance.Create(BuildingKind.Furnace).Locked,
				"Enqueue must start smelting research, not unlock the furnace");
			Click(viewport, enqueue);
			Require(research.Queue.Count == 1, "Repeated click duplicated a queued project");
			await Pick(ResearchManager.Assembly);
			Require(enqueue.Disabled, "A queued prerequisite enabled a dependent project");
			research.ApplyData(5000);
			Require(MachineManager.Instance.VariantCount(BuildingKind.Furnace) == 1 &&
				!world.TryPlace(BuildingKind.Assembler, Vector2I.Zero, 0),
				"Basic smelting made the advanced furnace selectable or buildable");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!overlayQueue.IsVisibleInTree() && mapViewport.OffsetTop == emptyMapTop && !enqueue.Disabled,
				"Finishing the last project did not release the icon strip and enable its selected dependent");
			var smeltingCard = (Button)tree.FindChild(ResearchManager.Smelting, true, false);
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == ResearchManager.Assembly, "Completing smelting did not enable its dependent project");
			Click(viewport, smeltingCard, doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { ResearchManager.Assembly }),
				"Double click on an unlocked project changed the queue");
			await Pick(ResearchManager.AutoPurchase);
			var autoPurchaseCard = (Button)tree.FindChild(ResearchManager.AutoPurchase, true, false);
			Require(research.Queue.Count == 1 && !enqueue.Disabled, "Selecting a second project changed the queue");
			Click(viewport, autoPurchaseCard, doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { ResearchManager.Assembly, ResearchManager.AutoPurchase }),
				"Native double-click did not append the project behind the active research");
			Click(viewport, autoPurchaseCard, doubleClick: true);
			Require(research.Queue.SequenceEqual(new[] { ResearchManager.Assembly, ResearchManager.AutoPurchase }),
				"A second double-click duplicated the waiting project");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(overlayQueue.IsVisibleInTree() && overlayQueue.HasNode("Entry0/Icon") && overlayQueue.HasNode("Entry1/Icon") &&
				overlayQueue.GetNode<Label>("Entry0/Progress").Visible && !overlayQueue.GetNode<Label>("Entry1/Progress").Visible &&
				overlayQueue.Size.Y == GlobalResearchQueue.TileHeight && overlayQueue.GlobalPosition == new Vector2(16, 12),
				"Global queue overlay did not expose both queued projects at the top-left corner");
			Require(mapViewport.GetGlobalRect().Position.Y >= overlayQueue.GetGlobalRect().End.Y,
				"Research map overlapped the global queue tiles");
			research.ApplyData(10000);
			Click(viewport, factoryTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) == workshop && workshop.IsTimePaused && workshop.GetCameraPosition() == cameraPosition &&
				workshop.GetZoom() == zoom && factoryTab.Active && !researchTab.Active,
				"Returning did not restore the same workshop, camera, pause state and factory tab");
			CheckCategory(hud, 0, BuildingKind.CopperSource, BuildingKind.IronSource, BuildingKind.SingularityOreSource, BuildingKind.Market);
			CheckCategory(hud, 1, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			Require(world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0), "Unlocked furnace cannot be placed");
			workshop.Select((int)BuildingKind.Assembler);
			workshop.Place((int)BuildingKind.Assembler, Vector2I.Right);
			Require(world.At(Vector2I.Right)?.Kind == BuildingKind.Assembler,
				"Newly unlocked assembler could not be placed");

			workshop.SetTimePaused(false);
			workshop.Select((int)BuildingKind.Crossing);
			viewport.PushInput(new InputEventKey { Keycode = Key.Y, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) is ResearchTree, "Y did not open research while placing a building");
			long playTime = manager.PlayTimeTicks;
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(manager.PlayTimeTicks == playTime, "The workshop advanced while research was open");
			viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) == workshop && !workshop.IsTimePaused && workshop.GetSelection() == (int)BuildingKind.Crossing,
				"Esc did not restore running time and the placement selection from the research tree");

			Click(viewport, blueprintTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(blueprintTab.Active && !factoryTab.Active &&
				((Control)workshop.FindChild("BlueprintPanel", recursive: true, owned: false)).IsVisibleInTree(),
				"The blueprint workspace tab did not reveal the blueprint workbench");
			Click(viewport, factoryTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(factoryTab.Active && !((Control)workshop.FindChild("BlueprintPanel", recursive: true, owned: false)).IsVisibleInTree(),
				"The factory workspace tab did not restore the factory floor");
		}
		finally
		{
			viewport.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			manager.EndSession();
		}
	}

	private static void CheckCategory(WorkshopHud hud, int index, params BuildingKind[] expected)
	{
		var tab = (TactileTabButton)hud.FindChild($"Category{index}", true, false);
		tab.EmitSignal(BaseButton.SignalName.Pressed);
		var cards = hud.FindChild("BuildCards", true, false).GetChildren().Cast<BuildCard>();
		Require(tab.Active && cards.Select(card => card.Kind).SequenceEqual(expected), $"Incorrect build cards in {tab.LabelText}");
	}

	private static void Click(Viewport viewport, Control control, bool doubleClick = false) =>
		Click(viewport, control.GetGlobalRect().GetCenter(), doubleClick);

	private static void Click(Viewport viewport, Vector2 point, bool doubleClick = false)
	{
		viewport.PushInput(new InputEventMouseMotion { Position = point }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = doubleClick }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
	}

	private async System.Threading.Tasks.Task TestResearchSaveRoundTrip()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		Require(research.TryEnqueue(ResearchManager.Smelting), "Cannot queue smelting");
		research.ApplyData(5000);
		Require(research.TryEnqueue(ResearchManager.Assembly) && research.TryEnqueue(ResearchManager.AutoPurchase), "Cannot queue save fixture");
		research.ApplyData(987);
		research.SetResearchValue(ItemManager.CopperOreId, 400);
		var world = new FactoryWorld();
		Place(world, BuildingKind.CopperSource, new Vector2I(0, 0), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);

		world.AdvanceTicks(82); // Supply at 13, three half-cell legs now take 20 ticks each, then nine study ticks.
		Require(lab.IsProducing && lab.ProcessingElapsedTicks == 9, "Save fixture did not start its study");
		research.SetResearchValue(ItemManager.CopperOreId, 25); // Change the yield during the active study.
		Place(world, BuildingKind.IronSource, new Vector2I(0, 1), 0);

		string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-research-{Guid.NewGuid():N}");
		var saveManager = SaveManager.Instance;
		string previousDirectory = saveManager.SaveDirectoryPath;
		try
		{
			saveManager.SaveDirectoryPath = directory;
			Require(saveManager.SaveWorld(1, world, "research round trip", GameManager.Instance.PlayTimeTicks), "SaveWorld failed");

			// Clear the singleton so the assertions below can only succeed from the slot's saved state.
			ResearchManager.Instance.Reset();
			Require(ResearchManager.Instance.GetResearchValue(ItemManager.CopperOreId) == ItemManager.Instance.GetInfo(ItemManager.CopperOreId).ResearchValue,
				"Reset must restore prototype research value");

			if (!saveManager.TryLoadGame(1, out var loaded) || loaded == null)
				throw new InvalidOperationException("TryLoadGame failed");
			Require(!MachineManager.Instance.Create(BuildingKind.Furnace).Locked && research.CurrentData == 987 &&
				research.Queue.SequenceEqual(new[] { ResearchManager.Assembly, ResearchManager.AutoPurchase }),
				"Save did not restore unlocks, FIFO order and head progress");
			var loadedLab = loaded.At(new Vector2I(2, 0));
			Require(loadedLab?.Kind == BuildingKind.ResearchLab, "Research lab missing after load");
			Require(loadedLab!.ProcessingDurationTicks == 80 && loadedLab.ProcessingElapsedTicks == 9 && research.GetResearchValue(ItemManager.CopperOreId) == 25,
				"Save did not preserve active duration, elapsed time and distinct current item value");
			loaded.AdvanceTicks(70);
			Require(research.CurrentData == 987 && loadedLab.IsProducing, "Restored study finished early");
			loaded.AdvanceTicks(1);
			Require(research.CurrentData == 1012 && research.GetResearchValue(ItemManager.CopperOreId) == 24,
				"Restored study did not settle exactly once at the current value");

			// The workbench must adopt the loaded session without re-rolling the research table.
			var workshop = GD.Load<PackedScene>("res://scene/workbench.tscn").Instantiate<Workshop>();
			AddChild(workshop);
			Require(research.CurrentData == 1012 && !MachineManager.Instance.Create(BuildingKind.Furnace).Locked && research.GetResearchValue(ItemManager.CopperOreId) == 24,
				"Entering the workshop reset restored research state");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			workshop.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

			string path = saveManager.GetSlotFilePath(1);
			var legacy = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path))!.AsObject();
			legacy.Remove("prototypes");
			legacy["version"] = 5;
			legacy.Remove("unlockedResearch");
			legacy.Remove("researchQueue");
			legacy.Remove("currentResearchData");
			legacy["world"]!["researchPoints"] = 19;
			System.IO.File.WriteAllText(path, legacy.ToJsonString());
			Require(saveManager.TryLoadGame(1, out var legacyWorld) && legacyWorld?.At(new Vector2I(0, 1))?.Kind == BuildingKind.IronSource &&
				research.Queue.Count == 0 && research.CurrentData == 0 && MachineManager.Instance.Create(BuildingKind.IronSource).Locked && !MachineManager.Instance.Create(BuildingKind.CopperSource).Locked,
				"An older save did not retain placed buildings with the default technology tree");
		}
		finally
		{
			saveManager.SaveDirectoryPath = previousDirectory;
			GameManager.Instance.EndSession();
			ResearchManager.Instance.Reset();
			if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
		}
	}
}
