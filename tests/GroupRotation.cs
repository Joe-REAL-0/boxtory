#nullable enable
using System;
using Godot;

public partial class GroupRotation : Node
{
	public override void _Ready()
	{
		TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
		var world = new FactoryWorld(12, 8, freeBuild: true);
		var board = new FactoryBoard { World = world };
		try
		{
			Check(world.TryPlace(BuildingKind.Packer, new(1, 1), 2, mirrored: true), "Cannot seed mirrored packer");
			Check(world.TryPlace(BuildingKind.Warehouse, new(5, 3), 1, mirrored: true), "Cannot seed warehouse");
			Check(world.TryPlace(BuildingKind.Belt, new(2, 4), 3), "Cannot seed belt");
			var warehouse = world.At(new(5, 3))!;
			warehouse.SetOutputEnabled(0, false);
			warehouse.SetOutputFilter(0, ItemManager.CopperOreId);
			world.At(new(2, 4))!.LogisticsInputOnly = true;
			board.GroupSelection = world.Buildings;
			MapEditor editor = null!;
			editor = new MapEditor(board, p => (Vector2I)p, () => editor.Clear(), () => { });
			int notifications = 0;
			editor.GroupRotationChanged += steps =>
			{
				notifications++;
				Check(steps == editor.GroupRotationSteps && steps.HasValue == (board.PlacementGroup != null),
					"Orientation notification preceded the placement group update");
			};
			void KeyPress(Key key, bool ctrl = false) => Check(editor.Handle(new InputEventKey
				{ Keycode = key, Pressed = true, CtrlPressed = ctrl }), $"Editor missed {key}");
			void Place(int x, int y, bool shift = false) => Check(editor.Handle(new InputEventMouseButton
				{ Position = new(x, y), Pressed = true, ButtonIndex = MouseButton.Left, ShiftPressed = shift }), "Editor missed click");
			void CheckLayout(int rotation, Vector2I packerCell, Vector2I warehouseCell, Vector2I beltCell)
			{
				var stamp = board.PlacementGroup!;
				Check(editor.GroupRotationSteps == rotation && stamp.Count == 3, "Incorrect group orientation or size");
				var p = stamp[0]; var w = stamp[1]; var b = stamp[2];
				Check(new Vector2I(p.X, p.Y) == packerCell && p.Rotation == ((2 + rotation) & 3) && p.Mirrored,
					"Rectangular mirrored footprint did not rotate about group bounds");
				Check(new Vector2I(w.X, w.Y) == warehouseCell && w.Rotation == ((1 + rotation) & 3) && w.Mirrored &&
					w.WarehouseFilters![rotation] == ItemManager.CopperOreId && w.DisabledOutputMask == 1 << rotation,
					"Warehouse direction-indexed configuration did not turn with its neighbors");
				Check(new Vector2I(b.X, b.Y) == beltCell && b.Rotation == ((3 + rotation) & 3) && !b.Mirrored && b.LogisticsInputOnly,
					"Belt lost local direction or settings");
			}

			KeyPress(Key.C, true);
			CheckLayout(0, new(0, 0), new(4, 2), new(1, 3));
			KeyPress(Key.R);
			CheckLayout(1, new(2, 0), new(1, 4), new(0, 1));
			KeyPress(Key.R);
			CheckLayout(2, new(4, 2), new(0, 1), new(3, 0));
			KeyPress(Key.R);
			CheckLayout(3, new(0, 4), new(2, 0), new(3, 3));
			KeyPress(Key.R);
			CheckLayout(0, new(0, 0), new(4, 2), new(1, 3));
			KeyPress(Key.R);
			KeyPress(Key.Escape);
			KeyPress(Key.V, true);
			CheckLayout(0, new(0, 0), new(4, 2), new(1, 3));
			KeyPress(Key.R);
			var rotated = board.PlacementGroup!;
			Check(!world.CanEditPlace(rotated, new(9, 1)), "Allowed rotated packer to hang off the board");
			Place(9, 1);
			Check(world.Buildings.Count == 3 && editor.GroupRotationSteps == 1, "Out-of-bounds click placed part of a group");
			Check(world.TryPlace(BuildingKind.Market, new(9, 1), 0), "Cannot seed blocker");
			Check(!world.CanEditPlace(rotated, new(6, 1)), "Preview missed blocker on far tile of rotated packer");
			Place(6, 1);
			Check(world.Buildings.Count == 4, "Placement ignored preview collision");
			var anchor = new Vector2I(5, 3);
			Check(world.CanEditPlace(rotated, anchor), "Preview rejected clear group");
			Place(anchor.X, anchor.Y, shift: true);
			foreach (var item in rotated)
			{
				var cell = anchor + new Vector2I(item.X, item.Y);
				Check(world.At(cell) is { } placed && item.MatchesPlacement(placed, cell), "Placed cells or settings diverged from preview");
			}
			KeyPress(Key.R);
			KeyPress(Key.Escape);
			KeyPress(Key.V, true);
			CheckLayout(1, new(2, 0), new(1, 4), new(0, 1));
			Place(anchor.X, anchor.Y);
			Check(editor.GroupRotationSteps == null && board.PlacementGroup == null, "Plain placement did not disarm orientation");
			KeyPress(Key.Z, true);
			Check(world.Buildings.Count == 4 && warehouse.GetOutputFilter(0) == ItemManager.CopperOreId && !warehouse.IsOutputEnabled(0),
				"Undo did not preserve the source group");
			Check(notifications == 13, "Missed or duplicated a group orientation transition");
			GD.Print("Group rotation passed: normalized footprint, mirrors, directional settings, collision, recall and undo.");
			GetTree().Quit();
		}
		catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
		finally { board.Free(); }
	}

	private static void Check(bool result, string message)
	{
		if (!result) throw new InvalidOperationException(message);
	}
}
