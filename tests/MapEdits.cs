using System;
using Godot;

public partial class MapEdits : Node
{
	public override async void _Ready()
	{
		TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
		try
		{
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
			Click(4, 1, shift: true); Click(3, 1, shift: true); Click(4, 1, shift: true);
			Check(world.Buildings.Count == 4 && board.GroupSelection.Count == 1 && board.GroupSelection[0].Cell == new Vector2I(3, 1), "Shift-click did not toggle demolition targets");
			Click(4, 1, shift: true);
			KeyPress(Key.Delete);
			Check(world.Buildings.Count == 2 && world.At(new(1, 1)) != null && world.At(new(2, 1)) != null, "Demolition removed the wrong selection");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 4 && world.Money == 25, "Point-selected demolition was not a single undo");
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
			Check(world.Buildings.Count == 0 && world.Money == 77, "Cut did not remove/refund the selection");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 2 && world.Money == 55, "Undo cut lost layout or refunded twice");
			KeyPress(Key.V, true);
			Click(1, 2);
			Check(world.Buildings.Count == 4 && world.Money == 10, "Recall did not re-arm last placed group");

			workshop.Select((int)BuildingKind.Processor);
			Click(3, 2);
			var ghost = world.At(new(3, 2));
			Check(ghost is { PendingPurchase: true } && world.Money == 10, "Pending placement charged money");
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
			workshop.ShowWorkspace(blueprints: true);
			board = workshop.GetNode<FactoryBoard>("BlueprintWorkbench/World/FactoryBoard");
			var draft = board.World;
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
			world.AdvanceTicks(2);
			workshop.ShowWorkspace(blueprints: false);
			KeyPress(Key.Z, true);
			Check(ghost is { PendingPurchase: true } && world.Money == 17 && world.At(new(1, 1))?.Kind == BuildingKind.Processor,
				"An idle simulation frame blocked undo of the demolition that funded a ghost");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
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
