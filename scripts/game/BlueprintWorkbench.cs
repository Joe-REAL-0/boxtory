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
	private enum Mode { Inspect, Build, Demolish, Power }
	private readonly WorkspaceCamera _view = new();
	private static readonly Vector2I Outside = new(-1, -1);
	private static PackedScene? _inletSettingsPrefab, _diagnosticLabelPrefab, _diagnosticButtonPrefab;

	private FactoryWorld _world = null!;
	private FactoryBoard _board = null!;
	private Camera2D _camera = null!;
	private CanvasLayer _ui = null!;
	private WorkshopHud _hud = null!;
	private ColorRect _researchLock = null!;
	private bool _interactive = true;
	internal bool IsLocked => !ResearchManager.Instance.IsUnlocked("K04");
	private bool CanEditTier(int level) => !IsLocked && (level == 1 || level == 2 && ResearchManager.Instance.IsUnlocked("K06"));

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
	private TactileTabButton _openLibrary = null!;
	private Label _compileStatusLabel = null!;
	private Label _nestingDepth = null!;
	private Label _installationQuote = null!;
	private TactileTabButton _saveBtn = null!;
	private Control? _firstScanError;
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
		_interactive = interactive;
		if (!interactive || IsLocked)
		{
			_library.Close();
			_editor?.Clear();
		}
		ProcessMode = interactive && !IsLocked ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
	}

	public override void _Ready()
	{
		_board = GetNode<FactoryBoard>("World/FactoryBoard");
		_diagnosticOverlay = _board.GetNode<Node2D>("DiagnosticFlash");
		_diagnosticOverlay.Draw += DrawDiagnosticFlash;
		_camera = GetNode<Camera2D>("World/Camera2D");
		_ui = GetNode<CanvasLayer>("UI");
		_hud = _ui.GetNode<WorkshopHud>("WorkshopHud");
		_researchLock = _ui.GetNode<ColorRect>("ResearchLock");

		_hud.FreeBuildMode = true;
		_hud.RebuildCategoryCards();
		_hud.BlueprintFilter = bp => CanEditTier(bp.Level) && bp.Id != _editingBlueprintId;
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
		_hud.BoxBlueprintSelected += OnBoxBlueprintSelected;
		_hud.ConfigurationChanged += OnConfigurationChanged;

		BindBlueprintPanel();
		RefreshResearchAccess();
	}

	public override void _EnterTree()
	{
		BlueprintDiagnostics.RulesChanged += UpdateCompilePreview;
		BlueprintManager.Instance.BlueprintsChanged += RefreshDraftBoxes;
		PrototypeCatalog.Changed += RefreshResearchAccess;
		if (_panel != null) RefreshResearchAccess();
	}

	public override void _ExitTree()
	{
		BlueprintDiagnostics.RulesChanged -= UpdateCompilePreview;
		BlueprintManager.Instance.BlueprintsChanged -= RefreshDraftBoxes;
		PrototypeCatalog.Changed -= RefreshResearchAccess;
	}

	private void RefreshResearchAccess()
	{
		if (_panel == null) return;
		bool locked = IsLocked;
		bool showAdvanced = CanEditTier(2);
		if (_researchLock.Visible == locked && _lv2Btn.Visible == showAdvanced && (_world != null || locked)) return;
		_researchLock.Visible = locked;
		_board.Visible = _hud.Visible = !locked;
		_panel.Visible = !locked && _mode != Mode.Build;
		_lv2Btn.Visible = showAdvanced;
		_lv2Btn.SetDisabledState(!showAdvanced);
		SetInteractive(_interactive);
		if (!locked && (_world == null || !CanEditTier(_boxLevel))) StartNewBlueprint(1);
		_library.OnLibraryChanged();
	}

	private void BindBlueprintPanel()
	{
		_panel = _ui.GetNode<ChamferPanelContainer>("BlueprintPanel");
		_lv1Btn = _panel.GetNode<TactileTabButton>("%TierLv1");
		_lv2Btn = _panel.GetNode<TactileTabButton>("%TierLv2");
		_saveBtn = _panel.GetNode<TactileTabButton>("%SaveBlueprint");
		_deleteBtn = _panel.GetNode<TactileTabButton>("%DeleteBlueprint");
		_nameInput = _panel.GetNode<LineEdit>("%BlueprintNameInput");
		_mosaicEditor = _panel.GetNode<BlueprintMosaicEditor>("%BlueprintMosaicEditor");
		_compileStatusLabel = _panel.GetNode<Label>("%CompileStatus");
		_nestingDepth = _panel.GetNode<Label>("%NestingDepth");
		_installationQuote = _panel.GetNode<Label>("%InstallationQuote");
		_diagnosticsHeading = _panel.GetNode<Label>("%DiagnosticsHeading");
		_diagnosticsScroll = _panel.GetNode<ScrollContainer>("%BlueprintDiagnosticsScroll");
		_diagnosticsList = _panel.GetNode<VBoxContainer>("%BlueprintDiagnosticsList");
		_lv1Btn.Pressed += () => StartNewBlueprint(1);
		_lv2Btn.Pressed += () => StartNewBlueprint(2);
		_saveBtn.Pressed += SaveCurrentBlueprint;
		_deleteBtn.Pressed += DeleteCurrentBlueprint;
		_panel.GetNode<TactileTabButton>("%NewBlueprint").Pressed += () => StartNewBlueprint(_boxLevel);
		_hud.TrackPicker(_mosaicEditor.Picker);
		_library = GetNode<BlueprintLibraryWindow>("LibraryLayer/BlueprintLibraryWindow");
		_library.BindLibrary(LoadBlueprint, SyncRenamedBlueprint, DeleteLibraryEntries, bp => CanEditTier(bp.Level));
		BindBoxLibrary(_hud);
		_openLibrary = _panel.GetNode<TactileTabButton>("%OpenBlueprintLibrary");
		_openLibrary.Pressed += () =>
		{
			_nameInput.ReleaseFocus();
			_editor.Clear();
			_library.Open();
		};
	}

	private void StartNewBlueprint(int level)
	{
		if (!CanEditTier(level)) return;
		_boxLevel = level;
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
		if (!CanEditTier(blueprint.Level) || BlueprintManager.Instance == null) return;
		_boxLevel = blueprint.Level;
		_editingBlueprintId = blueprint.Id;
		_admissionOverrides.Clear();
		if (blueprint.AdmissionOverrides != null)
			foreach (var (port, items) in blueprint.AdmissionOverrides) _admissionOverrides[port] = items;
		_world = BlueprintManager.Instance.InstantiateBlueprintWorld(blueprint);
		_nameInput.Text = blueprint.DisplayName;
		_mosaicEditor.Mosaic = blueprint.Mosaic;
		_deleteBtn.Visible = true;
		ApplyWorldToBoard();
		UpdateTierButtons();
		UpdateCompilePreview();
		_hud.RefreshFavoriteCards();
	}

	internal void BindBoxLibrary(WorkshopHud hud)
	{
		hud.LibraryBlueprintRenamed += SyncRenamedBlueprint;
		hud.LibraryDeletionRequested += DeleteLibraryEntries;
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
		_hud.StockWorld = _world;
		_editor = new MapEditor(_board, CellAt, () => SetMode(Mode.Inspect), RefreshLayout);
		_editor.GroupRotationChanged += steps => { _hud.SetGroupRotation(steps); RefreshPlacementCost(); };
		_view.Reset(ViewBounds.GetCenter(), _view.Zoom);
		_view.ApplyTo(_camera);
		SetMode(Mode.Inspect);
		RefreshWorld();
	}

	private void UpdateTierButtons()
	{
		_lv1Btn.Active = _boxLevel == 1;
		_lv2Btn.Active = _boxLevel == 2;
	}

	internal Rect2? TutorialOpenLibraryTarget()
	{
		if (!_interactive || !IsVisibleInTree() || IsLocked || IsLibraryOpen) return null;
		if (_hud.IsPickerOpen) return null;
		if (_mode == Mode.Build) return _hud.TutorialModeTarget(HudMode.Inspect);
		return WorkshopHud.TutorialRect(_openLibrary);
	}

	internal Rect2? TutorialFavoriteTarget() =>
		IsVisibleInTree() && IsLibraryOpen ? _library.TutorialFavoriteTarget(BlueprintManager.BuiltInTripleFurnaceId) : null;

	internal Rect2? TutorialCloseLibraryTarget() => IsVisibleInTree() && IsLibraryOpen ? _library.TutorialCloseTarget() : null;

	internal Rect2? TutorialPlaceBoxTarget()
	{
		if (!_interactive || !IsVisibleInTree() || IsLocked) return null;
		if (IsLibraryOpen) return _library.TutorialCloseTarget();
		if (_hud.IsPickerOpen) return null;
		if (_mode != Mode.Build) return _hud.TutorialModeTarget(HudMode.Build);
		if (_selected is BuildingKind kind)
		{
			if (kind is not (BuildingKind.BoxLv1 or BuildingKind.BoxLv2)) return _hud.TutorialReselectTarget;
			return PlacementTarget();
		}
		return _hud.TutorialBuildTarget(BuildingKind.BoxLv1);
	}

	private Rect2? PlacementTarget()
	{
		if (_board.PlacementDefinition is not { } definition) return null;
		var blueprint = _board.PlacementBlueprint;
		var size = definition.RotatedSize(_rotation);
		var center = new Vector2I(_world.Width / 2, _world.Height / 2);
		if (Available(center)) return CellTarget(center, size);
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
		return best is { } tile ? CellTarget(tile, size) : null;

		bool Available(Vector2I cell) => _world.At(cell) == null && _world.CanEditPlace(definition, cell, _rotation, blueprint);
	}

	private Rect2 CellTarget(Vector2I cell, Vector2I size) => _board.GetGlobalTransformWithCanvas() *
		new Rect2((Vector2)(cell * FactoryBoard.CellSize), (Vector2)(size * FactoryBoard.CellSize));

	internal Rect2? TutorialSaveTarget()
	{
		if (!_interactive || !IsVisibleInTree() || !CanEditTier(_boxLevel)) return null;
		if (IsLibraryOpen) return _library.TutorialCloseTarget();
		if (_hud.IsPickerOpen) return null;
		if (!_saveBtn.Disabled)
		{
			if (_compiledPreview is { } preview)
				foreach (var device in preview.Devices)
					if (!MachineManager.Instance.IsUnlocked(device.Layout.Kind, device.Layout.Variant))
						return WorkshopHud.TutorialRect(_hud.SessionUI?.TutorialTab(WorkspaceKind.Research));
			return _mode == Mode.Build ? _hud.TutorialModeTarget(HudMode.Inspect) : WorkshopHud.TutorialRect(_saveBtn);
		}
		if (_world.Buildings.Count > 0)
			return _mode == Mode.Build ? _hud.TutorialModeTarget(HudMode.Inspect) : WorkshopHud.TutorialScrollTarget(_firstScanError, _diagnosticsScroll);
		if (_selected != BuildingKind.Belt) return _hud.TutorialBuildTarget(BuildingKind.Belt);
		var definition = _board.PlacementDefinition!;
		var output = definition.OutputPorts[0].InWorld(Vector2I.Zero, definition.Size, _rotation, _board.PlacementMirrored);
		foreach (var port in _ports)
		{
			if (port.Facing != output.Facing) continue;
			var cell = port.Cell - output.Cell;
			var rect = _board.GetGlobalTransformWithCanvas() * new Rect2((Vector2)cell * FactoryBoard.CellSize, Vector2.One * FactoryBoard.CellSize);
			if (CellAt(rect.GetCenter()) == cell) return rect;
		}
		return null;
	}

	private void SaveCurrentBlueprint()
	{
		if (!_interactive || !IsVisibleInTree() || !CanEditTier(_boxLevel) || BlueprintManager.Instance == null) return;
		var result = BlueprintManager.Instance.SaveFromWorld(
			_editingBlueprintId,
			_nameInput.Text,
			_boxLevel,
			_world,
			out var saved, GameDataPaths.Blueprints, _admissionOverrides, _mosaicEditor.Mosaic, _library.FolderId);
		// A storage error leaves the layout valid. Keep Save available for retry.
		bool invalidLayout = result.Diagnostics.Any(issue => issue.Severity == BlueprintDiagnosticSeverity.Error);
		if (result.Ok || invalidLayout) ShowDiagnostics(result);

		if (!result.Ok || saved == null)
		{
			SetStatusMessage(invalidLayout ? _compileStatusLabel.GetMeta("save_failure").AsString() : result.Message, StyleManager.Instance.SignalCoral);
			return;
		}

		_editingBlueprintId = saved.Id;
		_hud.RefreshFavoriteCards();
		_nameInput.Text = saved.DisplayName;
		_deleteBtn.Visible = true;
		SetStatusMessage(L10n.Format(_compileStatusLabel.GetMeta("saved").AsString(), saved.DisplayName, saved.Compiled.Summary), StyleManager.Instance.SignalCyan);
		if (!ResearchManager.Instance.IsBlueprintLocked(saved))
			TutorialManager.Instance.Report(TutorialGoal.SaveBlueprint, blueprintId: saved.Id);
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
		SetStatusMessage(_compileStatusLabel.GetMeta("deleted").AsString(), StyleManager.Instance.SignalAmber);
	}

	private void RefreshDraftBoxes()
	{
		if (_world == null) return;
		bool changed = false;
		foreach (var box in _world.Buildings)
		{
			if (box.BlueprintId is not { } id) continue;
			var current = BlueprintManager.Instance.Get(id);
			if (box.Blueprint == current && box.Box?.Definition == (current?.CanInstall == true ? current.Compiled : null)) continue;
			if (!changed) _preview.Stop();
			_world.AssignBoxBlueprint(box, current);
			changed = true;
		}
		if (changed) RefreshLayout();
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady()) UpdateCompilePreview();
	}

	private void UpdateCompilePreview()
	{
		if (_world == null) return;
		RefreshInlets();
		var preview = BlueprintCompiler.Compile(_world, _boxLevel, id => BlueprintManager.Instance?.Get(id), _editingBlueprintId, _admissionOverrides);
		_compiledPreview = preview.Ok ? preview.Compiled : null;
		_nestingDepth.Text = L10n.Format("ui.nesting_depth", preview.Compiled.NestingDepth, BoxGeometry.MaxNestingDepth(_boxLevel));
		var (cost, parts) = preview.InstallationQuote;
		_installationQuote.Text = L10n.Format(_installationQuote.GetMeta("format").AsString(), WorkshopHud.PlacementCostText(cost, parts));
		ShowDiagnostics(preview);
		if (_world.Buildings.Count == 0)
			SetStatusMessage(L10n.Format(_compileStatusLabel.GetMeta("blank").AsString(), _boxLevel), StyleManager.Instance.InkSecondary);
		else if (!preview.Ok)
			SetStatusMessage(L10n.Text(_compileStatusLabel.GetMeta("invalid").AsString()), StyleManager.Instance.SignalCoral);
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
		var col = (_inletSettingsPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_inlet_settings.tscn")).Instantiate<VBoxContainer>();
		var inlet = _inlets[port]!;
		var select = _previewItemButton = col.GetNode<ItemInfo>("%PreviewSelection");
		select.SetSlotDetails(select.AccessibilityName);
		var previewPicker = select.GetNode<SearchDropdown>("SearchDropdown");
		previewPicker.BindItemGrid(id =>
		{
			inlet.SetSelectedItem(id);
			RefreshPlayback(port);
		}, previewPicker.GetMeta("clear_hint").AsString(), id => inlet.SelectedItem == id, closeOnSelect: true);
		_hud.TrackPicker(previewPicker);
		_inspectorPlayback = col.GetNode<BlueprintActionButton>("%InspectorPlayback");
		_inspectorPlayback.Pressed += () => TogglePreview(port);
		RefreshPlayback(port);
		var button = col.GetNode<TactileTabButton>("%AdmissionItems");
		var summary = col.GetNode<Label>("%AdmissionSummary");
		var admitted = col.GetNode<GridContainer>("%AdmissionIcons");
		var picker = button.GetNode<SearchDropdown>("SearchDropdown");
		picker.BindItemGrid(id =>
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
		}, picker.GetMeta("clear_hint").AsString(), id => _admissionOverrides.TryGetValue(port, out var items) && Array.IndexOf(items, id) >= 0, closeOnSelect: false);
		_hud.TrackPicker(picker);
		UpdateSummary();
		_hud.ShowInspectionPanel(col.AccessibilityName, BoxGeometry.PortLabel(_boxLevel, port), col);

		void UpdateSummary()
		{
			_admissionOverrides.TryGetValue(port, out var ids);
			summary.Text = summary.GetMeta(ids == null ? "auto" : ids.Length == 0 ? "none" : "select").AsString();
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
		_firstScanError = null;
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
			if (issue.Cells.Count == 0)
			{
				var label = (_diagnosticLabelPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_diagnostic_label.tscn")).Instantiate<Label>();
				if (error) label.ThemeTypeVariation = "ErrorLabel";
				if (error) _firstScanError ??= label;
				label.Text = L10n.Format(label.GetMeta(error ? "error" : "warning").AsString(), issue.Message);
				_diagnosticsList.AddChild(label);
				continue;
			}
			var button = (_diagnosticButtonPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_diagnostic_button.tscn")).Instantiate<Button>();
			if (error) button.ThemeTypeVariation = "ErrorButton";
			if (error) _firstScanError ??= button;
			button.Text = L10n.Format(button.GetMeta(error ? "error" : "warning").AsString(), issue.Message);
			button.Pressed += () => FocusDiagnostic(issue);
			_diagnosticsList.AddChild(button);
		}
		_diagnosticsHeading.Text = L10n.Format(_diagnosticsHeading.GetMeta("summary").AsString(), errors, warnings);
		_diagnosticsHeading.Visible = _diagnosticsScroll.Visible = result.Diagnostics.Count != 0;
	}

	private void FocusDiagnostic(BlueprintDiagnostic issue)
	{
		_view.AimAt(_board.Position + ((Vector2)issue.Cells[0] + Vector2.One * 0.5f) * FactoryBoard.CellSize);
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
		if (_view.Pan(delta, !_hud.IsPickerOpen && !IsLibraryOpen && !_nameInput.HasFocus(), ViewBounds))
			_view.ApplyTo(_camera);
		var pointer = GetViewport().GetMousePosition();
		UpdateHover(CellAt(pointer));
		if ((_selected.HasValue || _board.PlacementGroup != null) && _hover != Outside && !IsLibraryOpen)
			_hud.ShowPlacementCursorAt(pointer);
		else _hud.HidePlacementCursor();
	}

	private Rect2 ViewBounds => new(_board.Position, _board.Size - Vector2.One);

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

		if (WorkspaceCamera.TryGetZoomPointer(e, out var pointer) && !BlocksWorld(pointer))
		{
			if (_view.ZoomAt(e, pointer - GetViewportRect().GetCenter(), ViewBounds)) _view.ApplyTo(_camera);
			GetViewport().SetInputAsHandled();
			return;
		}
		if (e is InputEventMouseButton { Pressed: true } button)
		{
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
			else if (_mode == Mode.Power)
				_editor.TogglePowerAt(cell);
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
			else if (_mode == Mode.Build && _board.PlacementGroup == null && _world.At(cell) is { } existing)
			{
				SetMode(Mode.Inspect);
				Inspect(existing);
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
			case Key.P:
				SetMode(_mode == Mode.Power ? Mode.Inspect : Mode.Power);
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
		bool enteringBuild = mode == Mode.Build && _mode != mode;
		_editor.Clear();
		_mode = mode;
		_panel.Visible = mode != Mode.Build && !IsLocked;
		foreach (var inlet in _inlets)
			if (inlet != null) inlet.Visible = mode == Mode.Inspect;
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
		if (enteringBuild && TutorialManager.Instance.CurrentGoal == TutorialGoal.PlaceBox)
			_hud.ShowTutorialBuildCategory(BuildingKind.BoxLv1);
	}

	private void Inspect(PlacedBuilding? building)
	{
		_inspectedInlet = null;
		_previewItemButton = null;
		_inspectorPlayback = null;
		_inspected = _board.Inspected = building;
		_hud.SetInspection(building, _world.WarehouseInputMask(building));
	}

	private bool Place(BuildingKind kind, Vector2I cell)
	{
		var layout = new BlueprintBuildingData { Kind = kind, Rotation = _rotation,
			Variant = _board.PlacementVariant, Mirrored = _board.PlacementMirrored, BlueprintId = _board.PlacementBlueprintId };
		if (!_world.EditPlace(layout, cell)) return false;
		RefreshLayout();
		if (_world.At(cell) is { Definition.IsBox: true })
			TutorialManager.Instance.Report(TutorialGoal.PlaceBox, cell);
		else if (_world.At(cell) is { Kind: BuildingKind.Splitter })
			TutorialManager.Instance.Trigger(TutorialManager.BuildingVariants);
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
}
