#nullable enable
using System.Collections.Generic;
using System.Threading.Tasks;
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
	private (TutorialGoal Goal, PlacedBuilding Building)? _tutorialSite;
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
		MusicManager.Instance.SetMenu(false);
		_world = manager.ActiveWorld!;
		AttachWorldHandlers();
		_board.World = _world;
		_floor = _board.GetNode<TileMapLayer>("Floor");
		_editor = new MapEditor(_board, p => IsWorldPointer(p) ? CellAt(p) : Outside,
			() => SetMode(Mode.Inspect), RefreshWorld);
		_editor.GroupRotationChanged += steps => { _hud.SetGroupRotation(steps); RefreshPlacementCost(); };
		_editor.SelectionChanged += OnEditorSelectionChanged;
		_editor.ClipboardCaptured += OnEditorClipboardCaptured;
		_editor.LayoutPasted += OnEditorLayoutPasted;
		_hud.RebuildCategoryCards();
		_hud.StockWorld = _world;
		_hud.StockChanged += RefreshWorld;
		_backpack = _factoryUi.GetNode<BackpackView>("Backpack");
		_backpack.Bind(_world);
		_hud.ConfigurationChanged += RefreshWorld;
		_hud.RecipeChosen += OnRecipeChosen;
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
		_blueprints.BindBoxLibrary(_hud);
		_hud.BoxBlueprintSelected += OnBoxBlueprintSelected;
		_hud.MenuRequested += OpenEscapeMenu;
		_hud.PauseToggleRequested += ToggleTimePause;
		_blueprints.MenuRequested += OpenEscapeMenu;
		_blueprints.Hud.MenuRequested += OpenEscapeMenu;
		_blueprints.Hud.PauseToggleRequested += ToggleTimePause;

		_sessionUi = SceneManager.Instance.GetSessionUI(this);
		_sessionUi.TutorialWorkshop = this;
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
		PlaySessionIntro(GameManager.Instance.ConsumeSessionIntro());
	}

	internal void ShowWorkspace(WorkspaceKind kind)
	{
		if (_escapeMenu.Visible) return;
		if (_workspace == kind)
		{
			ReportWorkspace(kind);
			return;
		}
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
		ReportWorkspace(kind);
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

	private void ReportWorkspace(WorkspaceKind kind)
	{
		if (!GameManager.Instance.IsInSession || GameManager.Instance.ActiveWorld != _world) return;
		if (kind == WorkspaceKind.Research) TutorialManager.Instance.Report(TutorialGoal.OpenResearch);
		else if (kind == WorkspaceKind.Blueprints) TutorialManager.Instance.Report(TutorialGoal.OpenBlueprints);
	}

	private void OnBoxBlueprintSelected(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		var previous = box.Box;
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
		else if (InTutorialFactory && box.Box != null && box.Box != previous && blueprint != null &&
			MatchesTutorialBox(box) && (TutorialBlueprint is not { } saved || saved.Id == blueprint.Id))
			TutorialManager.Instance.Report(TutorialGoal.InstallBlueprint, box.Cell);
		RefreshWorld();
	}

	public override void _PhysicsProcess(double delta)
	{
		if (_introPlaying) return;
		var game = GameManager.Instance;
		if (_escapeMenu.Visible || _timePaused || game.IsPaused) return;
		_worldChanged |= _world.AdvanceTicks(1);
		if (game.IsInSession) game.AdvancePlayTime(1);
	}

	public override void _Process(double delta)
	{
		if (_introPlaying) return;
		if (_workspace == WorkspaceKind.Factory)
			_board.UpdateItemAnimation(_escapeMenu.Visible || _timePaused || GameManager.Instance.IsPaused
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
		if (_workspace == WorkspaceKind.Factory) UpdateFactoryView(delta);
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
		if (_world.OwnsCell(cell) || _world.At(cell)?.Kind == BuildingKind.CorridorPort) return cell;
		int plot = _world.OuterPlotAt(cell);
		return plot >= 0 && _world.CanPurchasePlot(plot) ? cell : Outside;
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
		if (_introPlaying || _escapeMenu.Visible || _blueprints.IsLibraryOpen || ActiveHud.IsPickerOpen) return;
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
		if (_introPlaying) return;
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
		bool enteringBuild = mode == Mode.Build && _mode != mode;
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
		if (enteringBuild && InTutorialFactory)
		{
			BuildingKind? requested = TutorialManager.Instance.CurrentGoal switch
			{
				TutorialGoal.PlaceFurnace => BuildingKind.Furnace,
				TutorialGoal.PlaceMarket => BuildingKind.Market,
				TutorialGoal.PlaceIronSource => BuildingKind.IronSource,
				TutorialGoal.PlaceResearchStation => BuildingKind.ResearchLab,
				TutorialGoal.PlaceBeltOnExpansion => BuildingKind.Belt,
				_ => null
			};
			if (requested is { } kind) _hud.ShowTutorialBuildCategory(kind);
		}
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
		_hud.ShowNotice(L10n.Format("game.plot_purchased", L10n.Text(FactoryWorld.PlotName(plot)), _world.PurchasedPlotCount, FactoryWorld.PlotCount - 1));
		RefreshWorld();
	}

	private void Inspect(PlacedBuilding? building, bool userInitiated = false)
	{
		_inspected = _board.Inspected = building;
		_hud.SetInspection(building, _world.WarehouseInputMask(building));
		if (!userInitiated || !InTutorialFactory || building is not { PendingPurchase: false }) return;
		var tutorial = TutorialManager.Instance;
		switch (building.Kind)
		{
			case BuildingKind.Furnace when LineBuilding(BuildingKind.Furnace) == building:
				tutorial.Report(TutorialGoal.InspectFurnace, building.Cell);
				break;
			case BuildingKind.Market when MatchesFocus(building, BuildingKind.Market):
				tutorial.Report(TutorialGoal.InspectMarket);
				break;
			case BuildingKind.ResearchLab when MatchesFocus(building, BuildingKind.ResearchLab):
				tutorial.Report(TutorialGoal.InspectResearchStation, building.Cell);
				break;
			case BuildingKind.BoxLv1 or BuildingKind.BoxLv2 when building.Box != null && MatchesInstalledBox(building):
				tutorial.Report(TutorialGoal.InspectInstalledBox, building.Cell);
				break;
		}
	}

	private bool Place(BuildingKind kind, Vector2I cell)
	{
		var previous = _world.At(cell);
		var layout = new BlueprintBuildingData { Kind = kind, Rotation = _rotation,
			Variant = _board.PlacementVariant, Mirrored = _board.PlacementMirrored, BlueprintId = _board.PlacementBlueprintId };
		if (!_world.EditPlace(layout, cell))
		{
			if (kind is BuildingKind.Crossing or BuildingKind.Splitter && _world.At(cell) is { Kind: BuildingKind.Belt } belt && _world.HasPackedCargo(belt))
				_hud.ShowNotice("game.move_or_unpack_the_cargo_on_the_belt_first");
			return false;
		}
		if (InTutorialFactory && _world.At(cell) is { } building &&
			(previous != building || kind is BuildingKind.Furnace or BuildingKind.Market or BuildingKind.IronSource))
		{
			if (!building.PendingPurchase) ReportTutorialPlacement(building);
			else if (IsTutorialPlacement(building) && PlacementMatchesGoal(building))
				_tutorialSite = (TutorialManager.Instance.CurrentGoal, building);
		}
		RefreshWorld();
		return true;
	}

	private void OnEditorSelectionChanged(int count)
	{
		if (InTutorialFactory && count >= 3 && TutorialManager.Instance.CurrentGoal == TutorialGoal.SelectProductionLine)
			TutorialManager.Instance.Report(TutorialGoal.SelectProductionLine);
	}

	private void OnEditorClipboardCaptured(int count)
	{
		if (InTutorialFactory && count >= 3 && TutorialManager.Instance.CurrentGoal == TutorialGoal.CopyProductionLine)
			TutorialManager.Instance.Report(TutorialGoal.CopyProductionLine);
	}

	private void OnEditorLayoutPasted()
	{
		if (!InTutorialFactory) return;
		TutorialManager.Instance.Report(TutorialGoal.PasteProductionLine);
	}

	private bool InTutorialFactory => _workspace == WorkspaceKind.Factory && _world is { FreeBuild: false } &&
		GameManager.Instance.ActiveWorld == _world && GameManager.Instance.IsInSession && IsInsideTree();
	private static BoxBlueprint? TutorialBlueprint => BlueprintManager.Instance.Get(TutorialManager.Instance.BlueprintId);
	private PlacedBuilding? FocusBuilding => TutorialManager.Instance.FocusCell is { } cell ? _world.At(cell) : null;

	private static Vector2I? LineCell(BuildingKind kind) => kind switch
	{
		BuildingKind.IronSource => TutorialManager.Instance.SourceCell,
		BuildingKind.Furnace => TutorialManager.Instance.FocusCell,
		BuildingKind.Market => TutorialManager.Instance.MarketCell,
		_ => null
	};

	private PlacedBuilding? LineBuilding(BuildingKind kind) => LineCell(kind) is { } cell &&
		_world.At(cell) is { PendingPurchase: false } building && building.Kind == kind ? building : null;

	private bool MatchesFocus(PlacedBuilding building, BuildingKind kind) => building.Kind == kind &&
		(FocusBuilding is not { PendingPurchase: false } focus || focus.Kind != kind || focus == building);

	private bool MatchesTutorialBox(PlacedBuilding box) => box.Definition.IsBox &&
		(TutorialBlueprint is not { } saved || box.Kind == saved.BoxKind) &&
		(FocusBuilding is not { Definition.IsBox: true, PendingPurchase: false } focus || focus == box);

	private bool MatchesInstalledBox(PlacedBuilding box) => FocusBuilding is not { Box: not null, PendingPurchase: false } focus || focus == box;

	private void OnRecipeChosen(PlacedBuilding building, string id)
	{
		if (InTutorialFactory && _inspected == building && _world.At(building.Cell) == building && !building.PendingPurchase &&
			id == RecipeManager.IronSmeltingId && building.SelectedRecipeId == id && LineBuilding(BuildingKind.Furnace) == building)
			TutorialManager.Instance.Report(TutorialGoal.ChooseIronRecipe, building.Cell);
	}

	private static TutorialGoal? PlacementGoal(BuildingKind kind) => kind switch
	{
		BuildingKind.Furnace => TutorialGoal.PlaceFurnace,
		BuildingKind.Market => TutorialGoal.PlaceMarket,
		BuildingKind.IronSource => TutorialGoal.PlaceIronSource,
		BuildingKind.Belt => TutorialGoal.PlaceBeltOnExpansion,
		BuildingKind.ResearchLab => TutorialGoal.PlaceResearchStation,
		_ => null
	};

	private bool IsTutorialPlacement(PlacedBuilding building) => PlacementGoal(building.Kind) is { } goal &&
		(goal == TutorialManager.Instance.CurrentGoal || TutorialManager.Instance.ActiveId == TutorialManager.FirstProductionLine &&
		LineCell(building.Kind).HasValue && LineBuilding(building.Kind) == null);

	private void ReportTutorialPlacement(PlacedBuilding building)
	{
		var tutorial = TutorialManager.Instance;
		if (!IsTutorialPlacement(building) || !PlacementMatchesGoal(building)) return;
		var goal = PlacementGoal(building.Kind)!.Value;
		if (goal == tutorial.CurrentGoal) tutorial.Report(goal, building.Cell);
		else tutorial.RebindPlacement(goal, building.Cell);
	}

	private bool PlacementMatchesGoal(PlacedBuilding building)
	{
		switch (building.Kind)
		{
			case BuildingKind.Furnace:
				if (LineCell(BuildingKind.IronSource) == null)
					return LineBuilding(BuildingKind.Market) is not { } market || Connected(building, market);
				return LineBuilding(BuildingKind.IronSource) is { } source && Connected(source, building) &&
					building.OutputPorts.Count > 0 && CanEndLine(building.OutputPorts[0].Opposite);
			case BuildingKind.IronSource when LineBuilding(BuildingKind.Furnace) == null:
				return (TutorialManager.Instance.SourceFirst || TutorialManager.Instance.SourceCell.HasValue) && building.Definition.Variant == 0 &&
					building.OutputPorts.Count > 0 && CanStartLine(building.OutputPorts[0]);
			case BuildingKind.Market:
			case BuildingKind.IronSource:
				return LineBuilding(BuildingKind.Furnace) is { } furnace && (!NeedsLineRecipe || furnace.SelectedRecipeId == RecipeManager.IronSmeltingId) &&
					(building.Kind == BuildingKind.Market ? Connected(furnace, building) : Connected(building, furnace));
			case BuildingKind.Belt: return TutorialExpansion(building.Cell);
			default: return true;
		}
	}

	private static bool NeedsLineRecipe => !TutorialManager.Instance.SourceFirst || TutorialManager.Instance.CurrentGoal == TutorialGoal.EarnIncome;

	private bool EmptyOwnedCell(Vector2I cell)
	{
		return _world.OwnsCell(cell) && _world.At(cell) == null;
	}

	private bool CanStartLine(BuildingPort output)
	{
		var inlet = output.Opposite;
		if (_world.At(inlet.Cell) is { Kind: BuildingKind.Furnace, PendingPurchase: false } furnace)
			return furnace.InputPorts.Count > 0 && furnace.InputPorts[0] == inlet && furnace.OutputPorts.Count > 0 &&
				CanEndLine(furnace.OutputPorts[0].Opposite);
		return EmptyOwnedCell(inlet.Cell) && CanEndLine(new(inlet.Cell + output.Facing, inlet.Facing));
	}

	private bool CanEndLine(BuildingPort inlet) => LineBuilding(BuildingKind.Market) is { } market
		? market.InputPorts.Count > 0 && market.InputPorts[0] == inlet
		: EmptyOwnedCell(inlet.Cell) || _world.At(inlet.Cell) is { Kind: BuildingKind.Market } existing &&
			existing.InputPorts.Count > 0 && existing.InputPorts[0] == inlet;

	private static bool Connected(PlacedBuilding sender, PlacedBuilding receiver)
	{
		for (int i = 0; i < sender.OutputPorts.Count; i++)
			for (int j = 0; j < receiver.InputPorts.Count; j++)
				if (sender.OutputPorts[i].Opposite == receiver.InputPorts[j]) return true;
		return false;
	}

	private bool TutorialExpansion(Vector2I cell)
	{
		int plot = _world.OuterPlotAt(cell);
		int requested = TutorialManager.Instance.FocusCell is { } focus ? _world.OuterPlotAt(focus) : -1;
		return plot > 0 && _world.OwnsPlot(plot) && (!_world.OwnsPlot(requested) || requested == plot);
	}

	private PlacedBuilding? GuidedBuilding(BuildingKind kind, bool installed = false)
	{
		bool Matches(PlacedBuilding? b) => b is { PendingPurchase: false } && (installed ? b.Box != null : b.Kind == kind);
		if (FocusBuilding is { } focus && Matches(focus)) return focus;
		if (Matches(_inspected)) return _inspected;
		for (int i = 0; i < _world.Buildings.Count; i++)
			if (Matches(_world.Buildings[i])) return _world.Buildings[i];
		return null;
	}

	internal Rect2? TutorialObstruction => _workspace == WorkspaceKind.Research ? _research?.TutorialObstruction : ActiveHud.TutorialObstruction;

	internal Rect2? TutorialTarget(TutorialGoal goal)
	{
		if (_escapeMenu == null || _escapeMenu.Visible || goal == TutorialGoal.Read) return null;
		if (goal == TutorialGoal.PlaceBox)
		{
			if (_workspace != WorkspaceKind.Blueprints) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Blueprints));
			return _blueprints.TutorialPlaceBoxTarget();
		}
		if (goal is TutorialGoal.SelectProductionLine or TutorialGoal.CopyProductionLine or TutorialGoal.PasteProductionLine)
		{
			if (_workspace != WorkspaceKind.Factory) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Factory));
			if (_hud.IsPickerOpen) return null;
			return goal switch
			{
				TutorialGoal.SelectProductionLine => BuildingsTarget(StarterLineBuildings()),
				TutorialGoal.CopyProductionLine => BuildingsTarget(_board.GroupSelection.Count > 0 ? _board.GroupSelection : StarterLineBuildings()),
				TutorialGoal.PasteProductionLine => GroupPasteTarget(),
				_ => null
			};
		}
		if (_workspace == WorkspaceKind.Blueprints && goal == TutorialGoal.OpenBlueprintLibrary)
			return _blueprints.IsLibraryOpen ? null : _blueprints.TutorialOpenLibraryTarget();
		if (goal == TutorialGoal.FavoriteBlueprint)
		{
			if (_workspace != WorkspaceKind.Blueprints) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Blueprints));
			return _blueprints.IsLibraryOpen ? _blueprints.TutorialFavoriteTarget() : _blueprints.TutorialOpenLibraryTarget();
		}
		if (_workspace == WorkspaceKind.Blueprints && goal == TutorialGoal.SaveBlueprint) return _blueprints.TutorialSaveTarget();
		if (_blueprints.IsLibraryOpen || _workspace != WorkspaceKind.Research && ActiveHud.IsPickerOpen)
		{
			if (_workspace == WorkspaceKind.Factory && _inspected is { } inspected)
			{
				bool repairingRecipe = goal is (TutorialGoal.PlaceMarket or TutorialGoal.PlaceIronSource or TutorialGoal.EarnIncome) &&
					NeedsLineRecipe && inspected.SelectedRecipeId != RecipeManager.IronSmeltingId;
				if ((goal == TutorialGoal.ChooseIronRecipe || repairingRecipe) && LineBuilding(BuildingKind.Furnace) == inspected)
					return _hud.TutorialRecipeTarget;
				if (goal is (TutorialGoal.InstallBlueprint or TutorialGoal.InspectInstalledBox) && MatchesTutorialBox(inspected)) return _hud.TutorialInstallTarget(TutorialBlueprint?.Id);
			}
			return null;
		}
		if (goal == TutorialGoal.OpenResearch) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Research));
		if (goal == TutorialGoal.OpenBlueprints) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Blueprints));
		if (goal == TutorialGoal.SaveBlueprint) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Blueprints));
		if (_workspace != WorkspaceKind.Factory) return WorkshopHud.TutorialRect(_sessionUi.TutorialTab(WorkspaceKind.Factory));
		if (_world.Inventory.Hand.Item != null && goal is not (TutorialGoal.EarnIncome or TutorialGoal.PickUpStock or TutorialGoal.StoreInBag or TutorialGoal.SellHeld) &&
			!(_tutorialSite is { } pending && pending.Goal == goal && pending.Building.PendingPurchase && _world.At(pending.Building.Cell) == pending.Building))
			return _backpack.TutorialBagTarget(TutorialGoal.StoreInBag);
		if (_tutorialSite is { } site && site.Goal == goal && site.Building.PendingPurchase && _world.At(site.Building.Cell) == site.Building)
			return InspectTarget(site.Building);
		switch (goal)
		{
			case TutorialGoal.PlaceFurnace: return LinePlacementTarget(BuildingKind.Furnace);
			case TutorialGoal.InspectFurnace:
			case TutorialGoal.ChooseIronRecipe:
				if (LineBuilding(BuildingKind.Furnace) is not { } furnace) return LinePlacementTarget(BuildingKind.Furnace);
				return goal == TutorialGoal.ChooseIronRecipe && _inspected == furnace ? _hud.TutorialRecipeTarget : InspectTarget(furnace);
			case TutorialGoal.PlaceMarket: return LinePlacementTarget(BuildingKind.Market);
			case TutorialGoal.PlaceIronSource: return LinePlacementTarget(BuildingKind.IronSource);
			case TutorialGoal.EarnIncome:
				if (LineBuilding(BuildingKind.Furnace) is not { } producer) return LinePlacementTarget(BuildingKind.Furnace);
				if (producer.SelectedRecipeId != RecipeManager.IronSmeltingId) return _inspected == producer ? _hud.TutorialRecipeTarget : InspectTarget(producer);
				if (LineBuilding(BuildingKind.IronSource) is not { } feeder || !Connected(feeder, producer)) return LinePlacementTarget(BuildingKind.IronSource);
				if (LineBuilding(BuildingKind.Market) is not { } market || !Connected(producer, market)) return LinePlacementTarget(BuildingKind.Market);
				return _timePaused || GameManager.Instance.IsPaused ? _hud.TutorialPauseTarget : BoardTarget(market.Cell, market.Size);
			case TutorialGoal.InspectMarket: return InspectOrPlace(BuildingKind.Market);
			case TutorialGoal.PlaceBeltOnExpansion:
				if (_world.PurchasedPlotCount == 0)
				{
					for (int plot = 1; plot < FactoryWorld.PlotCount; plot++)
						if (_world.CanPurchasePlot(plot))
							return _hud.TutorialModeTarget(HudMode.Inspect) ?? BoardTarget(FactoryWorld.PlotOrigin(plot), Vector2I.One * FactoryWorld.PlotSize);
					return null;
				}
				return PlacementTarget(BuildingKind.Belt, expansion: true);
			case TutorialGoal.PlaceResearchStation: return PlacementTarget(BuildingKind.ResearchLab);
			case TutorialGoal.InspectResearchStation: return InspectOrPlace(BuildingKind.ResearchLab);
			case TutorialGoal.PickUpStock:
			case TutorialGoal.StoreInBag:
			case TutorialGoal.SellHeld: return TutorialInventoryTarget(goal);
			case TutorialGoal.InstallBlueprint:
			{
				var kind = TutorialBlueprint?.BoxKind ?? (FocusBuilding is { Definition.IsBox: true } focus ? focus.Kind : BuildingKind.BoxLv1);
				if (GuidedBuilding(kind) is not { } box) return PlacementTarget(kind);
				return _inspected == box ? _hud.TutorialInstallTarget(TutorialBlueprint?.Id) : InspectTarget(box);
			}
			case TutorialGoal.InspectInstalledBox:
				if (GuidedBuilding(BuildingKind.BoxLv1, installed: true) is { } deployed) return InspectTarget(deployed);
				return TutorialTarget(TutorialGoal.InstallBlueprint);
			default: return null;
		}
	}

	private Rect2? InspectOrPlace(BuildingKind kind) => GuidedBuilding(kind) is { } building ? InspectTarget(building) : PlacementTarget(kind);
	private Rect2? InspectTarget(PlacedBuilding building)
	{
		// An idle build cursor already opens the inspector when clicking an existing machine.
		if (_board.PlacementGroup == null && (_mode == Mode.Inspect || _mode == Mode.Build && !_selected.HasValue))
			return BoardTarget(building.Cell, building.Size);
		return _hud.TutorialModeTarget(_mode == Mode.Inspect ? HudMode.Build : HudMode.Inspect);
	}
	private Rect2 BoardTarget(Vector2I cell, Vector2I size) => _board.GetGlobalTransformWithCanvas() *
		new Rect2((Vector2)(cell * FactoryBoard.CellSize), (Vector2)(size * FactoryBoard.CellSize));

	private List<PlacedBuilding> StarterLineBuildings()
	{
		var line = new List<PlacedBuilding>();
		PlacedBuilding? furnace = null;
		foreach (var building in _world.Buildings)
			if (!building.PendingPurchase && building.Kind == BuildingKind.Furnace && building.SelectedRecipeId == RecipeManager.IronSmeltingId)
			{
				furnace = building;
				break;
			}
		if (furnace == null)
			foreach (var building in _world.Buildings)
				if (!building.PendingPurchase && building.Kind == BuildingKind.Furnace)
				{
					furnace = building;
					break;
				}
		if (furnace == null)
		{
			foreach (var building in _world.Buildings)
				if (!building.PendingPurchase && !building.Definition.IsBox) line.Add(building);
			return line;
		}
		line.Add(furnace);
		foreach (var building in _world.Buildings)
			if (!building.PendingPurchase && building != furnace && building.Definition.SourceItemId != null && Connected(building, furnace))
			{
				line.Add(building);
				break;
			}
		foreach (var building in _world.Buildings)
			if (!building.PendingPurchase && building != furnace && building.Kind == BuildingKind.Market && Connected(furnace, building))
			{
				line.Add(building);
				break;
			}
		return line;
	}

	private Rect2? BuildingsTarget(IEnumerable<PlacedBuilding> buildings)
	{
		Rect2? result = null;
		foreach (var building in buildings)
		{
			if (building.PendingPurchase) continue;
			var rect = BoardTarget(building.Cell, building.Size);
			result = result is { } current ? current.Merge(rect) : rect;
		}
		return result;
	}

	private Rect2? GroupPasteTarget()
	{
		if (_board.PlacementGroup is not { Count: > 0 } group) return null;
		var center = new Vector2I(_world.Width / 2, _world.Height / 2);
		Vector2I? best = null;
		int distance = int.MaxValue;
		for (int y = 0; y < _world.Height; y++)
			for (int x = 0; x < _world.Width; x++)
			{
				var cell = new Vector2I(x, y);
				if (!CanPasteGroupAt(group, cell)) continue;
				int d = (cell - center).LengthSquared();
				if (d >= distance) continue;
				best = cell;
				distance = d;
			}
		return best is { } anchor ? BoardTarget(anchor, Vector2I.One) : null;
	}

	private bool CanPasteGroupAt(IReadOnlyList<BlueprintBuildingData> group, Vector2I anchor)
	{
		if (!_world.CanEditPlace(group, anchor)) return false;
		foreach (var layout in group)
		{
			var definition = MachineManager.Instance.GetInfo(layout.Kind, layout.Variant);
			var size = definition.RotatedSize(layout.Rotation);
			for (int x = 0; x < size.X; x++)
				for (int y = 0; y < size.Y; y++)
					if (_world.At(anchor + new Vector2I(layout.X + x, layout.Y + y)) != null) return false;
		}
		return true;
	}

	private Rect2? LinePlacementTarget(BuildingKind kind)
	{
		var tutorial = TutorialManager.Instance;
		var furnace = LineBuilding(BuildingKind.Furnace);
		if (kind == BuildingKind.IronSource && furnace == null && (tutorial.SourceFirst || tutorial.SourceCell.HasValue))
			return StartingSourceTarget();
		if (kind == BuildingKind.Furnace || furnace == null)
		{
			if (LineBuilding(BuildingKind.IronSource) is { } source) return ConnectedTarget(BuildingKind.Furnace, source, downstream: true);
			if (tutorial.SourceCell.HasValue) return StartingSourceTarget();
			if (LineBuilding(BuildingKind.Market) is { } market) return ConnectedTarget(BuildingKind.Furnace, market, downstream: false);
			return PlacementTarget(BuildingKind.Furnace);
		}
		if (NeedsLineRecipe && furnace.SelectedRecipeId != RecipeManager.IronSmeltingId)
			return _inspected == furnace ? _hud.TutorialRecipeTarget : InspectTarget(furnace);
		return ConnectedTarget(kind, furnace, downstream: kind == BuildingKind.Market);
	}

	private Rect2? StartingSourceTarget()
	{
		if (TutorialManager.Instance.SourceFirst && TutorialManager.Instance.CurrentGoal == TutorialGoal.PlaceIronSource &&
			_mode != Mode.Build && !_timePaused && !GameManager.Instance.IsPaused) return _hud.TutorialPauseTarget;
		if (_selected == BuildingKind.IronSource && _board.PlacementVariant != 0) return _hud.TutorialVariantTarget;
		return PlacementTarget(BuildingKind.IronSource, startingSource: true);
	}

	private Rect2? ConnectedTarget(BuildingKind kind, PlacedBuilding anchor, bool downstream)
	{
		if (_selected != kind || _mode != Mode.Build) return _hud.TutorialBuildTarget(kind);
		var anchorPorts = downstream ? anchor.OutputPorts : anchor.InputPorts;
		var definition = _board.PlacementDefinition!;
		var ports = downstream ? definition.InputPorts : definition.OutputPorts;
		if (ports.Count == 0 || anchorPorts.Count == 0) return null;
		var facing = anchorPorts[0].Opposite;
		for (int i = 0; i < ports.Count; i++)
		{
			var port = ports[i].InWorld(Vector2I.Zero, definition.Size, _rotation, _board.PlacementMirrored);
			if (port.Facing != facing.Facing) continue;
			var cell = facing.Cell - port.Cell;
			if (!_world.OwnsFootprint(cell, definition.RotatedSize(_rotation))) return null;
			if (_world.At(cell) is { } existing && existing.Kind == kind && existing.Definition.Variant != definition.Variant)
				return _hud.TutorialVariantTarget;
			if (kind == BuildingKind.Furnace && downstream && definition.OutputPorts.Count > 0 &&
				!CanEndLine(definition.OutputPorts[0].InWorld(cell, definition.Size, _rotation, _board.PlacementMirrored).Opposite))
				return _hud.TutorialVariantTarget;
			return BoardTarget(cell, definition.RotatedSize(_rotation));
		}
		return _hud.TutorialRotateTarget;
	}

	private Rect2? PlacementTarget(BuildingKind kind, bool expansion = false, bool startingSource = false)
	{
		if (_selected != kind || _mode != Mode.Build) return _hud.TutorialBuildTarget(kind);
		if (_board.PlacementBlueprintId != null) return _hud.TutorialReselectTarget;
		var definition = _board.PlacementDefinition!;
		var size = definition.RotatedSize(_rotation);
		var center = new Vector2I(_world.Width / 2, _world.Height / 2);
		if (startingSource) center += Vector2I.Left;
		if (expansion && TutorialManager.Instance.FocusCell is { } focus && TutorialExpansion(focus))
			center = FactoryWorld.PlotCenter(_world.OuterPlotAt(focus));
		// Reusing a machine still takes a placement click; never advance just for opening a lesson in a built factory.
		if (startingSource || kind == BuildingKind.Furnace)
			for (int i = 0; i < _world.Buildings.Count; i++)
			{
				var existing = _world.Buildings[i];
				if (existing.Kind == kind && existing.Definition.Variant == definition.Variant &&
					existing.Rotation == _rotation && existing.Mirrored == _board.PlacementMirrored && PlacementMatchesGoal(existing) &&
					(kind != BuildingKind.Furnace || existing.InputPorts.Count > 0 && CanFeed(existing.InputPorts[0])))
					return BoardTarget(existing.Cell, size);
			}

		bool CanFeed(BuildingPort inlet) => EmptyOwnedCell(inlet.Opposite.Cell) ||
			_world.At(inlet.Opposite.Cell) is { Kind: BuildingKind.IronSource } source && source.OutputPorts.Count > 0 && source.OutputPorts[0] == inlet.Opposite;

		if (Available(center)) return BoardTarget(center, size);
		Vector2I? best = null;
		int distance = int.MaxValue;
		for (int y = 0; y < _world.Height; y++)
			for (int x = 0; x < _world.Width; x++)
			{
				var cell = new Vector2I(x, y);
				int d = (cell - center).LengthSquared();
				if (d >= distance || !Available(cell)) continue;
				best = cell;
				distance = d;
			}
		return best is { } tile ? BoardTarget(tile, size) : null;

		bool Available(Vector2I cell) => _world.At(cell) == null && (!expansion || TutorialExpansion(cell)) &&
			_world.CanEditPlace(definition, cell, _rotation, null) && (!startingSource || definition.OutputPorts.Count > 0 &&
			CanStartLine(definition.OutputPorts[0].InWorld(cell, definition.Size, _rotation, _board.PlacementMirrored))) &&
			(kind != BuildingKind.Furnace || HasFreeNeighbor(definition.InputPorts, cell) && HasFreeNeighbor(definition.OutputPorts, cell));

		bool HasFreeNeighbor(System.Collections.Generic.IReadOnlyList<BuildingPort> ports, Vector2I origin)
		{
			for (int i = 0; i < ports.Count; i++)
			{
				var neighbor = ports[i].InWorld(origin, definition.Size, _rotation, _board.PlacementMirrored).Opposite.Cell;
				if (EmptyOwnedCell(neighbor)) return true;
			}
			return false;
		}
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
		if (_tutorialSite is { } site && site.Building == building)
		{
			_tutorialSite = null;
			if (InTutorialFactory && site.Goal == TutorialManager.Instance.CurrentGoal) ReportTutorialPlacement(building);
		}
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
		_world.MachineSold += TutorialManager.Instance.MachineSold;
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
		if (_sessionUi != null)
		{
			_sessionUi.WorkspaceRequested -= ShowWorkspace;
			if (_sessionUi.TutorialWorkshop == this) _sessionUi.TutorialWorkshop = null;
		}
		if (_escapeMenu != null) _escapeMenu.ResumeRequested -= CloseEscapeMenu;
		GameManager.Instance.PauseChanged -= OnGamePauseChanged;
		BlueprintManager.Instance.BlueprintsChanged -= OnBlueprintsChanged;
		PrototypeCatalog.Changed -= RefreshPrototypeUi;
		if (_world != null)
		{
			_world.Inventory.Changed -= OnInventoryChanged;
			_world.PurchaseCompleted -= OnPurchaseCompleted;
			_world.BoxInstalled -= OnBoxInstalled;
			_world.MachineSold -= TutorialManager.Instance.MachineSold;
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
		_timePaused = paused;
		ActiveHud.SetTimePaused(_timePaused);
		GameManager.Instance.IsPaused = _timePaused || _escapeMenu.Visible;
	}

	public void ToggleTimePause() => SetTimePaused(!_timePaused);

	public void OpenEscapeMenu()
	{
		if (_escapeMenu.Visible) return;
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

	private bool _introPlaying;

	private void PlaySessionIntro(SessionIntroKind kind)
	{
		if (kind == SessionIntroKind.None) return;
		_introPlaying = true;
		HideUiForIntro();
		if (kind == SessionIntroKind.New)
		{
			_board.HideMapForIntro();
			_ = PlayBootSequence();
		}
		else BeginSessionReveal();
	}

	private async System.Threading.Tasks.Task PlayBootSequence()
	{
		var layer = new CanvasLayer { Name = "BootOverlay", Layer = 64 };
		var root = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
		root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		layer.AddChild(root);
		var backdrop = new ColorRect { Color = StyleManager.Instance.BgCanvas };
		backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		root.AddChild(backdrop);
		var label = new Label
		{
			Text = L10n.Text("ui.fmos_initializing"),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		label.AddThemeFontOverride("font", GD.Load<Font>("res://assets/ui/mono_bold_font.tres"));
		label.AddThemeFontSizeOverride("font_size", 22);
		label.AddThemeColorOverride("font_color", StyleManager.Instance.SignalCyan);
		root.AddChild(label);
		AddChild(layer);
		await ToSignal(GetTree().CreateTimer(1.4, processAlways: false, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);
		if (!IsInsideTree()) return;
		var tween = layer.CreateTween();
		tween.TweenProperty(root, "modulate:a", 0f, 0.3);
		await ToSignal(tween, Tween.SignalName.Finished);
		layer.QueueFree();
		if (!IsInsideTree()) return;
		BeginSessionReveal();
	}

	private void BeginSessionReveal()
	{
		_board.PlayReveal();
		PlayUiReveal();
		_introPlaying = false;
	}

	private Tween? _uiRevealTween;
	private readonly List<CanvasItem> _introUiItems = new();

	private static void CollectVisibleUi(Node root, List<CanvasItem> items)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child is CanvasLayer layer) CollectVisibleUi(layer, items);
			else if (child is Control { Visible: true } control) items.Add(control);
		}
	}

	private void CollectSessionUi()
	{
		_introUiItems.Clear();
		if (_sessionUi.GetNodeOrNull<Control>("SessionOverlay") is { } overlay)
			CollectVisibleUi(overlay, _introUiItems);
		CollectVisibleUi(_hud, _introUiItems);
		if (_backpack.IsVisibleInTree()) _introUiItems.Add(_backpack);
	}

	private void HideUiForIntro()
	{
		_uiRevealTween?.Kill();
		_uiRevealTween = null;
		CollectSessionUi();
		foreach (var item in _introUiItems)
		{
			var color = item.Modulate;
			item.Modulate = new Color(color.R, color.G, color.B, 0f);
		}
	}

	private void PlayUiReveal()
	{
		if (_introUiItems.Count == 0) CollectSessionUi();
		_uiRevealTween?.Kill();
		_uiRevealTween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
		for (int i = 0; i < _introUiItems.Count; i++)
		{
			var item = _introUiItems[i];
			if (!GodotObject.IsInstanceValid(item)) continue;
			var color = item.Modulate;
			item.Modulate = new Color(color.R, color.G, color.B, 0f);
			_uiRevealTween.TweenProperty(item, "modulate:a", 1f, 0.28).SetDelay(0.12 + i * 0.07);
		}
	}

	public bool IsEscapeMenuOpen() => _escapeMenu.Visible;
}
