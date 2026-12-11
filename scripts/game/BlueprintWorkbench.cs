#nullable enable
using System;
using Godot;

/// <summary>
/// Blueprint workspace: allows designing Lv.1 (3x3 -> 1x1) and Lv.2 (5x5 -> 2x2) factory box layouts,
/// scanning physical port connections into processing cores and logistics routes, and saving/loading blueprints.
/// </summary>
public partial class BlueprintWorkbench : Node2D
{
	private enum Mode { Inspect, Build, Demolish }
	private const float PanSpeed = 440f;
	private const float CameraFollowRate = 12f;
	private const float ZoomStep = 1.2f;
	private const float MinZoom = 0.55f;
	private const float MaxZoom = 2.5f;
	private static readonly Vector2I Outside = new(-1, -1);

	private FactoryWorld _world = null!;
	private FactoryPlot _plot = null!;
	private FactoryBoard _board = null!;
	private Marker2D _viewAnchor = null!;
	private Camera2D _camera = null!;
	private CanvasLayer _ui = null!;
	private WorkshopHud _hud = null!;

	private int _boxLevel = 1;
	private string? _editingBlueprintId;
	private BuildingKind? _selected;
	private Vector2I _hover = Outside;
	private int _rotation;
	private Mode _mode;
	private PlacedBuilding? _inspected;
	private MapEditor _editor = null!;

	// Left-side Blueprint Management Panel
	private ChamferPanelContainer _panel = null!;
	private TactileTabButton _lv1Btn = null!;
	private TactileTabButton _lv2Btn = null!;
	private LineEdit _nameInput = null!;
	private Label _compileStatusLabel = null!;
	private TactileTabButton _deleteBtn = null!;
	private VBoxContainer _savedList = null!;

	internal WorkshopHud Hud => _hud;
	internal event Action? MenuRequested;

	internal void SetActive(bool active)
	{
		Visible = _ui.Visible = _camera.Enabled = active;
		SetInteractive(active);
		if (!active) return;
		_camera.MakeCurrent();
		_camera.ForceUpdateScroll();
	}

	internal void SetInteractive(bool interactive)
	{
		if (!interactive) _editor.Clear();
		ProcessMode = interactive ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
	}

	public override void _Ready()
	{
		_plot = GetNode<FactoryPlot>("World");
		_board = GetNode<FactoryBoard>("World/FactoryBoard");
		_viewAnchor = GetNode<Marker2D>("World/ViewAnchor");
		_camera = GetNode<Camera2D>("World/Camera2D");
		_ui = GetNode<CanvasLayer>("UI");
		_hud = _ui.GetNode<WorkshopHud>("WorkshopHud");

		_hud.FreeBuildMode = true;
		_hud.RebuildCategoryCards();
		_hud.BlueprintFilter = bp => bp.Id != _editingBlueprintId;
		_hud.BuildSelected += Select;
		_hud.ModeRequested += requested => SetMode(requested switch
		{
			HudMode.Build => Mode.Build,
			HudMode.Demolish => Mode.Demolish,
			_ => Mode.Inspect
		});
		_hud.CancelRequested += HandleCancelAction;
		_hud.BoxBlueprintSelected += OnBoxBlueprintSelected;

		BuildBlueprintPanel();
		StartNewBlueprint(1);
		RefreshSavedList();
	}

	private void BuildBlueprintPanel()
	{
		_panel = new ChamferPanelContainer
		{
			Name = "BlueprintPanel",
			Cut = 8f,
			AllCorners = false,
			AccentSpine = StyleManager.Instance.SignalAmber,
			AnchorLeft = 0f,
			AnchorRight = 0f,
			AnchorTop = 0f,
			AnchorBottom = 0f,
			OffsetLeft = 16f,
			OffsetTop = 66f,
			OffsetRight = 272f,
			OffsetBottom = 640f,
			CustomMinimumSize = new Vector2(256, 0),
			MouseFilter = Control.MouseFilterEnum.Stop
		};
		_ui.AddChild(_panel);

		var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		margin.AddThemeConstantOverride("margin_left", 14);
		margin.AddThemeConstantOverride("margin_top", 10);
		margin.AddThemeConstantOverride("margin_right", 12);
		margin.AddThemeConstantOverride("margin_bottom", 12);
		_panel.AddChild(margin);

		var col = new VBoxContainer();
		col.AddThemeConstantOverride("separation", 8);
		margin.AddChild(col);

		col.AddChild(MakeLabel("蓝图工作台", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeTitlePanel, StyleManager.Instance.InkPrimary));

		col.AddChild(MakeDivider());

		// Box tier selector
		col.AddChild(MakeLabel("盒子规格（青色端口映射至外部）", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary));
		var tierRow = new HBoxContainer();
		tierRow.AddThemeConstantOverride("separation", 6);
		col.AddChild(tierRow);

		_lv1Btn = new TactileTabButton { Name = "TierLv1", LabelText = "Lv.1 (3×3→1×1)", CustomMinimumSize = new Vector2(110, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_lv1Btn.Pressed += () => StartNewBlueprint(1);
		tierRow.AddChild(_lv1Btn);

		_lv2Btn = new TactileTabButton { Name = "TierLv2", LabelText = "Lv.2 (5×5→2×2)", CustomMinimumSize = new Vector2(110, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_lv2Btn.Pressed += () => StartNewBlueprint(2);
		tierRow.AddChild(_lv2Btn);

		// Blueprint name input
		col.AddChild(MakeLabel("蓝图名称", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary));
		_nameInput = new LineEdit
		{
			Name = "BlueprintNameInput",
			PlaceholderText = "输入蓝图名称...",
			CustomMinimumSize = new Vector2(0, 30)
		};
		_nameInput.AddThemeFontOverride("font", StyleManager.Instance.UiFont);
		_nameInput.AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeLabelControl);
		_nameInput.AddThemeColorOverride("font_color", StyleManager.Instance.InkPrimary);
		_nameInput.AddThemeColorOverride("font_placeholder_color", StyleManager.Instance.InkMuted);
		var inputBox = new StyleBoxFlat
		{
			BgColor = StyleManager.Instance.SurfaceRecessed,
			BorderColor = StyleManager.Instance.BorderStruct,
			BorderWidthLeft = 1,
			BorderWidthTop = 1,
			BorderWidthRight = 1,
			BorderWidthBottom = 1,
			ContentMarginLeft = 8,
			ContentMarginRight = 8
		};
		_nameInput.AddThemeStyleboxOverride("normal", inputBox);
		var focusBox = (StyleBoxFlat)inputBox.Duplicate();
		focusBox.BorderColor = StyleManager.Instance.SignalCyan;
		_nameInput.AddThemeStyleboxOverride("focus", focusBox);
		col.AddChild(_nameInput);

		// Save / New / Delete buttons
		var actionRow = new HBoxContainer();
		actionRow.AddThemeConstantOverride("separation", 6);
		col.AddChild(actionRow);

		var saveBtn = new TactileTabButton { Name = "SaveBlueprint", LabelText = "扫描并保存", Active = true, CustomMinimumSize = new Vector2(110, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		saveBtn.Pressed += SaveCurrentBlueprint;
		actionRow.AddChild(saveBtn);

		var newBtn = new TactileTabButton { Name = "NewBlueprint", LabelText = "新建空白", CustomMinimumSize = new Vector2(84, 30) };
		newBtn.Pressed += () => StartNewBlueprint(_boxLevel);
		actionRow.AddChild(newBtn);

		_deleteBtn = new TactileTabButton { Name = "DeleteBlueprint", LabelText = "删除当前蓝图", CustomMinimumSize = new Vector2(0, 28), Visible = false };
		_deleteBtn.Pressed += DeleteCurrentBlueprint;
		col.AddChild(_deleteBtn);

		// Live scan status
		_compileStatusLabel = MakeLabel("请放置建筑并连接至边界端口", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		_compileStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_compileStatusLabel.CustomMinimumSize = new Vector2(224, 36);
		col.AddChild(_compileStatusLabel);

		col.AddChild(MakeDivider());

		// Saved blueprints list
		col.AddChild(MakeLabel("已保存蓝图（点击加载编辑）", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary));
		var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 180) };
		col.AddChild(scroll);

		_savedList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_savedList.AddThemeConstantOverride("separation", 4);
		scroll.AddChild(_savedList);
	}

	private void StartNewBlueprint(int level)
	{
		_boxLevel = level == 2 ? 2 : 1;
		_editingBlueprintId = null;
		int size = BoxGeometry.InteriorSize(_boxLevel);
		_world = new FactoryWorld(size, size, freeBuild: true);
		_nameInput.Text = "";
		_deleteBtn.Visible = false;
		ApplyWorldToBoard();
		UpdateTierButtons();
		UpdateCompilePreview();
	}

	private void LoadBlueprint(BoxBlueprint blueprint)
	{
		if (BlueprintManager.Instance == null) return;
		_boxLevel = blueprint.Level;
		_editingBlueprintId = blueprint.Id;
		_world = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint);
		_nameInput.Text = blueprint.Name;
		_deleteBtn.Visible = true;
		ApplyWorldToBoard();
		UpdateTierButtons();
		UpdateCompilePreview();
		RefreshSavedList();
	}

	private void ApplyWorldToBoard()
	{
		_plot.SetBoardSize(_world.Width, _world.Height);
		_board.BlueprintBoxLevel = _boxLevel;
		_board.World = _world;
		_editor = new MapEditor(_board, CellAt, () => SetMode(Mode.Inspect), RefreshLayout);
		_camera.Position = _viewAnchor.Position = ClampViewPosition(_board.Position + _board.Size * 0.5f);
		_camera.ForceUpdateScroll();
		SetMode(Mode.Inspect);
		RefreshWorld();
	}

	private void UpdateTierButtons()
	{
		_lv1Btn.Active = _boxLevel == 1;
		_lv2Btn.Active = _boxLevel == 2;
	}

	private void SaveCurrentBlueprint()
	{
		if (BlueprintManager.Instance == null) return;
		var result = BlueprintManager.Instance.SaveFromWorld(
			_editingBlueprintId,
			_nameInput.Text,
			_boxLevel,
			_world,
			out var saved);

		if (!result.Ok || saved == null)
		{
			SetStatusMessage(string.IsNullOrEmpty(result.Message) ? "蓝图扫描失败" : result.Message, StyleManager.Instance.SignalCoral);
			return;
		}

		_editingBlueprintId = saved.Id;
		_nameInput.Text = saved.Name;
		_deleteBtn.Visible = true;
		string buyerWarning = UnconfiguredBuyerWarning(saved.Compiled);
		string savedStatus = $"已保存「{saved.Name}」\n{saved.Compiled.Summary}";
		if (buyerWarning.Length != 0) savedStatus += $"\n{buyerWarning}";
		SetStatusMessage(savedStatus, buyerWarning.Length == 0 ? StyleManager.Instance.SignalCyan : StyleManager.Instance.SignalAmber);
		RefreshSavedList();
	}

	private void DeleteCurrentBlueprint()
	{
		if (BlueprintManager.Instance == null || string.IsNullOrEmpty(_editingBlueprintId)) return;
		BlueprintManager.Instance.Delete(_editingBlueprintId);
		StartNewBlueprint(_boxLevel);
		SetStatusMessage("已删除蓝图", StyleManager.Instance.SignalAmber);
		RefreshSavedList();
	}

	private void UpdateCompilePreview()
	{
		if (_world.Buildings.Count == 0)
		{
			SetStatusMessage($"Lv.{_boxLevel} 空白蓝图 · 按 B 放置建筑，接入青色端口", StyleManager.Instance.InkSecondary);
			return;
		}
		var preview = BlueprintCompiler.Compile(_world, _boxLevel, id => BlueprintManager.Instance?.Get(id), _editingBlueprintId);
		if (!preview.Ok)
			SetStatusMessage($"扫描提示：{preview.Message}", StyleManager.Instance.SignalCoral);
		else
			SetStatusMessage($"扫描预览：{preview.Compiled.Summary}", StyleManager.Instance.SignalAmber);
	}

	private void SetStatusMessage(string text, Color color)
	{
		_compileStatusLabel.Text = text;
		_compileStatusLabel.AddThemeColorOverride("font_color", color);
	}

	private static string UnconfiguredBuyerWarning(CompiledBoxData compiled)
	{
		foreach (var device in compiled.Devices)
			if (device.Layout.Kind == BuildingKind.Buyer && device.Layout.GetInputSlotAcceptedItemIds(0).Count == 0)
				return "有采购站没有设置采购项目";
		return "";
	}

	private void RefreshSavedList()
	{
		foreach (var child in _savedList.GetChildren())
		{
			_savedList.RemoveChild(child);
			child.QueueFree();
		}
		if (BlueprintManager.Instance == null) return;
		var all = BlueprintManager.Instance.GetAll();
		if (all.Count == 0)
		{
			_savedList.AddChild(MakeLabel("暂无已保存蓝图", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkMuted));
			return;
		}
		foreach (var bp in all)
		{
			var item = bp;
			var btn = new TactileTabButton
			{
				Name = "Saved_" + item.Id,
				LabelText = $"[Lv.{item.Level}] {item.Name}",
				Active = item.Id == _editingBlueprintId,
				CustomMinimumSize = new Vector2(0, 28),
				SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
			};
			InfoManager.Instance.Register(btn, $"{item.Name} (Lv.{item.Level})", item.Compiled.Summary);
			btn.Pressed += () => LoadBlueprint(item);
			_savedList.AddChild(btn);
		}
	}

	private void OnBoxBlueprintSelected(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		_world.AssignBoxBlueprint(box, blueprint);
		RefreshWorld();
		UpdateCompilePreview();
	}

	public override void _Process(double delta)
	{
		bool typing = _nameInput.HasFocus();
		var direction = (_hud.IsPickerOpen || typing) ? Vector2.Zero : new Vector2(
			(Input.IsPhysicalKeyPressed(Key.D) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.A) ? 1 : 0),
			(Input.IsPhysicalKeyPressed(Key.S) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.W) ? 1 : 0));
		var start = _viewAnchor.Position;
		var velocity = direction.Normalized() * (PanSpeed / _camera.Zoom.X);
		var end = ClampViewPosition(start + velocity * (float)delta);
		_viewAnchor.Position = end;
		var camera = _camera.Position;
		if (camera != end || start != end)
		{
			double decay = Math.Exp(-CameraFollowRate * delta);
			var next = new Vector2(
				FollowAxis(camera.X, start.X, end.X, velocity.X, delta, decay),
				FollowAxis(camera.Y, start.Y, end.Y, velocity.Y, delta, decay));
			_camera.Position = start == end && next.DistanceSquaredTo(end) < 0.0001f ? end : next;
			_camera.ForceUpdateScroll();
		}
		UpdateHover(CellAt(GetViewport().GetMousePosition()));
	}

	private static float FollowAxis(float camera, float start, float end, float velocity, double delta, double decay)
	{
		double movingTime = velocity == 0 ? 0 : Math.Clamp(((double)end - start) / velocity, 0, delta);
		double restDecay = movingTime > 0 ? Math.Exp(-CameraFollowRate * (delta - movingTime)) : decay;
		return (float)(end + (camera - start) * decay - velocity / CameraFollowRate * (restDecay - decay));
	}

	private Vector2 ClampViewPosition(Vector2 position) =>
		position.Clamp(_board.Position, _board.Position + _board.Size - Vector2.One);

	private void ZoomAt(Vector2 pointer, float steps)
	{
		var before = _camera.GetCanvasTransform().AffineInverse() * pointer;
		float zoom = Mathf.Clamp(_camera.Zoom.X * Mathf.Pow(ZoomStep, steps), MinZoom, MaxZoom);
		if (Mathf.IsEqualApprox(zoom, _camera.Zoom.X)) return;
		_camera.Zoom = Vector2.One * zoom;
		_camera.ForceUpdateScroll();
		var after = _camera.GetCanvasTransform().AffineInverse() * pointer;
		var center = ClampViewPosition(_camera.Position + before - after);
		_viewAnchor.Position = ClampViewPosition(_viewAnchor.Position + (center - _camera.Position));
		_camera.Position = center;
		_camera.ForceUpdateScroll();
	}

	private bool BlocksWorld(Vector2 pointer)
	{
		if (_hud.BlocksWorld(pointer)) return true;
		return _panel.IsVisibleInTree() &&
		       new Rect2(Vector2.Zero, _panel.Size).HasPoint(_panel.GetGlobalTransformWithCanvas().AffineInverse() * pointer);
	}

	private Vector2I CellAt(Vector2 pointer)
	{
		if (!GetViewportRect().HasPoint(pointer) || BlocksWorld(pointer)) return Outside;
		var local = _board.GetGlobalTransformWithCanvas().AffineInverse() * pointer;
		int x = Mathf.FloorToInt(local.X / FactoryBoard.CellSize);
		int y = Mathf.FloorToInt(local.Y / FactoryBoard.CellSize);
		return (uint)x < _world.Width && (uint)y < _world.Height ? new Vector2I(x, y) : Outside;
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
		if (_hud.IsPickerOpen) return;
		if (_nameInput.HasFocus())
		{
			if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
			{
				_nameInput.ReleaseFocus();
				GetViewport().SetInputAsHandled();
			}
			return;
		}
		if (GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit) && _editor.Handle(e))
		{
			GetViewport().SetInputAsHandled();
			return;
		}
		if (e is InputEventKey { Keycode: Key.Tab } tab && _selected is BuildingKind kind && BuildingCatalog.VariantCount(kind, freeBuild: true) > 1)
		{
			if (tab.Pressed && !tab.Echo)
			{
				_board.PlacementVariant = (_board.PlacementVariant + 1) % BuildingCatalog.VariantCount(kind, freeBuild: true);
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
		if (_hud.IsPickerOpen)
		{
			GetViewport().SetInputAsHandled();
			return;
		}
		if (_nameInput.HasFocus()) return;

		if (e is InputEventMouseButton { Pressed: true } button)
		{
			if (button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
			{
				if (!BlocksWorld(button.Position))
				{
					ZoomAt(button.Position, (button.ButtonIndex == MouseButton.WheelUp ? 1f : -1f) * (button.Factor > 0 ? button.Factor : 1f));
					GetViewport().SetInputAsHandled();
				}
				return;
			}
			var cell = CellAt(button.Position);
			if (button.ButtonIndex == MouseButton.Right)
			{
				HandleCancelAction();
				GetViewport().SetInputAsHandled();
				return;
			}
			if (button.ButtonIndex != MouseButton.Left) return;
			if (_mode == Mode.Inspect)
				Inspect(_world.At(cell));
			else if (cell != Outside && _mode == Mode.Demolish)
			{
				if (_world.At(cell) is { } target && _world.EditRemove([target])) RefreshLayout();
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
				_board.RotationSteps = _rotation = (-_rotation) & 3;
				_board.PlacementMirrored = !_board.PlacementMirrored;
				RefreshPlacement();
				break;
			case Key.B:
				SetMode(_mode == Mode.Build ? Mode.Inspect : Mode.Build);
				break;
			case Key.X:
				SetMode(_mode == Mode.Demolish ? Mode.Inspect : Mode.Demolish);
				break;
			case Key.Escape when _mode != Mode.Inspect || _inspected != null:
				SetMode(Mode.Inspect);
				break;
			case Key.Escape:
				MenuRequested?.Invoke();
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
		_editor.Clear();
		_selected = _board.Selected = kind;
		_board.RotationSteps = _rotation = 0;
		_board.PlacementVariant = 0;
		_board.PlacementMirrored = false;
		RefreshPlacement();
	}

	private void RefreshPlacement() => _hud.SetSelection(_selected, _rotation, _board.PlacementVariant, _board.PlacementMirrored);

	private void ClearBuildSelection()
	{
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

	private bool Place(BuildingKind kind, Vector2I cell)
	{
		var layout = new BlueprintBuildingData { Kind = kind, Rotation = _rotation,
			Variant = _board.PlacementVariant, Mirrored = _board.PlacementMirrored };
		if (!_world.EditPlace(layout, cell)) return false;
		RefreshLayout();
		return true;
	}

	private void RefreshLayout()
	{
		RefreshWorld();
		UpdateCompilePreview();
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
	}

	private void RefreshWorld()
	{
		RefreshReadout();
		if (_inspected != null)
		{
			if (_world.At(_inspected.Cell) != _inspected) Inspect(null);
			else _hud.SetInspection(_inspected, _world.WarehouseInputMask(_inspected));
		}
		_board.Refresh();
	}

	private static Label MakeLabel(string text, Font font, int size, Color color)
	{
		var label = new Label
		{
			Text = text,
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		return StyleManager.Instance.ApplyLabelStyle(label, font, size, color);
	}

	private static Control MakeDivider() => new ColorRect
	{
		Color = StyleManager.Instance.BorderStruct,
		CustomMinimumSize = new Vector2(0, 1),
		MouseFilter = Control.MouseFilterEnum.Ignore
	};
}
