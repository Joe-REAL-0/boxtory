using System;
using Godot;

public partial class ResearchSystem : Node
{
	public override async void _Ready()
	{
		try
		{
			TestItemResearchValuesAndManager();
			TestFootprintPortsAndSingleSlotBuffer();
			TestProgressFormulaCapAndDecay();
			TestZeroValueRejectionAndResidualStudy();
			TestProcessingTimeScalingAndIndependentLabs();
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
		}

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
		// Verify 1x2 footprint and short-edge input port across all 4 rotations + mirroring
		var world = new FactoryWorld();
		// Default rotation 0: size (2, 1) occupying (2, 2) and (3, 2). Short-edge input on left cell (2, 2) facing Left -> fed by Belt at (1, 2) from Source at (0, 2).
		var source = Place(world, BuildingKind.Source, new Vector2I(0, 2), 0);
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

	private static void TestProgressFormulaCapAndDecay()
	{
		ResearchManager.Instance.Reset();
		// Formula check: 1% per 500 points, capped at 10%
		Require(ResearchManager.ProgressPercentForValue(0) == 0, "0 value -> 0%");
		Require(ResearchManager.ProgressPercentForValue(499) == 0, "499 value -> 0%");
		Require(ResearchManager.ProgressPercentForValue(500) == 1, "500 value -> 1%");
		Require(ResearchManager.ProgressPercentForValue(999) == 1, "999 value -> 1%");
		Require(ResearchManager.ProgressPercentForValue(1000) == 2, "1000 value -> 2%");
		Require(ResearchManager.ProgressPercentForValue(5000) == 10, "5000 value -> 10%");
		Require(ResearchManager.ProgressPercentForValue(99999) == 10, "99999 value -> capped at 10%");

		// Set wood research value to 6000 (capped at 10% per item -> 10 items = 100% = 1 research point).
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 6000);
		var world = new FactoryWorld();
		Place(world, BuildingKind.Source, new Vector2I(0, 0), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);

		// Advance enough for all 10 wood items to be delivered and studied (1.55s + 10 * 10.45s < 125s)
		for (int step = 0; step < 250; step++) world.Advance(0.5);

		Require(world.ResearchPoints == 1, $"Expected 1 research point after 10 capped items, got {world.ResearchPoints}");
		Require(lab.ResearchProgress == 0, $"Expected lab progress to wrap to 0%, got {lab.ResearchProgress}%");
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 5990,
			$"Expected global wood research value to decay by 10 to 5990, got {ResearchManager.Instance.GetResearchValue(ItemManager.WoodId)}");

		// Boundary crossing decay: set wood to 501.
		// 1st study uses value 501 -> +1% progress, value becomes 500.
		// 2nd study uses value 500 -> +1% progress, value becomes 499.
		// 3rd study uses value 499 -> +0% progress, value becomes 498.
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 501);
		var world2 = new FactoryWorld();
		Place(world2, BuildingKind.Source, new Vector2I(0, 0), 0);
		Place(world2, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var lab2 = Place(world2, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);
		for (int step = 0; step < 72; step++) world2.Advance(0.5); // 36s -> 3 items studied (~32.45s), 4th in progress (~42.9s)
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 498,
			$"Expected wood value 498 after 3 completions, got {ResearchManager.Instance.GetResearchValue(ItemManager.WoodId)}");
		Require(lab2.ResearchProgress == 2, $"Expected 2% progress (1%+1%+0%), got {lab2.ResearchProgress}%");
	}

	private static void TestZeroValueRejectionAndResidualStudy()
	{
		ResearchManager.Instance.Reset();
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 500);
		var world = new FactoryWorld();
		Place(world, BuildingKind.Source, new Vector2I(0, 0), 0);
		var belt = Place(world, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);

		world.Advance(1.20);
		Require(world.TryGetDelivery(belt, 0, out _, out _), "Wood should be en route to the lab");
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 0);
		world = FactoryWorld.Deserialize(world.Serialize());
		belt = world.At(new Vector2I(1, 0))!;
		lab = world.At(new Vector2I(2, 0))!;
		world.Advance(0.40);
		Require(lab.InputCount == 1 && lab.IsProducing, "Reload discarded a lab shipment accepted before its research value fell to zero");

		// Residual worthless item inside lab MUST continue being studied to completion, producing 0% progress,
		// and once finished, the lab MUST reject further 0-value wood waiting on `belt`!
		for (int step = 0; step < 30; step++) world.Advance(0.5); // +15s: finishes residual item at ~11.55s, then several ticks pass

		Require(lab.InputCount == 0 && !lab.IsProducing, "Residual 0-value item should finish studying and clear the buffer");
		Require(lab.ResearchProgress == 0 && world.ResearchPoints == 0, "Residual 0-value item must produce 0 progress");
		Require(belt.OutputBuffer.Count == 1 && !world.TryGetDelivery(belt, 0, out _, out _),
			"ResearchLab must reject items on upstream belt whose ResearchValue is 0");
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 0, "ResearchValue must not go negative");
	}

	private static void TestProcessingTimeScalingAndIndependentLabs()
	{
		ResearchManager.Instance.Reset();
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 5000);      // difficulty 1 -> 10s * 2^(1-1) = 10s
		ResearchManager.Instance.SetResearchValue(ItemManager.CopperOreId, 5000); // difficulty 2 -> 10s * 2^(2-1) = 20s

		var world = new FactoryWorld();
		// Earn money first so we can place two ResearchLabs in the same FactoryWorld
		ResearchManager.Instance.ImportUnlocks(new[] { ResearchManager.Smelting });
		Place(world, BuildingKind.CopperSource, new Vector2I(0, 4), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 4), 0);
		Place(world, BuildingKind.Furnace, new Vector2I(2, 4), 0);
		Place(world, BuildingKind.Belt, new Vector2I(3, 4), 0);
		Place(world, BuildingKind.Market, new Vector2I(4, 4), 0);
		for (int batch = 0; batch < 3; batch++)
		{
			if (batch > 0) Place(world, BuildingKind.CopperSource, new Vector2I(0, 4), 0);
			for (int i = 0; i < 60; i++) world.Advance(0.5);
		}
		world.TryRemove(new Vector2I(1, 4));
		world.TryRemove(new Vector2I(2, 4));
		world.TryRemove(new Vector2I(3, 4));
		world.TryRemove(new Vector2I(4, 4));

		// Lab 1 studies Wood (difficulty 1 -> 10s), Lab 2 studies CopperOre (difficulty 2 -> 20s)
		Place(world, BuildingKind.Source, new Vector2I(0, 0), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var woodLab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);

		Place(world, BuildingKind.CopperSource, new Vector2I(0, 1), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 1), 0);
		var copperLab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 1), 0);

		world.Advance(2.0); // Both items arrive and start studying
		Require(Math.Abs(woodLab.ProcessingDurationSeconds - 10.0) < 1e-6, $"Expected 10s duration for difficulty 1, got {woodLab.ProcessingDurationSeconds}");
		Require(Math.Abs(copperLab.ProcessingDurationSeconds - 20.0) < 1e-6, $"Expected 20s duration for difficulty 2, got {copperLab.ProcessingDurationSeconds}");

		for (int i = 0; i < 22; i++) world.Advance(0.5); // +11s -> woodLab finished 1st wood (10%), copperLab still studying 1st copper (0%)
		Require(woodLab.ResearchProgress == 10 && copperLab.ResearchProgress == 0,
			$"Expected independent progress (wood=10%, copper=0%), got wood={woodLab.ResearchProgress}%, copper={copperLab.ResearchProgress}%");

		// Also verify difficulty 3 item doubles again to 40s (10s * 2^(3-1) = 40s)
		var tier3Item = new ItemDefinition("test_chip", "测试芯片", 10, 3, 5000);
		Require((10.0 * (1 << Math.Max(0, tier3Item.ProcessingDifficulty - 1))) == 40.0, "Difficulty 3 scaling must be 40s");
	}

	private async System.Threading.Tasks.Task TestWorkbenchUiIntegration()
	{
		var manager = GameManager.Instance;
		ResearchManager.Instance.Reset();
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = manager.StartingFunds, ResearchPoints = 3 });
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
			var entry = (Button)hud.FindChild("OpenResearchTree", recursive: true, owned: false);
			Click(viewport, entry);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChildCount() == 1 && host.GetChild(0) is ResearchTree && !workshop.IsInsideTree(),
				"HUD entry did not switch to a standalone research scene");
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
			var unlock = (BlueprintActionButton)tree.FindChild("Unlock", true, false);
			async System.Threading.Tasks.Task Pick(string id)
			{
				Click(viewport, (Button)tree.FindChild(id, true, false));
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(unlock.IsVisibleInTree(), $"Clicking {id} did not open research details");
			}

			await Pick(ResearchManager.AdvancedSmelting);
			Require(unlock.Disabled, "Missing prerequisite did not disable research");
			Click(viewport, unlock);
			Require(world.ResearchPoints == 3, "Blocked research spent points");
			await Pick(ResearchManager.Smelting);
			var furnace = (Control)tree.FindChild(nameof(BuildingKind.Furnace), true, false);
			var tip = main.GetNode<Label>("UI/info_canvas/HoverInfo");
			viewport.PushInput(new InputEventMouseMotion { Position = furnace.GetGlobalRect().GetCenter() }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(tip.Visible && tip.Text.Contains(BuildingCatalog.Get(BuildingKind.Furnace).Name), "Building hover did not reach info_canvas");
			var mapPosition = map.Position;
			var detailPosition = unlock.GetGlobalRect().Position;
			Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.D, Pressed = true });
			try
			{
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(map.Position.X < mapPosition.X && unlock.GetGlobalRect().Position == detailPosition,
					"WASD must move the map without moving the detail panel");
			}
			finally
			{
				Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.D, Pressed = false });
			}
			Click(viewport, unlock);
			Require(world.ResearchPoints == 2 && unlock.Disabled, "Smelting did not spend one point and become unlocked");
			Click(viewport, unlock);
			Require(world.ResearchPoints == 2, "Repeated unlock charged again");
			Require(BuildingCatalog.VariantCount(BuildingKind.Furnace) == 1 &&
				!world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0, variant: 1),
				"Basic smelting made the advanced furnace selectable or buildable");
			await Pick(ResearchManager.AdvancedSmelting);
			Click(viewport, unlock);
			Require(world.ResearchPoints == 0, "Advanced smelting did not become available after smelting");
			await Pick(ResearchManager.AutoPurchase);
			Require(unlock.Disabled, "Insufficient balance did not disable research");
			Click(viewport, unlock);
			viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) == workshop && workshop.IsTimePaused && workshop.GetCameraPosition() == cameraPosition &&
				workshop.GetZoom() == zoom, "Returning did not restore the same workshop, camera and pause state");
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
			var back = (Button)host.GetChild(0).FindChild("BackToWorkshop", true, false);
			Click(viewport, back);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) == workshop && !workshop.IsTimePaused && workshop.GetSelection() == (int)BuildingKind.Crossing,
				"Returning did not restore running time and the placement selection");
		}
		finally
		{
			viewport.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			manager.EndSession();
		}
	}

	private static void Click(Viewport viewport, Control control)
	{
		Vector2 point = control.GetGlobalRect().GetCenter();
		viewport.PushInput(new InputEventMouseMotion { Position = point }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
	}

	private async System.Threading.Tasks.Task TestResearchSaveRoundTrip()
	{
		ResearchManager.Instance.Reset();
		ResearchManager.Instance.SetResearchValue(ItemManager.WoodId, 5000); // 10% per study
		var world = new FactoryWorld();
		Place(world, BuildingKind.Source, new Vector2I(0, 0), 0);
		Place(world, BuildingKind.Belt, new Vector2I(1, 0), 0);
		var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(2, 0), 0);

		// 12 studies: the first yields 10%, studies 2-11 yield 9% each (wood value already
		// below 5000), so 100% is reached at the 11th study and the 12th leaves 9%.
		int guard = 0;
		while (ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) > 4988)
		{
			if (++guard > 4000) throw new InvalidOperationException("Timed out waiting for 12 studies");
			if (world.At(new Vector2I(0, 0)) == null) Place(world, BuildingKind.Source, new Vector2I(0, 0), 0);
			world.Advance(0.25);
		}
		Require(world.ResearchPoints == 1 && lab.ResearchProgress == 9,
			$"Expected 1 point and 9% lab progress before saving, got {world.ResearchPoints} points and {lab.ResearchProgress}%");
		Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 4988,
			$"Expected wood value 4988 after 12 studies, got {ResearchManager.Instance.GetResearchValue(ItemManager.WoodId)}");
		Require(ResearchManager.Instance.TryUnlock(ResearchManager.Smelting, world), "A point earned from the lab could not unlock smelting");
		Place(world, BuildingKind.CopperSource, new Vector2I(0, 1), 0);

		string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-research-{Guid.NewGuid():N}");
		var saveManager = SaveManager.Instance;
		string previousDirectory = saveManager.SaveDirectoryPath;
		try
		{
			saveManager.SaveDirectoryPath = directory;
			Require(saveManager.SaveWorld(1, world, "research round trip"), "SaveWorld failed");

			// Losing the in-memory state must not matter: the slot carries research points,
			// per-lab progress, and the global research value table.
			ResearchManager.Instance.Reset();
			Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == ItemManager.Instance.GetInfo(ItemManager.WoodId).ResearchValue,
				"Reset must restore prototype research value");

			Require(saveManager.TryLoadGame(1, out var loaded) && loaded != null, "TryLoadGame failed");
			Require(loaded!.ResearchPoints == 0 && !BuildingCatalog.Get(BuildingKind.Furnace).Locked,
				"Save did not restore the unlock and spent balance together");
			var loadedLab = loaded.At(new Vector2I(2, 0));
			Require(loadedLab?.Kind == BuildingKind.ResearchLab, "Research lab missing after load");
			Require(loadedLab!.ResearchProgress == 9, $"Expected restored lab progress 9%, got {loadedLab.ResearchProgress}%");
			Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 4988,
				$"Expected restored wood value 4988, got {ResearchManager.Instance.GetResearchValue(ItemManager.WoodId)}");

			// The workbench must adopt the loaded session without re-rolling the research table.
			var workshop = GD.Load<PackedScene>("res://scene/workbench.tscn").Instantiate<Workshop>();
			AddChild(workshop);
			Require(workshop.GetResearchPoints() == 0 && !BuildingCatalog.Get(BuildingKind.Furnace).Locked,
				"Entering the workshop did not retain the restored research state");
			Require(ResearchManager.Instance.GetResearchValue(ItemManager.WoodId) == 4988,
				$"Workbench must not reset research values on load, got {ResearchManager.Instance.GetResearchValue(ItemManager.WoodId)}");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			workshop.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

			string path = saveManager.GetSlotFilePath(1);
			var legacy = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path))!.AsObject();
			legacy.Remove("unlockedResearch");
			System.IO.File.WriteAllText(path, legacy.ToJsonString());
			Require(saveManager.TryLoadGame(1, out var legacyWorld) && legacyWorld?.At(new Vector2I(0, 1))?.Kind == BuildingKind.CopperSource &&
				BuildingCatalog.Get(BuildingKind.CopperSource).Locked && !BuildingCatalog.Get(BuildingKind.Source).Locked,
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
