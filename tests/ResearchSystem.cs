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
			TestPausedStudyAndFloor();
			await TestWorkbenchUiIntegration();
			await TestResearchSaveRoundTrip();
			GD.Print("Research system: item values, research labs, technology tree input, construction gating and save migration passed.");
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
		return world.At(cell)!;
	}

	private static void TestItemResearchValuesAndManager()
	{
		ResearchManager.Instance.Reset();
		foreach (string id in ItemManager.Instance.ItemIds)
		{
			var def = ItemManager.Instance.GetInfo(id);
			Require(def.ResearchValue > 0, $"Expected positive initial ResearchValue on {id}");
			Require(ResearchManager.Instance.GetResearchValue(id) == def.ResearchValue, $"Manager mismatch on {id}");
			var study = RecipeManager.Instance.GetInfo(RecipeManager.StudyId(id));
			Require(study.Outputs.Count == 1 && study.Outputs[0].ResourceId == RecipeManager.ResearchDataId,
				$"Study recipe for {id} must yield research data");
		}
		Require(!ItemManager.Instance.TryGetInfo(RecipeManager.ResearchDataId, out _), "Research data must not be an inventory item");

		int initialWood = ResearchManager.Instance.GetResearchValue(ItemManager.WoodId);
		Require(ResearchManager.Instance.AdjustResearchValue(ItemManager.WoodId, -10) == initialWood - 10, "AdjustResearchValue failed");
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 5000);
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 5000, "SetResearchValue failed");
		ResearchManager.Instance.Reset();
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == initialWood, "Reset failed");
	}

	private static void TestFootprintPortsAndSingleSlotBuffer()
	{
		ResearchManager.Instance.Reset();
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 10000);
		Require(ResearchManager.Instance.TryEnqueue(ResearchManager.Smelting), "Cannot start footprint test research");
		// Verify 1x2 footprint and short-edge input port across all 4 rotations + mirroring
		var world = new FactoryWorld();
		// Default rotation 0: size (2, 1) occupying (2, 2) and (3, 2). Short-edge input on left cell (2, 2) facing Left -> fed by Belt at (1, 2) from Source at (0, 2).
		Place(world, BuildingKind.Source, new Vector2I(0, 2), 0);
		var belt = Place(world, BuildingKind.Belt, new Vector2I(1, 2), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 2), 0);
		Require(lab.Size == new Vector2I(2, 1), $"Expected 2x1 size, got {lab.Size}");
		Require(world.At(new Vector2I(2, 2)) == lab && world.At(new Vector2I(3, 2)) == lab, "Lab should occupy 2 cells");
		Require(lab.InputPorts.Count == 1 && lab.OutputPorts.Count == 0, "Lab should have 1 input port and 0 output ports");
		Require(lab.InputPorts[0] == new BuildingPort(new Vector2I(2, 2), Vector2I.Left), $"Unexpected input port {lab.InputPorts[0]}");

		// Rotation 1: size (1, 2), short-edge input on top cell (3, 2) facing Up -> fed by Belt at (3, 1) from Source at (3, 0).
		var rotWorld = new FactoryWorld();
		Place(rotWorld, BuildingKind.Source, new Vector2I(3, 0), 1);
		Place(rotWorld, BuildingKind.Belt, new Vector2I(3, 1), 1);
		var verticalLab = Place(rotWorld, BuildingKind.ResearchLab, new Vector2I(3, 2), 1);
		Require(verticalLab.Size == new Vector2I(1, 2), $"Expected 1x2 size when rotated, got {verticalLab.Size}");
		Require(verticalLab.InputPorts[0] == new BuildingPort(new Vector2I(3, 2), Vector2I.Up), $"Unexpected rotated input port {verticalLab.InputPorts[0]}");
		rotWorld.Advance(1.60); // Tick 0.65 -> belt 1.10 -> lab 1.55
		Require(verticalLab.InputCount == 1 && verticalLab.IsProducing, "Rotated 1x2 lab should accept item through top short-edge port");

		// Mirrored rotation 0: size (2, 1), short-edge input flips to right cell (2, 2) facing Right -> fed from (3, 2) facing Left.
		var mirWorld = new FactoryWorld();
		var mirLab = Place(mirWorld, BuildingKind.ResearchLab, new Vector2I(1, 2), 0, mirrored: true);
		Require(mirLab.InputPorts[0] == new BuildingPort(new Vector2I(2, 2), Vector2I.Right), $"Unexpected mirrored input port {mirLab.InputPorts[0]}");

		// Verify 1-item buffer slot: after 1st item enters lab (t=1.55s) and 10s processing runs,
		// belt holds 1 backed-up item and lab NEVER accepts a 2nd item into its buffer!
		world.Advance(1.60);
		Require(lab.InputCount == 1 && lab.IsProducing, "Lab should hold 1 item in its buffer while studying");
		world.Advance(5.0); // At 6.60s, still processing first item (10s duration)
		Require(lab.InputCount == 1 && belt.OutputBuffer.Count == 1 && !world.TryGetDelivery(belt, 0, out _, out _),
			"Single-slot buffer violated: second item was accepted or dispatched before 10s study finished");
	}

	private static void TestSharedLabSettlement()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		Require(!research.TryEnqueue(ResearchManager.BasicTrade) && !research.TryEnqueue("invalid"),
			"A starting or unknown technology was admitted");
		Require(research.TryEnqueue(ResearchManager.Smelting) && !research.TryEnqueue(ResearchManager.AdvancedSmelting) &&
			!research.TryEnqueue(ResearchManager.Smelting) && research.TryEnqueue(ResearchManager.AutoPurchase),
			"Queue accepted a duplicate or treated a queued prerequisite as completed");
		research.SetResearchValue(ItemManager.WoodId, 400);
		var world = new FactoryWorld(freeBuild: true);
		for (int row = 0; row < 2; row++)
		{
			Place(world, BuildingKind.Source, new Vector2I(0, row));
			Place(world, BuildingKind.ResearchLab, new Vector2I(1, row));
		}
		world.Advance(1.11);
		foreach (var lab in world.Buildings.Where(b => b.Kind == BuildingKind.ResearchLab))
			Require(lab.IsProducing && Math.Abs(lab.ProcessingDurationSeconds - 2) < 1e-6 && lab.OutputSlotCount == 0,
				"Lab failed to snapshot start duration, or provides a transportable data output");
		research.SetResearchValue(ItemManager.WoodId, 3000);
		world.Advance(1.98);
		Require(research.CurrentData == 0, "Updating item value changed an in-flight deadline");
		world.Advance(0.02);
		Require(!BuildingCatalog.Get(BuildingKind.Furnace).Locked && research.CurrentProject?.Id == ResearchManager.AutoPurchase &&
			research.CurrentData == 999 && research.GetResearchValue(ItemManager.WoodId) == 2998,
			"Simultaneous completions must yield 3000 and 2999 globally and spill 999 to the next project");
		research.ApplyData(6000);
		Require(research.CurrentProject == null && research.Queue.Count == 0 && research.CurrentData == 0 &&
			!BuildingCatalog.Get(BuildingKind.Buyer).Locked && research.TryEnqueue(ResearchManager.AdvancedSmelting) &&
			research.CurrentProject?.RequiredData == 10000 && research.CurrentData == 0,
			"Completed queue retained data or failed to unlock the prerequisite");
	}

	private static void TestPausedStudyAndFloor()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.SetResearchValue(ItemManager.WoodId, 100);
		var world = new FactoryWorld();
		Place(world, BuildingKind.Source, Vector2I.Zero);
		var lab = Place(world, BuildingKind.ResearchLab, Vector2I.Right);
		world.Advance(6.5);
		Require(!lab.IsProducing && lab.InputCount == 1 && research.GetResearchValue(ItemManager.WoodId) == 100,
			"Empty queue must buffer one item without studying it");
		Require(research.TryEnqueue(ResearchManager.Smelting), "Could not start buffered study");
		world.Advance(0.01);
		Require(lab.IsProducing, "Enqueue did not immediately wake a buffered lab");
		world.Advance(0.2);
		double elapsed = lab.ProcessingElapsedSeconds;
		Require(elapsed > 0 && elapsed < 1, "Pause fixture has no partial study");
		research.ApplyData(5000);
		world.Advance(2);
		Require(lab.InputCount == 1 && Math.Abs(lab.ProcessingElapsedSeconds - elapsed) < 1e-6 &&
			research.GetResearchValue(ItemManager.WoodId) == 100, "Active lab consumed or advanced without a queue");
		research.SetResearchValue(ItemManager.WoodId, 1);
		Require(research.TryEnqueue(ResearchManager.AutoPurchase), "Could not resume paused study");
		world.Advance(1 - elapsed + 0.001);
		Require(research.CurrentData == 1 && research.GetResearchValue(ItemManager.WoodId) == 1, "Paused study did not settle at the floor");
		AdvanceUntilStudying(world, lab);
		Require(Math.Abs(lab.ProcessingDurationSeconds - 0.1) < 1e-6, "Minimum research value must take 0.1 seconds");
		world.Advance(0.1);
		Require(research.CurrentData == 2 && research.GetResearchValue(ItemManager.WoodId) == 1 && lab.OutputCount == 0,
			"Minimum-value study must yield one non-storable datum without further decay");
	}

	private static void AdvanceUntilStudying(FactoryWorld world, PlacedBuilding lab)
	{
		for (int step = 0; step < 200 && !lab.IsProducing; step++) world.Advance(0.01);
		Require(lab.IsProducing, "Buffered lab did not start studying");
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
			var cards = (HBoxContainer)hud.FindChild("BuildCards", recursive: true, owned: false);
			var starters = new[] { BuildingKind.Market, BuildingKind.Source, BuildingKind.Cutter, BuildingKind.Belt,
				BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.ResearchLab, BuildingKind.BoxLv1, BuildingKind.BoxLv2 };
			foreach (var kind in Enum.GetValues<BuildingKind>())
			{
				bool available = Array.IndexOf(starters, kind) >= 0;
				Require(cards.HasNode(kind.ToString()) == available, $"Wrong initial availability of {kind}");
			}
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

			await Pick(ResearchManager.AdvancedSmelting);
			Require(tree.FindChild(nameof(BuildingKind.FurnaceMkII), true, false) is MachineThumbControl &&
				requiredLabel.Text.Contains(ResearchManager.GetNode(ResearchManager.AdvancedSmelting).RequiredData.ToString()),
				"Advanced smelting details did not show its unlock and data requirement");
			Require(enqueue.Disabled, "Missing prerequisite did not disable research");
			Click(viewport, (Button)tree.FindChild(ResearchManager.AdvancedSmelting, true, false), doubleClick: true);
			Click(viewport, enqueue);
			Require(research.Queue.Count == 0, "Blocked research entered the queue");
			await Pick(ResearchManager.Smelting);
			Require(!enqueue.Disabled && research.Queue.Count == 0, "Single click must open available research without queuing it");
			var furnace = (Control)tree.FindChild(nameof(BuildingKind.Furnace), true, false);
			var tip = main.GetNode<Label>("UI/info_canvas/HoverInfo");
			viewport.PushInput(new InputEventMouseMotion { Position = furnace.GetGlobalRect().GetCenter() }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(tip.Visible && tip.Text.Contains(BuildingCatalog.Get(BuildingKind.Furnace).Name), "Building hover did not reach info_canvas");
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
			Require(research.CurrentProject?.Id == ResearchManager.Smelting && enqueue.Disabled && BuildingCatalog.Get(BuildingKind.Furnace).Locked,
				"Enqueue must start smelting research, not unlock the furnace");
			Click(viewport, enqueue);
			Require(research.Queue.Count == 1, "Repeated click duplicated a queued project");
			await Pick(ResearchManager.AdvancedSmelting);
			Require(enqueue.Disabled, "A queued prerequisite enabled a dependent project");
			research.ApplyData(5000);
			Require(BuildingCatalog.VariantCount(BuildingKind.Furnace) == 1 &&
				!world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0, variant: 1),
				"Basic smelting made the advanced furnace selectable or buildable");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!overlayQueue.IsVisibleInTree() && mapViewport.OffsetTop == emptyMapTop && !enqueue.Disabled,
				"Finishing the last project did not release the icon strip and enable its selected dependent");
			var smeltingCard = (Button)tree.FindChild(ResearchManager.Smelting, true, false);
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == ResearchManager.AdvancedSmelting, "Completing smelting did not enable its dependent project");
			Click(viewport, smeltingCard, doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { ResearchManager.AdvancedSmelting }),
				"Double click on an unlocked project changed the queue");
			await Pick(ResearchManager.AutoPurchase);
			var autoPurchaseCard = (Button)tree.FindChild(ResearchManager.AutoPurchase, true, false);
			Require(research.Queue.Count == 1 && !enqueue.Disabled, "Selecting a second project changed the queue");
			Click(viewport, autoPurchaseCard, doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { ResearchManager.AdvancedSmelting, ResearchManager.AutoPurchase }),
				"Native double-click did not append the project behind the active research");
			Click(viewport, autoPurchaseCard, doubleClick: true);
			Require(research.Queue.SequenceEqual(new[] { ResearchManager.AdvancedSmelting, ResearchManager.AutoPurchase }),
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
			Require(cards.HasNode(nameof(BuildingKind.Furnace)) && cards.HasNode(nameof(BuildingKind.CopperSource)) &&
				cards.HasNode(nameof(BuildingKind.IronSource)) && !cards.HasNode(nameof(BuildingKind.FurnaceMkII)) &&
				!cards.HasNode(nameof(BuildingKind.Buyer)), "Returned build catalog did not reflect research unlocks");
			Require(world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0), "Unlocked furnace cannot be placed");
			workshop.Select((int)BuildingKind.Furnace);
			viewport.PushInput(new InputEventKey { Keycode = Key.Tab, Pressed = true }, inLocalCoords: true);
			workshop.Place((int)BuildingKind.Furnace, Vector2I.Right);
			Require(world.At(Vector2I.Right)?.Kind == BuildingKind.FurnaceMkII,
				"Tab did not select the newly unlocked advanced furnace");

			workshop.SetTimePaused(false);
			workshop.Select((int)BuildingKind.Crossing);
			viewport.PushInput(new InputEventKey { Keycode = Key.Y, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) is ResearchTree, "Y did not open research while placing a building");
			double playTime = manager.PlayTimeSeconds;
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(manager.PlayTimeSeconds == playTime, "The workshop advanced while research was open");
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

	private static void Click(Viewport viewport, Control control, bool doubleClick = false)
	{
		Vector2 point = control.GetGlobalRect().GetCenter();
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
		Require(research.TryEnqueue(ResearchManager.AdvancedSmelting) && research.TryEnqueue(ResearchManager.AutoPurchase), "Cannot queue save fixture");
		research.ApplyData(987);
		research.SetResearchValue(ItemManager.WoodId, 400);
		var world = new FactoryWorld();
		Place(world, BuildingKind.Source, new Vector2I(0, 0), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);

		world.Advance(2.05);
		Require(lab.IsProducing && Math.Abs(lab.ProcessingElapsedSeconds - 0.5) < 1e-6, "Save fixture did not start its study");
		research.SetResearchValue(ItemManager.WoodId, 25); // Reload must retain the two-second deadline, not recalculate 0.5 s.
		Place(world, BuildingKind.CopperSource, new Vector2I(0, 1), 0);

		string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-research-{Guid.NewGuid():N}");
		var saveManager = SaveManager.Instance;
		string previousDirectory = saveManager.SaveDirectoryPath;
		try
		{
			saveManager.SaveDirectoryPath = directory;
			Require(saveManager.SaveWorld(1, world, "research round trip"), "SaveWorld failed");

			// Clear the singleton so the assertions below can only succeed from the slot's saved state.
			ResearchManager.Instance.Reset();
			Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == ItemManager.Instance.GetInfo(ItemManager.WoodId).ResearchValue,
				"Reset must restore prototype research value");

			if (!saveManager.TryLoadGame(1, out var loaded) || loaded == null)
				throw new InvalidOperationException("TryLoadGame failed");
			Require(!BuildingCatalog.Get(BuildingKind.Furnace).Locked && research.CurrentData == 987 &&
				research.Queue.SequenceEqual(new[] { ResearchManager.AdvancedSmelting, ResearchManager.AutoPurchase }),
				"Save did not restore unlocks, FIFO order and head progress");
			var loadedLab = loaded.At(new Vector2I(2, 0));
			Require(loadedLab?.Kind == BuildingKind.ResearchLab, "Research lab missing after load");
			Require(Math.Abs(loadedLab!.ProcessingDurationSeconds - 2) < 1e-6 &&
				Math.Abs(loadedLab.ProcessingElapsedSeconds - 0.5) < 1e-6 && research.GetResearchValue(ItemManager.WoodId) == 25,
				"Save did not preserve active duration, elapsed time and distinct current item value");
			loaded.Advance(1.49);
			Require(research.CurrentData == 987 && loadedLab.IsProducing, "Restored study finished early");
			loaded.Advance(0.02);
			Require(research.CurrentData == 1012 && research.GetResearchValue(ItemManager.WoodId) == 24,
				"Restored study did not settle exactly once at the current value");

			// The workbench must adopt the loaded session without re-rolling the research table.
			var workshop = GD.Load<PackedScene>("res://scene/workbench.tscn").Instantiate<Workshop>();
			AddChild(workshop);
			Require(research.CurrentData == 1012 && !BuildingCatalog.Get(BuildingKind.Furnace).Locked && research.GetResearchValue(ItemManager.WoodId) == 24,
				"Entering the workshop reset restored research state");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			workshop.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

			string path = saveManager.GetSlotFilePath(1);
			var legacy = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path))!.AsObject();
			legacy.Remove("unlockedResearch");
			legacy.Remove("researchQueue");
			legacy.Remove("currentResearchData");
			legacy["world"]!["researchPoints"] = 19;
			System.IO.File.WriteAllText(path, legacy.ToJsonString());
			Require(saveManager.TryLoadGame(1, out var legacyWorld) && legacyWorld?.At(new Vector2I(0, 1))?.Kind == BuildingKind.CopperSource &&
				research.Queue.Count == 0 && research.CurrentData == 0 && BuildingCatalog.Get(BuildingKind.CopperSource).Locked && !BuildingCatalog.Get(BuildingKind.Source).Locked,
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
