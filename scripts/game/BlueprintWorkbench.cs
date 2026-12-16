#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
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
	private const float MinZoom = 1f;
	private const float MaxZoom = 3f;
	private static readonly Vector2I Outside = new(-1, -1);

	private FactoryWorld _world = null!;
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
	private BlueprintPreview _preview = null!;
	private BuildingPort[] _ports = Array.Empty<BuildingPort>();
	private BlueprintInletControl?[] _inlets = Array.Empty<BlueprintInletControl?>();
	private readonly Dictionary<int, string[]> _admissionOverrides = new();
	private CompiledBoxData? _compiledPreview;
	private int? _inspectedInlet;
	private ItemInfo? _previewItemButton;
	private BlueprintActionButton? _inspectorPlayback;
	private MapEditor _editor = null!;

	// Left-side Blueprint Management Panel
	private ChamferPanelContainer _panel = null!;
	private TactileTabButton _lv1Btn = null!;
	private TactileTabButton _lv2Btn = null!;
	private LineEdit _nameInput = null!;
	private BlueprintMosaicEditor _mosaicEditor = null!;
	private Label _compileStatusLabel = null!;
	private TactileTabButton _saveBtn = null!;
	private Label _diagnosticsHeading = null!;
	private ScrollContainer _diagnosticsScroll = null!;
	private VBoxContainer _diagnosticsList = null!;
	private Node2D _diagnosticOverlay = null!;
	private BlueprintDiagnostic? _focusedIssue;
	private Tween? _flash;
	private TactileTabButton _deleteBtn = null!;
	private BlueprintLibraryWindow _library = null!;
	internal bool IsLibraryOpen => _library != null && _library.IsVisibleInTree();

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
		if (!interactive)
		{
			_library.Close();
			_editor.Clear();
		}
		ProcessMode = interactive ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
	}

	public override void _Ready()
	{
		_board = GetNode<FactoryBoard>("World/FactoryBoard");
		_diagnosticOverlay = new Node2D { Name = "DiagnosticFlash", ZIndex = 6, Visible = false };
		_diagnosticOverlay.Draw += DrawDiagnosticFlash;
		_board.AddChild(_diagnosticOverlay);
		_viewAnchor = GetNode<Marker2D>("World/ViewAnchor");
		_camera = GetNode<Camera2D>("World/Camera2D");
		_ui = GetNode<CanvasLayer>("UI");
		_hud = _ui.GetNode<WorkshopHud>("WorkshopHud");

		_hud.FreeBuildMode = true;
		_hud.RebuildCategoryCards();
		_hud.BlueprintFilter = bp => bp.Id != _editingBlueprintId;
		_hud.BuildSelected += Select;
		_hud.FavoriteBlueprintSelected += blueprint => Select(blueprint.BoxKind, blueprint);
		_hud.ModeRequested += requested => SetMode(requested switch
		{
			HudMode.Build => Mode.Build,
			HudMode.Demolish => Mode.Demolish,
			_ => Mode.Inspect
		});
		_hud.CancelRequested += HandleCancelAction;
		_hud.BoxBlueprintSelected += OnBoxBlueprintSelected;
		_hud.ConfigurationChanged += OnConfigurationChanged;

		BuildBlueprintPanel();
		StartNewBlueprint(1);
	}

	public override void _EnterTree()
	{
		BlueprintDiagnostics.RulesChanged += UpdateCompilePreview;
		if (_world != null) UpdateCompilePreview(); // Refresh rules after returning from the research tree.
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || _world == null || !IsNodeReady()) return;
		UpdateCompilePreview();
		for (int i = 0; i < _inlets.Length; i++) _inlets[i]?.SetPortLabel(BoxGeometry.PortLabel(_boxLevel, i));
		if (_inspectedInlet is int port) InspectInlet(port);
	}

	public override void _ExitTree() => BlueprintDiagnostics.RulesChanged -= UpdateCompilePreview;

	private void BuildBlueprintPanel()
	{
		var style = StyleManager.Instance;
		_panel = new ChamferPanelContainer
		{
			Name = "BlueprintPanel",
			Cut = 8f,
			AllCorners = false,
			AccentSpine = StyleManager.Instance.SignalAmber,
			AnchorLeft = 0f,
			AnchorRight = 0f,
			AnchorTop = 0f,
			AnchorBottom = 1f,
			OffsetLeft = 16f,
			OffsetTop = GlobalSessionUI.HeaderHeight + 8f,
			OffsetRight = 272f,
			OffsetBottom = -16f,
			CustomMinimumSize = new Vector2(256, 0),
			MouseFilter = Control.MouseFilterEnum.Stop
		};
		_ui.AddChild(_panel);
		_ui.MoveChild(_panel, _hud.GetIndex());

		var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		margin.AddThemeConstantOverride("margin_left", 14);
		margin.AddThemeConstantOverride("margin_top", 10);
		margin.AddThemeConstantOverride("margin_right", 12);
		margin.AddThemeConstantOverride("margin_bottom", 12);
		_panel.AddChild(margin);

		var col = new VBoxContainer();
		col.AddThemeConstantOverride("separation", 6);
		margin.AddChild(col);

		col.AddChild(MakeLabel("封装终端", style.UiBoldFont, style.SizeTitlePanel, style.InkPrimary));

		col.AddChild(MakeDivider());

		// Box tier selector
		col.AddChild(MakeLabel("盒体规格", style.UiBoldFont, style.SizeBodyMeta, style.InkSecondary));
		var tierRow = new HBoxContainer();
		tierRow.AddThemeConstantOverride("separation", 6);
		col.AddChild(tierRow);

		_lv1Btn = new TactileTabButton { Name = "TierLv1", LabelText = "Lv.1 (3×3→1×1)", CustomMinimumSize = new Vector2(110, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_lv1Btn.Pressed += () => StartNewBlueprint(1);
		tierRow.AddChild(_lv1Btn);

		_lv2Btn = new TactileTabButton { Name = "TierLv2", LabelText = "Lv.2 (5×5→2×2)", CustomMinimumSize = new Vector2(110, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_lv2Btn.Pressed += () => StartNewBlueprint(2);
		tierRow.AddChild(_lv2Btn);

		var identity = new HBoxContainer();
		identity.AddThemeConstantOverride("separation", 8);
		col.AddChild(identity);
		_mosaicEditor = BlueprintMosaicEditor.Create();
		_mosaicEditor.PickerCreated += _hud.TrackPicker;
		identity.AddChild(_mosaicEditor);
		var nameColumn = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
		identity.AddChild(nameColumn);
		nameColumn.AddChild(MakeLabel("蓝图名称", style.UiFont, style.SizeBodyMeta, style.InkSecondary));
		_nameInput = new LineEdit
		{
			Name = "BlueprintNameInput",
			PlaceholderText = "输入蓝图名称...",
			CustomMinimumSize = new Vector2(0, 30)
		};
		_nameInput.AddThemeFontOverride("font", style.UiFont);
		_nameInput.AddThemeFontSizeOverride("font_size", style.SizeLabelControl);
		_nameInput.AddThemeColorOverride("font_color", style.InkPrimary);
		_nameInput.AddThemeColorOverride("font_placeholder_color", style.InkSecondary);
		_nameInput.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 8, 4));
		var focusBox = style.MakeFlatBox(style.SurfaceRecessed, style.SignalCyan, 1, 8, 4);
		focusBox.DrawCenter = false;
		_nameInput.AddThemeStyleboxOverride("focus", focusBox);
		nameColumn.AddChild(_nameInput);

		// Save / New / Delete buttons
		var actionRow = new HBoxContainer();
		actionRow.AddThemeConstantOverride("separation", 6);
		col.AddChild(actionRow);

		_saveBtn = new TactileTabButton { Name = "SaveBlueprint", LabelText = "保存蓝图", Active = true, CustomMinimumSize = new Vector2(110, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_saveBtn.Pressed += SaveCurrentBlueprint;
		actionRow.AddChild(_saveBtn);

		var newBtn = new TactileTabButton { Name = "NewBlueprint", LabelText = "新建空白", CustomMinimumSize = new Vector2(84, 30) };
		newBtn.Pressed += () => StartNewBlueprint(_boxLevel);
		actionRow.AddChild(newBtn);

		_deleteBtn = new TactileTabButton { Name = "DeleteBlueprint", LabelText = "删除当前蓝图", CustomMinimumSize = new Vector2(0, 28), Visible = false };
		_deleteBtn.Pressed += DeleteCurrentBlueprint;
		col.AddChild(_deleteBtn);

		// Live scan status
		col.AddChild(MakeDivider());
		col.AddChild(MakeLabel("产线概况", style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		_compileStatusLabel = MakeLabel("请放置建筑并连接至边界端口", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		_compileStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_compileStatusLabel.CustomMinimumSize = new Vector2(0, 36);
		var scanWell = new RecessedSlotContainer();
		var scanMargin = new MarginContainer();
		scanMargin.AddThemeConstantOverride("margin_left", 8);
		scanMargin.AddThemeConstantOverride("margin_right", 8);
		scanMargin.AddThemeConstantOverride("margin_top", 6);
		scanMargin.AddThemeConstantOverride("margin_bottom", 6);
		col.AddChild(scanWell);
		scanWell.AddChild(scanMargin);
		scanMargin.AddChild(_compileStatusLabel);

		_diagnosticsHeading = MakeLabel("", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		col.AddChild(_diagnosticsHeading);
		_diagnosticsScroll = new ScrollContainer
		{
			Name = "BlueprintDiagnosticsScroll",
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			CustomMinimumSize = new Vector2(0, 36)
		};
		col.AddChild(_diagnosticsScroll);
		_diagnosticsList = new VBoxContainer { Name = "BlueprintDiagnosticsList", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		_diagnosticsScroll.AddChild(_diagnosticsList);

		col.AddChild(MakeDivider());

		var openLibrary = new TactileTabButton
		{
			Name = "OpenBlueprintLibrary", LabelText = "打开蓝图库", CustomMinimumSize = new Vector2(0, 32)
		};
		col.AddChild(openLibrary);
		var libraryLayer = new CanvasLayer { Layer = 20 };
		AddChild(libraryLayer);
		_library = new BlueprintLibraryWindow(LoadBlueprint, SyncRenamedBlueprint, DeleteLibraryEntries);
		libraryLayer.AddChild(_library);
		openLibrary.Pressed += () =>
		{
			_nameInput.ReleaseFocus();
			_editor.Clear();
			_library.Open();
		};
	}

	private void StartNewBlueprint(int level)
	{
		_boxLevel = level == 2 ? 2 : 1;
		_editingBlueprintId = null;
		_admissionOverrides.Clear();
		int size = BoxGeometry.InteriorSize(_boxLevel);
		_world = new FactoryWorld(size, size, freeBuild: true);
		_nameInput.Text = "";
		_mosaicEditor.Mosaic = default;
		_deleteBtn.Visible = false;
		ApplyWorldToBoard();
		UpdateTierButtons();
		UpdateCompilePreview();
		_hud.RefreshFavoriteCards();
	}

	private void LoadBlueprint(BoxBlueprint blueprint)
	{
		if (BlueprintManager.Instance == null) return;
		_boxLevel = blueprint.Level;
		_editingBlueprintId = blueprint.Id;
		_admissionOverrides.Clear();
		if (blueprint.AdmissionOverrides != null)
			foreach (var (port, items) in blueprint.AdmissionOverrides) _admissionOverrides[port] = items;
		_world = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint);
		_nameInput.Text = blueprint.Name;
		_mosaicEditor.Mosaic = blueprint.Mosaic;
		_deleteBtn.Visible = true;
		ApplyWorldToBoard();
		UpdateTierButtons();
		UpdateCompilePreview();
		_hud.RefreshFavoriteCards();
	}

	private void SyncRenamedBlueprint(string id, string oldName, string newName)
	{
		if (_editingBlueprintId == id && _nameInput.Text == oldName) _nameInput.Text = newName;
	}

	private void ApplyWorldToBoard()
	{
		foreach (var inlet in _inlets) inlet?.QueueFree();
		_ports = BoxGeometry.InteriorPorts(_boxLevel);
		_inlets = new BlueprintInletControl?[_ports.Length];
		_preview = new BlueprintPreview(_world, _boxLevel, AcceptsPreviewItem);
		_board.Preview = _preview;
		_board.BlueprintBoxLevel = _boxLevel;
		_board.World = _world;
		_editor = new MapEditor(_board, CellAt, () => SetMode(Mode.Inspect), RefreshLayout);
		_editor.GroupRotationChanged += steps => { _hud.SetGroupRotation(steps); RefreshPlacementCost(); };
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
			out var saved, GameDataPaths.Blueprints, _admissionOverrides, _mosaicEditor.Mosaic, _library.FolderId);
		ShowDiagnostics(result);

		if (!result.Ok || saved == null)
		{
			SetStatusMessage("未保存 · 请先修正下列错误", StyleManager.Instance.SignalCoral);
			return;
		}

		_editingBlueprintId = saved.Id;
		_hud.RefreshFavoriteCards();
		_nameInput.Text = saved.Name;
		_deleteBtn.Visible = true;
		SetStatusMessage(L10n.Format("已保存「{0}」\n{1}", saved.Name, saved.Compiled.Summary), StyleManager.Instance.SignalCyan);
	}

	private void DeleteCurrentBlueprint()
	{
		if (_editingBlueprintId is { } id && BlueprintManager.Instance.Delete(id)) ResetAfterBlueprintDeletion();
	}

	private void DeleteLibraryEntries(BlueprintDeletion deletion)
	{
		if (BlueprintManager.Instance.DeleteEntries(deletion) && _editingBlueprintId is { } id && BlueprintManager.Instance.Get(id) == null)
			ResetAfterBlueprintDeletion();
	}

	private void ResetAfterBlueprintDeletion()
	{
		StartNewBlueprint(_boxLevel);
		SetStatusMessage("已删除蓝图", StyleManager.Instance.SignalAmber);
	}

	private void UpdateCompilePreview()
	{
		RefreshInlets();
		var preview = BlueprintCompiler.Compile(_world, _boxLevel, id => BlueprintManager.Instance?.Get(id), _editingBlueprintId, _admissionOverrides);
		_compiledPreview = preview.Ok ? preview.Compiled : null;
		ShowDiagnostics(preview);
		if (_world.Buildings.Count == 0)
			SetStatusMessage(L10n.Format("Lv.{0} · 空白蓝图", _boxLevel), StyleManager.Instance.InkSecondary);
		else if (!preview.Ok)
			SetStatusMessage("无法保存 · 请先修正下列错误", StyleManager.Instance.SignalCoral);
		else
			SetStatusMessage(preview.Compiled.Summary, StyleManager.Instance.SignalCyan);
	}

	private bool AcceptsPreviewItem(int port, string id)
	{
		if (_admissionOverrides.TryGetValue(port, out var items)) return Array.IndexOf(items, id) >= 0;
		if (_compiledPreview == null) return true;
		foreach (var binding in _compiledPreview.Inputs)
			if (binding.PortIndex == port) return binding.ResourceIds.Contains(id);
		return false;
	}

	private void RefreshInlets()
	{
		_preview.RefreshConnections();
		for (int i = 0; i < _ports.Length; i++)
		{
			var inlet = _inlets[i];
			if (BlueprintBoundary.Find(_world, _ports[i], input: true) == null)
			{
				_admissionOverrides.Remove(i);
				if (_inspectedInlet == i) Inspect(null);
				if (inlet == null) continue;
				inlet.QueueFree();
				_inlets[i] = null;
				continue;
			}
			if (inlet == null)
			{
				int port = i;
				inlet = _inlets[i] = BlueprintInletControl.Create(_ports[i], BoxGeometry.PortLabel(_boxLevel, i),
					() => TogglePreview(port), () => InspectInlet(port));
				inlet.Name = $"Inlet{i}";
				_board.AddChild(inlet);
			}
			inlet.Visible = _mode == Mode.Inspect;
			RefreshPlayback(i);
		}
	}

	private void TogglePreview(int port)
	{
		if (_preview.IsPlaying(port)) _preview.Stop();
		else if (_inlets[port]?.SelectedItem is { } item) _preview.TrySetInput(port, item);
		for (int i = 0; i < _inlets.Length; i++) RefreshPlayback(i);
		RefreshWorld();
	}

	private void RefreshPlayback(int port)
	{
		if (_inlets[port] is not { } inlet) return;
		bool playing = _preview.IsPlaying(port);
		inlet.SetPlaying(playing);
		if (_inspectedInlet != port || _previewItemButton == null || _inspectorPlayback == null) return;
		_previewItemButton.SetItem(inlet.SelectedItem);
		_previewItemButton.Disabled = playing;
		inlet.ShowPlaybackState(_inspectorPlayback, playing);
	}

	private void InspectInlet(int port)
	{
		Inspect(null);
		_inspectedInlet = port;
		var col = new VBoxContainer { Name = "InletSettings", CustomMinimumSize = new Vector2(230, 0) };
		var style = StyleManager.Instance;
		col.AddChild(MakeLabel("进料预览", style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		var row = new HBoxContainer();
		col.AddChild(row);
		var inlet = _inlets[port]!;
		var select = _previewItemButton = ItemInfo.Create();
		select.Name = "PreviewSelection";
		select.AccessibilityName = "选择预览物品";
		select.SetSlotDetails("选择预览物品");
		row.AddChild(select);
		var previewPicker = SearchDropdown.ItemGrid(id =>
		{
			inlet.SetSelectedItem(id);
			RefreshPlayback(port);
		}, "清除预览物品", id => inlet.SelectedItem == id, closeOnSelect: true);
		_hud.TrackPicker(previewPicker);
		select.AddChild(previewPicker);
		_inspectorPlayback = new BlueprintActionButton { Name = "InspectorPlayback", SquareStyle = true, CustomMinimumSize = select.CustomMinimumSize, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
		_inspectorPlayback.Pressed += () => TogglePreview(port);
		row.AddChild(_inspectorPlayback);
		RefreshPlayback(port);
		col.AddChild(MakeDivider());
		col.AddChild(MakeLabel("入口收料", style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		var button = new TactileTabButton { Name = "AdmissionItems", LabelText = "选择接收物品", CustomMinimumSize = new Vector2(230, 30) };
		var summary = MakeLabel("", style.UiFont, style.SizeBodyMeta, style.InkSecondary);
		summary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		col.AddChild(summary);
		var admitted = new GridContainer { Name = "AdmissionIcons", Columns = 4 };
		col.AddChild(admitted);
		col.AddChild(button);
		var picker = SearchDropdown.ItemGrid(id =>
		{
			if (id == null) _admissionOverrides.Remove(port);
			else
			{
				var selected = new List<string>(_admissionOverrides.GetValueOrDefault(port) ?? Array.Empty<string>());
				if (!selected.Remove(id)) selected.Add(id);
				_admissionOverrides[port] = selected.ToArray();
			}
			UpdateSummary();
			UpdateCompilePreview();
		}, "恢复按需收料", id => _admissionOverrides.TryGetValue(port, out var items) && Array.IndexOf(items, id) >= 0, closeOnSelect: false);
		_hud.TrackPicker(picker);
		button.AddChild(picker);
		UpdateSummary();
		_hud.ShowInspectionPanel("蓝图输入口", BoxGeometry.PortLabel(_boxLevel, port), col);

		void UpdateSummary()
		{
			_admissionOverrides.TryGetValue(port, out var ids);
			summary.Text = ids == null ? "按产线需要收料" : ids.Length == 0 ? "拒绝所有物品" : "仅接收以下物品";
			foreach (var child in admitted.GetChildren())
			{
				admitted.RemoveChild(child);
				child.QueueFree();
			}
			admitted.Visible = ids is { Length: > 0 };
			if (ids == null) return;
			foreach (var id in ids)
			{
				var tile = ItemInfo.Create();
				tile.SetItem(id);
				admitted.AddChild(tile);
			}
		}
	}

	private void SetStatusMessage(string text, Color color)
	{
		_compileStatusLabel.Text = text;
		_compileStatusLabel.AddThemeColorOverride("font_color", color);
	}

	private void ShowDiagnostics(BlueprintCompiler.CompileResult result)
	{
		_flash?.Kill();
		_flash = null;
		_focusedIssue = null;
		_diagnosticOverlay.Hide();
		_saveBtn.Disabled = !result.Ok;
		_saveBtn.MouseDefaultCursorShape = result.Ok ? Control.CursorShape.PointingHand : Control.CursorShape.Arrow;
		foreach (var child in _diagnosticsList.GetChildren())
		{
			_diagnosticsList.RemoveChild(child);
			child.QueueFree();
		}
		int warnings = 0, errors = 0;
		foreach (var issue in result.Diagnostics)
		{
			bool error = issue.Severity == BlueprintDiagnosticSeverity.Error;
			if (error) errors++; else warnings++;
			string text = $"{L10n.Text(error ? "错误" : "警告")} · {issue.Message}";
			var style = StyleManager.Instance;
			var color = error ? style.SignalCoral : style.SignalAmber;
			var fill = error ? style.SignalCoralBacking : style.SignalAmberBacking;
			if (issue.Cells.Count == 0)
			{
				var label = MakeLabel(text, style.UiFont, style.SizeBodyMeta, color);
				label.AddThemeStyleboxOverride("normal", style.MakeFlatBox(fill, style.BorderStruct, 1, 8, 4));
				label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
				_diagnosticsList.AddChild(label);
				continue;
			}
			var button = new Button
			{
				Text = text, Alignment = HorizontalAlignment.Left,
				AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseDefaultCursorShape = Control.CursorShape.PointingHand
			};
			button.AddThemeFontOverride("font", style.UiFont);
			button.AddThemeFontSizeOverride("font_size", style.SizeBodyMeta);
			button.AddThemeColorOverride("font_color", color);
			button.AddThemeStyleboxOverride("normal", style.MakeFlatBox(fill, style.BorderStruct, 1, 8, 4));
			button.AddThemeStyleboxOverride("hover", style.MakeFlatBox(fill, color, 1, 8, 4));
			button.AddThemeStyleboxOverride("pressed", style.MakeFlatBox(style.SurfaceRecessed, color, 1, 8, 4));
			button.Pressed += () => FocusDiagnostic(issue);
			_diagnosticsList.AddChild(button);
		}
		_diagnosticsHeading.Text = L10n.Format("蓝图检查 · {0} 错误 / {1} 警告", errors, warnings);
		_diagnosticsHeading.Visible = _diagnosticsScroll.Visible = result.Diagnostics.Count != 0;
	}

	private void FocusDiagnostic(BlueprintDiagnostic issue)
	{
		_viewAnchor.Position = ClampViewPosition(_board.Position + ((Vector2)issue.Cells[0] + Vector2.One * 0.5f) * FactoryBoard.CellSize);
		_flash?.Kill();
		_focusedIssue = issue;
		_diagnosticOverlay.Modulate = Colors.White;
		_diagnosticOverlay.Show();
		_diagnosticOverlay.QueueRedraw();
		_flash = _diagnosticOverlay.CreateTween();
		_flash.TweenProperty(_diagnosticOverlay, "modulate:a", 0.2f, 0.25);
		_flash.TweenProperty(_diagnosticOverlay, "modulate:a", 1f, 0.2);
		_flash.TweenProperty(_diagnosticOverlay, "modulate:a", 0f, 0.45);
		_flash.TweenCallback(Callable.From(_diagnosticOverlay.Hide));
	}

	private void DrawDiagnosticFlash()
	{
		if (_focusedIssue == null) return;
		var style = StyleManager.Instance;
		var color = _focusedIssue.Severity == BlueprintDiagnosticSeverity.Error ? style.SignalCoral : style.SignalAmber;
		foreach (var cell in _focusedIssue.Cells)
		{
			var rect = new Rect2((Vector2)cell * FactoryBoard.CellSize, Vector2.One * FactoryBoard.CellSize).Grow(-2);
			_diagnosticOverlay.DrawRect(rect, new Color(color, 0.36f));
			style.DrawCornerBrackets(_diagnosticOverlay, rect, color, 12f, 3f);
		}
	}

	private void OnConfigurationChanged()
	{
		_board.Refresh();
		UpdateCompilePreview();
	}

	private void OnBoxBlueprintSelected(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		_world.AssignBoxBlueprint(box, blueprint);
		RefreshWorld();
		UpdateCompilePreview();
	}

	public override void _PhysicsProcess(double delta)
	{
		if (_preview.Playing && !GameManager.Instance.IsPaused)
		{
			if (_preview.AdvanceTicks(1)) RefreshWorld();
			_hud.RefreshProcessingProgress();
		}
	}

	public override void _Process(double delta)
	{
		_board.UpdateItemAnimation(_preview.Playing && !GameManager.Instance.IsPaused
			? Engine.GetPhysicsInterpolationFraction() : null);
		bool typing = _nameInput.HasFocus();
		var direction = (_hud.IsPickerOpen || IsLibraryOpen || typing) ? Vector2.Zero : new Vector2(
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
		if (_hud.SessionUI is { } session)
		{
			float top = Mathf.Max(GlobalSessionUI.HeaderHeight, session.QueueBottom) + 8f;
			if (_panel.OffsetTop != top) _panel.OffsetTop = top;
		}
		var pointer = GetViewport().GetMousePosition();
		UpdateHover(CellAt(pointer));
		if ((_selected.HasValue || _board.PlacementGroup != null) && _hover != Outside && !IsLibraryOpen)
			_hud.ShowPlacementCursorAt(pointer);
		else _hud.HidePlacementCursor();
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
		float zoom = Mathf.Clamp(_camera.Zoom.X + steps, MinZoom, MaxZoom);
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
			ClearBuildSelection(userInitiated: true);
		else
			SetMode(Mode.Inspect);
	}

	public override void _Input(InputEvent e)
	{
		if (_hud.IsPickerOpen) return;
		if (IsLibraryOpen) return;
		if (_nameInput.HasFocus())
		{
			if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
			{
				_nameInput.ReleaseFocus();
				GetViewport().SetInputAsHandled();
				return;
			}
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle } click ||
				new Rect2(Vector2.Zero, _nameInput.Size).HasPoint(_nameInput.GetGlobalTransformWithCanvas().AffineInverse() * click.Position)) return;
			_nameInput.ReleaseFocus();
		}
		if (GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit) && _editor.Handle(e))
		{
			GetViewport().SetInputAsHandled();
			return;
		}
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
		if (IsLibraryOpen) return;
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
					ZoomAt(button.Position, button.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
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
				Inspect(_world.At(cell), userInitiated: true);
			else if (cell != Outside && _mode == Mode.Demolish)
			{
				var target = _world.At(cell);
				if (target != null && _world.EditRemove([target])) RefreshLayout();
				else SoundTriggers.Pulse(SoundCue.Rejected, target?.Cell ?? cell);
			}
			else if (_selected is BuildingKind kind)
			{
				if (cell != Outside)
				{
					if (Place(kind, cell) && !button.ShiftPressed) ClearBuildSelection();
				}
				else if (!BlocksWorld(button.Position)) SoundTriggers.Pulse(SoundCue.Rejected);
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
			case Key.Escape when _mode != Mode.Inspect || _inspected != null || _inspectedInlet.HasValue:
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

	private void Select(BuildingKind kind) => Select(kind, null);

	private void Select(BuildingKind kind, BoxBlueprint? blueprint)
	{
		if (_mode != Mode.Build) return;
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
		_selected = _board.Selected = null;
		_board.PlacementBlueprintId = null;
		_hud.SetSelection(null, userInitiated: userInitiated);
	}

	private void SetMode(Mode mode)
	{
		_editor.Clear();
		_mode = mode;
		foreach (var inlet in _inlets)
			if (inlet != null) inlet.Visible = mode == Mode.Inspect;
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

	private void Inspect(PlacedBuilding? building, bool userInitiated = false)
	{
		_inspectedInlet = null;
		_previewItemButton = null;
		_inspectorPlayback = null;
		_inspected = _board.Inspected = building;
		_hud.SetInspection(building, _world.WarehouseInputMask(building), userInitiated);
	}

	private bool Place(BuildingKind kind, Vector2I cell)
	{
		var layout = new BlueprintBuildingData { Kind = kind, Rotation = _rotation,
			Variant = _board.PlacementVariant, Mirrored = _board.PlacementMirrored, BlueprintId = _board.PlacementBlueprintId };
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
		_hud.SetCursorTelemetry(_hover == Outside ? null : _world.MapCoordinate(_hover), building, _world.Buildings.Count);
		RefreshPlacementCost();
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
