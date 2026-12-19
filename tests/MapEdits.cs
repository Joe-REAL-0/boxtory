using System;
using Godot;

public partial class MapEdits : Node
{
	public override async void _Ready()
	{
		TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
		var tutorials = TutorialManager.Instance;
		string previousPath = tutorials.StatePath;
		string tutorialState = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-map-edits-{Guid.NewGuid():N}.json");
		try
		{
			tutorials.StatePath = tutorialState;
			ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
			var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100 });
			GameManager.Instance.AttachSession(1, "map editor test", 0, world);
			var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
			main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
			AddChild(main);
			var workshop = (Workshop)main.GetNode("SceneContent").GetChild(0);
			var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			workshop.SetTimePaused(true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			void Push(InputEvent e) => GetViewport().PushInput(e, true);
			void KeyPress(Key k, bool ctrl = false) => Push(new InputEventKey { Keycode = k, Pressed = true, CtrlPressed = ctrl });
			Vector2 Point(int x, int y) => board.GetGlobalTransformWithCanvas() * (new Vector2(x + .5f, y + .5f) * FactoryBoard.CellSize);
			void Button(int x, int y, bool down, bool shift = false) => Push(new InputEventMouseButton
				{ Position = Point(x, y), ButtonIndex = MouseButton.Left, Pressed = down, ShiftPressed = shift });
			void Click(int x, int y, bool shift = false) { Button(x, y, true, shift); Button(x, y, false, shift); }
			void PointerClick(Vector2 point, MouseButton button, bool shift = false)
			{
				Push(new InputEventMouseMotion { Position = point });
				Push(new InputEventMouseButton { Position = point, ButtonIndex = button, Pressed = true, ShiftPressed = shift });
				Push(new InputEventMouseButton { Position = point, ButtonIndex = button, ShiftPressed = shift });
			}
			void InspectUpperCorner(PlacedBuilding building)
			{
				var corner = new Vector2(building.Cell.X + building.Size.X, building.Cell.Y) * FactoryBoard.CellSize;
				var position = board.GetGlobalTransformWithCanvas() * (corner + new Vector2(-8, 8));
				Push(new InputEventMouseButton { Position = position, ButtonIndex = MouseButton.Left, Pressed = true });
				Push(new InputEventMouseButton { Position = position, ButtonIndex = MouseButton.Left });
				Check(board.Inspected == building && building.PoweredOn, "Clicking the building corner must inspect, not switch power");
			}
			void SelectPair()
			{
				Button(2, 1, true, true);
				Push(new InputEventMouseMotion { Position = Point(1, 1), ShiftPressed = true });
				Button(1, 1, false);
				Check(board.GroupSelection.Count == 2, "Reverse Shift-drag missed a selected building");
			}

			workshop.Select((int)BuildingKind.Processor);
			KeyPress(Key.F);
			Click(1, 1);
			Click(3, 1);
			Check(world.Buildings.Count == 1 && world.At(new(3, 1)) == null, "Plain clicks kept placing the cutter");
			var cutter = world.At(new(1, 1))!;
			var factoryHud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
			Check(factoryHud.Mode == HudMode.Build, "Clicking empty ground closed the build catalog");
			Click(1, 1);
			Check(factoryHud.Mode == HudMode.Inspect && board.Inspected == cutter &&
				factoryHud.GetNode<Control>("BuildingInspectorAnchor").IsVisibleInTree(), "An idle build click did not open the cutter inspector");
			workshop.Select((int)BuildingKind.Processor);
			KeyPress(Key.R); Click(1, 1);
			Check(board.Selected == null && world.At(new(1, 1)) == cutter && cutter.Rotation == 1 && !cutter.Mirrored && world.Money == 70,
				"Rebuilding the cutter did not apply the selected orientation for free");
			workshop.Select((int)BuildingKind.Processor);
			KeyPress(Key.R); Click(1, 1);
			KeyPress(Key.Z, true);
			Check(cutter.Rotation == 0 && cutter.Mirrored && world.Money == 70,
				"Undo did not restore the original orientation after an identical repeat build");
			workshop.Select((int)BuildingKind.Market);
			Click(1, 1); // Occupied: retain the tool so the next valid click can place.
			Click(4, 1, shift: true);
			Click(3, 1, shift: true);
			Click(2, 1);
			Check(world.Buildings.Count == 4 && board.Selected == null, "Shift did not repeat placement through the final plain click");
			KeyPress(Key.P);
			Click(1, 1);
			var market = world.At(new(2, 1))!;
			var outside = world.At(new(3, 1))!;
			Check(board.PowerMode && !cutter.PoweredOn && market.PoweredOn, "Single power click changed the wrong building");
			Click(1, 1, shift: true); Click(2, 1, shift: true);
			Check(!cutter.PoweredOn && market.PoweredOn, "Point selection changed power before confirmation");
			Click(2, 1);
			Check(!cutter.PoweredOn && !market.PoweredOn && outside.PoweredOn, "Group did not follow the clicked building");
			Click(1, 1);
			Check(cutter.PoweredOn && market.PoweredOn && outside.PoweredOn, "Clicking a selected building toggled only itself");
			KeyPress(Key.Escape);
			Check(!board.PowerMode && board.GroupSelection.Count == 0, "Escape did not leave power mode and clear its selection");
			KeyPress(Key.P);
			Click(1, 1);
			SelectPair();
			Check(cutter.PoweredOn && market.PoweredOn && outside.PoweredOn, "Mixed marquee did not turn on the selected buildings");
			SelectPair();
			Check(!cutter.PoweredOn && !market.PoweredOn && outside.PoweredOn, "Marquee did not turn off just the selected buildings");
			Click(1, 1);
			KeyPress(Key.P);
			Check(!board.PowerMode && board.GroupSelection.Count == 0, "P kept the old power selection active");
			InspectUpperCorner(cutter);
			KeyPress(Key.X);
			Click(4, 1, shift: true);
			Check(board.DeleteMode && world.Buildings.Count == 3 && world.At(new(4, 1)) == null && board.GroupSelection.Count == 0,
				"Shift-click did not immediately demolish its target and clear the selection");
			Click(3, 1, shift: true);
			Check(board.DeleteMode && world.Buildings.Count == 2 && world.At(new(3, 1)) == null &&
				world.At(new(1, 1)) != null && world.At(new(2, 1)) != null && board.GroupSelection.Count == 0,
				"Repeated Shift-clicks selected buildings or demolished the wrong target");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 3 && world.At(new(3, 1)) != null && world.At(new(4, 1)) == null,
				"Undo of a Shift-click demolition changed another target");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 4 && world.Money == 25, "Shift-click demolition did not restore the building and funds");
			Button(4, 1, true, true);
			Push(new InputEventMouseMotion { Position = Point(3, 1), ShiftPressed = true });
			Check(board.DeleteMode && board.SelectionBox == new Rect2I(3, 1, 2, 1) && world.Buildings.Count == 4, "Drag demolished buildings before release");
			Button(3, 1, false);
			Check(board.DeleteMode && board.SelectionBox == null && world.Buildings.Count == 2 && world.Money == 39, "Drag did not commit one demolition");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 4 && world.Money == 25, "Drag demolition did not undo as a group");
			// Undo the three market placements and re-create only the market used by the clipboard scenario.
			KeyPress(Key.Z, true); KeyPress(Key.Z, true); KeyPress(Key.Z, true);
			workshop.Select((int)BuildingKind.Market); Click(2, 1);
			var originalCutter = world.At(new(1, 1));
			board.HoverCell = new(1, 1);
			KeyPress(Key.C, true); Click(1, 2);
			Check(world.At(new(1, 2)) is { Kind: BuildingKind.Processor, Mirrored: true } && world.Money == 25,
				"Hover copy failed to place the mirrored cutter");
			KeyPress(Key.V, true); Click(1, 2);
			Check(board.PlacementGroup == null && world.Money == 25, "Identical paste was rejected or charged twice");
			KeyPress(Key.Z, true);
			Check(world.At(new(1, 2)) == null && world.Money == 55, "Identical paste consumed an undo step");
			Click(1, 1, shift: true); Click(2, 1, shift: true);
			Check(board.GroupSelection.Count == 2, "Inspect Shift-click replaced the earlier selection");
			KeyPress(Key.Escape);
			SelectPair();
			KeyPress(Key.C, true);
			Click(2, 1);
			Check(world.At(new(2, 1))?.Kind == BuildingKind.Market && world.At(new(3, 1)) == null && world.Money == 55,
				"Conflicting occupant allowed a partial paste");
			Click(4, 2);
			Check(world.Buildings.Count == 2 && world.Money == 55, "Invalid group partially placed or charged");
			Click(1, 2);
			Check(world.At(new(1, 2)) is { Kind: BuildingKind.Processor, Mirrored: true } && world.At(new(2, 2))?.Kind == BuildingKind.Market && world.Money == 10,
				"Group stamp lost relative geometry, mirror, or price");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 2 && world.Money == 55, "Paste was not undone as one edit");
			KeyPress(Key.X); Click(2, 1);
			KeyPress(Key.V, true); Click(1, 1);
			Check(world.At(new(1, 1)) == originalCutter && world.At(new(2, 1))?.Kind == BuildingKind.Market && world.Money == 47,
				"Partial overlap did not reuse the cutter and purchase just the market");
			KeyPress(Key.Z, true);
			Check(world.At(new(1, 1)) == originalCutter && world.At(new(2, 1)) == null && world.Money == 62,
				"Undo of partial overlap changed the existing cutter or its cost");
			KeyPress(Key.Z, true);
			SelectPair();
			KeyPress(Key.X, true);
			Check(world.Buildings.Count == 0 && world.Money == 77 && board.GroupSelection.Count == 0 &&
				!board.DeleteMode && board.PlacementGroup?.Count == 2, "Ctrl+X did not cut the selection into a placement preview");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 2 && world.Money == 55, "Undo cut lost layout or refunded twice");
			KeyPress(Key.V, true);
			Click(1, 2);
			Check(world.Buildings.Count == 4 && world.Money == 10, "Recall did not re-arm last placed group");

			workshop.Select((int)BuildingKind.Processor);
			Click(3, 2);
			var ghost = world.At(new(3, 2));
			Check(ghost is { PendingPurchase: true } && world.Money == 10, "Pending placement charged money");
			Click(3, 2);
			var cashOnly = (Control)factoryHud.FindChild("ConstructionSite", true, false);
			Check(factoryHud.Mode == HudMode.Inspect && board.Inspected == ghost && cashOnly.IsVisibleInTree() &&
				cashOnly.GetNode<Label>("Funds").Text == "尚缺信用点：¥20" && !cashOnly.GetNode<Control>("MissingParts").IsVisibleInTree(),
				"Clicking an unfunded cutter from the build catalog did not show its actual cash shortfall");
			workshop.Select((int)BuildingKind.Processor); KeyPress(Key.R); Click(3, 2);
			Check(world.At(new(3, 2)) == ghost && ghost is { PendingPurchase: true, Rotation: 1 } && world.Money == 10,
				"Rebuilding an unpaid cutter changed its purchase status or price");
			var loaded = FactoryWorld.Deserialize(world.Serialize());
			Check(loaded.At(new(3, 2)) is { PendingPurchase: true } && loaded.Money == 10, "Save/load activated unpaid building");
			int purchases = 0;
			world.PurchaseCompleted += b => { if (b == ghost) purchases++; };
			KeyPress(Key.X);
			Click(2, 1);
			Check(world.Money == 17 && purchases == 0, "Partial funds activated ghost");
			Click(1, 1);
			Check(ghost is { PendingPurchase: false } && purchases == 1 && world.Money == 2, "Paused refund failed to purchase exactly once");
			var research = ResearchManager.Instance;
			research.ImportUnlocks([], applyGrants: false);
			workshop.ShowWorkspace(WorkspaceKind.Blueprints);
			var bench = workshop.GetNode<BlueprintWorkbench>("BlueprintWorkbench");
			board = bench.GetNode<FactoryBoard>("World/FactoryBoard");
			var panel = bench.GetNode<Control>("UI/BlueprintPanel");
			var lockScreen = bench.GetNode<ColorRect>("UI/ResearchLock");
			KeyPress(Key.B);
			Check(lockScreen.IsVisibleInTree() && lockScreen.Color == Colors.Black && !board.IsVisibleInTree() &&
				!panel.IsVisibleInTree() && !bench.Hud.IsVisibleInTree() && !bench.CanProcess(), "Locked workbench exposed the draft or accepted input");
			KeyPress(Key.H);
			Check(!lockScreen.IsVisibleInTree(), "Locked workbench trapped the factory shortcut");
			KeyPress(Key.G);
			research.ImportUnlocks(["K04"], applyGrants: false);
			var lv2 = panel.GetNode<Button>("%TierLv2");
			Check(!lockScreen.IsVisibleInTree() && panel.IsVisibleInTree() && bench.CanProcess() && !lv2.IsVisibleInTree() && board.World.Width == 3,
				"Basic compression did not immediately unlock only 3×3 drafts");
			lv2.EmitSignal(BaseButton.SignalName.Pressed);
			Check(board.World.Width == 3, "Locked tier action created a 5×5 draft");
			var largeLayout = new FactoryWorld(5, 5, freeBuild: true);
			for (int x = 0; x < 5; x++) Check(largeLayout.TryPlace(BuildingKind.Belt, new(x, 1), 0), "Could not seed large library blueprint");
			var manager = BlueprintManager.Instance;
			var saved = manager.SaveFromWorld(null, "Large test blueprint", 2, largeLayout, out var large, savePath: null);
			Check(saved.Ok, saved.Message);
			var library = bench.GetNode<BlueprintLibraryWindow>("LibraryLayer/BlueprintLibraryWindow");
			library.Open();
			string cardName = "Bp_" + large!.Id;
			Check(library.FindChild(cardName, true, false) == null, "Library offered a locked large blueprint");
			research.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
			Check(lv2.IsVisibleInTree() && library.FindChild(cardName, true, false) != null, "Unlock did not refresh the open library and tier selector");
			library.Close();
			lv2.EmitSignal(BaseButton.SignalName.Pressed);
			Check(board.World.Width == 5 && panel.GetNode<Label>("%NestingDepth").Text == "嵌套深度：0 / 5", "Advanced draft did not show its nesting budget");
			panel.GetNode<Button>("%TierLv1").EmitSignal(BaseButton.SignalName.Pressed);
			Check(panel.GetNode<Label>("%NestingDepth").Text == "嵌套深度：0 / 2", "Switching to a basic draft kept the advanced nesting budget");
			manager.Delete(large.Id, savePath: null);
			var draft = board.World;
			var beforeDraft = draft.Money;
			KeyPress(Key.B);
			Check(!panel.IsVisibleInTree(), "Blueprint settings overlap the build dock");
			var dock = bench.Hud.GetNode<Control>("FloatingBuildDockAnchor");
			Check(dock.OffsetLeft == workshop.GetNode<Control>("UI/WorkshopHud/FloatingBuildDockAnchor").OffsetLeft,
				"Blueprint build dock was shifted relative to the factory dock");
			dock.GetNode<Button>("BuildCategoryBar/Margin/Categories/Category2").EmitSignal(BaseButton.SignalName.Pressed);
			((Button)dock.FindChild("Packer", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
			var packerCost = MachineManager.Instance.GetInfo(BuildingKind.Packer).PlacementPrice;
			var packerParts = new InstallationParts(default, 1);
			Check(board.PlacementQuote() == (packerCost, packerParts) &&
				bench.Hud.GetNode<Label>("PlacementCost/Quote/PlacementFunds").Text == $"¥{packerCost}", "Draft cursor hid real placement requirements");
			Click(0, 0);
			Click(0, 1); // Hit the other cell of the packer's footprint with no placement tool selected.
			Check(bench.Hud.Mode == HudMode.Inspect && board.Inspected == draft.At(Vector2I.Zero) &&
				bench.Hud.GetNode<Control>("BuildingInspectorAnchor").IsVisibleInTree(), "An idle blueprint click did not open the packer inspector");
			Check(panel.IsVisibleInTree() && draft.At(Vector2I.Zero) is { Kind: BuildingKind.Packer, PendingPurchase: false } &&
				draft.Money == beforeDraft && world.Money == 2 && panel.GetNode<Label>("%InstallationQuote").Text.Contains(WorkshopHud.PlacementCostText(packerCost, packerParts)),
				"Unfunded draft construction was delayed, charged, or omitted from its installation quote");
			KeyPress(Key.Z, true);
			Check(draft.TryPlace(BuildingKind.Processor, Vector2I.Zero, 0), "Could not seed blueprint draft");
			InspectUpperCorner(draft.At(Vector2I.Zero)!);
			KeyPress(Key.P); Click(0, 0);
			Check(!draft.At(Vector2I.Zero)!.PoweredOn && world.At(new(1, 2))!.PoweredOn,
				"Blueprint power click did not stay within the draft");
			Click(0, 0); KeyPress(Key.P);
			Button(0, 0, true, true); Button(0, 0, false);
			KeyPress(Key.C, true); Click(1, 1);
			Check(board.PlacementGroup == null, "Plain group placement kept the stamp armed");
			KeyPress(Key.V, true); Click(2, 1, shift: true); Click(2, 2);
			Check(draft.Buildings.Count == 4 && board.PlacementGroup == null, "Blueprint stamp repeat or release failed");
			KeyPress(Key.Z, true); KeyPress(Key.Z, true);
			Check(draft.Buildings.Count == 2 && draft.At(Vector2I.One)?.Kind == BuildingKind.Processor, "Blueprint stamp failed");
			KeyPress(Key.Z, true);
			Check(draft.Buildings.Count == 1 && world.Money == 2, "Draft undo leaked into factory");
			Check(draft.TryPlace(BuildingKind.Market, Vector2I.Right, 0), "Could not seed a second draft building");
			Click(0, 0, shift: true); Click(1, 0, shift: true);
			Check(board.GroupSelection.Count == 2, "Draft Shift-click did not retain both cut targets");
			KeyPress(Key.X, true);
			Check(draft.Buildings.Count == 0 && !board.DeleteMode && board.PlacementGroup?.Count == 2 && world.Money == 2,
				"Draft Ctrl+X did not cut both buildings into a placement preview");
			Click(0, 1);
			Check(draft.At(new(0, 1))?.Kind == BuildingKind.Processor && draft.At(new(1, 1))?.Kind == BuildingKind.Market,
				"Pasting a cut draft group lost its relative layout");
			KeyPress(Key.Z, true); KeyPress(Key.Z, true);
			Click(0, 0, shift: true); Click(1, 0, shift: true);
			Push(new InputEventKey { Keycode = Key.X, Pressed = true, MetaPressed = true });
			Check(draft.Buildings.Count == 0 && !board.DeleteMode && board.PlacementGroup?.Count == 2,
				"Command+X fell through to demolition mode instead of cutting the group");
			KeyPress(Key.Z, true);
			KeyPress(Key.X);
			Click(0, 0, shift: true);
			Check(board.DeleteMode && draft.At(Vector2I.Zero) == null && draft.At(Vector2I.Right) != null && board.GroupSelection.Count == 0,
				"Draft Shift-click selected a building instead of demolishing it");
			KeyPress(Key.Z, true);
			Button(1, 0, true, true); Button(0, 0, false);
			Check(board.DeleteMode && draft.Buildings.Count == 0 && board.SelectionBox == null && board.GroupSelection.Count == 0,
				"Draft Shift-drag did not demolish the group on release");
			KeyPress(Key.Z, true);
			Check(draft.Buildings.Count == 2 && world.Money == 2, "Draft demolition undo changed the factory");
			world.AdvanceTicks(2);
			workshop.ShowWorkspace(WorkspaceKind.Factory);
			KeyPress(Key.Z, true);
			Check(ghost is { PendingPurchase: true } && world.Money == 17 && world.At(new(1, 1))?.Kind == BuildingKind.Processor,
				"An idle simulation frame blocked undo of the demolition that funded a ghost");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			workshop.SetMode((int)HudMode.Inspect);
			Check(world.TryPlace(BuildingKind.Packer, Vector2I.Zero, 0), "Could not plan the unfunded packer");
			Click(0, 1);
			var site = (Control)factoryHud.FindChild("ConstructionSite", true, false);
			var engine = site.GetNode<ItemInfo>("MissingParts/Small");
			Check(site.IsVisibleInTree() && site.GetNode<Label>("Funds").Text == "尚缺信用点：¥13" &&
				engine.IsVisibleInTree() && engine.ItemId == InstallationParts.SmallEngineId && engine.GetNode<Label>("Quantity").Text == "×1",
				"Packer site did not show its missing part as an item tile alongside its funding gap");
			Check(world.Inventory.TryChangeBagParts(new InstallationParts(default, 1)), "Could not stock the construction part");
			world.Inventory.BagChanged();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Check(!engine.IsVisibleInTree() && site.GetNode<Label>("Funds").IsVisibleInTree(), "A part available in the bag was still listed as missing");
			tutorials.SkipAll(); // First-run guidance covers the backpack. Exercise the actual slot after dismissing it.
			KeyPress(Key.E);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var bagSlot = (ItemInfo)workshop.GetNode("UI/Backpack").FindChild("BagSlot0", true, false);
			PointerClick(bagSlot.GetGlobalRect().GetCenter(), MouseButton.Right);
			Check(world.Inventory.Hand.Item == null && world.Inventory.Slot(0).Count == 1, "Empty-hand right-click consumed backpack stock");
			PointerClick(bagSlot.GetGlobalRect().GetCenter(), MouseButton.Left);
			Check(world.Inventory.Hand.Count == 1 && world.Inventory.Slot(0).Count == 0, "Left-click did not pick up the construction part");
			PointerClick(bagSlot.GetGlobalRect().GetCenter(), MouseButton.Left);
			Check(world.Inventory.Hand.Item == null && world.Inventory.Slot(0).Count == 1, "Left-click did not put the part back");
			PointerClick(bagSlot.GetGlobalRect().GetCenter(), MouseButton.Left);
			KeyPress(Key.E);
			Click(2, 0);
			Check(world.Inventory.Hand.Count == 1 && world.Money == 17, "Empty ground sold or dropped the construction part");
			Click(0, 0);
			var packer = world.At(Vector2I.Zero)!;
			Check(packer.DeliveredParts.SmallEngines == 1 && !engine.IsVisibleInTree(), "Clicking the site with a held part did not deliver it");
			world.CreditPlayerSale(43); // Both the earlier cutter and this packer can now settle.
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Check(!packer.PendingPurchase && board.Inspected == packer && factoryHud.FindChild("ConstructionSite", true, false) == null &&
				factoryHud.GetNode<Control>("BuildingInspectorAnchor").IsVisibleInTree(), "Completing the selected site did not replace its shortfall with building details");
			world.CreditPlayerSale(20);
			Check(world.TryPlace(BuildingKind.IronSource, new(2, 0), 0), "Could not place a stocked ore box");
			var oreBox = world.At(new(2, 0))!;
			Click(2, 0);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var stock = (InspectorStockView)factoryHud.FindChild("InspectorStockView", true, false);
			var input = stock.GetNode<GridContainer>("Grid").GetChild(0).GetNode<ItemInfo>("Slot");
			var inputPoint = input.GetGlobalRect().GetCenter();
			PointerClick(inputPoint, MouseButton.Left);
			Check(world.Inventory.Hand.Count == 1 && oreBox.RemainingStock == 9, "Left-click did not take one from live stock");
			PointerClick(inputPoint, MouseButton.Left);
			Check(world.Inventory.Hand.Item == null && oreBox.RemainingStock == 10, "Left-click did not return the held ore");
			PointerClick(inputPoint, MouseButton.Left);
			Credits beforeSale = world.Money, unitPrice = world.Inventory.SaleValue!.Value;
			PointerClick(inputPoint, MouseButton.Right);
			Check(world.Inventory.Hand.Item == null && world.Money == beforeSale + unitPrice && oreBox.RemainingStock == 9,
				"Inspector quick sell did not settle just the held stack");
			PointerClick(inputPoint, MouseButton.Left, shift: true);
			Check(world.Inventory.Hand.Count == 9 && world.At(new(2, 0)) == null, "Shift-click did not take the available stock up to the hand limit");
			KeyPress(Key.E);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var bagPoint = bagSlot.GetGlobalRect().GetCenter();
			PointerClick(bagPoint, MouseButton.Left);
			PointerClick(bagPoint, MouseButton.Left);
			PointerClick(bagPoint, MouseButton.Right);
			Check(world.Inventory.Hand.Item == null && world.Inventory.Slot(0).Count == 8 && world.Money == beforeSale + unitPrice * 2,
				"Backpack quick sell consumed the targeted slot instead of just the held item");
			PointerClick(bagPoint, MouseButton.Left);
			var salePoint = workshop.GetNode<Control>("UI/Backpack/BackpackPanel/Inset/Column/Sale/SaleSlot").GetGlobalRect().GetCenter();
			PointerClick(salePoint, MouseButton.Left);
			Check(world.Inventory.Hand.Count == 1, "Sale slot sold an item on left-click");
			PointerClick(salePoint, MouseButton.Right);
			Check(world.Inventory.Hand.Item == null && world.Money == beforeSale + unitPrice * 3, "Sale slot did not quick-sell on right-click");
			PointerClick(bagPoint, MouseButton.Left, shift: true);
			Check(world.Inventory.Hand.Count == 7 && world.Inventory.Slot(0).Count == 0, "Shift-click did not pick up the remaining backpack stack");
			KeyPress(Key.E);
			workshop.Select((int)BuildingKind.Processor);
			PointerClick(Point(2, 0), MouseButton.Right);
			Check(world.Inventory.Hand.Item == null && board.Selected == BuildingKind.Processor && world.Money == beforeSale + unitPrice * 10,
				"World quick sell did not sell the stack or cancelled placement instead");
			PointerClick(Point(2, 0), MouseButton.Right);
			Check(board.Selected == null, "Empty-hand right-click stopped cancelling placement");
			var journal = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 15 });
			Check(journal.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Market }, Vector2I.Right), "Cannot place sale station");
			Check(journal.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.CopperSource }, Vector2I.Zero), "Cannot plan wood source");
			journal.AdvanceTicks(12 * BuildingManager.TicksPerSecond);
			Check(journal.Money == 0 && journal.At(Vector2I.Zero) is { PendingPurchase: true, RemainingStock: 10 }, "Unpaid source delivered or sold stock");
			Check(journal.EditRemove([journal.At(Vector2I.Zero)!]) && journal.Money == 0, "Cancelled plan minted stock or cash");
			Check(journal.UndoEdit() && journal.At(Vector2I.Zero) is { PendingPurchase: true }, "Undo did not restore the plan");
			Check(journal.UndoEdit() && journal.At(Vector2I.Zero) == null && journal.UndoEdit() && journal.Money == 15, "Multi-step undo lost prior placement history");
			ConfiguredStampOverlap();
			GD.Print("Map edits passed: contextual Shift placement, batch demolition, selection, cut/copy/recall, undo and pending purchases.");
			GetTree().Quit();
		}
		catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
		finally { tutorials.StatePath = previousPath; System.IO.File.Delete(tutorialState); }
	}

	private static void ConfiguredStampOverlap()
	{
		CheckOverlap(BuildingKind.Processor, b => Check(b.TrySelectRecipe("iron_plate"), "Cannot configure processor stamp"));
		CheckOverlap(BuildingKind.Belt, b => b.LogisticsInputOnly = true);
		CheckOverlap(BuildingKind.Splitter, b => b.SetOutputEnabled(1, false));
		CheckOverlap(BuildingKind.Splitter, b => b.SetOutputAllowlist(1, [])); // Empty and unrestricted are distinct.
		CheckOverlap(BuildingKind.Warehouse, b => b.SetOutputEnabled(2, false));
		CheckOverlap(BuildingKind.Warehouse, b => b.SetOutputFilter(2, ItemManager.CopperOreId));

		static void CheckOverlap(BuildingKind kind, Action<PlacedBuilding> configure)
		{
			var world = new FactoryWorld(freeBuild: true);
			Check(world.TryPlace(kind, Vector2I.Zero, 0), $"Cannot seed {kind} overlap");
			var occupant = world.At(Vector2I.Zero)!;
			var original = BlueprintBuildingData.Snapshot(occupant);
			var extra = new BlueprintBuildingData { Kind = BuildingKind.Belt, X = 1 };
			configure(occupant);
			Check(!world.EditPlaceGroup([extra, original], Vector2I.Zero) && world.At(Vector2I.Right) == null,
				$"Overlapping {kind} with mismatched settings allowed a partial stamp");
			Check(world.EditPlaceGroup([extra, BlueprintBuildingData.Snapshot(occupant)], Vector2I.Zero) &&
				world.At(Vector2I.Zero) == occupant && world.At(Vector2I.Right)?.Kind == BuildingKind.Belt,
				$"Matching {kind} settings did not allow the stamp to reuse its occupant");
		}
	}

	private static void Check(bool condition, string message)
	{
		if (!condition) throw new InvalidOperationException(message);
	}
}
