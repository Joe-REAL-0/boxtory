#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public enum HudMode { Inspect, Build, Demolish }

/// <summary>
/// Floating Modular HUD implementing the Tactile Blueprint design language:
/// A. Top Telemetry Pod (center-top below the global workspace tabs, 42px height: Mode Pill | Economy Readout)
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
	private static string FacingLabel(int rotation, bool mirrored) => mirrored
		? $"{RotationNames[(rotation + 2) & 3]} · 镜像" : RotationNames[rotation & 3];

	private readonly List<BuildCard> _cards = new();
	private readonly List<TactileTabButton> _categoryButtons = new();
	private readonly List<Node> _inspectorDynamic = new();

	// Module A: Top Telemetry Pod
	private HBoxContainer _topPodAnchor = null!;
	private ChamferPanelContainer _telemetryPod = null!;
	internal Control? WorkspaceTabs { get; set; }
	private ModeBadgeControl _modeBadge = null!;
	private RecessedSlotContainer _moneyWell = null!;
	private Label _moneyLabel = null!;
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
	private MachineThumbControl _placementIcon = null!;
	private Label _placementTitleLabel = null!;
	private KeycapActionChip _variantChip = null!;
	private Label _placementCostLabel = null!;
	private (int Cost, bool Affordable, EngineStock Engines, bool HasEngines) _displayedPrice = (-1, false, default, false);

	// Module D: Contextual Inspector
	private HBoxContainer _inspectorAnchor = null!;
	private ChamferPanelContainer _inspector = null!;
	private VBoxContainer _inspectorContent = null!;
	private ScrollContainer _inspectorScroll = null!;
	private VBoxContainer _inspectorBody = null!;
	private Label _inspectTitle = null!;
	private Label _inspectDetailBadge = null!;
	private StatusDotControl _inspectStatusDot = null!;
	private SearchDropdown? _openPicker;
	private StockSalePanel _stockSale = null!;
	private Label _notice = null!;
	private Tween? _noticeTimer;
	internal FactoryWorld? StockWorld { get; set; }
	internal event Action? StockSold;
	public bool IsPickerOpen => _openPicker != null || _splitterView?.MenuVisible == true || (_stockSale?.Visible ?? false);
	private InspectorStockView? _stockView;
	private Label? _stockHeading;
	private ProductionStockView? _productionView;
	private BoxPortInspector? _boxPortInspector;
	private WarehouseView? _warehouseView;
	private SplitterView? _splitterView;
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
	private int _rotationSteps;
	private int _category;
	private int _money = -1;
	private PlacedBuilding? _inspected;
	private string? _inspectedRecipeId;
	private BoxBlueprint? _inspectedBlueprint;
	private CompiledBoxData? _inspectedCompiledBox;
	private BoxRuntime? _inspectedBox;
	private bool _boxBlueprintOptionsDirty;
	private bool _freeBuildMode;
	private Control? _econRow;
	private Control? _econDivider;
	private HBoxContainer _engineRow = null!;
	private Label _engineUsage = null!;
	private readonly Button[] _discardEngine = new Button[2];
	public Func<BoxBlueprint, bool>? BlueprintFilter { get; set; }
	private long _lastPlayTimeSeconds = -1;
	private bool _timePaused;
	private int _catalogUnlockCount;

	public bool FreeBuildMode
	{
		get => _freeBuildMode;
		set
		{
			_freeBuildMode = value;
			if (_econRow != null) _econRow.Visible = !value;
			if (_econDivider != null) _econDivider.Visible = !value;
			RefreshCardAffordability();
		}
	}
	private Tween? _dockTween;
	private Tween? _stripTween;
	private Tween? _inspectorTween;
	private Tween? _moneyTween;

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
		if (_category == BlueprintCategory && _cardRow != null) RebuildCategoryCards();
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

		BuildTelemetryPod();
		BuildFloatingDock();
		BuildPlacementStrip();
		BuildContextualInspector();
		BuildKeybindLegend();
		_stockSale = new StockSalePanel { Name = "StockSale" };
		AddChild(_stockSale);
		var style = StyleManager.Instance;
		_placementCostLabel = MakeLabel("", style.UiFont, style.SizeBodyMeta, style.SignalAmber);
		_placementCostLabel.Name = "PlacementCost";
		_placementCostLabel.Visible = false;
		_placementCostLabel.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 6, 2));
		AddChild(_placementCostLabel);
		_notice = MakeLabel("", style.UiBoldFont, style.SizeBodyMeta, style.SignalCyan);
		_notice.Name = "WorkshopNotice";
		_notice.MouseFilter = MouseFilterEnum.Ignore;
		_notice.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 12, 5));
		AddChild(_notice);
		_notice.Hide();

		SetEconomy(FactoryWorld.StartingMoney, animate: false);
		SetPlayTime(GameManager.Instance.PlayTimeTicks);
		SetTimePaused(GameManager.Instance.IsPaused);
		SetCursorTelemetry(new Vector2I(-1, -1), null, 0);
		SetHudMode(HudMode.Inspect, animate: false);
	}

	// -------------------------------------------------------------------------
	// Public API (compatible with Workshop.cs + richer semantic entrypoints)
	// -------------------------------------------------------------------------

	public void SetHudMode(HudMode mode, bool animate = true)
	{
		bool changed = _mode != mode;
		_mode = mode;
		_modeBadge.Mode = mode;

		if (mode != HudMode.Build)
			_selectedKind = null;
		if (mode != HudMode.Inspect)
			SetInspection(null, 0);

		_buildKeyChip.ActiveAccent = mode == HudMode.Build ? StyleManager.Instance.SignalCyan : null;
		_demolishKeyChip.ActiveAccent = mode == HudMode.Demolish ? StyleManager.Instance.SignalCoral : null;
		_returnKeyChip.Visible = mode == HudMode.Demolish;

		UpdateBottomModules(animate && changed);
	}

	public void SetBuildMode(bool enabled) =>
		SetHudMode(enabled ? HudMode.Build : HudMode.Inspect);

	public void SetDemolishMode(bool enabled) =>
		SetHudMode(enabled ? HudMode.Demolish : HudMode.Inspect);

	public void SetSelection(BuildingKind? kind, int rotationSteps = 0, int variant = 0, bool mirrored = false, BoxBlueprint? blueprint = null)
	{
		bool changed = _selectedKind != kind;
		_selectedKind = kind;
		_rotationSteps = rotationSteps & 3;

		if (kind is BuildingKind k)
		{
			var def = MachineManager.Instance.Create(k, variant);
			int variantCount = MachineManager.Instance.DemoVariantCount(k);
			_placementIcon.Configure(def.Kind, _rotationSteps, def.Variant, mirrored);
			_variantChip.Visible = variantCount > 1;
			_variantChip.ActionText = k == BuildingKind.Crossing ? "换线" : "换规格";
			var size = def.RotatedSize(_rotationSteps);
			string facing = FacingLabel(_rotationSteps, mirrored);
			_placementTitleLabel.Text = blueprint != null ? $"{blueprint.Name} · Lv.{blueprint.Level} ({size.X}×{size.Y}) · {facing}" : k switch
			{
				_ when def.RequiresRecipeSelection => $"{def.Name} ({size.X}×{size.Y}) · {def.ProcessingLevel} 级 · ¥{def.PlacementPrice} · {facing}",
				BuildingKind.Crossing => $"{def.Name} ({size.X}×{size.Y}) · {facing} · 线路 {variant % 3 + 1}/3",
				_ when def.SourceItemId != null => $"{def.Name}{(variant == 0 ? $"（{def.InputStackLimit} 件）" : "")} · ¥{def.PlacementPrice} · {facing}",
				_ => $"{def.Name} ({size.X}×{size.Y}) · {facing}"
			};
		}

		UpdateBottomModules(animate: changed);
	}

	public void SelectSlotIndex(int zeroBasedIndex)
	{
		if (_mode != HudMode.Build || _selectedKind.HasValue) return;
		if ((uint)zeroBasedIndex < (uint)_cards.Count)
			SelectCard(_cards[zeroBasedIndex]);
	}

	internal void SetPlacementCost(int cost, EngineStock engines = default)
	{
		bool affordable = FactoryWorld.CanAffordPlacement(_money, cost);
		bool hasEngines = engines.Total == 0 || StockWorld?.UploadedEngines.Covers(engines) == true;
		if (_displayedPrice == (cost, affordable, engines, hasEngines)) return;
		_displayedPrice = (cost, affordable, engines, hasEngines);
		_placementCostLabel.Text = engines.Total == 0
			? affordable ? $"¥{cost}" : $"¥{cost} · 放置待购虚影"
			: $"¥{cost} · {EngineCostText(engines)}" + (!hasEngines ? " · 引擎不足" : !affordable ? " · 信用点不足" : "");
		_placementCostLabel.AddThemeColorOverride("font_color", affordable && hasEngines ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
		_placementCostLabel.ResetSize();
	}

	internal static string EngineCostText(EngineStock engines) => engines switch
	{
		{ Level1: 0 } => $"引擎 II ×{engines.Level2}",
		{ Level2: 0 } => $"引擎 I ×{engines.Level1}",
		_ => $"引擎 I ×{engines.Level1} / II ×{engines.Level2}",
	};

	internal static string PlacementCostText(int cost, EngineStock engines) =>
		engines.Total == 0 ? $"¥{cost}" : $"¥{cost} + {EngineCostText(engines)}";

	private bool CanAffordCard(BuildCard card) => _freeBuildMode ||
		FactoryWorld.CanAffordPlacement(_money, card.PlacementPrice) && (StockWorld?.UploadedEngines ?? default).Covers(card.RequiredEngines);

	private void RefreshCardAffordability()
	{
		foreach (var card in _cards) card.Affordable = CanAffordCard(card);
	}

	internal void RefreshEngineInventory()
	{
		_engineRow.Visible = StockWorld is { FreeBuild: false } && MachineManager.Instance.IsUnlocked(BuildingKind.Uploader);
		if (!_engineRow.Visible || StockWorld is not { } world) return;
		var stock = world.UploadedEngines;
		_engineUsage.Text = $"折叠引擎 {world.EngineUsage}/{FoldingEngines.Capacity}";
		for (int i = 0; i < _discardEngine.Length; i++)
		{
			int available = i == 0 ? stock.Level1 : stock.Level2;
			_discardEngine[i].Text = i == 0 ? $"I {available} · 废弃" : $"II {available} · 废弃";
			_discardEngine[i].Disabled = available == 0;
		}
	}

	internal void ShowPlacementCostAt(Vector2 viewportPointer)
	{
		var pointer = GetGlobalTransformWithCanvas().AffineInverse() * viewportPointer;
		var size = _placementCostLabel.Size;
		var position = pointer + new Vector2(14, -size.Y - 10);
		if (position.X + size.X > Size.X) position.X = pointer.X - size.X - 14;
		if (position.Y < 0) position.Y = pointer.Y + 10;
		_placementCostLabel.Position = position.Round().Clamp(Vector2.Zero, (Size - size).Max(Vector2.Zero));
		_placementCostLabel.Visible = true;
	}

	internal void HidePlacementCost() => _placementCostLabel.Visible = false;

	public void PulseInsufficientFunds()
	{
		_moneyTween?.Kill();
		_moneyWell.AlertBorder = StyleManager.Instance.SignalCoral;
		float baseX = _moneyWell.Position.X;
		_moneyTween = CreateTween().SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.Out);
		_moneyTween.TweenProperty(_moneyWell, "position:x", baseX - 3f, 0.025);
		_moneyTween.TweenProperty(_moneyWell, "position:x", baseX + 3f, 0.025);
		_moneyTween.TweenProperty(_moneyWell, "position:x", baseX - 2f, 0.025);
		_moneyTween.TweenProperty(_moneyWell, "position:x", baseX, 0.025);
		_moneyTween.TweenCallback(Callable.From(() => { _moneyWell.AlertBorder = null; }));
	}

	public void SetEconomy(int money) => SetEconomy(money, animate: true);

	private void SetEconomy(int money, bool animate)
	{
		int prevMoney = _money;
		_money = money;
		_moneyLabel.Text = $"¥{money}";
		if (!_freeBuildMode && _catalogUnlockCount != ResearchManager.Instance.UnlockCount) RebuildCategoryCards();

		RefreshCardAffordability();

		if (animate && prevMoney >= 0 && money != prevMoney)
		{
			_moneyTween?.Kill();
			if (money > prevMoney)
			{
				// 120ms bright white -> SignalAmber pulse on sale income
				_moneyLabel.Modulate = new Color(1.35f, 1.35f, 1.35f, 1f);
				_moneyLabel.AddThemeColorOverride("font_color", StyleManager.Instance.InkPrimary);
				_moneyTween = CreateTween().SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.Out);
				_moneyTween.TweenProperty(_moneyLabel, "modulate", Colors.White, 0.12);
				_moneyTween.TweenCallback(Callable.From(() =>
				{
					_moneyLabel.AddThemeColorOverride("font_color", StyleManager.Instance.SignalAmber);
				}));
			}
			else
			{
				// Subtle deduction feedback
				_moneyWell.AlertBorder = StyleManager.Instance.SignalAmber;
				_moneyTween = CreateTween().SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.Out);
				_moneyTween.TweenInterval(0.10);
				_moneyTween.TweenCallback(Callable.From(() => { _moneyWell.AlertBorder = null; }));
			}
		}
	}


	public void SetCursorTelemetry(Vector2I cell, PlacedBuilding? building, int totalBuildings)
	{
		if (cell.X >= 0 && cell.Y >= 0)
		{
			string coord = $"{(char)('A' + cell.X)}{cell.Y + 1:00}";
			_cursorCoordLabel.Text = coord;
			_cursorCoordLabel.Visible = true;
			_cursorTargetLabel.Text = $"· {(building != null ? building.Definition.Name : "空地")}";
			_cursorTargetLabel.AddThemeColorOverride(
				"font_color",
				building != null ? StyleManager.Instance.InkPrimary : StyleManager.Instance.InkSecondary);
		}
		else
		{
			_cursorCoordLabel.Visible = false;
			_cursorTargetLabel.Text = $"设备 {totalBuildings}";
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

	public void SetStatus(string hint)
	{
		// Long sentence status prompts have been superseded by contextual mode pill,
		// placement strip, and keybind legend per Tactile Blueprint Section 1.3 & 6.
		if (hint.Contains("资金不足", StringComparison.Ordinal))
			PulseInsufficientFunds();
	}

	internal void ShowNotice(string text)
	{
		_noticeTimer?.Kill();
		_notice.Text = text;
		_notice.ResetSize();
		_notice.Position = new Vector2((Size.X - _notice.Size.X) * 0.5f, Size.Y - 84).Round();
		_notice.Show();
		_noticeTimer = CreateTween();
		_noticeTimer.TweenInterval(4);
		_noticeTimer.TweenCallback(Callable.From(_notice.Hide));
	}

	internal void InvalidateBoxBlueprintOptions() => _boxBlueprintOptionsDirty = _inspected?.Definition.IsBox == true;

	public void SetInspection(PlacedBuilding? building, int warehouseInputMask)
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
		_stockSale.Hide();
		_splitterView?.CloseMenu();
		bool wasVisible = _inspectorAnchor.Visible;
		_inspected = building;

		if (building == null)
		{
			HideAnchorFast(_inspectorAnchor, ref _inspectorTween);
			return;
		}

		RebuildInspectorContent(building);
		FitInspector();
		if (!wasVisible)
			AnimateAnchorIn(_inspectorAnchor, ref _inspectorTween, -280f, 66f, -16f, 66f, new Vector2(8f, 0f));
	}

	internal void ShowBlueprintInlet(string portLabel, Control settings)
	{
		SetInspection(null, 0);
		ClearInspectorContent();
		_inspectTitle.Text = "蓝图输入口";
		_inspectDetailBadge.Text = portLabel;
		_inspectStatusDot.Hide();
		_inspectorBody.AddChild(settings);
		_inspectorDynamic.Add(settings);
		FitInspector();
		AnimateAnchorIn(_inspectorAnchor, ref _inspectorTween, -280f, 66f, -16f, 66f, new Vector2(8f, 0f));
	}

	public bool BlocksWorld(Vector2 viewportPosition) =>
		IsVisibleInTree() &&
		ContainsPoint(this, viewportPosition) &&
		(IsPickerOpen || ContainsPoint(_telemetryPod, viewportPosition) ||
		 (WorkspaceTabs != null && ContainsPoint(WorkspaceTabs, viewportPosition)) ||
		 ContainsPoint(_cardPanel, viewportPosition) || ContainsPoint(_categoryPanel, viewportPosition) ||
		 (_placementStripAnchor.Visible && ContainsPoint(_placementStrip, viewportPosition)) ||
		 (_inspectorAnchor.Visible && ContainsPoint(_inspector, viewportPosition)) ||
		 ContainsPoint(_bottomRightAnchor, viewportPosition));

	// -------------------------------------------------------------------------
	// Module A: Top Telemetry Pod
	// -------------------------------------------------------------------------

	private void BuildTelemetryPod()
	{
		_topPodAnchor = new HBoxContainer
		{
			Name = "TopTelemetryAnchor",
			Alignment = BoxContainer.AlignmentMode.Center,
			AnchorLeft = 0f,
			AnchorRight = 1f,
			AnchorTop = 0f,
			AnchorBottom = 0f,
			OffsetTop = 54f,
			OffsetBottom = 96f,
			GrowVertical = GrowDirection.End,
			MouseFilter = MouseFilterEnum.Ignore
		};
		AddChild(_topPodAnchor);

		_telemetryPod = new ChamferPanelContainer
		{
			Name = "TopTelemetryPod",
			Cut = 8f,
			AllCorners = true,
			CustomMinimumSize = new Vector2(0, 42),
			SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
			SizeFlagsVertical = SizeFlags.ShrinkBegin,
			MouseFilter = MouseFilterEnum.Stop
		};
		_topPodAnchor.AddChild(_telemetryPod);

		var margin = MakeMargin(10, 6, 10, 6);
		_telemetryPod.AddChild(margin);

		var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
		row.AddThemeConstantOverride("separation", 8);
		margin.AddChild(row);
		var modeTag = MakeLabel("操作", StyleManager.Instance.UiFont, StyleManager.Instance.SizeMicroTag, StyleManager.Instance.InkSecondary);
		row.AddChild(modeTag);

		// 1. Mode Pill
		_modeBadge = new ModeBadgeControl();
		row.AddChild(_modeBadge);

		// 2. Core Economy Readout (the pause menu keeps the full ledger)
		_econDivider = MakeVerticalDivider();
		_econDivider.Visible = !_freeBuildMode;
		row.AddChild(_econDivider);

		var econRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, Visible = !_freeBuildMode };
		econRow.AddThemeConstantOverride("separation", 8);
		row.AddChild(econRow);
		econRow.AddChild(MakeLabel("余额", StyleManager.Instance.UiFont, StyleManager.Instance.SizeMicroTag, StyleManager.Instance.InkSecondary));
		_econRow = econRow;

		_moneyWell = new RecessedSlotContainer { CustomMinimumSize = new Vector2(78, 28) };
		var moneyMargin = MakeMargin(10, 2, 10, 2);
		_moneyWell.AddChild(moneyMargin);
		_moneyLabel = MakeLabel("¥100", StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeDataHero, StyleManager.Instance.SignalAmber);
		_moneyLabel.HorizontalAlignment = HorizontalAlignment.Center;
		moneyMargin.AddChild(_moneyLabel);
		econRow.AddChild(_moneyWell);

		_engineRow = new HBoxContainer { Name = "EngineInventory", Visible = false };
		row.AddChild(_engineRow);
		_engineUsage = MakeLabel("", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		_engineRow.AddChild(_engineUsage);
		for (int i = 0; i < _discardEngine.Length; i++)
		{
			int level = i + 1;
			var discard = new Button { Name = $"DiscardEngine{level}", FocusMode = FocusModeEnum.None,
				TooltipText = "永久废弃一个已上传引擎，不返还物料或信用点。" };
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

		_placementIcon = new MachineThumbControl();
		row.AddChild(_placementIcon);

		_placementTitleLabel = MakeLabel("切割机 (1×1) · 朝右 →", StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeLabelControl, StyleManager.Instance.InkPrimary);
		row.AddChild(_placementTitleLabel);

		row.AddChild(MakeVerticalDivider());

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
			OffsetTop = 66f,
			OffsetBottom = 66f,
			GrowHorizontal = GrowDirection.Begin,
			GrowVertical = GrowDirection.End,
			MouseFilter = MouseFilterEnum.Ignore
		};
		AddChild(_inspectorAnchor);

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

		var badgeWell = new RecessedSlotContainer();
		var badgeMargin = MakeMargin(6, 2, 6, 2);
		badgeWell.AddChild(badgeMargin);
		_inspectDetailBadge = MakeLabel("", StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeMicroTag, StyleManager.Instance.InkSecondary);
		badgeMargin.AddChild(_inspectDetailBadge);
		headerRow.AddChild(badgeWell);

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
		_inspectorBody.MinimumSizeChanged += FitInspector;
		Resized += FitInspector;
	}

	private void FitInspector()
	{
		float available = Mathf.Max(0, Size.Y - 204);
		var size = _inspectorBody.GetCombinedMinimumSize();
		// Reserve a gutter when the body overflows so the scrollbar cannot cover slots.
		float gutter = size.Y > available ? _inspectorScroll.GetVScrollBar().GetCombinedMinimumSize().X + 4 : 0;
		var minimum = new Vector2(Mathf.Max(236, size.X + gutter), Mathf.Min(size.Y, available));
		if (_inspectorScroll.CustomMinimumSize == minimum) return;
		_inspectorScroll.CustomMinimumSize = minimum;
		_inspector.ResetSize();
	}

	private void ClearInspectorContent()
	{
		foreach (var node in _inspectorDynamic)
		{
			_inspectorBody.RemoveChild(node);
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
	}

	private void RebuildInspectorContent(PlacedBuilding building)
	{
		_stockSale.Hide();
		_inspectTitle.Text = building.Definition.Name;
		_inspectTitle.TooltipText = building.Kind == BuildingKind.Belt ? "" : building.Definition.HoverDescription;
		var definition = building.Definition;
		var size = definition.RotatedSize(building.Rotation);
		_inspectDetailBadge.Text = definition.ProcessingLevel is int level
			? $"{size.X}×{size.Y} · Lv.{level}" : $"{size.X}×{size.Y}";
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

		if (building.Definition.IsBox && building.Blueprint != null)
		{
			_boxPortInspector = new BoxPortInspector(building, OpenStockSale);
			_productionView = _boxPortInspector.Production;
			_inspectorBody.AddChild(_boxPortInspector);
			_inspectorDynamic.Add(_boxPortInspector);
			_boxPortInspector.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			BuildBoxBlueprintSelector(building);
			if (building.ProcessingCores.Length != 0) _productionView.AddBoxRecipeCatalog(_boxPortInspector);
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
			var rate = MakeLabel($"物流上限 · 输出 {ProcessingStage.LogisticsItemsPerMinute:G4} 件/min", StyleManager.Instance.UiFont,
				StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
			_inspectorContent.AddChild(rate);
			_inspectorDynamic.Add(rate);
		}

		Control stock;
		if (building.Definition.ProcessingLevel.HasValue || building.Definition.IsBox)
			stock = _productionView = new ProductionStockView(building, OpenStockSale);
		else if (building.Kind == BuildingKind.Warehouse)
			stock = _warehouseView = new WarehouseView(building, TrackPicker, OpenStockSale, () => ConfigurationChanged?.Invoke());
		else if (building.Kind == BuildingKind.Splitter)
			stock = _splitterView = new SplitterView(building, TrackPicker, OpenStockSale, StockWorld,
				() => ConfigurationChanged?.Invoke());
		else
			stock = _stockView = new InspectorStockView(building, OpenStockSale);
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

	private void OpenStockSale(ItemInfo slot, StockLocation location)
	{
		if (slot.ItemId is { } item) OpenStockSale(slot, location, item, checkDisplayedItem: true);
	}

	private void OpenStockSale(ItemInfo slot, StockLocation location, string itemId) =>
		OpenStockSale(slot, location, itemId, checkDisplayedItem: false);

	private void OpenStockSale(ItemInfo slot, StockLocation location, string itemId, bool checkDisplayedItem)
	{
		if (StockWorld is not { FreeBuild: false } world) return;
		_openPicker?.Close(restoreFocus: false);
		_stockSale.Open(slot, itemId,
			() => _inspected == location.Owner && (!checkDisplayedItem || slot.ItemId == itemId)
				? world.AvailableForSale(location, itemId) : 0,
			quantity =>
			{
				if (!world.TrySell(location, itemId, quantity)) return false;
				StockSold?.Invoke();
				return true;
			});
	}

	private void BuildBoxBlueprintSelector(PlacedBuilding building)
	{
		int level = building.Definition.BoxLevel;

		var div = MakeHorizontalDivider();
		_inspectorBody.AddChild(div);
		_inspectorDynamic.Add(div);

		var selectHeading = MakeLabel($"选择 Lv.{level} 蓝图", StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);
		_inspectorBody.AddChild(selectHeading);
		_inspectorDynamic.Add(selectHeading);

		var selector = new VBoxContainer { Name = "BoxBlueprintSelector", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		selector.AddThemeConstantOverride("separation", 4);
		_inspectorBody.AddChild(selector);
		_inspectorDynamic.Add(selector);

		if (building.Blueprint != null)
		{
			var clearBtn = new TactileTabButton { Name = "ClearBoxBlueprint", LabelText = "清空蓝图", CustomMinimumSize = new Vector2(236, 28) };
			clearBtn.Pressed += () => BoxBlueprintSelected?.Invoke(building, null);
			selector.AddChild(clearBtn);
		}

		selector.AddChild(new BlueprintLibrary(candidate => BoxBlueprintSelected?.Invoke(building, candidate),
			building, candidate => candidate.Level == level && (BlueprintFilter?.Invoke(candidate) ?? true),
			showPrice: !_freeBuildMode, emptyText: $"此文件夹没有 Lv.{level} 蓝图") { Name = "BoxBlueprintLibrary" });

		if (!_freeBuildMode)
		{
			var openWb = new TactileTabButton { LabelText = "打开蓝图工作台 [G]", Active = false, CustomMinimumSize = new Vector2(236, 28) };
			openWb.Pressed += () => WorkbenchRequested?.Invoke();
			selector.AddChild(openWb);
		}
	}

	internal void ShowLoadWarnings(IReadOnlyList<string> warnings)
	{
		if (warnings.Count == 0) return;
		var dialog = new AcceptDialog { Title = "存档迁移提示", OkButtonText = "知道了" };
		dialog.Confirmed += dialog.QueueFree;
		dialog.Canceled += dialog.QueueFree;
		var scroll = new ScrollContainer
		{
			CustomMinimumSize = new Vector2(380, 140),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		var label = MakeLabel(string.Join("\n\n", warnings), StyleManager.Instance.UiFont,
			StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalAmber);
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		scroll.AddChild(label);
		dialog.AddChild(scroll);
		AddChild(dialog);
		Callable.From(() => dialog.PopupCentered()).CallDeferred();
	}

	internal static string PortSide(Vector2I facing) => facing switch
	{
		{ X: 1 } => "右", { X: -1 } => "左", { Y: 1 } => "下", _ => "上"
	};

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
	}

	private static string StockHeading(PlacedBuilding building)
	{
		if (building.Definition.IsBox)
			return building.Box != null
				? $"盒子 Lv.{building.Definition.BoxLevel} · {building.ProcessingCores.Length} 个加工核心"
				: $"盒子 Lv.{building.Definition.BoxLevel}";
		if (building.Definition.SourceItemId is string id)
		{
			var item = ItemManager.Instance.GetInfo(id);
			return $"{item.Name}储量 ({building.RemainingStock}/{building.InputCapacity}) · 难度 {item.ProcessingDifficulty}";
		}
		if (building.Kind == BuildingKind.ResearchLab)
			return $"输入缓存 ({building.InputCount}/{building.InputCapacity})";
		if (building.Definition.ProcessingLevel is int level)
			return $"加工等级 {level} · 输入 {building.InputCount}/{building.InputCapacity} · 输出 {building.OutputCount}/{building.OutputCapacity}";
		return building.Kind switch
		{
			BuildingKind.Warehouse => $"仓库缓存 ({building.InputCount}/{building.InputCapacity})",
			BuildingKind.Market => "交易状态",
			BuildingKind.Crossing => $"线路 {building.Definition.Variant % 3 + 1}/3 · {building.Definition.TransportRate} · 独立缓存",
			BuildingKind.Belt => $"运力 {building.Definition.ItemsPerMinute} 物品/min",
			_ => "运行缓存槽"
		};
	}

	public void RefreshProcessingProgress()
	{
		_productionView?.RefreshProgress();
	}

	private void RefreshProductionLight()
	{
		if (_inspected is not { } building) return;
		bool visible = (!building.Definition.RequiresRecipeSelection || building.SelectedRecipeId != null) &&
			GameManager.Instance.Settings.ShowsProductionLight(building);
		_inspectStatusDot.Visible = visible;
		if (visible) _inspectStatusDot.StatusColor = StyleManager.Instance.ProductionLightColor(building.IsProducing);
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

		_cursorCoordLabel = MakeLabel("A01", StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalCyan);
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
		if (_category == category) return;
		_category = category;
		RebuildCategoryCards();
		_cardScroll.ScrollHorizontal = 0;
	}

	internal void RebuildCategoryCards()
	{
		_catalogUnlockCount = ResearchManager.Instance.UnlockCount;
		foreach (var child in _cardRow.GetChildren())
		{
			_cardRow.RemoveChild(child);
			child.QueueFree();
		}
		_cards.Clear();

		int slot = 1;
		if (_category == BlueprintCategory)
		{
			foreach (var blueprint in BlueprintManager.Instance.GetAll())
				if (blueprint.IsFavorite && (BlueprintFilter?.Invoke(blueprint) ?? true))
					AddCard(MachineManager.Instance.Create(blueprint.BoxKind), slot++, blueprint);
			if (_cards.Count == 0)
			{
				var style = StyleManager.Instance;
				var empty = MakeLabel("暂无已收藏蓝图", style.UiFont, style.SizeLabelControl, style.InkSecondary);
				empty.CustomMinimumSize = new Vector2(0, BuildCard.CardHeight);
				_cardRow.AddChild(empty);
			}
		}
		else
			foreach (var kind in Categories[_category].Kinds)
			{
				var definition = MachineManager.Instance.Create(kind);
				if (_freeBuildMode || !definition.Locked) AddCard(definition, slot++);
			}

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
		card.Affordable = CanAffordCard(card);
		string description = blueprint == null ? def.HoverDescription :
			card.PlacementCostText + "\n" + blueprint.Compiled.Summary;
		if (locked) description = !blueprint!.CanInstall ? "蓝图未通过扫描" : "包含未解锁的建筑 · " + description;
		InfoManager.Instance.Register(card, blueprint == null ? def.Name : $"{blueprint.Name} (Lv.{blueprint.Level})", description);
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

	private void UpdateBottomModules(bool animate)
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

	private BlueprintActionButton CreateMachineRecipeSelector(PlacedBuilding building)
	{
		var selected = building.SelectedRecipeId;
		var anchor = new BlueprintActionButton(selected != null && building.Definition.FindRecipe(selected) is { } current
			? $"加工配方 · {RecipeInfo.ProductName(current)}" : "选择加工配方",
			shortcutTag: "▾") { Name = "MachineRecipeSelector" };
		void Select(string? id)
		{
			if (_inspected != building || id == building.SelectedRecipeId) return;
			if (!building.TrySelectRecipe(id))
			{
				var dialog = new AcceptDialog { Title = "无法更换加工配方", DialogText = "配方必须可执行；请先等待当前加工结束并清空缓存与在途物品。" };
				dialog.Confirmed += dialog.QueueFree;
				dialog.Canceled += dialog.QueueFree;
				AddChild(dialog);
				dialog.PopupCentered();
				return;
			}
			UpdateInspectionReadouts(building);
			ConfigurationChanged?.Invoke();
		}
		var picker = SearchDropdown.Create(menu =>
		{
			if (selected != null) menu.AddOption(new BlueprintActionButton("清除加工配方") { Name = "Clear" }, () => Select(null));
			foreach (var recipe in building.Definition.Recipes)
			{
				if (!building.Definition.CanSelectRecipe(recipe)) continue;
				var row = new SquareToggle { Name = recipe.Id, ButtonPressed = selected == recipe.Id };
				menu.AddOption(row, () =>
				{
					row.SetPressedNoSignal(selected == recipe.Id);
					Select(recipe.Id);
				}, RecipeInfo.ProductName(recipe), recipe.Id);
				var strip = RecipeInfo.Create(recipe);
				strip.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
				row.TooltipText = $"{RecipeInfo.ProductName(recipe)} · {recipe.DurationTicks} 刻";
				row.AddChild(strip);
				strip.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterLeft);
				strip.OffsetLeft = SquareToggle.IndicatorGutter;
				var size = strip.GetCombinedMinimumSize();
				strip.OffsetTop = -size.Y / 2;
				strip.Size = size;
				row.CustomMinimumSize = new Vector2(Math.Max(200, SquareToggle.IndicatorGutter + size.X + 4), Math.Max(42, size.Y));
			}
		}, 1, "搜索产物名称或配方 ID", refreshOnCatalogChange: true);
		TrackPicker(picker);
		anchor.AddChild(picker);
		return anchor;
	}

	private BlueprintActionButton CreatePurchaseSelector(PlacedBuilding building)
	{
		static string Caption(string? id)
		{
			if (id == null) return "选择采购配方";
			var product = ItemManager.Instance.GetInfo(id);
			return $"¥{product.Value} >>> {product.Name}";
		}
		var choices = new Dictionary<string, Button>(StringComparer.Ordinal);
		var anchor = new BlueprintActionButton(Caption(building.GetInputSlotFilter(0)), shortcutTag: "▾") { Name = "BuyerPurchaseRecipe" };
		void Select(Recipe? recipe)
		{
			if (_inspected != building) return;
			string? item = recipe?.Outputs[0].ResourceId;
			building.SetInputSlotFilter(0, item);
			anchor.LabelText = Caption(item);
			foreach (var (id, row) in choices) row.SetPressedNoSignal(id == item);
			UpdateInspectionReadouts(building);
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
				menu.AddOption(row, () => Select(recipe), product.Name, recipe.Id);
			}
		}, 1, "搜索品名、物品或配方 ID", refreshOnCatalogChange: true);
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
			StyleManager.Instance.BorderStruct,
			topBevel: new Color(StyleManager.Instance.BevelLight, 0.45f),
			bottomShadow: StyleManager.Instance.BevelDark,
			allCorners: AllCorners);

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

/// <summary>
/// Mode Pill inside Top Telemetry Pod:
/// - Inspect: BorderStruct spine + "查看"
/// - Build: SignalCyan spine + #123532 backing + "建造中"
/// - Demolish: SignalCoral spine + #3A171A hazard hatching backing + "拆除 · 退50%"
/// </summary>
internal sealed partial class ModeBadgeControl : Control
{
	private HudMode _mode = HudMode.Inspect;
	public HudMode Mode
	{
		get => _mode;
		set
		{
			if (_mode == value) return;
			_mode = value;
			UpdateMinimumSize();
			QueueRedraw();
		}
	}

	public override Vector2 _GetMinimumSize() => _mode switch
	{
		HudMode.Demolish => new Vector2(106, 28),
		HudMode.Build => new Vector2(74, 28),
		_ => new Vector2(62, 28)
	};

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		(Color bg, Color spine, Color textCol, string label, bool hazard) = _mode switch
		{
			HudMode.Build => (StyleManager.Instance.SignalCyanBacking, StyleManager.Instance.SignalCyan, StyleManager.Instance.SignalCyan, "建造中", false),
			HudMode.Demolish => (StyleManager.Instance.SignalCoralBacking, StyleManager.Instance.SignalCoral, StyleManager.Instance.SignalCoral, "拆除 · 退50%", true),
			_ => (StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, StyleManager.Instance.InkPrimary, "查看", false)
		};

		DrawRect(rect, bg);
		if (hazard)
			StyleManager.Instance.DrawHazardHatching(this, rect.Grow(-1f), new Color(StyleManager.Instance.SignalCoral, 0.24f), 8f, 2f);
		DrawRect(rect, new Color(spine, 0.55f), false, 1f);
		// 3px left status spine
		DrawRect(new Rect2(0, 0, 3f, Size.Y), spine);

		DrawString(
			StyleManager.Instance.UiBoldFont,
			new Vector2(8f, 19f),
			label,
			HorizontalAlignment.Center,
			Size.X - 10f,
			StyleManager.Instance.SizeLabelControl,
			textCol);
	}
}

/// <summary>Category segmented button with bottom 2px SignalCyan indicator bar and tactile press feedback.</summary>
internal sealed partial class TactileTabButton : Button
{
	private string _labelText = "";
	public string LabelText
	{
		get => _labelText;
		set { _labelText = value; QueueRedraw(); }
	}
	private bool _active;
	public bool Active
	{
		get => _active;
		set { if (_active != value) { _active = value; QueueRedraw(); } }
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

	public override void _Draw()
	{
		bool hovered = IsHovered();
		bool pressed = IsPressed();
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;

		var fill = Disabled ? style.SurfaceRecessed
			: _active ? style.SurfaceActive : (hovered ? style.SurfaceHover : style.SurfaceKeycap);
		var border = Disabled ? style.BorderStruct.Darkened(0.25f)
			: _active ? style.SignalCyan : (hovered ? style.BevelLight : style.BorderStruct);
		var topBevel = Disabled ? style.BevelDark : _active ? style.SignalCyan.Darkened(0.35f) : style.BevelLight;

		style.DrawKeycap(this, rect, fill, border, topBevel, style.BevelDark, topRightCut: 4f, pressed: pressed);

		if (_active && !Disabled)
		{
			float barY = rect.End.Y - (pressed ? 2f : 3f);
			DrawRect(new Rect2(3f, barY, Size.X - 6f, 2f), style.SignalCyan);
		}

		float textY = 20f + (pressed ? 2f : 0f);
		DrawString(
			_active && !Disabled ? style.UiBoldFont : style.UiFont,
			new Vector2(0f, textY),
			LabelText,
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

	public override Vector2 _GetMinimumSize()
	{
		float keyWidth = Mathf.Max(24f, _keyText.Length * 8f + 12f);
		if ((int)keyWidth % 2 != 0) keyWidth += 1f;
		float labelWidth = _actionText.Length * 13f + 10f;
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
			_actionText,
			HorizontalAlignment.Left,
			Size.X - capRect.End.X - 6f,
			StyleManager.Instance.SizeBodyMeta,
			_activeAccent ?? (_hovered && _clickable ? StyleManager.Instance.InkPrimary : StyleManager.Instance.InkSecondary));
	}
}

/// <summary>24x24 recessed machine thumbnail inside the Placement Strip.</summary>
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
