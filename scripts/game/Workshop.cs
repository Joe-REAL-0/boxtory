#nullable enable
using System.Linq;
using Godot;

public partial class Workshop : Node2D
{
	private enum Mode { Inspect, Build, Demolish, Power }
	private readonly WorkspaceCamera _view = new();
	private static readonly Vector2I Outside = new(-1, -1);
	private static PackedScene? _researchScene;
	private FactoryWorld _world = null!;
	private Node2D _factoryRoot = null!;
	private FactoryBoard _board = null!;
	private TileMapLayer _floor = null!;
	private ResearchTree? _research;
	private Camera2D _camera = null!;
	private WorkshopHud _hud = null!;
	private CanvasLayer _factoryUi = null!;
	private BackpackView _backpack = null!;
	private BlueprintWorkbench _blueprints = null!;
	private GlobalSessionUI _sessionUi = null!;
	private WorkspaceKind _workspace = WorkspaceKind.Factory;
	private WorkspaceKind _beforeResearch;
	private WorkshopHud ActiveHud => _workspace == WorkspaceKind.Blueprints ? _blueprints.Hud : _hud;
	private EscapeMenu _escapeMenu = null!;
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
				GD.PushWarning(L10n.Format("game.could_not_open_slot_pick_a_save_from_the_main_menu", slot));
				Callable.From(() => manager.OpenMainMenu()).CallDeferred();
				return;
			}
		}
		_world = manager.ActiveWorld!;
		AttachWorldHandlers();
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
		_hud.WorkbenchRequested += () => ShowWorkspace(WorkspaceKind.Blueprints);
		_hud.BoxBlueprintSelected += OnBoxBlueprintSelected;
		_hud.MenuRequested += OpenEscapeMenu;
		_hud.PauseToggleRequested += ToggleTimePause;
		_blueprints.MenuRequested += OpenEscapeMenu;
		_blueprints.Hud.MenuRequested += OpenEscapeMenu;
		_blueprints.Hud.PauseToggleRequested += ToggleTimePause;

		_sessionUi = SceneManager.Instance.GetSessionUI(this);
		TutorialManager.Instance.Trigger(TutorialManager.FirstProductionLine);
		_escapeMenu = _sessionUi.Menu;
		_sessionUi.WorkspaceRequested += ShowWorkspace;
		_hud.SessionUI = _blueprints.Hud.SessionUI = _sessionUi;
		_hud.HudModeChanged += RefreshModeStatus;
		_blueprints.Hud.HudModeChanged += RefreshModeStatus;
		_sessionUi.SetActiveWorkspace(_workspace, ActiveHud.Mode);
		_escapeMenu.ResumeRequested += CloseEscapeMenu;
		_view.Reset(_board.Position + _board.Size * 0.5f, 1f);
		_camera.MakeCurrent();
		_view.ApplyTo(_camera);
		SetMode(Mode.Inspect);
		RefreshWorld();
		_timePaused = GameManager.Instance.IsPaused;
		UpdateSoundMonitoring();
		_hud.SetPlayTime(GameManager.Instance.PlayTimeTicks);
		_hud.SetTimePaused(_timePaused);
		_hud.ShowLoadWarnings(_world.LoadWarnings);
	}

	internal void ShowWorkspace(WorkspaceKind kind)
	{
		if (_workspace == kind || _escapeMenu.Visible || GameManager.Instance.IsEmergencyLoanPending) return;
		if (_workspace == WorkspaceKind.Research) _research!.TryCloseDetail();
		if (kind == WorkspaceKind.Research) _beforeResearch = _workspace;
		_editor.Clear();
		_workspace = kind;
		UpdateSoundMonitoring();
		bool factory = kind == WorkspaceKind.Factory;
		_factoryRoot.Visible = _factoryUi.Visible = _camera.Enabled = factory;
		_factoryRoot.ProcessMode = _factoryUi.ProcessMode = factory ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
		_blueprints.SetActive(kind == WorkspaceKind.Blueprints);
		if (kind == WorkspaceKind.Research && _research == null)
		{
			_research = (_researchScene ??= GD.Load<PackedScene>("res://scene/research_tree.tscn")).Instantiate<ResearchTree>();
			_research.SessionUI = _sessionUi;
			GetNode<CanvasLayer>("ResearchLayer").AddChild(_research);
		}
		if (_research != null)
		{
			_research.Visible = kind == WorkspaceKind.Research;
			_research.ProcessMode = _research.Visible ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
		}
		_sessionUi.SetActiveWorkspace(kind, kind == WorkspaceKind.Research ? HudMode.Inspect : ActiveHud.Mode);
		if (kind == WorkspaceKind.Research) return;
		ActiveHud.SetPlayTime(GameManager.Instance.PlayTimeTicks);
		ActiveHud.SetTimePaused(_timePaused);
		if (factory)
		{
			_camera.MakeCurrent();
			_view.ApplyTo(_camera);
			RefreshWorld();
		}
	}

	private void OnBoxBlueprintSelected(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		if (!_world.InstallBoxBlueprint(box, blueprint))
		{
			// Choosing in the blueprint library stays silent unless installation commits.
			if (blueprint == null) SoundTriggers.Pulse(SoundCue.Rejected, box.Cell);
			var parts = FactoryWorld.BlueprintRebindParts(box.Box?.Definition, blueprint?.Compiled);
			if (_world.HasPackedCargo(box)) _hud.ShowNotice("game.move_or_unpack_the_cargo_inside_the_box_first");
			else if (!_world.HasParts(parts))
				_hud.ShowNotice(L10n.Format("game.installation_requires", WorkshopHud.PartsCostText(parts)));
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
		if (_workspace == WorkspaceKind.Factory)
			_board.UpdateItemAnimation(_escapeMenu.Visible || _timePaused || GameManager.Instance.IsPaused || GameManager.Instance.IsEmergencyLoanPending
				? null : Engine.GetPhysicsInterpolationFraction());
		if (_prototypeUiDirty)
		{
			_prototypeUiDirty = false;
			_hud.RebuildCategoryCards();
			_blueprints.Hud.RebuildCategoryCards();
			_hud.InvalidateBoxBlueprintOptions();
			if (_workspace == WorkspaceKind.Factory) RefreshWorld();
		}
		if (_escapeMenu.Visible || _workspace == WorkspaceKind.Research) return;
		if (_workspace == WorkspaceKind.Factory && !GameManager.Instance.IsEmergencyLoanPending) UpdateFactoryView(delta);
		if (_lastRenderedTick == _world.CurrentTick && !_worldChanged) return;
		_lastRenderedTick = _world.CurrentTick;
		ActiveHud.SetPlayTime(GameManager.Instance.PlayTimeTicks);
		bool changed = _worldChanged;
		_worldChanged = false;
		if (_workspace == WorkspaceKind.Blueprints)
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
				if (_inspected is { PendingPurchase: true } site) _hud.SetInspection(site, _world.WarehouseInputMask(site));
				RefreshPlacementCost();
			}
			_hud.RefreshProcessingProgress();
		}
	}

	private void UpdateFactoryView(double delta)
	{
		if (_view.Pan(delta, !_hud.IsPickerOpen, ViewBounds)) _view.ApplyTo(_camera);
		var pointer = GetViewport().GetMousePosition();
		bool overWorld = IsWorldPointer(pointer);
		UpdateHover(overWorld ? CellAt(pointer) : Outside);
		if ((_selected.HasValue || _board.PlacementGroup != null) && _hover != Outside && _world.Inventory.Hand.Item == null)
			_hud.ShowPlacementCursorAt(pointer);
		else _hud.HidePlacementCursor();
	}

	private Rect2 ViewBounds => new(_board.Position, _board.Size - Vector2.One);

	private bool IsWorldPointer(Vector2 pointer) => GetViewportRect().HasPoint(pointer) && !_hud.BlocksWorld(pointer) && !_backpack.BlocksWorld(pointer);

	private Vector2I CellAt(Vector2 pointer)
	{
		var cell = _floor.LocalToMap(_floor.GetGlobalTransformWithCanvas().AffineInverse() * pointer);
		if ((uint)cell.X >= _world.Width || (uint)cell.Y >= _world.Height) return Outside;
		int plot = _world.OuterPlotAt(cell);
		return _world.OwnsCell(cell) || _world.CanPurchasePlot(plot) ? cell : Outside;
	}

	private void HandleCancelAction()
	{
		if (_mode == Mode.Build && _selected.HasValue)
			ClearBuildSelection(userInitiated: true);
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
		if (_workspace != WorkspaceKind.Factory) return;
		if (e is InputEventKey { Pressed: true, Echo: false } bagKey &&
			(bagKey.Keycode == Key.E || bagKey.Keycode == Key.Escape && _backpack.IsOpen) &&
			GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
		{
			if (_world.Inventory.SlotCount == 0) _hud.ShowNotice("game.backpack_locked_complete_logistics_tech_l02_first");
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
				SoundTriggers.Pulse(SoundCue.Variant, _hover != Outside ? _hover : null);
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
		if (e is InputEventKey { Pressed: true, Echo: false } shortcut && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
		{
			WorkspaceKind? next = shortcut.Keycode switch
			{
				Key.G => WorkspaceKind.Blueprints,
				Key.H => WorkspaceKind.Factory,
				Key.Y => _workspace == WorkspaceKind.Research ? _beforeResearch : WorkspaceKind.Research,
				Key.Escape when _workspace == WorkspaceKind.Research => _research!.TryCloseDetail() ? _workspace : _beforeResearch,
				_ => null
			};
			if (next.HasValue)
			{
				ShowWorkspace(next.Value);
				GetViewport().SetInputAsHandled();
				return;
			}
		}
		if (_workspace == WorkspaceKind.Blueprints && _blueprints.IsLocked && e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
		{
			OpenEscapeMenu();
			GetViewport().SetInputAsHandled();
			return;
		}
		if (_workspace != WorkspaceKind.Factory) return;
		if (WorkspaceCamera.TryGetZoomPointer(e, out var zoomPointer) && IsWorldPointer(zoomPointer))
		{
			if (_view.ZoomAt(e, zoomPointer - GetViewportRect().GetCenter(), ViewBounds)) _view.ApplyTo(_camera);
			UpdateHover(CellAt(zoomPointer));
			GetViewport().SetInputAsHandled();
			return;
		}
		if (e is InputEventMouseButton { Pressed: true } button)
		{
			if (!IsWorldPointer(button.Position)) return;
			var cell = CellAt(button.Position);
			UpdateHover(cell);
			if (_world.Inventory.Hand.Item != null && button.ButtonIndex is MouseButton.Left or MouseButton.Right)
			{
				if (button.ButtonIndex == MouseButton.Right)
					_world.Inventory.Sell(_world, cell != Outside ? cell : null);
				else if (_world.At(cell) is { } target)
				{
					if (target.PendingPurchase && (_mode == Mode.Inspect || _mode == Mode.Build && !_selected.HasValue && _board.PlacementGroup == null))
					{
						if (_mode == Mode.Build) SetMode(Mode.Inspect);
						Inspect(target, userInitiated: true);
					}
					if (_world.Inventory.Feed(_world, target)) RefreshWorld();
					else _hud.ShowNotice(target.PendingPurchase ? "game.this_ghost_does_not_need_the_held_item" : "game.this_machine_cannot_accept_the_held_item");
				}
				else SoundTriggers.Pulse(SoundCue.Rejected, cell != Outside ? cell : null);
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
				if (plot >= 0 && !_world.OwnsPlot(plot)) PurchaseLand(plot);
				else Inspect(_world.At(cell), userInitiated: true);
			}
			else if (_mode == Mode.Power)
				_editor.TogglePowerAt(cell);
			else if (cell != Outside && _mode == Mode.Demolish)
			{
				if (_world.At(cell) is { } target)
				{
					if (_world.EditRemove([target])) RefreshWorld();
					else
					{
						SoundTriggers.Pulse(SoundCue.Rejected, target.Cell);
						if (_world.HasPackedCargo(target)) _hud.ShowNotice("game.move_or_unpack_the_cargo_first");
						else if (target.PendingPurchase && !target.DeliveredParts.IsEmpty) _hud.ShowNotice("game.not_enough_backpack_space_to_return_the_delivered_materials");
					}
				}
				else SoundTriggers.Pulse(SoundCue.Rejected, cell);
			}
			else if (_selected is BuildingKind kind)
			{
				if (cell == Outside) SoundTriggers.Pulse(SoundCue.Rejected);
				else if (Place(kind, cell) && !button.ShiftPressed) ClearBuildSelection();
			}
			else if (_mode == Mode.Build && _board.PlacementGroup == null && _world.At(cell) is { } existing)
			{
				SetMode(Mode.Inspect);
				Inspect(existing, userInitiated: true);
			}
			GetViewport().SetInputAsHandled();
			return;
		}

		if (e is not InputEventKey { Pressed: true, Echo: false } key) return;
		switch (key.Keycode)
		{
			case Key.R when _selected.HasValue:
				_board.RotationSteps = _rotation = (_rotation + 1) % 4;
				SoundTriggers.Pulse(SoundCue.Rotate, _hover != Outside ? _hover : null);
				RefreshPlacement();
				break;
			case Key.F when _selected.HasValue:
				// A board-horizontal flip reverses the rotation of the local reflected sprite.
				_board.RotationSteps = _rotation = (-_rotation) & 3;
				_board.PlacementMirrored = !_board.PlacementMirrored;
				SoundTriggers.Pulse(SoundCue.Mirror, _hover != Outside ? _hover : null);
				RefreshPlacement();
				break;
			case Key.B:
				SetMode(_mode == Mode.Build ? Mode.Inspect : Mode.Build);
				break;
			case Key.X:
				SetMode(_mode == Mode.Demolish ? Mode.Inspect : Mode.Demolish);
				break;
			case Key.P:
				SetMode(_mode == Mode.Power ? Mode.Inspect : Mode.Power);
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

	private void ClearBuildSelection(bool userInitiated = false)
	{
		_board.PlacementBlueprintId = null;
		_selected = _board.Selected = null;
		_hud.SetSelection(null, userInitiated: userInitiated);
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

	private void PurchaseLand(int plot)
	{
		Inspect(null);
		if (!_world.CanPurchasePlot(plot))
		{
			SoundTriggers.Pulse(SoundCue.Rejected, FactoryWorld.PlotOrigin(plot));
			_hud.ShowNotice("game.no_purchases_left_research_the_next_factory_expansion");
			return;
		}
		var price = _world.NextPlotPrice;
		if (!_world.TryPurchasePlot(plot))
		{
			_board.FlashPlot(plot);
			SoundTriggers.Pulse(SoundCue.Rejected, FactoryWorld.PlotOrigin(plot));
			_sessionUi.PulseInsufficientFunds();
			_hud.ShowNotice(L10n.Format("game.plot_price_short_by", price, price - _world.Money));
			return;
		}
		SoundTriggers.Pulse(SoundCue.LandPurchase, FactoryWorld.PlotOrigin(plot));
		_board.RevealPlot(plot, price);
		_hud.ShowNotice(L10n.Format("game.bought_the_plot_plots_owned_9", L10n.Text(FactoryWorld.PlotNames[plot]), _world.PurchasedPlotCount + 1));
		RefreshWorld();
	}

	private void Inspect(PlacedBuilding? building, bool userInitiated = false)
	{
		_inspected = _board.Inspected = building;
		_hud.SetInspection(building, _world.WarehouseInputMask(building), userInitiated);
	}

	private bool Place(BuildingKind kind, Vector2I cell)
	{
		if (GameManager.Instance.IsEmergencyLoanPending) return false;
		var layout = new BlueprintBuildingData { Kind = kind, Rotation = _rotation,
			Variant = _board.PlacementVariant, Mirrored = _board.PlacementMirrored, BlueprintId = _board.PlacementBlueprintId };
		if (!_world.EditPlace(layout, cell))
		{
			if (kind is BuildingKind.Crossing or BuildingKind.Splitter && _world.At(cell) is { Kind: BuildingKind.Belt } belt && _world.HasPackedCargo(belt))
				_hud.ShowNotice("game.move_or_unpack_the_cargo_on_the_belt_first");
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
			_hud.ShowNotice("game.phase_one_complete_you_can_keep_playing");
		}
		RefreshReadout();
		if (_inspected != null)
		{
			if (_world.At(_inspected.Cell) != _inspected) Inspect(null);
			else _hud.SetInspection(_inspected, _world.WarehouseInputMask(_inspected));
		}
		_board.Refresh();
	}

	private void RefreshModeStatus() => _sessionUi.SetMode(_workspace == WorkspaceKind.Research ? HudMode.Inspect : ActiveHud.Mode);

	private void OnInventoryChanged() => _worldChanged = true;
	private void OnPurchaseCompleted(PlacedBuilding building)
	{
		_worldChanged = true;
		if (_workspace == WorkspaceKind.Factory && IsInsideTree() && !_world.ConstructionSoundsSuppressed)
			SoundTriggers.Pulse(_world.PlacementCue(building), building.Cell);
	}

	private void OnBoxInstalled(PlacedBuilding box)
	{
		if (_workspace == WorkspaceKind.Factory && IsInsideTree()) SoundTriggers.Pulse(SoundCue.BoxDeploy, box.Cell);
	}

	private void AttachWorldHandlers()
	{
		_world.Inventory.Changed += OnInventoryChanged;
		_world.PurchaseCompleted += OnPurchaseCompleted;
		_world.BoxInstalled += OnBoxInstalled;
	}

	private void UpdateSoundMonitoring() => _world?.SetSoundMonitoring(
		_workspace == WorkspaceKind.Factory && !GameManager.Instance.IsPaused && IsInsideTree());

	public override void _EnterTree()
	{
		_hud = GetNode<WorkshopHud>("UI/WorkshopHud");
		GameManager.Instance.PauseChanged += OnGamePauseChanged;
		BlueprintManager.Instance.BlueprintsChanged += OnBlueprintsChanged;
		PrototypeCatalog.Changed += RefreshPrototypeUi;
	}

	public override void _ExitTree()
	{
		_world?.SetSoundMonitoring(false);
		if (_sessionUi != null) _sessionUi.WorkspaceRequested -= ShowWorkspace;
		if (_escapeMenu != null) _escapeMenu.ResumeRequested -= CloseEscapeMenu;
		GameManager.Instance.PauseChanged -= OnGamePauseChanged;
		BlueprintManager.Instance.BlueprintsChanged -= OnBlueprintsChanged;
		PrototypeCatalog.Changed -= RefreshPrototypeUi;
		if (_world != null)
		{
			_world.Inventory.Changed -= OnInventoryChanged;
			_world.PurchaseCompleted -= OnPurchaseCompleted;
			_world.BoxInstalled -= OnBoxInstalled;
		}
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

	private void OnGamePauseChanged(bool paused)
	{
		UpdateSoundMonitoring();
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

	public void OpenEscapeMenu()
	{
		if (_escapeMenu.Visible || GameManager.Instance.IsEmergencyLoanPending) return;
		_backpack.Hide();
		_editor.Clear();
		_focusBeforeMenu = GetViewport().GuiGetFocusOwner();
		if (_workspace == WorkspaceKind.Blueprints) _blueprints.SetInteractive(false);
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
		if (_workspace == WorkspaceKind.Blueprints) _blueprints.SetInteractive(true);
		GameManager.Instance.IsPaused = _timePaused;
		ActiveHud.SetTimePaused(_timePaused);
		if (_workspace == WorkspaceKind.Factory) RefreshWorld();
		if (_focusBeforeMenu is { } previous && GodotObject.IsInstanceValid(previous) && previous.IsVisibleInTree() &&
			previous.GetFocusModeWithOverride() != Control.FocusModeEnum.None)
			previous.GrabFocus();
		_focusBeforeMenu = null;
	}

	public bool IsEscapeMenuOpen() => _escapeMenu.Visible;
}
