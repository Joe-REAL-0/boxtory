#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public enum HudMode { Inspect, Build, Demolish }

/// <summary>
/// Floating Workshop HUD; the shared header lives in GlobalSessionUI.
/// B. Build Dock (single horizontal card strip above an independent bottom-edge category bar)
/// C. Placement Strip (center-bottom compact 36px tactical bar when a building is selected for placement)
/// D. Contextual Inspector (top-right, at least 264px wide, expands for processing readouts)
/// E. Bottom-Right Telemetry & Keybind Legend (cursor readout, play time and pause keycap above the tactile micro-keycaps)
/// </summary>
public partial class WorkshopHud : Control
{
	public event Action<BuildingKind>? BuildSelected;
	internal event Action<BoxBlueprint>? FavoriteBlueprintSelected;
	public event Action<HudMode>? ModeRequested;
	public event Action? CancelRequested;
	public event Action? WorkbenchRequested;
	public event Action<PlacedBuilding, BoxBlueprint?>? BoxBlueprintSelected;
	public event Action? MenuRequested;
	public event Action? PauseToggleRequested;
	internal event Action? ConfigurationChanged;
	internal event Action? HudModeChanged;

	private const int CardGap = 14;
	private const int VisibleCardCount = 7;
	private const int BlueprintCategory = 4;

	private static readonly (string Label, BuildingKind[] Kinds)[] Categories =
	{
		("资源", [BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource, BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource, BuildingKind.Market, BuildingKind.Buyer]),
		("生产", [BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2]),
		("物流", [BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Warehouse, BuildingKind.Packer, BuildingKind.Unpacker, BuildingKind.Uploader]),
		("科研", [BuildingKind.ResearchLab]),
		("蓝图", [])
	};
	private static readonly string[] RotationNames = { "朝右 →", "朝下 ↓", "朝左 ←", "朝上 ↑" };
	private static string FacingLabel(int rotation, bool mirrored) => L10n.Format(mirrored ? "{0} · 镜像" : "{0} · 未镜像",
		L10n.Text(RotationNames[(rotation + (mirrored ? 2 : 0)) & 3]));

	private readonly List<BuildCard> _cards = new();
	private readonly List<TactileTabButton> _categoryButtons = new();
	private readonly List<Node> _inspectorDynamic = new();

	internal GlobalSessionUI? SessionUI { get; set; }
	internal HudMode Mode => _mode;

	private Label _playTimeLabel = null!;
	private KeycapActionChip _pauseKeyChip = null!;
	private Label _cursorCoordLabel = null!;
	private Label _cursorTargetLabel = null!;

	// Module B: Floating Build Dock
	private VBoxContainer _buildDockAnchor = null!;
	private ChamferPanelContainer _cardPanel = null!;
	private ChamferPanelContainer _categoryPanel = null!;
	private ScrollContainer _cardScroll = null!;
	private HBoxContainer _cardRow = null!;

	// Module C: Placement Strip
	private HBoxContainer _placementStripAnchor = null!;
	private ChamferPanelContainer _placementStrip = null!;
	private KeycapActionChip _variantChip = null!;
	private PanelContainer _placementCostPanel = null!;
	private Label _placementFunds = null!, _placementFacing = null!;
	private ConstructionMaterials _placementMaterials = null!;
	private (Credits Cost, bool Affordable)? _displayedFunds;
	private (BuildingDefinition? Definition, int Rotation, bool Mirrored) _selection;
	private int? _groupRotation;
	private (Vector2I? Coordinate, PlacedBuilding? Building, int Total) _cursor;

	// Module D: Contextual Inspector
	private HBoxContainer _inspectorAnchor = null!;
	private ChamferPanelContainer _inspector = null!;
	private InspectorSubPanel _subInfo = null!;
	private VBoxContainer _inspectorContent = null!;
	private ScrollContainer _inspectorScroll = null!;
	private VBoxContainer _inspectorBody = null!;
	private Label _inspectTitle = null!;
	private Label _inspectStatusText = null!;
	private StatusDotControl _inspectStatusDot = null!;
	private SearchDropdown? _openPicker;
	private BlueprintLibraryWindow? _boxBrowser;
	private Label _notice = null!;
	private Tween? _noticeTimer;
	private Func<string>? _noticeMessage;
	private Action? _refreshWarnings;
	private Action? _refreshInspectorLabels;
	internal FactoryWorld? StockWorld { get; set; }
	internal event Action? StockChanged;
	public bool IsPickerOpen => _openPicker != null || _boxBrowser?.Visible == true;
	private InspectorStockView? _stockView;
	private Label? _stockHeading;
	private ProductionStockView? _productionView;
	private int _inspectionData = -1, _inspectionCapacity = -1;
	private BoxPortInspector? _boxPortInspector;
	private WarehouseView? _warehouseView;
	private SplitterView? _splitterView;
	private UploaderTargetPicker? _uploaderTargetPicker;
	private int _warehouseInputMask;

	// Module E: Bottom-Right Telemetry & Keybind Legend
	private VBoxContainer _bottomRightAnchor = null!;
	private ChamferPanelContainer _telemetryPanel = null!;
	private HBoxContainer _keybindLegend = null!;
	private KeycapActionChip _buildKeyChip = null!;
	private KeycapActionChip _demolishKeyChip = null!;
	private KeycapActionChip _returnKeyChip = null!;
	private KeycapActionChip _menuKeyChip = null!;

	// State
	private HudMode _mode = HudMode.Inspect;
	private BuildingKind? _selectedKind;
	private int _category;
	private Credits _money = -1;
	private PlacedBuilding? _inspected;
	private string? _inspectedRecipeId;
	private BoxBlueprint? _inspectedBlueprint;
	private CompiledBoxData? _inspectedCompiledBox;
	private BoxRuntime? _inspectedBox;
	private bool _boxBlueprintOptionsDirty;
	private bool _freeBuildMode;
	private HBoxContainer _engineRow = null!;
	private Label _engineUsage = null!;
	private readonly Button[] _discardEngine = new Button[2];
	private (int Usage, EngineStock Stock)? _displayedEngines;
	public Func<BoxBlueprint, bool>? BlueprintFilter { get; set; }
	private long _lastPlayTimeSeconds = -1;
	private bool _timePaused;
	private int _catalogUnlockCount = -1;

	public bool FreeBuildMode
	{
		get => _freeBuildMode;
		set
		{
			_freeBuildMode = value;
			RefreshCardAffordability();
		}
	}
	private Tween? _dockTween;
	private Tween? _stripTween;
	private Tween? _inspectorTween;

	public Vector2 WorkspaceCenter => Size * 0.5f;

	public override void _EnterTree()
	{
		GameManager.Instance.SettingsChanged += RefreshProductionLight;
		BlueprintManager.Instance.BlueprintsChanged += RefreshFavoriteCards;
		RefreshFavoriteCards();
	}

	public override void _ExitTree()
	{
		GameManager.Instance.SettingsChanged -= RefreshProductionLight;
		BlueprintManager.Instance.BlueprintsChanged -= RefreshFavoriteCards;
	}

	internal void RefreshFavoriteCards()
	{
		if (_cardRow == null) return;
		if (_category < 0 || _category == BlueprintCategory) RebuildCategoryCards();
		else _categoryButtons[BlueprintCategory].SetDisabledState(!HasFavoriteBlueprint(BlueprintManager.Instance.GetAll()));
	}

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		Theme = new Theme
		{
			DefaultFont = StyleManager.Instance.UiFont,
			DefaultFontSize = StyleManager.Instance.SizeBodyMeta
		};

		BuildEngineInventory();
		BuildFloatingDock();
		BuildPlacementStrip();
		BuildContextualInspector();
		BuildKeybindLegend();
		_bottomRightAnchor.ItemRectChanged += FitInspector;
		_inspector.MinimumSizeChanged += FitInspector;
		_inspectorBody.MinimumSizeChanged += FitInspector;
		var style = StyleManager.Instance;
		BuildPlacementCursor();
		_notice = MakeLabel("", style.UiBoldFont, style.SizeBodyMeta, style.SignalCyan);
		_notice.Name = "WorkshopNotice";
		_notice.MouseFilter = MouseFilterEnum.Ignore;
		_notice.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 12, 5));
		AddChild(_notice);
		_notice.Hide();

		SetEconomy(GameManager.Instance.Funds);
		SetPlayTime(GameManager.Instance.PlayTimeTicks);
		SetTimePaused(GameManager.Instance.IsPaused);
		SetCursorTelemetry(null, null, 0);
		SetHudMode(HudMode.Inspect, animate: false);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		_displayedEngines = null;
		RefreshEngineUsage();
		SetCursorTelemetry(_cursor.Coordinate, _cursor.Building, _cursor.Total);
		if (_groupRotation.HasValue) SetGroupRotation(_groupRotation);
		else if (_selectedKind.HasValue && _selection.Definition != null) SetSelection(_selection.Definition, _selection.Rotation, _selection.Mirrored);
		if (_inspected is { } building)
		{
			SetInspectorTitle(building);
			_refreshInspectorLabels?.Invoke();
			UpdateInspectionReadouts(building);
		}
		if (_notice.Visible) SetNoticeText(_noticeMessage?.Invoke() ?? _notice.Text);
		_refreshWarnings?.Invoke();
	}

	// -------------------------------------------------------------------------
	// Public API (compatible with Workshop.cs + richer semantic entrypoints)
	// -------------------------------------------------------------------------

	public void SetHudMode(HudMode mode, bool animate = true)
	{
		bool changed = _mode != mode;
		_mode = mode;

		if (mode != HudMode.Build)
			_selectedKind = null;
		if (mode != HudMode.Inspect)
			SetInspection(null, 0);

		_buildKeyChip.ActiveAccent = mode == HudMode.Build ? StyleManager.Instance.SignalCyan : null;
		_demolishKeyChip.ActiveAccent = mode == HudMode.Demolish ? StyleManager.Instance.SignalCoral : null;
		_returnKeyChip.Visible = mode == HudMode.Demolish;

		UpdateBottomModules(animate && changed, userInitiated: animate && changed);
		if (changed) HudModeChanged?.Invoke();
	}

	public void SetBuildMode(bool enabled) =>
		SetHudMode(enabled ? HudMode.Build : HudMode.Inspect);

	public void SetDemolishMode(bool enabled) =>
		SetHudMode(enabled ? HudMode.Demolish : HudMode.Inspect);

	internal void SetSelection(BuildingDefinition? definition, int rotationSteps = 0, bool mirrored = false, bool userInitiated = false)
	{
		_selection = (definition, rotationSteps, mirrored);
		_groupRotation = null;
		bool changed = _selectedKind != definition?.Kind;
		_selectedKind = definition?.Kind;

		if (definition != null)
		{
			bool cornerLayout = BuildingDefinition.HasCornerLayout(definition.Kind);
			_variantChip.Visible = MachineManager.Instance.DemoVariantCount(definition.Kind) > 1;
			_variantChip.ActionText = cornerLayout ? "换走向" : definition.Kind == BuildingKind.Crossing ? "换线" : "换规格";
			string facing;
			if (cornerLayout && definition.InputPorts.Count == 1 && definition.OutputPorts.Count == 1)
			{
				var input = definition.InputPorts[0].InWorld(Vector2I.Zero, definition.Size, rotationSteps, mirrored);
				var output = definition.OutputPorts[0].InWorld(Vector2I.Zero, definition.Size, rotationSteps, mirrored);
				facing = L10n.Format("{0}进{1}出 · {2}", PortSide(input.Facing), PortSide(output.Facing), L10n.Text(mirrored ? "镜像" : "未镜像"));
			}
			else facing = FacingLabel(rotationSteps, mirrored);
			_placementFacing.Text = definition.SourceItemId != null && definition.InitialItems.Count > 0
				? L10n.Format("（{0} 件） · {1}", definition.InitialItems[0].Amount, facing) : facing;
			_placementFacing.ResetSize();
		}
		else HidePlacementCursor();

		UpdateBottomModules(animate: changed, userInitiated: userInitiated);
	}

	public void SelectSlotIndex(int zeroBasedIndex)
	{
		if (_mode != HudMode.Build || _selectedKind.HasValue) return;
		if ((uint)zeroBasedIndex < (uint)_cards.Count)
			SelectCard(_cards[zeroBasedIndex]);
	}

	private void BuildPlacementCursor()
	{
		var style = StyleManager.Instance;
		var panelStyle = style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 6, 2);
		_placementCostPanel = new PanelContainer { Name = "PlacementCost", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
		_placementCostPanel.AddThemeStyleboxOverride("panel", panelStyle);
		var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
		_placementCostPanel.AddChild(row);
		_placementMaterials = new ConstructionMaterials();
		row.AddChild(_placementMaterials);
		_placementFunds = MakeLabel("", style.MonoBoldFont, style.SizeBodyMeta, style.SignalAmber);
		_placementFunds.Name = "PlacementFunds";
		row.AddChild(_placementFunds);
		AddChild(_placementCostPanel);
		_placementFacing = MakeLabel("", style.UiFont, style.SizeBodyMeta, style.InkPrimary);
		_placementFacing.Name = "PlacementFacing";
		_placementFacing.AddThemeStyleboxOverride("normal", panelStyle);
		_placementFacing.Hide();
		AddChild(_placementFacing);
	}

	internal void SetGroupRotation(int? steps)
	{
		_groupRotation = steps;
		if (!steps.HasValue) { HidePlacementCursor(); return; }
		_placementFacing.Text = L10n.Format("建筑组 · {0}°　[R] 旋转", steps.Value * 90);
		_placementFacing.ResetSize();
	}

	internal void SetPlacementCost(Credits cost, InstallationParts parts)
	{
		bool affordable = _freeBuildMode || FactoryWorld.CanAffordPlacement(_money, cost);
		_placementMaterials.Display(parts, _freeBuildMode ? parts : StockWorld?.AvailableParts ?? default);
		if (_displayedFunds != (cost, affordable))
		{
			_displayedFunds = (cost, affordable);
			_placementFunds.Text = _freeBuildMode ? "工作台免费" : $"¥{cost}";
			_placementFunds.AddThemeColorOverride("font_color", affordable ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCoral);
		}
		_placementCostPanel.ResetSize();
	}

	private static string EngineCostText(EngineStock engines) => engines switch
	{
		{ Level1: 0 } => L10n.Format("引擎 II ×{0}", engines.Level2),
		{ Level2: 0 } => L10n.Format("引擎 I ×{0}", engines.Level1),
		_ => L10n.Format("引擎 I ×{0} / II ×{1}", engines.Level1, engines.Level2),
	};

	internal static string PartsCostText(InstallationParts parts)
	{
		if (parts.SmallEngines == 0) return parts.Engines.Total == 0 ? "" : EngineCostText(parts.Engines);
		string small = L10n.Format("小型折叠引擎 ×{0}", parts.SmallEngines);
		return parts.Engines.Total == 0 ? small : $"{EngineCostText(parts.Engines)} + {small}";
	}

	internal static string PlacementCostText(Credits cost, InstallationParts parts) =>
		parts.IsEmpty ? $"¥{cost}" : $"¥{cost} + {PartsCostText(parts)}";

	private void UpdateCardResources(BuildCard card, InstallationParts available) => card.SetResources(
		_freeBuildMode || FactoryWorld.CanAffordPlacement(_money, card.PlacementPrice),
		_freeBuildMode ? card.RequiredParts : available);

	private void RefreshCardAffordability()
	{
		var available = StockWorld?.AvailableParts ?? default;
		foreach (var card in _cards) UpdateCardResources(card, available);
	}

	internal void RefreshEngineUsage()
	{
		_engineRow.Visible = StockWorld is { FreeBuild: false } stockWorld &&
			(ItemManager.Instance.IsUnlocked(FoldingEngines.Level1Id) || stockWorld.UploadedEngines.Total != 0);
		if (!_engineRow.Visible || StockWorld is not { } world) return;
		var stock = world.AvailableEngines;
		var usage = world.EngineUsage;
		if (_displayedEngines == (usage, stock)) return;
		_displayedEngines = (usage, stock);
		_engineUsage.Text = L10n.Format("折叠引擎 {0}/{1}", usage, FoldingEngines.Capacity);
		for (int i = 0; i < _discardEngine.Length; i++)
		{
			int available = i == 0 ? stock.Level1 : stock.Level2;
			_discardEngine[i].Text = L10n.Format("{0} {1} · 废弃", i == 0 ? "I" : "II", available);
			_discardEngine[i].Disabled = available == 0;
		}
	}

	internal void ShowPlacementCursorAt(Vector2 viewportPointer)
	{
		var pointer = GetGlobalTransformWithCanvas().AffineInverse() * viewportPointer;
		_placementCostPanel.Show();
		_placementFacing.Show();
		var costSize = _placementCostPanel.Size;
		var facingSize = _placementFacing.Size;
		float width = Mathf.Max(costSize.X, facingSize.X);
		float x = pointer.X + 14 + width > Size.X ? pointer.X - width - 14 : pointer.X + 14;
		// Keep both readouts on the same side and separated even at viewport corners.
		x = Mathf.Clamp(x, 0, Mathf.Max(0, Size.X - width));
		float costY = Mathf.Clamp(pointer.Y - costSize.Y - 8, 0, Mathf.Max(0, Size.Y - costSize.Y - facingSize.Y - 4));
		float facingY = Mathf.Clamp(pointer.Y + 8, costY + costSize.Y + 4, Size.Y - facingSize.Y);
		_placementCostPanel.Position = new Vector2(x, costY).Round();
		_placementFacing.Position = new Vector2(x, facingY).Round();
	}

	internal void HidePlacementCursor()
	{
		_placementCostPanel.Hide();
		_placementFacing.Hide();
	}

	internal void SetEconomy(Credits money)
	{
		_money = money;
		if (!_freeBuildMode && _catalogUnlockCount != ResearchManager.Instance.UnlockCount) RebuildCategoryCards();
		RefreshCardAffordability();
	}


	internal void SetCursorTelemetry(Vector2I? coordinate, PlacedBuilding? building, int totalBuildings)
	{
		_cursor = (coordinate, building, totalBuildings);
		if (coordinate is { } position)
		{
			_cursorCoordLabel.Text = position.ToString();
			_cursorCoordLabel.Visible = true;
			_cursorTargetLabel.Text = $"· {building?.Definition.Name ?? L10n.Text("空地")}";
			_cursorTargetLabel.AddThemeColorOverride(
				"font_color",
				building != null ? StyleManager.Instance.InkPrimary : StyleManager.Instance.InkSecondary);
		}
		else
		{
			_cursorCoordLabel.Visible = false;
			_cursorTargetLabel.Text = L10n.Format("设备 {0}", totalBuildings);
			_cursorTargetLabel.AddThemeColorOverride("font_color", StyleManager.Instance.InkSecondary);
		}
	}

	public void SetPlayTime(long playTimeTicks)
	{
		long seconds = playTimeTicks / BuildingManager.TicksPerSecond;
		if (seconds == _lastPlayTimeSeconds) return;
		_lastPlayTimeSeconds = seconds;
		RefreshTimeReadout();
	}

	public void SetTimePaused(bool paused)
	{
		_timePaused = paused;
		if (_pauseKeyChip != null)
		{
			_pauseKeyChip.ActionText = paused ? "已暂停" : "暂停";
			_pauseKeyChip.ActiveAccent = paused ? StyleManager.Instance.SignalAmber : null;
		}
		RefreshTimeReadout();
	}

	private void RefreshTimeReadout()
	{
		if (_playTimeLabel == null) return;
		long seconds = _lastPlayTimeSeconds;
		_playTimeLabel.Text = $"{(_timePaused ? "⏸" : "⏱")} {seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
		_playTimeLabel.AddThemeColorOverride(
			"font_color",
			_timePaused ? StyleManager.Instance.SignalAmber : StyleManager.Instance.InkSecondary);
	}


	internal void ShowNotice(Func<string> message)
	{
		ShowNotice(message());
		_noticeMessage = message;
	}

	internal void ShowNotice(string text)
	{
		_noticeTimer?.Kill();
		_noticeMessage = null;
		SetNoticeText(text);
		_notice.Show();
		_noticeTimer = CreateTween();
		_noticeTimer.TweenInterval(4);
		_noticeTimer.TweenCallback(Callable.From(() => { _notice.Hide(); _noticeMessage = null; }));
	}

	private void SetNoticeText(string text)
	{
		_notice.Text = text;
		_notice.ResetSize();
		_notice.Position = new Vector2((Size.X - _notice.Size.X) * 0.5f, Size.Y - 84).Round();
	}

	internal void InvalidateBoxBlueprintOptions() => _boxBlueprintOptionsDirty = _inspected?.Definition.IsBox == true;

	public void SetInspection(PlacedBuilding? building, int warehouseInputMask, bool userInitiated = false)
	{
		if (_mode != HudMode.Inspect) building = null;
		_warehouseInputMask = warehouseInputMask;

		if (_inspected == building)
		{
			if (building == null)
			{
				HideAnchorFast(_inspectorAnchor, ref _inspectorTween);
				return;
			}
			UpdateInspectionReadouts(building);
			return;
		}

		_openPicker?.Close(restoreFocus: false);
		_boxBrowser?.Close();
		bool wasVisible = _inspectorAnchor.Visible;
		_inspected = building;

		if (building == null)
		{
			ClearInspectorContent();
			HideAnchorFast(_inspectorAnchor, ref _inspectorTween);
			return;
		}

		RebuildInspectorContent(building);
		FitInspector();
		if (userInitiated) SoundTriggers.Pulse(SoundCue.PanelOpen);
		if (!wasVisible)
			AnimateAnchorIn(_inspectorAnchor, ref _inspectorTween, -280f, GlobalSessionUI.HeaderHeight + 4f, -16f, GlobalSessionUI.HeaderHeight + 4f, new Vector2(8f, 0f));
	}

	internal void ShowInspectionPanel(string title, string badge, Control settings)
	{
		SetInspection(null, 0);
		ClearInspectorContent();
		_inspectTitle.Text = title;
		_inspectTitle.TooltipText = "";
		_inspectStatusText.Text = badge;
		_inspectStatusText.Show();
		_inspectStatusDot.Hide();
		_inspectorBody.AddChild(settings);
		_inspectorDynamic.Add(settings);
		FitInspector();
		AnimateAnchorIn(_inspectorAnchor, ref _inspectorTween, -280f, GlobalSessionUI.HeaderHeight + 4f, -16f, GlobalSessionUI.HeaderHeight + 4f, new Vector2(8f, 0f));
	}

	internal void SetInspectionPanelTitle(string title) => _inspectTitle.Text = title;

	public bool BlocksWorld(Vector2 viewportPosition) =>
		IsVisibleInTree() &&
		ContainsPoint(this, viewportPosition) &&
		(IsPickerOpen || SessionUI?.BlocksWorld(viewportPosition) == true ||
		 ContainsPoint(_engineRow, viewportPosition) ||
		 ContainsPoint(_cardPanel, viewportPosition) || ContainsPoint(_categoryPanel, viewportPosition) ||
		 (_placementStripAnchor.Visible && ContainsPoint(_placementStrip, viewportPosition)) ||
		 ContainsPoint(_inspector, viewportPosition) || ContainsPoint(_subInfo, viewportPosition) ||
		 ContainsPoint(_bottomRightAnchor, viewportPosition));

	private void BuildEngineInventory()
	{
		_engineRow = new HBoxContainer
		{
			Name = "EngineInventory", Visible = false,
			AnchorLeft = 1f, AnchorRight = 1f, OffsetLeft = -16f, OffsetRight = -16f,
			OffsetTop = 12f, GrowHorizontal = GrowDirection.Begin
		};
		AddChild(_engineRow);
		_engineUsage = MakeLabel("", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		_engineUsage.Name = "EngineUsage";
		_engineRow.AddChild(_engineUsage);
		for (int i = 0; i < _discardEngine.Length; i++)
		{
			int level = i + 1;
			var discard = new Button { Name = $"DiscardEngine{level}", FocusMode = FocusModeEnum.None,
				TooltipText = "永久废弃一个可用于建造的引擎，不返还物料或信用点。" };
			discard.Pressed += () =>
			{
				if (StockWorld?.TryDiscardEngine(level) == true) ConfigurationChanged?.Invoke();
			};
			_discardEngine[i] = discard;
			_engineRow.AddChild(discard);
		}
	}

	// -------------------------------------------------------------------------
	// Module B: Floating Build Dock
	// -------------------------------------------------------------------------

	private void BuildFloatingDock()
	{
		_buildDockAnchor = new VBoxContainer
		{
			Name = "FloatingBuildDockAnchor",
			Alignment = BoxContainer.AlignmentMode.End,
			Visible = false,
			AnchorRight = 1f,
			AnchorBottom = 1f,
			OffsetLeft = 16f,
			OffsetRight = -16f,
			MouseFilter = MouseFilterEnum.Ignore
		};
		_buildDockAnchor.AddThemeConstantOverride("separation", 8);
		AddChild(_buildDockAnchor);

		_cardPanel = new ChamferPanelContainer
		{
			Name = "BuildCardStrip",
			SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Stop
		};
		_buildDockAnchor.AddChild(_cardPanel);
		var cardMargin = MakeMargin(12, 8, 12, 8);
		_cardPanel.AddChild(cardMargin);
		var carousel = new VBoxContainer();
		carousel.AddThemeConstantOverride("separation", 6);
		cardMargin.AddChild(carousel);
		carousel.AddChild(MakeLabel("设备目录", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary));
		_cardScroll = new ScrollContainer
		{
			Name = "CardScroll",
			HorizontalScrollMode = ScrollContainer.ScrollMode.MaximizeFirst,
			CustomMaximumSize = new Vector2(VisibleCardCount * BuildCard.CardWidth + (VisibleCardCount - 1) * CardGap, -1),
			VerticalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		carousel.AddChild(_cardScroll);
		_cardRow = new HBoxContainer
		{
			Name = "BuildCards",
			Alignment = BoxContainer.AlignmentMode.Center,
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		_cardRow.AddThemeConstantOverride("separation", CardGap);
		_cardScroll.AddChild(_cardRow);

		_categoryPanel = new ChamferPanelContainer
		{
			Name = "BuildCategoryBar",
			SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Stop
		};
		_buildDockAnchor.AddChild(_categoryPanel);
		var tabMargin = MakeMargin(8, 6, 8, 6);
		_categoryPanel.AddChild(tabMargin);
		var tabRow = new HBoxContainer();
		tabRow.AddThemeConstantOverride("separation", 6);
		tabMargin.AddChild(tabRow);

		for (int i = 0; i < Categories.Length; i++)
		{
			int cat = i;
			var tab = new TactileTabButton
			{
				Name = "Category" + i,
				LabelText = Categories[i].Label
			};
			tab.Pressed += () => SelectCategory(cat);
			tabRow.AddChild(tab);
			_categoryButtons.Add(tab);
		}

		var spacer = new Control { CustomMinimumSize = new Vector2(12, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
		tabRow.AddChild(spacer);

		var exitHint = new KeycapActionChip("RMB", "退出", clickable: true);
		exitHint.Clicked += () => CancelRequested?.Invoke();
		tabRow.AddChild(exitHint);
	}

	// -------------------------------------------------------------------------
	// Module C: Placement Tactical Strip
	// -------------------------------------------------------------------------

	private void BuildPlacementStrip()
	{
		_placementStripAnchor = new HBoxContainer
		{
			Name = "PlacementStripAnchor",
			Alignment = BoxContainer.AlignmentMode.Center,
			Visible = false,
			AnchorLeft = 0f,
			AnchorRight = 1f,
			AnchorTop = 1f,
			AnchorBottom = 1f,
			OffsetTop = -16f,
			OffsetBottom = -16f,
			GrowVertical = GrowDirection.Begin,
			MouseFilter = MouseFilterEnum.Ignore
		};
		AddChild(_placementStripAnchor);

		_placementStrip = new ChamferPanelContainer
		{
			Name = "PlacementStrip",
			Cut = 8f,
			AllCorners = true,
			AccentSpine = StyleManager.Instance.SignalCyan,
			CustomMinimumSize = new Vector2(0, 36),
			SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
			SizeFlagsVertical = SizeFlags.ShrinkEnd,
			MouseFilter = MouseFilterEnum.Stop
		};
		_placementStripAnchor.AddChild(_placementStrip);

		var margin = MakeMargin(12, 5, 12, 5);
		_placementStrip.AddChild(margin);

		var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
		row.AddThemeConstantOverride("separation", 10);
		margin.AddChild(row);

		row.AddChild(new KeycapActionChip("LMB", "放置", clickable: false));
		row.AddChild(new KeycapActionChip("R", "旋转", clickable: false));
		row.AddChild(new KeycapActionChip("F", "镜像", clickable: false));
		_variantChip = new KeycapActionChip("Tab", "换线", clickable: false) { Visible = false };
		row.AddChild(_variantChip);

		var reselectChip = new KeycapActionChip("RMB", "重选", clickable: true);
		reselectChip.Clicked += () => CancelRequested?.Invoke();
		row.AddChild(reselectChip);
	}

	// -------------------------------------------------------------------------
	// Module D: Contextual Inspector
	// -------------------------------------------------------------------------

	private void BuildContextualInspector()
	{
		_inspectorAnchor = new HBoxContainer
		{
			Name = "BuildingInspectorAnchor",
			Alignment = BoxContainer.AlignmentMode.End,
			Visible = false,
			AnchorLeft = 1f,
			AnchorRight = 1f,
			AnchorTop = 0f,
			AnchorBottom = 0f,
			OffsetLeft = -280f,
			OffsetRight = -16f,
			OffsetTop = GlobalSessionUI.HeaderHeight + 4f,
			OffsetBottom = GlobalSessionUI.HeaderHeight + 4f,
			GrowHorizontal = GrowDirection.Begin,
			GrowVertical = GrowDirection.End,
			MouseFilter = MouseFilterEnum.Ignore
		};
		AddChild(_inspectorAnchor);
		_inspectorAnchor.AddThemeConstantOverride("separation", 8);
		_subInfo = new InspectorSubPanel();
		_inspectorAnchor.AddChild(_subInfo);

		_inspector = new ChamferPanelContainer
		{
			Name = "BuildingInspector",
			Cut = 8f,
			AllCorners = false,
			AccentSpine = StyleManager.Instance.SignalCyan,
			CustomMinimumSize = new Vector2(264, 0),
			SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
			SizeFlagsVertical = SizeFlags.ShrinkBegin,
			MouseFilter = MouseFilterEnum.Stop
		};
		_inspectorAnchor.AddChild(_inspector);

		var margin = MakeMargin(14, 10, 12, 12);
		_inspector.AddChild(margin);

		_inspectorContent = new VBoxContainer
		{
			Name = "InspectorContent",
			SizeFlagsVertical = SizeFlags.ShrinkBegin
		};
		_inspectorContent.AddThemeConstantOverride("separation", 8);
		margin.AddChild(_inspectorContent);

		_inspectorContent.AddChild(MakeLabel("设备检查", StyleManager.Instance.UiFont, StyleManager.Instance.SizeMicroTag, StyleManager.Instance.InkSecondary));
		var headerRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Begin };
		headerRow.AddThemeConstantOverride("separation", 8);
		_inspectorContent.AddChild(headerRow);

		_inspectTitle = MakeLabel("设备检查器", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeTitlePanel, StyleManager.Instance.InkPrimary);
		_inspectTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		headerRow.AddChild(_inspectTitle);

		_inspectStatusText = MakeLabel("", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		headerRow.AddChild(_inspectStatusText);

		_inspectStatusDot = new StatusDotControl();
		headerRow.AddChild(_inspectStatusDot);

		_inspectorContent.AddChild(MakeHorizontalDivider());
		_inspectorScroll = new ScrollContainer
		{
			Name = "InspectorScroll",
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			CustomMinimumSize = new Vector2(236, 0),
			MouseForcePassScrollEvents = false
		};
		_inspectorContent.AddChild(_inspectorScroll);
		_inspectorBody = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_inspectorBody.AddThemeConstantOverride("separation", 8);
		_inspectorScroll.AddChild(_inspectorBody);
	}

	private void FitInspector()
	{
		const float panelGap = 8f;
		float fixedHeight = _inspector.GetCombinedMinimumSize().Y - _inspectorScroll.GetCombinedMinimumSize().Y;
		float available = Mathf.Max(0, _bottomRightAnchor.Position.Y - panelGap - _inspectorAnchor.Position.Y - fixedHeight);
		var size = _inspectorBody.GetCombinedMinimumSize();
		// Reserve a gutter when the body overflows so the scrollbar cannot cover slots.
		float gutter = size.Y > available ? _inspectorScroll.GetVScrollBar().GetCombinedMinimumSize().X + 4 : 0;
		var minimum = new Vector2(Mathf.Max(236, size.X + gutter), Mathf.Min(size.Y, available));
		if (_inspectorScroll.CustomMinimumSize != minimum)
		{
			_inspectorScroll.CustomMinimumSize = minimum;
			_inspector.ResetSize();
		}
		if (_boxPortInspector != null)
		{
			var frame = _subInfo.GetThemeStylebox("panel").GetMinimumSize();
			float width = Size.X - 32 - _inspector.GetCombinedMinimumSize().X - _inspectorAnchor.GetThemeConstant("separation") - frame.X;
			float height = Size.Y - GlobalSessionUI.HeaderHeight - 20 - _subInfo.GetTabBar().GetCombinedMinimumSize().Y - frame.Y;
			_boxPortInspector.FitGraphPage(Mathf.Clamp(width, 1, 480), height);
		}
	}

	private void ClearInspectorContent()
	{
		_refreshInspectorLabels = null;
		_subInfo.ClearPages();
		foreach (var node in _inspectorDynamic)
		{
			node.GetParent().RemoveChild(node);
			node.QueueFree();
		}
		_inspectorDynamic.Clear();
		_inspectorScroll.ScrollVertical = 0;
		_stockView = null;
		_stockHeading = null;
		_productionView = null;
		_boxPortInspector = null;
		_warehouseView = null;
		_splitterView = null;
		_uploaderTargetPicker = null;
	}

	private void SetInspectorTitle(PlacedBuilding building)
	{
		_inspectTitle.Text = building.Definition.Name;
		_inspectTitle.TooltipText = building.Kind == BuildingKind.Belt ? "" : building.Definition.HoverDescription;
	}

	private void RebuildInspectorContent(PlacedBuilding building)
	{
		ItemInfo.StockInteraction? interact = !_freeBuildMode && StockWorld is { FreeBuild: false } ? InteractWithStock : null;
		SetInspectorTitle(building);
		RefreshProductionLight();
		ClearInspectorContent();

		_inspectedRecipeId = building.SelectedRecipeId;
		_inspectedBlueprint = building.Blueprint;
		_inspectedCompiledBox = building.CompiledBox;
		_inspectedBox = building.Box;
		_boxBlueprintOptionsDirty = false;

		if (building.Definition.RequiresRecipeSelection)
		{
			var selector = CreateMachineRecipeSelector(building);
			_inspectorBody.AddChild(selector);
			_inspectorDynamic.Add(selector);
			if (_inspectedRecipeId == null) return;
		}
		else if (building.Kind == BuildingKind.Buyer)
		{
			var selector = CreatePurchaseSelector(building);
			_inspectorBody.AddChild(selector);
			_inspectorDynamic.Add(selector);
		}

		if (building.Kind == BuildingKind.Uploader)
		{
			// A blueprint configures destinations in the player's real backpack, not in the preview world.
			var inventory = (_freeBuildMode ? GameManager.Instance.ActiveWorld : StockWorld)?.Inventory;
			_uploaderTargetPicker = new UploaderTargetPicker(building.Machine!, inventory, () => ConfigurationChanged?.Invoke());
			_inspectorBody.AddChild(_uploaderTargetPicker);
			_inspectorDynamic.Add(_uploaderTargetPicker);
		}

		if (building.Definition.IsBox && building.Blueprint != null)
		{
			_boxPortInspector = new BoxPortInspector(building, interact, _subInfo);
			_productionView = _boxPortInspector.Production;
			_inspectorBody.AddChild(_boxPortInspector);
			_inspectorDynamic.Add(_boxPortInspector);
			_boxPortInspector.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			BuildBoxBlueprintSelector(building);
			return;
		}

		if (!building.Definition.RequiresRecipeSelection && building.ProcessingCores.Length <= 1 && building.Kind != BuildingKind.Splitter)
		{
			_stockHeading = MakeLabel(StockHeading(building), StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
			_stockHeading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			_inspectorBody.AddChild(_stockHeading);
			_inspectorDynamic.Add(_stockHeading);
		}
		if (building.Definition.SourceItemId != null)
		{
			var rate = MakeLabel("", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
			void RefreshRate() => rate.Text = L10n.Format("物流上限：{0:G4}物品/min", ProcessingStage.LogisticsItemsPerMinute);
			RefreshRate();
			_refreshInspectorLabels += RefreshRate;
			_inspectorBody.AddChild(rate);
			_inspectorDynamic.Add(rate);
		}

		Control stock;
		if (building.Definition.ProcessingLevel.HasValue || building.Definition.IsBox)
			stock = _productionView = new ProductionStockView(building, interact);
		else if (building.Kind == BuildingKind.Warehouse)
			stock = _warehouseView = new WarehouseView(building, TrackPicker, interact, () => ConfigurationChanged?.Invoke());
		else if (building.Kind == BuildingKind.Splitter)
			stock = _splitterView = new SplitterView(building, TrackPicker, interact,
				() => ConfigurationChanged?.Invoke());
		else
			stock = _stockView = new InspectorStockView(building, interact);
		_inspectorBody.AddChild(stock);
		_inspectorDynamic.Add(stock);
		_warehouseView?.Refresh(building, _warehouseInputMask);

		if (building.Definition.IsBox)
			BuildBoxBlueprintSelector(building);
		else if (building.Kind == BuildingKind.Belt)
		{
			var inputOnly = new SquareToggle
			{
				Name = "LogisticsInputOnly",
				Text = "仅接收物流设备输入",
				ButtonPressed = building.LogisticsInputOnly
			};
			InfoManager.Instance.Register(inputOnly, "仅接收物流设备输入",
				"只接收传送带、交叉器和分流器的来料。");
			inputOnly.Toggled += enabled =>
			{
				if (_inspected != building) return;
				building.LogisticsInputOnly = enabled;
				ConfigurationChanged?.Invoke();
			};
			_inspectorBody.AddChild(inputOnly);
			_inspectorDynamic.Add(inputOnly);
		}
	}

	private void InteractWithStock(StockLocation location, InputEventMouseButton click, string? displayedId, int packingLevel)
	{
		if (_freeBuildMode || StockWorld is not { FreeBuild: false } world || _inspected != location.Owner || IsPickerOpen) return;
		bool changed = click.ButtonIndex == MouseButton.Right
			? world.Inventory.TakeStock(world, location, displayedId, packingLevel, bulk: click.ShiftPressed)
			: world.Inventory.ReturnOrSell(world, location);
		if (changed) StockChanged?.Invoke();
	}

	private void BuildBoxBlueprintSelector(PlacedBuilding building)
	{
		var div = MakeHorizontalDivider();
		_inspectorBody.AddChild(div);
		_inspectorDynamic.Add(div);

		var selector = new VBoxContainer { Name = "BoxBlueprintSelector", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		selector.AddThemeConstantOverride("separation", 4);
		_inspectorBody.AddChild(selector);
		_inspectorDynamic.Add(selector);
		var choose = new BlueprintActionButton("选择蓝图", BlueprintActionButton.AccentKind.Primary, new Vector2(236, 32)) { Name = "ChooseBoxBlueprint" };
		choose.Pressed += OpenBoxBlueprintBrowser;
		selector.AddChild(choose);

		if (building.Blueprint != null)
		{
			var clearBtn = new TactileTabButton { Name = "ClearBoxBlueprint", LabelText = "清空蓝图", CustomMinimumSize = new Vector2(236, 28) };
			clearBtn.Pressed += () => BoxBlueprintSelected?.Invoke(building, null);
			selector.AddChild(clearBtn);
		}

		if (!_freeBuildMode)
		{
			var openWb = new TactileTabButton { LabelText = "打开蓝图工作台 [G]", Active = false, CustomMinimumSize = new Vector2(236, 28) };
			openWb.Pressed += () => WorkbenchRequested?.Invoke();
			selector.AddChild(openWb);
		}
	}

	private void OpenBoxBlueprintBrowser()
	{
		if (_inspected is not { Definition.IsBox: true } box) return;
		if (_boxBrowser == null)
		{
			_boxBrowser = new BlueprintLibraryWindow(candidate =>
			{
				if (_inspected is { } target)
					BoxBlueprintSelected?.Invoke(target, candidate);
			}, candidate => _inspected is { } target && target.Definition.BoxLevel == candidate.Level &&
				(BlueprintFilter?.Invoke(candidate) ?? true), showPrice: !_freeBuildMode);
			var layer = new CanvasLayer { Layer = 20 };
			AddChild(layer);
			layer.AddChild(_boxBrowser);
			VisibilityChanged += () => { if (!IsVisibleInTree()) _boxBrowser.Close(); };
		}
		_boxBrowser.Open(box);
	}

	internal void ShowLoadWarnings(FactoryWorld world)
	{
		var warnings = world.LoadWarnings;
		if (warnings.Count == 0) return;
		var dialog = new AcceptDialog { Title = "存档迁移提示", OkButtonText = "知道了" };
		void Dismiss() { _refreshWarnings = null; dialog.QueueFree(); }
		dialog.Confirmed += Dismiss;
		dialog.Canceled += Dismiss;
		var scroll = new ScrollContainer
		{
			CustomMinimumSize = new Vector2(380, 140),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		var label = MakeLabel(string.Join("\n\n", warnings), StyleManager.Instance.UiFont,
			StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalAmber);
		_refreshWarnings = () => label.Text = string.Join("\n\n", world.LoadWarnings);
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		scroll.AddChild(label);
		dialog.AddChild(scroll);
		AddChild(dialog);
		Callable.From(() => dialog.PopupCentered()).CallDeferred();
	}

	internal static string PortSide(Vector2I facing) => L10n.Text(facing switch
	{
		{ X: 1 } => "右", { X: -1 } => "左", { Y: 1 } => "下", _ => "上"
	});

	private void UpdateInspectionReadouts(PlacedBuilding building)
	{
		if (_inspectedRecipeId != building.SelectedRecipeId || _boxBlueprintOptionsDirty || _inspectedBlueprint != building.Blueprint ||
			_inspectedCompiledBox != building.CompiledBox || _inspectedBox != building.Box)
		{
			RebuildInspectorContent(building);
			FitInspector();
			return;
		}
		RefreshProductionLight();
		if (_stockHeading != null) _stockHeading.Text = StockHeading(building);
		_productionView?.Refresh();
		_boxPortInspector?.Refresh();
		_stockView?.Refresh(building);
		_warehouseView?.Refresh(building, _warehouseInputMask);
		_splitterView?.Refresh();
		_uploaderTargetPicker?.RefreshTarget();
	}

	private static string StockHeading(PlacedBuilding building)
	{
		if (building.Definition.IsBox)
			return building.Box != null
				? L10n.Format("盒子 Lv.{0} · {1} 个加工核心", building.Definition.BoxLevel, building.ProcessingCores.Length)
				: L10n.Format("盒子 Lv.{0}", building.Definition.BoxLevel);
		if (building.Definition.SourceItemId is string id)
		{
			var item = ItemManager.Instance.GetInfo(id);
			return L10n.Format("{0}储量 ({1}/{2}) · 难度 {3}", L10n.Text(item.Name), building.RemainingStock, building.InputCapacity, item.ProcessingDifficulty);
		}
		if (building.Kind is BuildingKind.ResearchLab or BuildingKind.Uploader)
			return L10n.Format("进料 ({0}/{1})", building.InputCount, building.InputCapacity);
		if (building.Definition.ProcessingLevel is int level)
			return L10n.Format("加工等级 {0} · 输入 {1}/{2} · 输出 {3}/{4}", level, building.InputCount, building.InputCapacity, building.OutputCount, building.OutputCapacity);
		return building.Kind switch
		{
			BuildingKind.Warehouse => L10n.Format("库存 ({0}/{1})", building.InputCount, building.InputCapacity),
			BuildingKind.Market => "交易状态",
			BuildingKind.Crossing => L10n.Format("线路 {0}/3 · {1}", building.Definition.Variant % 3 + 1, building.Definition.TransportRate),
			BuildingKind.Belt => L10n.Format("运力 {0} 物品/min", building.Definition.ItemsPerMinute),
			_ => "货物"
		};
	}

	public override void _Process(double delta)
	{
		if (_inspected == null || _productionView == null || !IsVisibleInTree()) return;
		var research = ResearchManager.Instance;
		int stored = research.StoredData, capacity = research.StoredDataCapacity;
		if (_inspectionData == stored && _inspectionCapacity == capacity) return;
		(_inspectionData, _inspectionCapacity) = (stored, capacity);
		RefreshProductionLight();
		_productionView.RefreshProgress();
	}

	public void RefreshProcessingProgress()
	{
		_productionView?.RefreshProgress();
	}

	private void RefreshProductionLight()
	{
		if (_inspected is not { } building) return;
		var cores = building.ProcessingCores;
		_inspectStatusText.Visible = !cores.IsEmpty;
		_inspectStatusDot.Visible = !cores.IsEmpty && GameManager.Instance.Settings.ShowsProductionLight(building);
		if (cores.IsEmpty) return;
		bool running = building.IsProducing;
		if (building.Kind == BuildingKind.Uploader)
		{
			var uploader = building.Machine!;
			_inspectStatusText.Text = _freeBuildMode ? "仅在工厂中上传" : uploader.UploadTargetSlot == null ? "等待选择目标格"
				: uploader.IsOutputBlocked ? "等待目标格可用" : "等待物品";
		}
		else _inspectStatusText.Text = running ? "运行中" : building.Machine is { } machine && ProductionStockView.HasStudyRecipe(machine)
			? ProductionStockView.ResearchWaitingStatus(machine) : IdleCoreStatus(cores);
		_inspectStatusDot.StatusColor = StyleManager.Instance.ProductionLightColor(running);
	}

	private static string IdleCoreStatus(ReadOnlySpan<ProcessingCore> cores)
	{
		bool blocked = false;
		foreach (var core in cores)
			foreach (var (_, stage) in core.Stages)
			{
				if (stage.StudyPausedForStorage) return ProductionStockView.StudyStoragePause;
				blocked |= stage.IsOutputBlocked;
			}
		return blocked ? "输出堵塞" : "等待原料";
	}

	// -------------------------------------------------------------------------
	// Module E: Bottom-Right Telemetry & Keybind Legend
	// -------------------------------------------------------------------------

	private void BuildKeybindLegend()
	{
		_bottomRightAnchor = new VBoxContainer
		{
			Name = "BottomRightAnchor",
			Alignment = BoxContainer.AlignmentMode.End,
			AnchorLeft = 1f,
			AnchorRight = 1f,
			AnchorTop = 1f,
			AnchorBottom = 1f,
			OffsetRight = -16f,
			OffsetBottom = -16f,
			GrowHorizontal = GrowDirection.Begin,
			GrowVertical = GrowDirection.Begin,
			MouseFilter = MouseFilterEnum.Ignore
		};
		_bottomRightAnchor.AddThemeConstantOverride("separation", 8);
		AddChild(_bottomRightAnchor);

		// Session telemetry strip: hover readout + play time + pause keycap.
		_telemetryPanel = new ChamferPanelContainer
		{
			Name = "SessionTelemetry",
			Cut = 8f,
			AllCorners = true,
			CustomMinimumSize = new Vector2(0, 36),
			SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
			MouseFilter = MouseFilterEnum.Stop
		};
		_bottomRightAnchor.AddChild(_telemetryPanel);
		var telemetryMargin = MakeMargin(12, 4, 12, 4);
		_telemetryPanel.AddChild(telemetryMargin);
		var telemetryRow = new HBoxContainer();
		telemetryRow.AddThemeConstantOverride("separation", 8);
		telemetryMargin.AddChild(telemetryRow);

		_cursorCoordLabel = MakeLabel("", StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalCyan);
		telemetryRow.AddChild(_cursorCoordLabel);

		_cursorTargetLabel = MakeLabel("设备 0", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		_cursorTargetLabel.CustomMinimumSize = new Vector2(92, 0);
		telemetryRow.AddChild(_cursorTargetLabel);

		telemetryRow.AddChild(MakeVerticalDivider());

		_playTimeLabel = MakeLabel("", StyleManager.Instance.MonoFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		telemetryRow.AddChild(_playTimeLabel);

		_pauseKeyChip = new KeycapActionChip("SPACE", "暂停", clickable: true);
		_pauseKeyChip.Clicked += () => PauseToggleRequested?.Invoke();
		InfoManager.Instance.Register(_pauseKeyChip, "空格 (Space)", "暂停 / 继续游戏时间");
		telemetryRow.AddChild(_pauseKeyChip);

		// Keybind legend row along the bottom edge.
		_keybindLegend = new HBoxContainer
		{
			Name = "KeybindLegend",
			Alignment = BoxContainer.AlignmentMode.End,
			MouseFilter = MouseFilterEnum.Stop
		};
		_keybindLegend.AddThemeConstantOverride("separation", 8);
		_bottomRightAnchor.AddChild(_keybindLegend);
		_buildKeyChip = new KeycapActionChip("B", "建造", clickable: true);
		_buildKeyChip.Clicked += () => ModeRequested?.Invoke(_mode == HudMode.Build ? HudMode.Inspect : HudMode.Build);
		_keybindLegend.AddChild(_buildKeyChip);

		_demolishKeyChip = new KeycapActionChip("X", "拆除", clickable: true);
		_demolishKeyChip.Clicked += () => ModeRequested?.Invoke(_mode == HudMode.Demolish ? HudMode.Inspect : HudMode.Demolish);
		_keybindLegend.AddChild(_demolishKeyChip);

		_returnKeyChip = new KeycapActionChip("RMB", "返回", clickable: true) { Visible = false };
		_returnKeyChip.Clicked += () => CancelRequested?.Invoke();
		_keybindLegend.AddChild(_returnKeyChip);

		_menuKeyChip = new KeycapActionChip("ESC", "菜单", clickable: true);
		_menuKeyChip.Clicked += () => MenuRequested?.Invoke();
		_keybindLegend.AddChild(_menuKeyChip);
	}

	// -------------------------------------------------------------------------
	// Dock Category & Card Management
	// -------------------------------------------------------------------------

	private void SelectCategory(int category)
	{
		if (_category == category || _categoryButtons[category].Disabled) return;
		_category = category;
		RebuildCategoryCards();
		_cardScroll.ScrollHorizontal = 0;
	}

	private bool ShowsBuilding(BuildingKind kind) => _freeBuildMode || MachineManager.Instance.IsUnlocked(kind);

	private bool HasBuildings(BuildingKind[] kinds)
	{
		foreach (var kind in kinds)
			if (ShowsBuilding(kind)) return true;
		return false;
	}

	private bool ShowsBlueprint(BoxBlueprint blueprint) => blueprint.IsFavorite && (BlueprintFilter?.Invoke(blueprint) ?? true);

	private bool HasFavoriteBlueprint(IReadOnlyList<BoxBlueprint> blueprints)
	{
		for (int i = 0; i < blueprints.Count; i++)
			if (ShowsBlueprint(blueprints[i])) return true;
		return false;
	}

	internal void RebuildCategoryCards()
	{
		_catalogUnlockCount = ResearchManager.Instance.UnlockCount;
		var blueprints = BlueprintManager.Instance.GetAll();
		int firstAvailable = -1;
		for (int i = 0; i < _categoryButtons.Count; i++)
		{
			bool available = i == BlueprintCategory ? HasFavoriteBlueprint(blueprints) : HasBuildings(Categories[i].Kinds);
			_categoryButtons[i].SetDisabledState(!available);
			if (available && firstAvailable < 0) firstAvailable = i;
		}
		if (_category < 0 || _categoryButtons[_category].Disabled)
		{
			_category = firstAvailable;
			_cardScroll.ScrollHorizontal = 0;
		}
		_cardPanel.Visible = _category >= 0;
		foreach (var child in _cardRow.GetChildren())
		{
			_cardRow.RemoveChild(child);
			child.QueueFree();
		}
		_cards.Clear();

		int slot = 1;
		if (_category == BlueprintCategory)
		{
			for (int i = 0; i < blueprints.Count; i++)
				if (ShowsBlueprint(blueprints[i]))
					AddCard(MachineManager.Instance.Create(blueprints[i].BoxKind), slot++, blueprints[i]);
		}
		else if (_category >= 0)
			foreach (var kind in Categories[_category].Kinds)
				if (ShowsBuilding(kind)) AddCard(MachineManager.Instance.Create(kind), slot++);

		for (int i = 0; i < _categoryButtons.Count; i++)
			_categoryButtons[i].Active = i == _category;
	}

	private void AddCard(BuildingDefinition def, int slotNumber, BoxBlueprint? blueprint = null)
	{
		var kind = def.Kind;
		bool locked = blueprint != null && (!blueprint.CanInstall || !_freeBuildMode &&
			(def.Locked || ResearchManager.Instance.IsBlueprintLocked(blueprint)));
		var card = new BuildCard
		{
			Name = blueprint == null ? kind.ToString() : "Favorite_" + blueprint.Id,
			Kind = kind,
			Blueprint = blueprint,
			Disabled = locked,
			SlotNumber = slotNumber
		};
		UpdateCardResources(card, StockWorld?.AvailableParts ?? default);
		card.Pressed += () => SelectCard(card);
		_cardRow.AddChild(card);
		_cards.Add(card);
	}

	private void SelectCard(BuildCard card)
	{
		if (card.Disabled) return;
		if (card.Blueprint is { } blueprint) FavoriteBlueprintSelected?.Invoke(blueprint);
		else BuildSelected?.Invoke(card.Kind);
	}

	// -------------------------------------------------------------------------
	// Micro-Motion Transitions (Section 8: 80ms-140ms, Quart Out)
	// -------------------------------------------------------------------------

	private void UpdateBottomModules(bool animate, bool userInitiated)
	{
		bool showDock = _mode == HudMode.Build && !_selectedKind.HasValue;
		bool showStrip = _mode == HudMode.Build && _selectedKind.HasValue;

		if (showDock)
		{
			if (!_buildDockAnchor.Visible)
			{
				// Keep the card strip above telemetry and outside the blueprint terminal.
				float left = _freeBuildMode ? 288f : 16f;
				float bottom = _freeBuildMode ? -96f : -56f;
				if (animate)
					AnimateAnchorIn(_buildDockAnchor, ref _dockTween, left, 0f, -16f, bottom, new Vector2(0, 8f));
				else
					ShowAnchorImmediate(_buildDockAnchor, ref _dockTween, left, 0f, -16f, bottom);
				if (userInitiated && _category != BlueprintCategory) SoundTriggers.Pulse(SoundCue.PanelOpen);
			}
		}
		else
		{
			HideAnchorFast(_buildDockAnchor, ref _dockTween);
		}

		if (showStrip)
		{
			_placementStrip.ResetSize();
			if (!_placementStripAnchor.Visible)
			{
				// The blueprint terminal ends above this strip; only the shortcut row needs clearance.
				float right = -16f - _keybindLegend.GetCombinedMinimumSize().X - 8f;
				if (animate)
					AnimateAnchorIn(_placementStripAnchor, ref _stripTween, 16f, -16f, right, -16f, new Vector2(0, 8f));
				else
					ShowAnchorImmediate(_placementStripAnchor, ref _stripTween, 16f, -16f, right, -16f);
			}
		}
		else
		{
			HideAnchorFast(_placementStripAnchor, ref _stripTween);
		}
	}

	private void AnimateAnchorIn(
		Control anchor,
		ref Tween? tween,
		float baseLeft,
		float baseTop,
		float baseRight,
		float baseBottom,
		Vector2 slideOffset)
	{
		tween?.Kill();
		anchor.Visible = true;
		anchor.Modulate = new Color(1, 1, 1, 0f);
		anchor.OffsetLeft = baseLeft + slideOffset.X;
		anchor.OffsetRight = baseRight + slideOffset.X;
		anchor.OffsetTop = baseTop + slideOffset.Y;
		anchor.OffsetBottom = baseBottom + slideOffset.Y;

		tween = CreateTween().SetParallel(true).SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.Out);
		tween.TweenProperty(anchor, "modulate:a", 1f, 0.11);
		tween.TweenProperty(anchor, "offset_left", baseLeft, 0.11);
		tween.TweenProperty(anchor, "offset_right", baseRight, 0.11);
		tween.TweenProperty(anchor, "offset_top", baseTop, 0.11);
		tween.TweenProperty(anchor, "offset_bottom", baseBottom, 0.11);
	}

	private static void ShowAnchorImmediate(
		Control anchor,
		ref Tween? tween,
		float baseLeft,
		float baseTop,
		float baseRight,
		float baseBottom)
	{
		tween?.Kill();
		anchor.OffsetLeft = baseLeft;
		anchor.OffsetRight = baseRight;
		anchor.OffsetTop = baseTop;
		anchor.OffsetBottom = baseBottom;
		anchor.Modulate = Colors.White;
		anchor.Visible = true;
	}

	private static void HideAnchorFast(Control anchor, ref Tween? tween)
	{
		tween?.Kill();
		anchor.Visible = false;
		anchor.Modulate = Colors.White;
	}

	// -------------------------------------------------------------------------
	// Helpers & Blueprint Sub-Controls
	// -------------------------------------------------------------------------

	private Control CreateMachineRecipeSelector(PlacedBuilding building)
	{
		static ItemInfo ProductTile(ResourceAmount product)
		{
			var tile = ItemInfo.Create();
			tile.CustomMinimumSize = new Vector2(32, 32);
			tile.SetItem(product.ResourceId, product.Amount);
			return tile;
		}
		var section = new VBoxContainer();
		var selected = building.SelectedRecipeId;
		var anchor = new BlueprintActionButton("选择配方", shortcutTag: "▾") { Name = "MachineRecipeSelector" };
		if (selected != null && building.Definition.FindRecipe(selected) is { } current && current.Outputs.Count > 0)
		{
			var content = new HBoxContainer();
			section.AddChild(content);
			if (current.ResearchOutputMultiplier > 0)
			{
				var label = MakeLabel("", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeLabelControl, StyleManager.Instance.InkPrimary);
				void RefreshRecipe() => label.Text = L10n.Format("研究配方：{0}", RecipeInfo.ProductName(current));
				RefreshRecipe();
				_refreshInspectorLabels += RefreshRecipe;
				content.AddChild(label);
			}
			else
			{
				content.AddChild(MakeLabel("正在生产：", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeLabelControl, StyleManager.Instance.InkPrimary));
				foreach (var product in current.Outputs) content.AddChild(ProductTile(product));
			}
		}
		section.AddChild(anchor);
		void Select(string? id)
		{
			if (_inspected != building || id == building.SelectedRecipeId) return;
			if (!building.TrySelectRecipe(id))
			{
				var dialog = new AcceptDialog { Title = "无法更换加工配方", DialogText = "请等当前批次完成、在途货物到达，再清空设备。" };
				dialog.Confirmed += dialog.QueueFree;
				dialog.Canceled += dialog.QueueFree;
				AddChild(dialog);
				dialog.PopupCentered();
				return;
			}
			UpdateInspectionReadouts(building);
			SoundTriggers.Pulse(SoundCue.Configure);
			ConfigurationChanged?.Invoke();
		}
		var picker = SearchDropdown.Create(menu =>
		{
			if (selected != null) menu.AddOption(new BlueprintActionButton("清除加工配方") { Name = "Clear" }, () => Select(null));
			foreach (var recipe in building.Definition.Recipes)
			{
				if (!building.Definition.CanSelectRecipe(recipe)) continue;
				var row = new BlueprintActionButton("", selected == recipe.Id ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Neutral)
					{ Name = recipe.Id, SizeFlagsHorizontal = SizeFlags.ExpandFill };
				var strip = RecipeInfo.Create(recipe);
				strip.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
				string productName = RecipeInfo.ProductName(recipe);
				row.TooltipText = L10n.Format("{0} · 基础用时 {1}", productName, GameManager.FormatDuration(recipe.DurationTicks));
				row.AddChild(strip);
				strip.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
				strip.OffsetLeft = strip.OffsetTop = 2;
				strip.OffsetRight = strip.OffsetBottom = -2;
				string names = productName;
				foreach (var product in recipe.Outputs)
				{
					string name = L10n.Text(product.ResourceId == RecipeManager.ResearchDataId ? "研究数据" : ItemManager.Instance.GetInfo(product.ResourceId).Name);
					if (name != productName) names += " " + name;
				}
				menu.AddOption(row, () => Select(recipe.Id), names, recipe.Id);
				row.CustomMinimumSize = row.CustomMinimumSize.Max(strip.GetCombinedMinimumSize() + new Vector2(4, 4));
			}
		}, 1, "搜索产物名称", refreshOnCatalogChange: true, heading: "选择配方");
		TrackPicker(picker);
		anchor.AddChild(picker);
		return section;
	}

	private BlueprintActionButton CreatePurchaseSelector(PlacedBuilding building)
	{
		static string Caption(string? id)
		{
			if (id == null) return "选择采购配方";
			var product = ItemManager.Instance.GetInfo(id);
			return $"¥{(Credits)product.Value} >>> {L10n.Text(product.Name)}";
		}
		var choices = new Dictionary<string, Button>(StringComparer.Ordinal);
		var anchor = new BlueprintActionButton(Caption(building.GetInputSlotFilter(0)), shortcutTag: "▾") { Name = "BuyerPurchaseRecipe" };
		_refreshInspectorLabels += () => anchor.LabelText = Caption(building.GetInputSlotFilter(0));
		void Select(Recipe? recipe)
		{
			if (_inspected != building) return;
			string? item = recipe?.Outputs[0].ResourceId;
			if (building.GetInputSlotFilter(0) == item)
			{
				if (item != null) choices[item].SetPressedNoSignal(true);
				return;
			}
			building.SetInputSlotFilter(0, item);
			anchor.LabelText = Caption(item);
			foreach (var (id, row) in choices) row.SetPressedNoSignal(id == item);
			UpdateInspectionReadouts(building);
			SoundTriggers.Pulse(SoundCue.Configure);
			ConfigurationChanged?.Invoke();
		}
		var picker = SearchDropdown.Create(menu =>
		{
			choices.Clear();
			menu.AddOption(new BlueprintActionButton("停用采购", minSize: new Vector2(192, 32)) { Name = "Clear" }, () => Select(null));
			foreach (var recipe in building.Definition.Recipes)
			{
				string productId = recipe.Outputs[0].ResourceId;
				if (!RecipeManager.Instance.IsUnlocked(recipe.Id) || !ItemManager.Instance.IsUnlocked(productId)) continue;
				var product = ItemManager.Instance.GetInfo(productId);
				var row = new SquareToggle { Name = product.Id, CustomMinimumSize = new Vector2(192, 42),
					ButtonPressed = building.GetInputSlotFilter(0) == product.Id };
				choices.Add(product.Id, row);
				var flow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
				row.AddChild(flow);
				flow.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
				flow.OffsetLeft = SquareToggle.IndicatorGutter;
				var strip = RecipeInfo.Create(recipe);
				strip.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
				strip.SizeFlagsVertical = SizeFlags.ShrinkCenter;
				flow.AddChild(strip);
				flow.AddChild(MakeLabel(product.Name, StyleManager.Instance.UiFont, StyleManager.Instance.SizeLabelControl, StyleManager.Instance.InkPrimary));
				menu.AddOption(row, () => Select(recipe), L10n.Text(product.Name), recipe.Id);
			}
		}, 1, "搜索采购品名称", refreshOnCatalogChange: true);
		TrackPicker(picker);
		anchor.AddChild(picker);
		return anchor;
	}

	internal void TrackPicker(SearchDropdown picker) =>
		picker.OpenChanged += open => _openPicker = open ? picker : null;

	private static bool ContainsPoint(Control control, Vector2 point) =>
		control.IsVisibleInTree() &&
		new Rect2(Vector2.Zero, control.Size).HasPoint(control.GetGlobalTransformWithCanvas().AffineInverse() * point);

	private static MarginContainer MakeMargin(int left, int top, int right, int bottom)
	{
		var m = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
		m.AddThemeConstantOverride("margin_left", left);
		m.AddThemeConstantOverride("margin_top", top);
		m.AddThemeConstantOverride("margin_right", right);
		m.AddThemeConstantOverride("margin_bottom", bottom);
		return m;
	}

	private static Label MakeLabel(string text, Font font, int size, Color color)
	{
		var label = new Label
		{
			Text = text,
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = MouseFilterEnum.Ignore
		};
		return StyleManager.Instance.ApplyLabelStyle(label, font, size, color);
	}

	private static Control MakeVerticalDivider()
	{
		var line = new ColorRect
		{
			Color = StyleManager.Instance.BorderStruct,
			CustomMinimumSize = new Vector2(1, 22),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Ignore
		};
		return line;
	}

	private static Control MakeHorizontalDivider()
	{
		return new ColorRect
		{
			Color = StyleManager.Instance.BorderStruct,
			CustomMinimumSize = new Vector2(0, 1),
			MouseFilter = MouseFilterEnum.Ignore
		};
	}
}

// Auxiliary pages share the inspector's anchor, not its vertical scroll container.
internal sealed partial class InspectorSubPanel : TabContainer
{
	internal InspectorSubPanel()
	{
		Name = "SubInfoPanel";
		Visible = false;
		SizeFlagsVertical = SizeFlags.ShrinkBegin;
		MouseFilter = MouseFilterEnum.Stop;
		var style = StyleManager.Instance;
		AddThemeStyleboxOverride("panel", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 6, 6));
		var tabs = GetTabBar();
		tabs.AddThemeFontOverride("font", style.UiBoldFont);
		tabs.AddThemeFontSizeOverride("font_size", style.SizeLabelControl);
		tabs.AddThemeStyleboxOverride("tab_selected", style.MakeFlatBox(style.SurfaceActive, style.BorderStruct, 1, 10, 5));
	}

	internal void AddPage(Control page, string title)
	{
		AddChild(page);
		int index = GetTabIdxFromControl(page);
		SetTabTitle(index, title);
		SetTabHidden(index, true);
	}

	internal void ShowPage(Control page, bool show)
	{
		int index = GetTabIdxFromControl(page);
		SetTabHidden(index, !show);
		if (show) { CurrentTab = index; Show(); }
		else
		{
			for (int i = 0; i < GetTabCount(); i++)
				if (!IsTabHidden(i)) return;
			Hide();
		}
	}

	internal void ClearPages()
	{
		Hide();
		for (int i = GetTabCount() - 1; i >= 0; i--)
		{
			var page = GetTabControl(i);
			RemoveChild(page);
			page.QueueFree();
		}
	}
}

// =============================================================================
// Custom Tactile Blueprint Controls
// =============================================================================

/// <summary>
/// Auto-hugging Container that renders a primary 8px 45-degree chamfered blueprint panel
/// with hard outer outline, structural border, optional top highlight, and optional 3px left accent spine.
/// </summary>
internal sealed partial class ChamferPanelContainer : PanelContainer
{
	public float Cut { get; set; } = 8f;
	public bool AllCorners { get; set; }
	public Color? AccentSpine { get; set; }
	internal bool BlackOutline { get; set; }

	public override void _Ready()
	{
		AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		StyleManager.Instance.DrawChamferPanel(
			this,
			rect,
			Cut,
			StyleManager.Instance.SurfacePanel,
			BlackOutline ? Colors.Black : StyleManager.Instance.BorderStruct,
			topBevel: BlackOutline ? null : new Color(StyleManager.Instance.BevelLight, 0.45f),
			bottomShadow: BlackOutline ? Colors.Black : StyleManager.Instance.BevelDark,
			allCorners: AllCorners,
			outline: BlackOutline ? Colors.Black : null);

		if (AccentSpine is Color spine)
		{
			float topPad = Cut + 2f;
			float bottomPad = (AllCorners ? Cut : 0f) + 4f;
			float spineHeight = Mathf.Max(6f, Size.Y - topPad - bottomPad);
			DrawRect(new Rect2(2f, topPad, 3f, spineHeight), spine);
		}
	}
}

/// <summary>Recessed well container for numeric readouts, directional tags, and badges.</summary>
internal sealed partial class RecessedSlotContainer : PanelContainer
{
	private Color? _alertBorder;
	public Color? AlertBorder
	{
		get => _alertBorder;
		set { _alertBorder = value; QueueRedraw(); }
	}

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		StyleManager.Instance.DrawRecessedWell(this, rect, borderOverride: _alertBorder);
		if (_alertBorder is Color alert)
			DrawRect(rect, alert, false, 1f);
	}
}

/// <summary>Category segmented button with bottom 2px SignalCyan indicator bar and tactile press feedback.</summary>
internal sealed partial class TactileTabButton : Button
{
	internal bool SquareStyle { get; init; }
	internal float UnderlineOffsetY { get; init; }
	private string _labelText = "";
	public string LabelText
	{
		get => _labelText;
		set { _labelText = value; UpdateMinimumSize(); QueueRedraw(); }
	}
	private bool _active;
	public bool Active
	{
		get => _active;
		set { if (_active != value) { _active = value; QueueRedraw(); } }
	}

	public override Vector2 _GetMinimumSize()
	{
		var style = StyleManager.Instance;
		return new Vector2(Mathf.Ceil(style.UiBoldFont.GetStringSize(L10n.Text(_labelText), fontSize: style.SizeLabelControl).X) + 8, 0);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged) return;
		UpdateMinimumSize();
		QueueRedraw();
	}

	public override void _Ready()
	{
		Flat = true;
		FocusMode = FocusModeEnum.None;
		MouseDefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		if (CustomMinimumSize == Vector2.Zero) CustomMinimumSize = new Vector2(58, 30);
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	internal void SetDisabledState(bool disabled)
	{
		if (Disabled == disabled) return;
		Disabled = disabled;
		MouseDefaultCursorShape = disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		QueueRedraw();
	}

	public override void _Draw()
	{
		bool hovered = !Disabled && IsHovered();
		bool pressed = !Disabled && IsPressed();
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;

		var fill = Disabled ? style.SurfaceRecessed
			: _active ? style.SurfaceActive : (hovered ? style.SurfaceHover : style.SurfaceKeycap);
		var border = Disabled ? style.BorderStruct.Darkened(0.25f)
			: _active ? style.SignalCyan : (hovered ? style.BevelLight : style.BorderStruct);
		var topBevel = Disabled ? style.BevelDark : _active ? style.SignalCyan.Darkened(0.35f) : style.BevelLight;

		if (SquareStyle)
			DrawRect(rect, pressed ? style.SurfaceRecessed : fill);
		else
			style.DrawKeycap(this, rect, fill, border, topBevel, style.BevelDark, topRightCut: 4f, pressed: pressed);

		if (_active && !Disabled)
		{
			float inset = SquareStyle ? 0f : 3f;
			float barY = rect.End.Y - (SquareStyle || pressed ? 2f : 3f) + UnderlineOffsetY;
			DrawRect(new Rect2(inset, barY, Size.X - 2f * inset, 2f), style.SignalCyan);
		}

		var font = _active && !Disabled ? style.UiBoldFont : style.UiFont;
		float textY = SquareStyle
			? (Size.Y - font.GetHeight(style.SizeLabelControl)) * 0.5f + font.GetAscent(style.SizeLabelControl)
			: 20f + (pressed ? 2f : 0f);
		DrawString(
			font,
			new Vector2(0f, textY),
			L10n.Text(LabelText),
			HorizontalAlignment.Center,
			Size.X,
			style.SizeLabelControl,
			Disabled ? style.InkMuted
				: _active ? style.InkPrimary : (hovered ? style.InkPrimary : style.InkSecondary));
	}
}

/// <summary>
/// Tactile micro-keycap chip used in Keybind Legend, Build Dock exit tag, and Placement Strip:
/// Renders a physical [KEY] cap (2px bottom thickness, 2px press sink) paired with an action label.
/// </summary>
internal sealed partial class KeycapActionChip : Control
{
	public event Action? Clicked;

	private readonly string _keyText;
	private string _actionText;
	private readonly bool _clickable;
	private bool _hovered;
	private bool _pressed;
	private Color? _activeAccent;

	public Color? ActiveAccent
	{
		get => _activeAccent;
		set { _activeAccent = value; QueueRedraw(); }
	}

	public string ActionText
	{
		get => _actionText;
		set
		{
			if (_actionText == value) return;
			_actionText = value;
			UpdateMinimumSize();
			QueueRedraw();
		}
	}

	public KeycapActionChip(string keyText, string actionText, bool clickable)
	{
		_keyText = keyText;
		_actionText = actionText;
		_clickable = clickable;
		MouseFilter = clickable ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
		if (clickable)
			MouseDefaultCursorShape = CursorShape.PointingHand;

		MouseEntered += () => { _hovered = true; QueueRedraw(); };
		MouseExited += () => { _hovered = false; _pressed = false; QueueRedraw(); };
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged) return;
		UpdateMinimumSize();
		QueueRedraw();
	}

	public override Vector2 _GetMinimumSize()
	{
		float keyWidth = Mathf.Max(24f, _keyText.Length * 8f + 12f);
		if ((int)keyWidth % 2 != 0) keyWidth += 1f;
		var style = StyleManager.Instance;
		float labelWidth = Mathf.Ceil(style.UiFont.GetStringSize(L10n.Text(_actionText), fontSize: style.SizeBodyMeta).X) + 10;
		return new Vector2(keyWidth + labelWidth, 26f);
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (!_clickable) return;
		if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
		{
			if (mb.Pressed)
			{
				_pressed = true;
				QueueRedraw();
			}
			else
			{
				bool trigger = _pressed && _hovered;
				_pressed = false;
				QueueRedraw();
				if (trigger) Clicked?.Invoke();
			}
			AcceptEvent();
		}
	}

	public override void _Draw()
	{
		float keyWidth = Mathf.Max(24f, _keyText.Length * 8f + 12f);
		if ((int)keyWidth % 2 != 0) keyWidth += 1f;

		// Backing plate behind chip so bottom-right legend stays legible over any world state
		var pillRect = new Rect2(0, 1f, Size.X, Size.Y - 2f);
		DrawRect(pillRect, new Color(StyleManager.Instance.SurfacePanelSolid, 0.88f));
		DrawRect(pillRect, _activeAccent ?? StyleManager.Instance.BorderStruct, false, 1f);

		var capRect = new Rect2(2f, 2f, keyWidth, Size.Y - 4f);
		var capFill = _activeAccent.HasValue
			? (_activeAccent.Value == StyleManager.Instance.SignalCoral
				? StyleManager.Instance.SignalCoralBacking
				: (_activeAccent.Value == StyleManager.Instance.SignalAmber
					? StyleManager.Instance.SignalAmberBacking
					: StyleManager.Instance.SurfaceActive))
			: (_hovered && _clickable ? StyleManager.Instance.SurfaceHover : StyleManager.Instance.SurfaceKeycap);
		var capBorder = _activeAccent ?? (_hovered && _clickable ? StyleManager.Instance.SignalCyan : StyleManager.Instance.BorderStruct);
		var capTop = _activeAccent ?? StyleManager.Instance.BevelLight;

		StyleManager.Instance.DrawKeycap(this, capRect, capFill, capBorder, capTop, StyleManager.Instance.BevelDark, topRightCut: 2f, pressed: _pressed);

		float shift = _pressed ? 2f : 0f;
		DrawString(
			StyleManager.Instance.MonoBoldFont,
			new Vector2(capRect.Position.X, 17f + shift),
			_keyText,
			HorizontalAlignment.Center,
			capRect.Size.X,
			StyleManager.Instance.SizeMicroTag,
			_activeAccent ?? StyleManager.Instance.InkPrimary);

		DrawString(
			StyleManager.Instance.UiFont,
			new Vector2(capRect.End.X + 6f, 18f),
			L10n.Text(_actionText),
			HorizontalAlignment.Left,
			Size.X - capRect.End.X - 6f,
			StyleManager.Instance.SizeBodyMeta,
			_activeAccent ?? (_hovered && _clickable ? StyleManager.Instance.InkPrimary : StyleManager.Instance.InkSecondary));
	}
}

/// <summary>Recessed machine thumbnail for inspector diagrams and research cards.</summary>
internal sealed partial class MachineThumbControl : Control
{
	private BuildingKind _kind;
	private int _rotation;
	private int _variant;
	private bool _mirrored;

	public MachineThumbControl()
	{
		CustomMinimumSize = new Vector2(26, 26);
		TextureFilter = TextureFilterEnum.Nearest;
		MouseFilter = MouseFilterEnum.Ignore;
	}

	public void Configure(BuildingKind kind, int rotation, int variant = 0, bool mirrored = false)
	{
		_kind = kind;
		_rotation = rotation & 3;
		_variant = variant;
		_mirrored = mirrored;
		QueueRedraw();
	}

	public override void _Draw()
	{
		var well = new Rect2(Vector2.Zero, Size);
		StyleManager.Instance.DrawRecessedWell(this, well);
		FactoryBoard.DrawMachine(this, _kind, well.Grow(-2f), _rotation, variant: _variant, mirrored: _mirrored);
	}
}

/// <summary>Crisp pixel status LED indicator in the Inspector header.</summary>
internal sealed partial class StatusDotControl : Control
{
	private Color _statusColor = StyleManager.Instance.InkMuted;
	public Color StatusColor
	{
		get => _statusColor;
		set { if (_statusColor != value) { _statusColor = value; QueueRedraw(); } }
	}

	public StatusDotControl()
	{
		CustomMinimumSize = new Vector2(12, 22);
		MouseFilter = MouseFilterEnum.Ignore;
	}

	public override void _Draw()
	{
		var box = new Rect2(2f, (Size.Y - 8f) * 0.5f, 8f, 8f);
		DrawRect(box, StyleManager.Instance.OutlineHard);
		DrawRect(box.Grow(-1f), _statusColor);
	}
}
