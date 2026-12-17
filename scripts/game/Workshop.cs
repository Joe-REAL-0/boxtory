#nullable enable
using System.Linq;
using Godot;

public partial class Workshop : Node2D
{
	private enum Mode { Inspect, Build, Demolish, Power }
	private const float PanSpeed = 440f;
	private const float CameraFollowRate = 12f;
	private const float MinZoom = 1f;
	private const float MaxZoom = 3f;
	private static readonly Vector2I Outside = new(-1, -1);
	private static PackedScene? _researchScene;
	private FactoryWorld _world = null!;
	private Node2D _factoryRoot = null!;
	private FactoryBoard _board = null!;
	private TileMapLayer _floor = null!;
	private Marker2D _viewAnchor = null!;
	private Camera2D _camera = null!;
	private WorkshopHud _hud = null!;
	private CanvasLayer _factoryUi = null!;
	private BackpackView _backpack = null!;
	private BlueprintWorkbench _blueprints = null!;
	private GlobalSessionUI _sessionUi = null!;
	private bool _editingBlueprint;
	private WorkshopHud ActiveHud => _editingBlueprint ? _blueprints.Hud : _hud;
	private EscapeMenu _escapeMenu = null!;
	private int _offeredPlot = -1;
	private Control? _focusBeforeMenu;
	private BuildingKind? _selected;
	private Vector2I _hover = Outside;
	private int _rotation;
	private Mode _mode;
	private PlacedBuilding? _inspected;
	private bool _timePaused;
	private bool _worldChanged;
	private long _lastRenderedTick = -1;
	private Credits _shownMoney;
	private bool _prototypeUiDirty;
	private bool _phaseOneComplete;
	private MapEditor _editor = null!;

	public string GetMoney() => _world.Money.ToString();
	public string GetEarned() => _world.Earned.ToString();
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
	public void SetMode(int mode) => SetMode((Mode)System.Math.Clamp(mode, 0, 3));

	public override void _Ready()
	{
		_factoryRoot = GetNode<Node2D>("World");
		_board = GetNode<FactoryBoard>("World/FactoryBoard");
		_viewAnchor = GetNode<Marker2D>("World/ViewAnchor");
		_camera = GetNode<Camera2D>("World/Camera2D");
		_factoryUi = GetNode<CanvasLayer>("UI");
		_blueprints = GetNode<BlueprintWorkbench>("BlueprintWorkbench");
		_blueprints.SetActive(false);
		var manager = GameManager.Instance;
		if (manager.ActiveWorld == null)
		{
			// Standalone launch: resume the selected slot or create its initial save before enabling play.
			var saves = SaveManager.Instance;
			int slot = manager.CurrentSaveSlot;
			bool opened = System.IO.File.Exists(saves.GetSlotFilePath(slot))
				? saves.TryLoadGame(slot, out _) : saves.TryStartNewSavedSession(slot, manager.CurrentSaveName);
			if (!opened)
			{
				ProcessMode = ProcessModeEnum.Disabled;
				GD.PushWarning(L10n.Format("无法打开槽位 {0:00}，请在主菜单选择存档。", slot));
				Callable.From(() => manager.OpenMainMenu()).CallDeferred();
				return;
			}
		}
		_world = manager.ActiveWorld!;
		_world.Inventory.Changed += OnInventoryChanged;
		_board.World = _world;
		_floor = _board.GetNode<TileMapLayer>("Floor");
		_editor = new MapEditor(_board, p => IsWorldPointer(p) ? CellAt(p) : Outside,
			() => SetMode(Mode.Inspect), RefreshWorld);
		_editor.GroupRotationChanged += steps => { _hud.SetGroupRotation(steps); RefreshPlacementCost(); };
		_hud.RebuildCategoryCards();
		_hud.StockWorld = _world;
		_hud.StockChanged += RefreshWorld;
		_backpack = _factoryUi.GetNode<BackpackView>("Backpack");
		_backpack.Bind(_world);
		_hud.ConfigurationChanged += RefreshWorld;
		_hud.BuildSelected += Select;
		_hud.FavoriteBlueprintSelected += blueprint => Select(blueprint.BoxKind, blueprint);
		_hud.ModeRequested += requested => SetMode(requested switch
		{
			HudMode.Build => Mode.Build,
			HudMode.Demolish => Mode.Demolish,
			HudMode.Power => Mode.Power,
			_ => Mode.Inspect
		});
		_hud.CancelRequested += HandleCancelAction;
		_hud.WorkbenchRequested += () => ShowWorkspace(blueprints: true);
		_hud.BoxBlueprintSelected += OnBoxBlueprintSelected;
		_hud.MenuRequested += OpenEscapeMenu;
		_hud.PauseToggleRequested += ToggleTimePause;
		_blueprints.MenuRequested += OpenEscapeMenu;
		_blueprints.Hud.MenuRequested += OpenEscapeMenu;
		_blueprints.Hud.PauseToggleRequested += ToggleTimePause;

		_sessionUi = SceneManager.Instance.GetSessionUI(this);
		_escapeMenu = _sessionUi.Menu;
		_sessionUi.WorkspaceRequested += HandleWorkspaceRequested;
		_hud.SessionUI = _blueprints.Hud.SessionUI = _sessionUi;
		_hud.HudModeChanged += RefreshModeStatus;
		_blueprints.Hud.HudModeChanged += RefreshModeStatus;
		RefreshWorkspaceStatus();
		AttachEscapeMenuHandlers();
		_camera.Position = _viewAnchor.Position = ClampViewPosition(_board.Position + _board.Size * 0.5f);
		_camera.MakeCurrent();
		_camera.ForceUpdateScroll();
		SetMode(Mode.Inspect);
		RefreshWorld();
		_timePaused = GameManager.Instance.IsPaused;
		_hud.SetPlayTime(GameManager.Instance.PlayTimeTicks);
		_hud.SetTimePaused(_timePaused);
		_hud.ShowLoadWarnings(_world.LoadWarnings);
	}

	private void HandleWorkspaceRequested(WorkspaceKind kind)
	{
		if (_escapeMenu.Visible || GameManager.Instance.IsEmergencyLoanPending) return;
		switch (kind)
		{
			case WorkspaceKind.Factory: ShowWorkspace(blueprints: false); break;
			case WorkspaceKind.Blueprints: ShowWorkspace(blueprints: true); break;
			case WorkspaceKind.Research: OpenResearchTree(); break;
		}
	}

	internal void ShowWorkspace(bool blueprints)
	{
		if (_editingBlueprint == blueprints || _escapeMenu.Visible || GameManager.Instance.IsEmergencyLoanPending) return;
		_editor.Clear();
		_editingBlueprint = blueprints;
		_factoryRoot.Visible = _factoryUi.Visible = _camera.Enabled = !blueprints;
		_blueprints.SetActive(blueprints);
		RefreshWorkspaceStatus();

		ActiveHud.SetPlayTime(GameManager.Instance.PlayTimeTicks);
		ActiveHud.SetTimePaused(_timePaused);
		if (blueprints) return;

		_camera.MakeCurrent();
		_camera.ForceUpdateScroll();
		RefreshWorld();
	}

	private void OnBoxBlueprintSelected(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		if (!_world.AssignBoxBlueprint(box, blueprint))
		{
			var parts = FactoryWorld.BlueprintRebindParts(box.Box?.Definition, blueprint?.Compiled);
			if (_world.HasPackedCargo(box)) _hud.ShowNotice("先运走或解包盒内打包货");
			else if (!_world.HasParts(parts))
				_hud.ShowNotice(L10n.Format("安装需要{0}", WorkshopHud.PartsCostText(parts)));
			else _sessionUi.PulseInsufficientFunds();
		}
		RefreshWorld();
	}

	public override void _PhysicsProcess(double delta)
	{
		var game = GameManager.Instance;
		if (_escapeMenu.Visible || _timePaused || game.IsPaused || game.IsEmergencyLoanPending) return;
		_worldChanged |= _world.AdvanceTicks(1);
		if (game.IsInSession) game.AdvancePlayTime(1);
	}

	public override void _Process(double delta)
	{
		_board.UpdateItemAnimation(_escapeMenu.Visible || _timePaused || GameManager.Instance.IsPaused || GameManager.Instance.IsEmergencyLoanPending
			? null : Engine.GetPhysicsInterpolationFraction());
		if (_prototypeUiDirty)
		{
			_prototypeUiDirty = false;
			_hud.RebuildCategoryCards();
			_blueprints.Hud.RebuildCategoryCards();
			_board.Refresh();
		}
		if (_escapeMenu.Visible) return;
		if (!_editingBlueprint && !GameManager.Instance.IsEmergencyLoanPending) UpdateFactoryView(delta);
		if (_lastRenderedTick == _world.CurrentTick && !_worldChanged) return;
		_lastRenderedTick = _world.CurrentTick;
		ActiveHud.SetPlayTime(GameManager.Instance.PlayTimeTicks);
		bool changed = _worldChanged;
		_worldChanged = false;
		if (_editingBlueprint)
		{
			_blueprints.Hud.RefreshProcessingProgress();
			return;
		}
		if (changed) RefreshWorld();
		else
		{
			// Credit research changes affordability even on ticks with no building or cargo changes.
			if (_shownMoney != _world.Money)
			{
				_hud.SetEconomy(_shownMoney = _world.Money);
				RefreshPlacementCost();
			}
			_hud.RefreshProcessingProgress();
		}
	}

	private void UpdateFactoryView(double delta)
	{
		var direction = _hud.IsPickerOpen ? Vector2.Zero : new Vector2(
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
		if ((_selected.HasValue || _board.PlacementGroup != null) && _hover != Outside && _world.Inventory.Hand.Item == null)
			_hud.ShowPlacementCursorAt(pointer);
		else _hud.HidePlacementCursor();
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
		float zoom = Mathf.Clamp(_camera.Zoom.X + steps, MinZoom, MaxZoom);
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

	private bool IsWorldPointer(Vector2 pointer) => GetViewportRect().HasPoint(pointer) && !_hud.BlocksWorld(pointer) && !_backpack.BlocksWorld(pointer);

	private Vector2I CellAt(Vector2 pointer)
	{
		var cell = _floor.LocalToMap(_floor.GetGlobalTransformWithCanvas().AffineInverse() * pointer);
		if ((uint)cell.X >= _world.Width || (uint)cell.Y >= _world.Height) return Outside;
		int plot = _world.OuterPlotAt(cell);
		return plot < 0 || _world.OwnsPlot(plot) || _world.CanPurchasePlot(plot) ? cell : Outside;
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
		if (GameManager.Instance.IsEmergencyLoanPending)
		{
			GetViewport().SetInputAsHandled();
			return;
		}
		if (_escapeMenu.Visible || _blueprints.IsLibraryOpen || ActiveHud.IsPickerOpen) return;
		if (e is InputEventKey { Keycode: Key.Space } space &&
			GetViewport().GuiGetFocusOwner() is not LineEdit)
		{
			if (space.Pressed && !space.Echo)
				ToggleTimePause();
			GetViewport().SetInputAsHandled();
			return;
		}
		if (_editingBlueprint) return;
		if (e is InputEventKey { Pressed: true, Echo: false } bagKey &&
			(bagKey.Keycode == Key.E || bagKey.Keycode == Key.Escape && _backpack.IsOpen) &&
			GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
		{
			if (_world.Inventory.SlotCount == 0) _hud.ShowNotice("背包未解锁：请先完成物流科技 L02");
			else _backpack.Toggle();
			GetViewport().SetInputAsHandled();
			return;
		}
		// Let GUI slots consume the click before handling held items on the factory floor.
		if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } pointer &&
			(_world.Inventory.Hand.Item != null || _backpack.BlocksWorld(pointer.Position))) return;
		if (GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit) && _editor.Handle(e))
		{
			GetViewport().SetInputAsHandled();
			return;
		}
		// Handle placement variants before Tab can move UI focus.
		if (e is InputEventKey { Keycode: Key.Tab } tab && _selected is BuildingKind kind && MachineManager.Instance.DemoVariantCount(kind) > 1)
		{
			if (tab.Pressed && !tab.Echo)
			{
				_board.PlacementVariant = (_board.PlacementVariant + 1) % MachineManager.Instance.DemoVariantCount(kind);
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
		if (GameManager.Instance.IsEmergencyLoanPending) return;
		if (_escapeMenu.Visible)
		{
			if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } && _escapeMenu.HandleEscapeKey())
				GetViewport().SetInputAsHandled();
			return;
		}
		if (_blueprints.IsLibraryOpen || ActiveHud.IsPickerOpen)
		{
			GetViewport().SetInputAsHandled();
			return;
		}
		if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.G or Key.H } workspaceKey &&
			GetViewport().GuiGetFocusOwner() is not LineEdit)
		{
			GetViewport().SetInputAsHandled();
			ShowWorkspace(blueprints: workspaceKey.Keycode == Key.G);
			return;
		}
		if (_editingBlueprint) return;
		if (e is InputEventMouseButton { Pressed: true } button)
		{
			if (!IsWorldPointer(button.Position)) return;
			if (button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
			{
				ZoomAt(button.Position, button.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
				UpdateHover(CellAt(button.Position));
				GetViewport().SetInputAsHandled();
				return;
			}
			var cell = CellAt(button.Position);
			UpdateHover(cell);
			if (_world.Inventory.Hand.Item != null && button.ButtonIndex is MouseButton.Left or MouseButton.Right)
			{
				var target = _world.At(cell);
				if (button.ButtonIndex == MouseButton.Left)
				{
					if (target == null) _world.Inventory.Sell(_world);
					else if (_world.Inventory.Feed(_world, target)) RefreshWorld();
					else _hud.ShowNotice(target.PendingPurchase ? "此虚影不需要手中的物品" : "当前机器无法接收手持物品");
				}
				GetViewport().SetInputAsHandled();
				return;
			}
			if (button.ButtonIndex == MouseButton.Right)
			{
				SetMode(Mode.Inspect);
				GetViewport().SetInputAsHandled();
				return;
			}
			if (button.ButtonIndex != MouseButton.Left) return;
			if (_mode == Mode.Inspect)
			{
				int plot = _world.OuterPlotAt(cell);
				if (plot >= 0 && !_world.OwnsPlot(plot)) OfferLandPurchase(plot);
				else Inspect(_world.At(cell) is { PendingPurchase: false } building ? building : null);
			}
			else if (_mode == Mode.Power)
				_editor.TogglePowerAt(cell);
			else if (cell != Outside && _mode == Mode.Demolish)
			{
				if (_world.At(cell) is { } target)
				{
					if (_world.EditRemove([target])) RefreshWorld();
					else if (_world.HasPackedCargo(target)) _hud.ShowNotice("先运走或解包打包货");
					else if (target.PendingPurchase && !target.DeliveredParts.IsEmpty) _hud.ShowNotice("背包空间不足，无法退回已交付的材料");
				}
			}
			else if (cell != Outside && _selected is BuildingKind kind)
			{
				if (Place(kind, cell) && !button.ShiftPressed) ClearBuildSelection();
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
			case Key.Y:
				OpenResearchTree();
				break;
			case Key.X:
				SetMode(_mode == Mode.Demolish ? Mode.Inspect : Mode.Demolish);
				break;
			case Key.P:
				SetMode(_mode == Mode.Power ? Mode.Inspect : Mode.Power);
				break;
			case Key.Escape:
				if (_mode != Mode.Inspect || _inspected != null || _offeredPlot >= 0)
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

	private void Select(BuildingKind kind) => Select(kind, null);

	private void Select(BuildingKind kind, BoxBlueprint? blueprint)
	{
		if (_mode != Mode.Build) return;
		var def = MachineManager.Instance.Create(kind);
		if (def.Locked) return;
		_editor.Clear();
		_board.PlacementBlueprintId = blueprint?.Id;
		_selected = _board.Selected = kind;
		_board.RotationSteps = _rotation = 0;
		_board.PlacementVariant = 0;
		_board.PlacementMirrored = false;
		RefreshPlacement();
	}

	private void RefreshPlacement()
	{
		_hud.SetSelection(_board.PlacementDefinition, _rotation, _board.PlacementMirrored);
		RefreshPlacementCost();
	}

	private void RefreshPlacementCost()
	{
		if (!_selected.HasValue && _board.PlacementGroup == null) return;
		var quote = _board.PlacementQuote();
		_hud.SetPlacementCost(quote.Cost, quote.Materials);
	}

	private void ClearBuildSelection()
	{
		_board.PlacementBlueprintId = null;
		_selected = _board.Selected = null;
		_hud.SetSelection(null);
	}

	private void SetMode(Mode mode)
	{
		_editor.Clear();
		_mode = mode;
		ClearBuildSelection();
		Inspect(null);
		_board.DeleteMode = mode == Mode.Demolish;
		_board.PowerMode = mode == Mode.Power;
		_board.Refresh();
		_hud.SetHudMode(mode switch
		{
			Mode.Build => HudMode.Build,
			Mode.Demolish => HudMode.Demolish,
			Mode.Power => HudMode.Power,
			_ => HudMode.Inspect
		});
	}

	private static PackedScene? _landQuote;
	private static PackedScene LandQuote => _landQuote ??= GD.Load<PackedScene>("res://scene/prefab/menu/land_quote.tscn");

	private void OfferLandPurchase(int plot)
	{
		Inspect(null);
		if (!_world.CanPurchasePlot(plot))
		{
			_hud.ShowNotice("购买名额已用完，请研究下一项厂区扩建科技");
			return;
		}
		var price = _world.NextPlotPrice;
		if (_world.Money < price)
		{
			_sessionUi.PulseInsufficientFunds();
			_hud.ShowNotice(L10n.Format("地价 ¥{0}，还差 ¥{1}", price, price - _world.Money));
			return;
		}
		_offeredPlot = plot;
		var quote = LandQuote.Instantiate<VBoxContainer>();
		var priceLabel = quote.GetNode<Label>("%Price");
		priceLabel.Text = L10n.Format(priceLabel.Text, price);
		var allowance = quote.GetNode<Label>("%Allowance");
		allowance.Text = L10n.Format(allowance.Text, _world.AvailablePlotPurchases);
		var buy = quote.GetNode<Button>("%Buy");
		var cancel = quote.GetNode<Button>("%Cancel");
		buy.Pressed += ConfirmLandPurchase;
		cancel.Pressed += () => Inspect(null);
		_hud.ShowInspectionPanel(L10n.Format("{0}侧地块", L10n.Text(FactoryWorld.PlotNames[plot])), "5×5", quote);
	}

	private void ConfirmLandPurchase()
	{
		if (_world.TryPurchasePlot(_offeredPlot))
			_hud.ShowNotice(L10n.Format("已购入{0}侧地块 · 可用地块 {1}/9", L10n.Text(FactoryWorld.PlotNames[_offeredPlot]), _world.PurchasedPlotCount + 1));
		else
			_hud.ShowNotice("未成交，请重新查看地块和余额");
		Inspect(null);
		RefreshWorld();
	}

	private void Inspect(PlacedBuilding? building)
	{
		_offeredPlot = -1;
		_inspected = _board.Inspected = building;
		_hud.SetInspection(building, _world.WarehouseInputMask(building));
	}

	private bool Place(BuildingKind kind, Vector2I cell)
	{
		if (GameManager.Instance.IsEmergencyLoanPending) return false;
		var layout = new BlueprintBuildingData { Kind = kind, Rotation = _rotation,
			Variant = _board.PlacementVariant, Mirrored = _board.PlacementMirrored, BlueprintId = _board.PlacementBlueprintId };
		if (!_world.EditPlace(layout, cell))
		{
			if (kind is BuildingKind.Crossing or BuildingKind.Splitter && _world.At(cell) is { Kind: BuildingKind.Belt } belt && _world.HasPackedCargo(belt))
				_hud.ShowNotice("先运走或解包传送带上的打包货");
			return false;
		}
		RefreshWorld();
		return true;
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
		_hud.SetCursorTelemetry(_hover == Outside ? null : _world.MapCoordinate(_hover), building, _world.Buildings.Count);
		RefreshPlacementCost();
	}

	private void RefreshWorld()
	{
		_hud.SetEconomy(_shownMoney = _world.Money);
		if (!_phaseOneComplete && ResearchManager.Instance.PhaseOneComplete)
		{
			_phaseOneComplete = true;
			_hud.ShowNotice("第一阶段完成 · 可继续经营");
		}
		RefreshReadout();
		if (_inspected != null)
		{
			if (_world.At(_inspected.Cell) != _inspected) Inspect(null);
			else _hud.SetInspection(_inspected, _world.WarehouseInputMask(_inspected));
		}
		_board.Refresh();
	}

	private void RefreshModeStatus() => _sessionUi.SetMode(ActiveHud.Mode);

	private void RefreshWorkspaceStatus() => _sessionUi.SetActiveWorkspace(
		_editingBlueprint ? WorkspaceKind.Blueprints : WorkspaceKind.Factory, ActiveHud.Mode);

	private void OnInventoryChanged() => _worldChanged = true;

	public override void _EnterTree()
	{
		_hud = GetNode<WorkshopHud>("UI/WorkshopHud");
		GameManager.Instance.PauseChanged += OnGamePauseChanged;
		BlueprintManager.Instance.BlueprintsChanged += OnBlueprintsChanged;
		PrototypeCatalog.Changed += RefreshPrototypeUi;
		if (_world != null) _world.Inventory.Changed += OnInventoryChanged;
		if (_sessionUi != null)
		{
			_sessionUi.WorkspaceRequested += HandleWorkspaceRequested;
			RefreshWorkspaceStatus();
		}
		if (_escapeMenu != null) AttachEscapeMenuHandlers();
	}

	public override void _ExitTree()
	{
		if (_sessionUi != null) _sessionUi.WorkspaceRequested -= HandleWorkspaceRequested;
		if (_escapeMenu != null) DetachEscapeMenuHandlers();
		GameManager.Instance.PauseChanged -= OnGamePauseChanged;
		BlueprintManager.Instance.BlueprintsChanged -= OnBlueprintsChanged;
		PrototypeCatalog.Changed -= RefreshPrototypeUi;
		if (_world != null) _world.Inventory.Changed -= OnInventoryChanged;
	}

	private void OnBlueprintsChanged()
	{
		_hud.InvalidateBoxBlueprintOptions();
		if (_board?.PlacementBlueprintId == null) return;
		if (_board.PlacementBlueprint is not { IsFavorite: true, CanInstall: true } blueprint ||
			blueprint.BoxKind != _selected || ResearchManager.Instance.IsBlueprintLocked(blueprint)) ClearBuildSelection();
		else RefreshPlacement();
		_board.Refresh();
	}

	private void RefreshPrototypeUi() => _prototypeUiDirty = true;

	private void AttachEscapeMenuHandlers()
	{
		_escapeMenu.ResumeRequested += CloseEscapeMenu;
	}

	private void DetachEscapeMenuHandlers()
	{
		_escapeMenu.ResumeRequested -= CloseEscapeMenu;
	}


	private void OnGamePauseChanged(bool paused)
	{
		if (_escapeMenu == null || _escapeMenu.Visible) return;
		_timePaused = paused;
		ActiveHud.SetTimePaused(_timePaused);
	}

	public bool IsTimePaused => _timePaused;

	public void SetTimePaused(bool paused)
	{
		if (GameManager.Instance.IsEmergencyLoanPending) return;
		_timePaused = paused;
		ActiveHud.SetTimePaused(_timePaused);
		GameManager.Instance.IsPaused = _timePaused || _escapeMenu.Visible;
	}

	public void ToggleTimePause() => SetTimePaused(!_timePaused);

	private void OpenResearchTree()
	{
		if (_escapeMenu.Visible || _hud.IsPickerOpen) return;
		Callable.From(EnterResearchScene).CallDeferred();
	}

	private void EnterResearchScene()
	{
		if (!IsInsideTree() || !SceneManager.Instance.IsCurrentScene(this) || GameManager.Instance.IsEmergencyLoanPending) return;
		var tree = (_researchScene ??= GD.Load<PackedScene>("res://scene/research_tree.tscn")).Instantiate<ResearchTree>();
		tree.OpenFromWorkshop();
		SceneManager.Instance.PushScene(this, tree);
	}

	internal void ResumeFromResearch()
	{
		_camera.ForceUpdateScroll();
		OnGamePauseChanged(GameManager.Instance.IsPaused);
		_hud.RebuildCategoryCards();
		_hud.InvalidateBoxBlueprintOptions();
		RefreshWorld();
	}

	public void OpenEscapeMenu()
	{
		if (_escapeMenu.Visible || GameManager.Instance.IsEmergencyLoanPending) return;
		_backpack.Hide();
		_editor.Clear();
		_focusBeforeMenu = GetViewport().GuiGetFocusOwner();
		if (_editingBlueprint) _blueprints.SetInteractive(false);
		ActiveHud.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
		_escapeMenu.OpenMenu();
		ActiveHud.HidePlacementCursor();
		GameManager.Instance.IsPaused = true;
	}

	public void CloseEscapeMenu()
	{
		if (!_escapeMenu.Visible) return;
		_escapeMenu.CloseMenu();
		_backpack.Show();
		ActiveHud.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Inherited;
		if (_editingBlueprint) _blueprints.SetInteractive(true);
		GameManager.Instance.IsPaused = _timePaused;
		ActiveHud.SetTimePaused(_timePaused);
		if (!_editingBlueprint) RefreshWorld();
		if (_focusBeforeMenu is { } previous && GodotObject.IsInstanceValid(previous) && previous.IsVisibleInTree() &&
			previous.GetFocusModeWithOverride() != Control.FocusModeEnum.None)
			previous.GrabFocus();
		_focusBeforeMenu = null;
	}

	public bool IsEscapeMenuOpen() => _escapeMenu.Visible;
}
