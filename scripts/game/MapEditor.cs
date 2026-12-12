#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

// One editor per board. Selection and stamps are transient; the world owns edit history.
internal sealed class MapEditor(FactoryBoard board, Func<Vector2, Vector2I> cellAt,
	Action enterInspect, Action changed)
{
	private Vector2I? _dragStart;
	private BlueprintBuildingData[]? _clipboard, _lastPlaced;
	internal bool Active => _dragStart.HasValue || board.GroupSelection.Count != 0 || board.PlacementGroup != null;

	internal void Clear()
	{
		_dragStart = null;
		board.SelectionBox = null;
		board.GroupSelection = Array.Empty<PlacedBuilding>();
		board.PlacementGroup = null;
	}

	private Vector2I DragCell(Vector2 pointer)
	{
		Vector2 local = board.GetGlobalTransformWithCanvas().AffineInverse() * pointer / FactoryBoard.CellSize;
		return new Vector2I(Mathf.Clamp(Mathf.FloorToInt(local.X), 0, board.World.Width - 1),
			Mathf.Clamp(Mathf.FloorToInt(local.Y), 0, board.World.Height - 1));
	}

	private void UpdateBox(Vector2 pointer)
	{
		Vector2I a = _dragStart!.Value, b = DragCell(pointer);
		var start = a.Min(b);
		board.SelectionBox = new Rect2I(start, a.Max(b) - start + Vector2I.One);
	}

	internal bool Handle(InputEvent input)
	{
		if (input is InputEventMouseMotion motion && _dragStart.HasValue)
		{
			UpdateBox(motion.Position);
			return true;
		}
		if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
		{
			if (!click.Pressed && _dragStart.HasValue)
			{
				UpdateBox(click.Position);
				var box = board.SelectionBox!.Value;
				var selection = new List<PlacedBuilding>(board.GroupSelection);
				if (box.Size != Vector2I.One)
				{
					foreach (var building in board.World.Buildings)
						if (box.Intersects(new Rect2I(building.Cell, building.Size)) && !selection.Contains(building)) selection.Add(building);
				}
				else if (board.World.At(_dragStart.Value) is { } target)
				{
					if (!selection.Remove(target)) selection.Add(target);
				}
				board.GroupSelection = selection;
				_dragStart = null;
				board.SelectionBox = null;
				if (board.DeleteMode && box.Size != Vector2I.One) DeleteSelection();
				return true;
			}
			if (!click.Pressed) return false;
			var cell = cellAt(click.Position);
			if (cell.X < 0) return false;
			if (click.ShiftPressed && board.Selected == null && board.PlacementGroup == null)
			{
				if (!board.DeleteMode && board.GroupSelection.Count == 0) enterInspect();
				_dragStart = cell;
				UpdateBox(click.Position);
				return true;
			}
			if (board.DeleteMode && board.World.At(cell) is { } member && board.GroupSelection.Contains(member))
			{
				DeleteSelection();
				return true;
			}
			if (board.PlacementGroup is BlueprintBuildingData[] stamp)
			{
				if (board.World.EditPlaceGroup(stamp, cell))
				{
					_lastPlaced = stamp;
					changed();
					if (!click.ShiftPressed) Clear();
				}
				return true;
			}
			board.GroupSelection = Array.Empty<PlacedBuilding>();
			return false;
		}
		if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } && Active)
		{
			Clear();
			return true;
		}
		if (input is not InputEventKey { Pressed: true, Echo: false } key) return false;
		if (board.DeleteMode && key.Keycode == Key.Delete && board.GroupSelection.Count != 0 && !_dragStart.HasValue)
		{
			DeleteSelection();
			return true;
		}
		if (key.Keycode == Key.Escape && Active) { Clear(); return true; }
		if (!key.CtrlPressed) return false;
		switch (key.Keycode)
		{
			case Key.Z:
				if (board.World.UndoEdit()) { Clear(); changed(); }
				return true;
			case Key.C:
			case Key.X:
				CaptureSelection(cut: key.Keycode == Key.X);
				return true;
			case Key.V:
				if ((_lastPlaced ?? _clipboard) is { } previous)
				{
					enterInspect();
					board.PlacementGroup = previous;
				}
				return true;
			default: return false;
		}
	}

	private void DeleteSelection()
	{
		if (board.GroupSelection.Count == 0) return;
		var selected = new List<PlacedBuilding>(board.GroupSelection.Count);
		foreach (var building in board.GroupSelection)
			if (board.World.At(building.Cell) == building) selected.Add(building);
		if (selected.Count == 0 || !board.World.EditRemove(selected)) return;
		board.GroupSelection = Array.Empty<PlacedBuilding>();
		board.SelectionBox = null;
		changed();
	}

	private void CaptureSelection(bool cut)
	{
		var selected = new List<PlacedBuilding>(board.GroupSelection.Count);
		var origin = new Vector2I(board.World.Width, board.World.Height);
		foreach (var building in board.GroupSelection)
		{
			if (board.World.At(building.Cell) != building) continue;
			selected.Add(building);
			origin = origin.Min(building.Cell);
		}
		if (!cut && selected.Count == 0 && board.World.At(board.HoverCell) is { } hovered)
		{
			selected.Add(hovered);
			origin = hovered.Cell;
		}
		if (selected.Count == 0) return;
		var stamp = new BlueprintBuildingData[selected.Count];
		for (int i = 0; i < selected.Count; i++)
		{
			var layout = stamp[i] = BlueprintBuildingData.Snapshot(selected[i]);
			layout.X -= origin.X;
			layout.Y -= origin.Y;
		}
		if (cut && !board.World.EditRemove(selected)) return;
		_clipboard = stamp;
		enterInspect();
		board.PlacementGroup = stamp;
		if (cut) changed();
	}
}
