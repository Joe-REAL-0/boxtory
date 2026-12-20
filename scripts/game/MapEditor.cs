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
	private Stamp? _clipboard;
	private (Stamp Stamp, int Rotation)? _activeStamp, _lastPlaced;
	internal int? GroupRotationSteps => _activeStamp?.Rotation;
	internal event Action<int?>? GroupRotationChanged;
	internal bool Active => _dragStart.HasValue || board.GroupSelection.Count != 0 || board.PlacementGroup != null;
	internal event Action<int>? SelectionChanged;
	internal event Action<int>? ClipboardCaptured;
	internal event Action? LayoutPasted;

	internal void Clear()
	{
		_dragStart = null;
		board.SelectionBox = null;
		board.GroupSelection = Array.Empty<PlacedBuilding>();
		if (_activeStamp != null) SetPlacementGroup(null);
	}

	private void SetPlacementGroup((Stamp Stamp, int Rotation)? active)
	{
		_activeStamp = active;
		board.PlacementGroup = active is { } group ? group.Stamp.LayoutAt(group.Rotation) : null;
		GroupRotationChanged?.Invoke(GroupRotationSteps);
	}

	private sealed class Stamp(BlueprintBuildingData[] original)
	{
		// Frozen layouts can be shared safely by the preview, clipboard and placement history.
		private readonly BlueprintBuildingData[]?[] _layouts = [original, null, null, null];

		internal BlueprintBuildingData[] LayoutAt(int rotation)
		{
			if (_layouts[rotation] is { } cached) return cached;
			var previous = LayoutAt(rotation - 1);
			var rotated = new BlueprintBuildingData[previous.Length];
			int height = 0;
			for (int i = 0; i < previous.Length; i++)
			{
				var item = rotated[i] = previous[i].Copy();
				int bottom = item.Y + MachineManager.Instance.GetRotatedSize(item.Kind, item.Variant, item.Rotation).Y;
				height = Math.Max(height, bottom);
				// The old bottom-left corner becomes the new top-left; normalize below.
				(item.X, item.Y) = (-bottom, item.X);
				item.Rotation = (item.Rotation + 1) & 3;
				if (item.Kind != BuildingKind.Warehouse) continue;
				// Unlike local machine ports, warehouse output slots are indexed N, E, S, W.
				item.DisabledOutputMask = ((item.DisabledOutputMask << 1) & 15) | ((item.DisabledOutputMask >> 3) & 1);
				if (item.WarehouseFiltersUseWorldDirections && item.WarehouseFilters is { Length: 4 } f)
					(f[0], f[1], f[2], f[3]) = (f[3], f[0], f[1], f[2]);
			}
			foreach (var item in rotated) item.X += height;
			return _layouts[rotation] = rotated;
		}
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
					if (board.DeleteMode)
					{
						if (!selection.Contains(target)) selection.Add(target);
					}
					else if (!selection.Remove(target)) selection.Add(target);
				}
				board.GroupSelection = selection;
				_dragStart = null;
				board.SelectionBox = null;
				SelectionChanged?.Invoke(selection.Count);
				if (board.PowerMode && box.Size != Vector2I.One && selection.Count != 0)
					SetSelectionPower(selection.Any(building => !building.PoweredOn));
				if (board.DeleteMode) DeleteSelection();
				return true;
			}
			if (!click.Pressed) return false;
			var cell = cellAt(click.Position);
			if (cell.X < 0) return false;
			if (click.ShiftPressed && board.Selected == null && board.PlacementGroup == null)
			{
				if (!board.DeleteMode && !board.PowerMode && board.GroupSelection.Count == 0) enterInspect();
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
					_lastPlaced = _activeStamp;
					changed();
					LayoutPasted?.Invoke();
					if (!click.ShiftPressed) Clear();
				}
				return true;
			}
			if (!board.PowerMode) board.GroupSelection = Array.Empty<PlacedBuilding>();
			return false;
		}
		if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } && Active)
		{
			if (board.PowerMode) enterInspect(); else Clear();
			return true;
		}
		if (input is not InputEventKey { Pressed: true, Echo: false } key) return false;
		if (board.DeleteMode && key.Keycode == Key.Delete && board.GroupSelection.Count != 0 && !_dragStart.HasValue)
		{
			DeleteSelection();
			return true;
		}
		if (key.Keycode == Key.Escape && Active)
		{
			if (board.PowerMode) enterInspect(); else Clear();
			return true;
		}
		if (key.Keycode == Key.R && _activeStamp is { } active)
		{
			SetPlacementGroup((active.Stamp, (active.Rotation + 1) & 3));
			SoundTriggers.Pulse(SoundCue.Rotate, board.HoverCell.X >= 0 ? board.HoverCell : null);
			return true;
		}
		if (!(key.CtrlPressed || key.MetaPressed)) return false;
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
				if ((_lastPlaced?.Stamp ?? _clipboard) is { } previous)
				{
					enterInspect();
					SetPlacementGroup((previous, _lastPlaced?.Rotation ?? 0));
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
		if (selected.Count == 0) return;
		if (!board.World.EditRemove(selected))
		{
			SoundTriggers.Pulse(SoundCue.Rejected, selected[0].Cell);
			return;
		}
		board.GroupSelection = Array.Empty<PlacedBuilding>();
		board.SelectionBox = null;
		changed();
	}

	internal void TogglePowerAt(Vector2I cell)
	{
		if (board.World.At(cell) is not { } target) return;
		bool poweredOn = !target.PoweredOn;
		if (board.GroupSelection.Contains(target)) SetSelectionPower(poweredOn);
		else board.World.SetBuildingPower(target, poweredOn);
	}

	private void SetSelectionPower(bool poweredOn)
	{
		foreach (var building in board.GroupSelection) board.World.SetBuildingPower(building, poweredOn);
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
		if (cut && !board.World.EditRemove(selected))
		{
			SoundTriggers.Pulse(SoundCue.Rejected, selected[0].Cell);
			return;
		}
		_clipboard = new Stamp(stamp);
		enterInspect();
		SetPlacementGroup((_clipboard, 0));
		if (cut) changed();
		ClipboardCaptured?.Invoke(stamp.Length);
	}
}
