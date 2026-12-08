#nullable enable
using Godot;

public partial class Workshop : Node2D
{
	private enum Mode { Inspect, Build, Demolish }
	private const float PanSpeed = 440f;
	private const float CameraFollowRate = 12f;
	private const float ZoomStep = 1.2f;
	private const float MinZoom = 0.55f;
	private const float MaxZoom = 2.5f;
	private static readonly Vector2I Outside = new(-1, -1);
	private static PackedScene? _researchScene;
	private FactoryWorld _world = null!;
	private FactoryBoard _board = null!;
	private TileMapLayer _floor = null!;
	private Marker2D _viewAnchor = null!;
	private Camera2D _camera = null!;
	private WorkshopHud _hud = null!;
	private EscapeMenu _escapeMenu = null!;
	private Control? _focusBeforeMenu;
	private BuildingKind? _selected;
	private Vector2I _hover = Outside;
	private int _rotation;
	private Mode _mode;
	private PlacedBuilding? _inspected;
	private bool _timePaused;

	public int GetMoney() => _world.Money;
	public int GetEarned() => _world.Earned;
	public int GetResearchPoints() => _world.ResearchPoints;
	public int GetBuildingCount() => _world.Buildings.Count;
	public float GetZoom() => _camera.Zoom.X;
	public Vector2 GetCameraPosition() => _camera.Position;
	public string GetBuildingSummary()
	{
		var summary = new System.Text.StringBuilder();
		foreach (var building in _world.Buildings)
			summary.Append(building.Kind).Append('@').Append(building.Cell.X).Append(',').Append(building.Cell.Y).Append('/').Append(building.Rotation).Append(';');
		return summary.ToString();
	}
	public int GetSelection() => _selected.HasValue ? (int)_selected.Value : -1;
	public void Place(int kind, Vector2I cell) => Place((BuildingKind)kind, cell);
	public void Select(int kind)
	{
		if (_mode != Mode.Build) SetMode(Mode.Build);
		Select((BuildingKind)kind);
	}
	public void SetMode(int mode) => SetMode((Mode)System.Math.Clamp(mode, 0, 2));

	public override void _Ready()
	{
		_board = GetNode<FactoryBoard>("World/FactoryBoard");
		_floor = _board.GetNode<TileMapLayer>("Floor");
		_viewAnchor = GetNode<Marker2D>("World/ViewAnchor");
		_camera = GetNode<Camera2D>("World/Camera2D");
		_hud = GetNode<WorkshopHud>("UI/WorkshopHud");
		if (GameManager.Instance.ActiveWorld != null)
		{
			_world = GameManager.Instance.ActiveWorld;
		}
		else
		{
			ResearchManager.Instance.Reset();
			_world = new FactoryWorld(bindToGameManager: true);
		}
		_board.World = _world;
		_hud.RebuildCategoryCards();
		_hud.BuildSelected += Select;
		_hud.ModeRequested += requested => SetMode(requested switch
		{
			HudMode.Build => Mode.Build,
			HudMode.Demolish => Mode.Demolish,
			_ => Mode.Inspect
		});
		_hud.CancelRequested += HandleCancelAction;
		_hud.MenuRequested += OpenEscapeMenu;
		_hud.PauseToggleRequested += ToggleTimePause;
		_hud.ResearchRequested += OpenResearchTree;

		_escapeMenu = new EscapeMenu();
		_escapeMenu.ResumeRequested += CloseEscapeMenu;
		_escapeMenu.ReturnToMainMenuRequested += () => GameManager.Instance.OpenMainMenu();
		GetNode<CanvasLayer>("UI").AddChild(_escapeMenu);

		_camera.Position = _viewAnchor.Position = ClampViewPosition(_board.Position + _board.Size * 0.5f);
		_camera.ForceUpdateScroll();
		SetMode(Mode.Inspect);
		RefreshWorld();
		_timePaused = GameManager.Instance.IsPaused;
		_hud.SetPlayTime(GameManager.Instance.PlayTimeSeconds);
		_hud.SetTimePaused(_timePaused);
	}

	public override void _Process(double delta)
	{
		if (_escapeMenu.Visible) return;
		var direction = _hud.IsChoosingItem ? Vector2.Zero : new Vector2(
			(Input.IsPhysicalKeyPressed(Key.D) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.A) ? 1 : 0),
			(Input.IsPhysicalKeyPressed(Key.S) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.W) ? 1 : 0));
		var start = _viewAnchor.Position;
		var velocity = direction.Normalized() * (PanSpeed / _camera.Zoom.X);
		var end = ClampViewPosition(start + velocity * (float)delta);
		_viewAnchor.Position = end;
		var camera = _camera.Position;
		if (camera != end || start != end)
		{
			double decay = System.Math.Exp(-CameraFollowRate * delta);
			var next = new Vector2(
				FollowAxis(camera.X, start.X, end.X, velocity.X, delta, decay),
				FollowAxis(camera.Y, start.Y, end.Y, velocity.Y, delta, decay));
			_camera.Position = start == end && next.DistanceSquaredTo(end) < 0.0001f ? end : next;
			_camera.ForceUpdateScroll();
		}
		var pointer = GetViewport().GetMousePosition();
		bool overWorld = IsWorldPointer(pointer);
		UpdateHover(overWorld ? CellAt(pointer) : Outside);
		if (_selected.HasValue && overWorld) _hud.ShowPlacementCostAt(pointer);
		else _hud.HidePlacementCost();
		if (_timePaused || GameManager.Instance.IsPaused) return;
		if (GameManager.Instance.IsInSession)
		{
			GameManager.Instance.AdvancePlayTime(delta);
			_hud.SetPlayTime(GameManager.Instance.PlayTimeSeconds);
		}
		if (_world.Advance(delta)) RefreshWorld();
		else
		{
			if (_world.HasMovingItems) _board.RefreshItems();
			_hud.RefreshProcessingProgress();
		}
	}

	private static float FollowAxis(float camera, float start, float end, float velocity, double delta, double decay)
	{
		// Integrate exponential follow along the anchor's path, including time spent stopped at an edge.
		double movingTime = velocity == 0 ? 0 : System.Math.Clamp(((double)end - start) / velocity, 0, delta);
		double restDecay = movingTime > 0 ? System.Math.Exp(-CameraFollowRate * (delta - movingTime)) : decay;
		return (float)(end + (camera - start) * decay - velocity / CameraFollowRate * (restDecay - decay));
	}

	private Vector2 ClampViewPosition(Vector2 position)
	{
		// The right and bottom edges belong to the next (off-board) tile.
		return position.Clamp(_board.Position, _board.Position + _board.Size - Vector2.One);
	}

	private void ZoomAt(Vector2 pointer, float steps)
	{
		var before = _camera.GetCanvasTransform().AffineInverse() * pointer;
		float zoom = Mathf.Clamp(_camera.Zoom.X * Mathf.Pow(ZoomStep, steps), MinZoom, MaxZoom);
		if (Mathf.IsEqualApprox(zoom, _camera.Zoom.X)) return;
		_camera.Zoom = Vector2.One * zoom;
		_camera.ForceUpdateScroll();
		var after = _camera.GetCanvasTransform().AffineInverse() * pointer;
		// Shift both centers so zoom stays under the pointer without cancelling an ongoing pan.
		var center = ClampViewPosition(_camera.Position + before - after);
		_viewAnchor.Position = ClampViewPosition(_viewAnchor.Position + (center - _camera.Position));
		_camera.Position = center;
		_camera.ForceUpdateScroll();
	}

	private bool IsWorldPointer(Vector2 pointer) => GetViewportRect().HasPoint(pointer) && !_hud.BlocksWorld(pointer);

	private Vector2I CellAt(Vector2 pointer)
	{
		var cell = _floor.LocalToMap(_floor.GetGlobalTransformWithCanvas().AffineInverse() * pointer);
		return (uint)cell.X < FactoryWorld.Width && (uint)cell.Y < FactoryWorld.Height ? cell : Outside;
	}

	private void HandleCancelAction()
	{
		if (_mode == Mode.Build && _selected.HasValue)
			ClearBuildSelection();
		else
			SetMode(Mode.Inspect);
	}

	public override void _Input(InputEvent e)
	{
		if (_escapeMenu.Visible || _hud.IsChoosingItem) return;
		if (e is InputEventKey { Keycode: Key.Space } space &&
			GetViewport().GuiGetFocusOwner() is not LineEdit)
		{
			if (space.Pressed && !space.Echo)
				ToggleTimePause();
			GetViewport().SetInputAsHandled();
			return;
		}
		// Handle placement variants before Tab can move UI focus.
		if (e is InputEventKey { Keycode: Key.Tab } tab && _selected is BuildingKind kind && BuildingCatalog.VariantCount(kind) > 1)
		{
			if (tab.Pressed && !tab.Echo)
			{
				_board.PlacementVariant = (_board.PlacementVariant + 1) % BuildingCatalog.VariantCount(kind);
				RefreshPlacement();
			}
			GetViewport().SetInputAsHandled();
			return;
		}
		if (_mode == Mode.Build && e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
		{
			HandleCancelAction();
			GetViewport().SetInputAsHandled();
		}
	}

	public override void _UnhandledInput(InputEvent e)
	{
		if (_escapeMenu.Visible)
		{
			if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } && _escapeMenu.HandleEscapeKey())
				GetViewport().SetInputAsHandled();
			return;
		}
		if (_hud.IsChoosingItem)
		{
			GetViewport().SetInputAsHandled();
			return;
		}
		if (e is InputEventMouseButton { Pressed: true } button)
		{
			if (!IsWorldPointer(button.Position)) return;
			if (button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
			{
				float steps = button.Factor > 0 ? button.Factor : 1;
				ZoomAt(button.Position, button.ButtonIndex == MouseButton.WheelUp ? steps : -steps);
				UpdateHover(CellAt(button.Position));
				GetViewport().SetInputAsHandled();
				return;
			}
			var cell = CellAt(button.Position);
			UpdateHover(cell);
			if (button.ButtonIndex == MouseButton.Right)
			{
				SetMode(Mode.Inspect);
				GetViewport().SetInputAsHandled();
				return;
			}
			if (button.ButtonIndex != MouseButton.Left) return;
			if (_mode == Mode.Inspect)
				Inspect(_world.At(cell));
			else if (cell != Outside && _mode == Mode.Demolish)
			{
				if (_world.TryRemove(cell))
					RefreshWorld();
			}
			else if (cell != Outside && _selected is BuildingKind kind)
			{
				Place(kind, cell);
			}
			GetViewport().SetInputAsHandled();
			return;
		}

		if (e is not InputEventKey { Pressed: true, Echo: false } key) return;
		switch (key.Keycode)
		{
			case Key.R when _selected.HasValue:
				_board.RotationSteps = _rotation = (_rotation + 1) % 4;
				RefreshPlacement();
				break;
			case Key.F when _selected.HasValue:
				// A board-horizontal flip reverses the rotation of the local reflected sprite.
				_board.RotationSteps = _rotation = (-_rotation) & 3;
				_board.PlacementMirrored = !_board.PlacementMirrored;
				RefreshPlacement();
				break;
			case Key.B:
				SetMode(_mode == Mode.Build ? Mode.Inspect : Mode.Build);
				break;
			case Key.T:
				OpenResearchTree();
				break;
			case Key.X:
				SetMode(_mode == Mode.Demolish ? Mode.Inspect : Mode.Demolish);
				break;
			case Key.Escape:
				if (_mode != Mode.Inspect || _inspected != null)
					SetMode(Mode.Inspect);
				else
					OpenEscapeMenu();
				break;
			case Key.Key0 when _mode == Mode.Build && !_selected.HasValue:
				_hud.SelectSlotIndex(9);
				break;
			case >= Key.Key1 and <= Key.Key9 when _mode == Mode.Build && !_selected.HasValue:
				_hud.SelectSlotIndex((int)(key.Keycode - Key.Key1));
				break;
			default:
				return;
		}
		GetViewport().SetInputAsHandled();
	}

	private void Select(BuildingKind kind)
	{
		if (_mode != Mode.Build) return;
		var def = BuildingCatalog.Get(kind);
		if (def.Locked) return;
		// Junction prices depend on whether the target cell contains a belt.
		if (kind is not (BuildingKind.Crossing or BuildingKind.Splitter) && _world.Money < def.Price)
			_hud.PulseInsufficientFunds();
		_selected = _board.Selected = kind;
		_board.RotationSteps = _rotation = 0;
		_board.PlacementVariant = 0;
		_board.PlacementMirrored = false;
		RefreshPlacement();
	}

	private void RefreshPlacement()
	{
		_hud.SetSelection(_selected, _rotation, _board.PlacementVariant, _board.PlacementMirrored);
		RefreshPlacementCost();
	}

	private void RefreshPlacementCost()
	{
		if (_selected is BuildingKind kind)
			_hud.SetPlacementCost(_world.PlacementCost(BuildingCatalog.Get(kind, _board.PlacementVariant), _hover, out _));
	}

	private void ClearBuildSelection()
	{
		_selected = _board.Selected = null;
		_hud.SetSelection(null);
		_hud.HidePlacementCost();
	}

	private void SetMode(Mode mode)
	{
		_mode = mode;
		ClearBuildSelection();
		Inspect(null);
		_board.DeleteMode = mode == Mode.Demolish;
		_board.Refresh();
		_hud.SetHudMode(mode switch
		{
			Mode.Build => HudMode.Build,
			Mode.Demolish => HudMode.Demolish,
			_ => HudMode.Inspect
		});
	}

	private void Inspect(PlacedBuilding? building)
	{
		_inspected = _board.Inspected = building;
		_hud.SetInspection(building, _world.WarehouseInputMask(building));
	}

	private void Place(BuildingKind kind, Vector2I cell)
	{
		var def = BuildingCatalog.Get(kind, _board.PlacementVariant);
		if (def.Locked) return;
		if (!_world.TryPlace(kind, cell, _rotation, _board.PlacementVariant, _board.PlacementMirrored))
		{
			if (_world.Money < _world.PlacementCost(def, cell, out _))
				_hud.PulseInsufficientFunds();
			return;
		}
		RefreshWorld();
	}

	private void UpdateHover(Vector2I cell)
	{
		if (_hover == cell) return;
		_hover = _board.HoverCell = cell;
		RefreshReadout();
	}

	private void RefreshReadout()
	{
		var building = _world.At(_hover);
		_hud.SetCursorTelemetry(_hover, building, _world.Buildings.Count);
		RefreshPlacementCost();
	}

	private void RefreshWorld()
	{
		_hud.SetEconomy(_world.Money, _world.Earned, _world.ResearchPoints);
		RefreshReadout();
		if (_inspected != null)
		{
			if (_world.At(_inspected.Cell) != _inspected) Inspect(null);
			else _hud.SetInspection(_inspected, _world.WarehouseInputMask(_inspected));
		}
		_board.Refresh();
	}

	public override void _EnterTree() => GameManager.Instance.PauseChanged += OnGamePauseChanged;

	public override void _ExitTree()
	{
		GameManager.Instance.PauseChanged -= OnGamePauseChanged;
	}

	private void OnGamePauseChanged(bool paused)
	{
		if (_escapeMenu.Visible) return;
		_timePaused = paused;
		_hud.SetTimePaused(_timePaused);
	}

	public bool IsTimePaused => _timePaused;

	public void SetTimePaused(bool paused)
	{
		_timePaused = paused;
		_hud.SetTimePaused(_timePaused);
		GameManager.Instance.IsPaused = _timePaused || _escapeMenu.Visible;
	}

	public void ToggleTimePause() => SetTimePaused(!_timePaused);

	private void OpenResearchTree()
	{
		if (_escapeMenu.Visible || _hud.IsChoosingItem) return;
		Callable.From(EnterResearchScene).CallDeferred();
	}

	private void EnterResearchScene()
	{
		if (!IsInsideTree() || !SceneManager.Instance.IsCurrentScene(this)) return;
		var tree = (_researchScene ??= GD.Load<PackedScene>("res://scene/research_tree.tscn")).Instantiate<ResearchTree>();
		tree.UseWorld(_world);
		SceneManager.Instance.PushScene(this, tree);
	}

	internal void ResumeFromResearch()
	{
		_camera.ForceUpdateScroll();
		OnGamePauseChanged(GameManager.Instance.IsPaused);
		_hud.RebuildCategoryCards();
		RefreshWorld();
	}

	public void OpenEscapeMenu()
	{
		if (_escapeMenu.Visible) return;
		_focusBeforeMenu = GetViewport().GuiGetFocusOwner();
		_hud.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
		_escapeMenu.OpenMenu();
		_hud.HidePlacementCost();
		GameManager.Instance.IsPaused = true;
	}

	public void CloseEscapeMenu()
	{
		if (!_escapeMenu.Visible) return;
		_escapeMenu.CloseMenu();
		_hud.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Inherited;
		GameManager.Instance.IsPaused = _timePaused;
		_hud.SetTimePaused(_timePaused);
		RefreshWorld();
		if (_focusBeforeMenu is { } previous && GodotObject.IsInstanceValid(previous) && previous.IsVisibleInTree() &&
			previous.GetFocusModeWithOverride() != Control.FocusModeEnum.None)
			previous.GrabFocus();
		_focusBeforeMenu = null;
	}

	public bool IsEscapeMenuOpen() => _escapeMenu.Visible;
}
