#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public enum HudMode { Inspect, Build, Demolish, Power }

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
	internal event Action<string, string, string>? LibraryBlueprintRenamed;
	internal event Action<BlueprintDeletion>? LibraryDeletionRequested;
	public event Action<PlacedBuilding, BoxBlueprint?>? BoxBlueprintSelected;
	public event Action? MenuRequested;
	public event Action? PauseToggleRequested;
	internal event Action? ConfigurationChanged;
	internal event Action<PlacedBuilding, string>? RecipeChosen;
	internal event Action? HudModeChanged;

	private static PackedScene? _scene;
	public static WorkshopHud Create() => (_scene ??= GD.Load<PackedScene>("res://scene/prefab/hud/workshop_hud.tscn")).Instantiate<WorkshopHud>();
	private static readonly PackedScene BoxConfigurationScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_box_configuration.tscn");
	private static readonly PackedScene InspectorReadoutScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_inspector_readout.tscn");
	private static readonly PackedScene ConstructionSiteScene = GD.Load<PackedScene>("res://scene/prefab/inspector/construction_site.tscn");
	private static readonly PackedScene BeltConfigurationScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_belt_configuration.tscn");
	private static readonly PackedScene LoadWarningsScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_load_warnings.tscn");
	private static readonly PackedScene RecipeBlockedScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_recipe_blocked.tscn");
	private static readonly PackedScene ProductTileScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_product_tile.tscn");
	private static readonly PackedScene MachineRecipeScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_machine_recipe.tscn");
	private static readonly PackedScene DisablePurchaseScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_disable_purchase.tscn");
	private static readonly PackedScene ClearRecipeScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_clear_recipe.tscn");
	private static readonly PackedScene RecipeOptionScene = GD.Load<PackedScene>("res://scene/prefab/hud/hud_recipe_option.tscn");
	private const int BlueprintCategory = 4;

	private static readonly BuildingKind[][] Categories =
	{
		[BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource, BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource, BuildingKind.Market, BuildingKind.Buyer],
		[BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2],
		[BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Warehouse, BuildingKind.Packer, BuildingKind.Unpacker, BuildingKind.Uploader],
		[BuildingKind.ResearchLab],
		[]
	};
	private static readonly string[] RotationNames = { "ui.right", "ui.down", "ui.left", "ui.up" };
	private static string FacingLabel(int rotation, bool mirrored) => L10n.Format(mirrored ? "ui.mirrored" : "ui.not_mirrored",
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
	private (Vector2I? Coordinate, PlacedBuilding? Building, int TotalBuildings) _cursorTelemetry;

	// Module B: Floating Build Dock
	private VBoxContainer _buildDockAnchor = null!;
	private ChamferPanelContainer _cardPanel = null!;
	private ChamferPanelContainer _categoryPanel = null!;
	private ScrollContainer _cardScroll = null!;
	private HBoxContainer _cardRow = null!;

	// Module C: Placement Strip
	private HBoxContainer _placementStripAnchor = null!;
	private Control _placementStrip = null!;
	private KeycapActionChip _variantChip = null!;
	private KeycapActionChip _reselectChip = null!, _rotateChip = null!;
	private BuildingVariantStrip _variantStrip = null!;
	private HBoxContainer _operationHints = null!;
	private PanelContainer _placementCostPanel = null!;
	private Label _placementFunds = null!, _placementFacing = null!;
	private ConstructionMaterials _placementMaterials = null!;
	private (Credits Cost, bool Affordable)? _displayedFunds;

	// Module D: Contextual Inspector
	private HBoxContainer _inspectorAnchor = null!;
	private ChamferPanelContainer _inspector = null!;
	private InspectorSubPanel _subInfo = null!;
	private ScrollContainer _inspectorScroll = null!;
	private VBoxContainer _inspectorBody = null!;
	private Label _inspectTitle = null!;
	private Label _inspectStatusText = null!;
	private StatusDotControl _inspectStatusDot = null!;
	private BaseButton _inspectPower = null!;
	private SearchDropdown? _openPicker;
	private BlueprintLibraryWindow? _boxBrowser;
	private Label _notice = null!;
	private Tween? _noticeTimer;
	private FactoryWorld? _stockWorld;
	internal FactoryWorld? StockWorld
	{
		get => _stockWorld;
		set
		{
			if (_stockWorld == value) return;
			if (_stockWorld != null && IsInsideTree()) _stockWorld.BuildingPowerChanged -= OnBuildingPowerChanged;
			_stockWorld = value;
			if (_stockWorld != null && IsInsideTree()) _stockWorld.BuildingPowerChanged += OnBuildingPowerChanged;
		}
	}
	internal event Action? StockChanged;
	public bool IsPickerOpen => _openPicker != null || _boxBrowser?.Visible == true;
	private InspectorStockView? _stockView;
	private Label? _stockHeading;
	private BlueprintActionButton? _purchaseSelector;
	private BaseButton? _recipeSelector, _boxSelector;
	private ProductionStockView? _productionView;
	private ConstructionMaterials? _missingParts;
	private Label? _missingFunds, _missingPartsHeading, _constructionNotice;
	private (Credits Funds, InstallationParts Parts, bool Locked)? _shownShortfall;
	private int _inspectionData = -1, _inspectionCapacity = -1;
	private bool _inspectionHasProject;
	private BoxPortInspector? _boxPortInspector;
	private PortOutputView? _portOutputView;
	private WarehouseView? _warehouseView;
	private SplitterView? _splitterView;
	private CrossingView? _crossingView;
	private UploaderTargetPicker? _uploaderTargetPicker;
	private int _warehouseInputMask;
	private const float InspectorTop = GlobalSessionUI.HeaderHeight + 8f;

	// Module E: Bottom-Right Telemetry & Keybind Legend
	private VBoxContainer _bottomRightAnchor = null!;
	private HBoxContainer _keybindLegend = null!;
	private KeycapActionChip _buildKeyChip = null!;
	private KeycapActionChip _demolishKeyChip = null!;
	private KeycapActionChip _powerKeyChip = null!;
	private KeycapActionChip _returnKeyChip = null!;
	private KeycapActionChip _menuKeyChip = null!;

	// State
	private HudMode _mode = HudMode.Inspect;
	private BuildingKind? _selectedKind;
	private int _category;
	private Credits _money = -1;
	private PlacedBuilding? _inspected;
	private string? _inspectedRecipeKey;
	private BoxBlueprint? _inspectedBlueprint;
	private CompiledBoxData? _inspectedCompiledBox;
	private BoxRuntime? _inspectedBox;
	private bool _boxBlueprintOptionsDirty;
	private bool _freeBuildMode;
	public Func<BoxBlueprint, bool>? BlueprintFilter { get; set; }
	private long _lastPlayTimeSeconds = -1;
	private bool _timePaused;
	private int _catalogUnlockCount = -1;
	private (BuildingDefinition? Definition, int Rotation, bool Mirrored) _selection;
	private int? _groupRotation;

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
		if (_stockWorld != null) _stockWorld.BuildingPowerChanged += OnBuildingPowerChanged;
		GameManager.Instance.SettingsChanged += RefreshProductionLight;
		BlueprintManager.Instance.BlueprintsChanged += RefreshFavoriteCards;
		RefreshFavoriteCards();
	}

	public override void _ExitTree()
	{
		if (_stockWorld != null) _stockWorld.BuildingPowerChanged -= OnBuildingPowerChanged;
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
		_playTimeLabel = GetNode<Label>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Time");
		_pauseKeyChip = GetNode<KeycapActionChip>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Pause");
		_cursorCoordLabel = GetNode<Label>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Coordinates");
		_cursorTargetLabel = GetNode<Label>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Target");
		_buildDockAnchor = GetNode<VBoxContainer>("FloatingBuildDockAnchor");
		_cardPanel = GetNode<ChamferPanelContainer>("FloatingBuildDockAnchor/BuildCardStrip");
		_categoryPanel = GetNode<ChamferPanelContainer>("FloatingBuildDockAnchor/BuildCategoryBar");
		_cardScroll = GetNode<ScrollContainer>("FloatingBuildDockAnchor/BuildCardStrip/Margin/Carousel/CardScroll");
		StyleManager.Instance.StyleScrollContainer(_cardScroll);
		_cardRow = GetNode<HBoxContainer>("FloatingBuildDockAnchor/BuildCardStrip/Margin/Carousel/CardScroll/BuildCards");
		_placementStripAnchor = GetNode<HBoxContainer>("PlacementStripAnchor");
		_placementStrip = GetNode<Control>("PlacementStripAnchor/PlacementStrip");
		_variantChip = GetNode<KeycapActionChip>("PlacementStripAnchor/PlacementStrip/Margin/Hints/Variant");
		_rotateChip = GetNode<KeycapActionChip>("PlacementStripAnchor/PlacementStrip/Margin/Hints/Rotate");
		_reselectChip = GetNode<KeycapActionChip>("PlacementStripAnchor/PlacementStrip/Margin/Hints/Reselect");
		_variantStrip = GetNode<BuildingVariantStrip>("VariantStripAnchor/VariantStrip");
		_operationHints = GetNode<HBoxContainer>("OperationHints");
		_placementCostPanel = GetNode<PanelContainer>("PlacementCost");
		_placementFunds = GetNode<Label>("PlacementCost/Quote/PlacementFunds");
		_placementFacing = GetNode<Label>("PlacementFacing");
		_placementMaterials = GetNode<ConstructionMaterials>("PlacementCost/Quote/Materials");
		_inspectorAnchor = GetNode<HBoxContainer>("BuildingInspectorAnchor");
		_inspector = GetNode<ChamferPanelContainer>("BuildingInspectorAnchor/BuildingInspector");
		_subInfo = GetNode<InspectorSubPanel>("BuildingInspectorAnchor/SubInfoPanel");
		_inspectorScroll = GetNode<ScrollContainer>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/InspectorScroll");
		StyleManager.Instance.StyleScrollContainer(_inspectorScroll);
		_inspectorBody = GetNode<VBoxContainer>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/InspectorScroll/Body");
		_inspectTitle = GetNode<Label>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/Header/Title");
		_inspectStatusText = GetNode<Label>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/Header/Status");
		_inspectStatusDot = GetNode<StatusDotControl>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/Header/StatusDot");
		_inspectPower = GetNode<BaseButton>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/Header/PowerSwitch");
		_inspectPower.Toggled += poweredOn =>
		{
			if (_inspected is { } building) StockWorld?.SetBuildingPower(building, poweredOn);
		};
		_notice = GetNode<Label>("WorkshopNotice");
		_bottomRightAnchor = GetNode<VBoxContainer>("BottomRightAnchor");
		_keybindLegend = GetNode<HBoxContainer>("BottomRightAnchor/KeybindLegend");
		_buildKeyChip = GetNode<KeycapActionChip>("BottomRightAnchor/KeybindLegend/Build");
		_demolishKeyChip = GetNode<KeycapActionChip>("BottomRightAnchor/KeybindLegend/Demolish");
		_returnKeyChip = GetNode<KeycapActionChip>("BottomRightAnchor/KeybindLegend/Return");
		_powerKeyChip = GetNode<KeycapActionChip>("BottomRightAnchor/KeybindLegend/Power");
		_menuKeyChip = GetNode<KeycapActionChip>("BottomRightAnchor/KeybindLegend/Menu");
		for (int i = 0; i < Categories.Length; i++)
		{
			int category = i;
			var tab = GetNode<TactileTabButton>($"FloatingBuildDockAnchor/BuildCategoryBar/Margin/Categories/Category{i}");
			tab.Pressed += () => SelectCategory(category);
			_categoryButtons.Add(tab);
		}
		GetNode<KeycapActionChip>("FloatingBuildDockAnchor/BuildCategoryBar/Margin/Categories/Exit").Clicked += () => CancelRequested?.Invoke();
		_reselectChip.Clicked += () => CancelRequested?.Invoke();
		_bottomRightAnchor.ItemRectChanged += FitInspector;
		_inspector.MinimumSizeChanged += FitInspector;
		_inspectorBody.MinimumSizeChanged += FitInspector;
		_pauseKeyChip.Clicked += () => PauseToggleRequested?.Invoke();
		InfoManager.Instance.Register(_pauseKeyChip, "ui.space", "ui.pause_or_resume_game_time");
		_buildKeyChip.Clicked += () => ModeRequested?.Invoke(_mode == HudMode.Build ? HudMode.Inspect : HudMode.Build);
		_powerKeyChip.Clicked += () => ModeRequested?.Invoke(_mode == HudMode.Power ? HudMode.Inspect : HudMode.Power);
		_demolishKeyChip.Clicked += () => ModeRequested?.Invoke(_mode == HudMode.Demolish ? HudMode.Inspect : HudMode.Demolish);
		_returnKeyChip.Clicked += () => CancelRequested?.Invoke();
		_menuKeyChip.Clicked += () => MenuRequested?.Invoke();

		SetEconomy(GameManager.Instance.Funds);
		SetPlayTime(GameManager.Instance.PlayTimeTicks);
		SetTimePaused(GameManager.Instance.IsPaused);
		SetCursorTelemetry(null, null, 0);
		SetHudMode(HudMode.Inspect, animate: false);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		SetTimePaused(_timePaused);
		SetCursorTelemetry(_cursorTelemetry.Coordinate, _cursorTelemetry.Building, _cursorTelemetry.TotalBuildings);
		if (_groupRotation.HasValue) SetGroupRotation(_groupRotation);
		else if (_selection.Definition != null) SetSelection(_selection.Definition, _selection.Rotation, _selection.Mirrored);
		if (_inspected is { } building)
		{
			_inspectTitle.Text = L10n.Text(building.Definition.Name);
			_inspectTitle.TooltipText = building.Kind == BuildingKind.Belt ? "" : L10n.Text(building.Definition.HoverDescription);
			if (_purchaseSelector != null) _purchaseSelector.Text = L10n.Text("ui.select_purchase_recipe");
			_shownShortfall = null;
			UpdateInspectionReadouts(building);
		}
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
		_powerKeyChip.ActiveAccent = mode == HudMode.Power ? StyleManager.Instance.SignalAmber : null;
		_returnKeyChip.Visible = mode is HudMode.Demolish or HudMode.Power;
		_operationHints.Visible = mode != HudMode.Build;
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
			int variantCount = MachineManager.Instance.DemoVariantCount(definition.Kind);
			_variantChip.Visible = variantCount > 1;
			_variantChip.ActionText = cornerLayout ? "ui.change_bend" : definition.Kind == BuildingKind.Crossing ? "ui.switch_route" : "ui.change_type";
			if (variantCount > 1) _variantStrip.ShowVariants(definition.Kind, definition.Variant, variantCount);
			else _variantStrip.HideVariants();
			string facing;
			if (cornerLayout && definition.InputPorts.Count == 1 && definition.OutputPorts.Count == 1)
			{
				var input = definition.InputPorts[0].InWorld(Vector2I.Zero, definition.Size, rotationSteps, mirrored);
				var output = definition.OutputPorts[0].InWorld(Vector2I.Zero, definition.Size, rotationSteps, mirrored);
				facing = L10n.Format("ui.in_out", PortSide(input.Facing), PortSide(output.Facing),
					L10n.Text(mirrored ? "ui.mirror" : "ui.not_mirrored_44fe19"));
			}
			else facing = FacingLabel(rotationSteps, mirrored);
			_placementFacing.Text = definition.SourceItemId != null && definition.InitialItems.Count > 0
				? L10n.Format("ui.items", definition.InitialItems[0].Amount, facing) : facing;
			_placementFacing.ResetSize();
		}
		else
		{
			HidePlacementCursor();
			_variantStrip.HideVariants();
		}

		UpdateBottomModules(animate: changed, userInitiated: userInitiated);
	}

	public void SelectSlotIndex(int zeroBasedIndex)
	{
		if (_mode != HudMode.Build || _selectedKind.HasValue) return;
		if ((uint)zeroBasedIndex < (uint)_cards.Count)
			SelectCard(_cards[zeroBasedIndex]);
	}


	internal void SetGroupRotation(int? steps)
	{
		_groupRotation = steps;
		_variantStrip.HideVariants();
		if (!steps.HasValue) { HidePlacementCursor(); return; }
		_placementFacing.Text = L10n.Format("ui.building_group_r_rotate", steps.Value * 90);
		_placementFacing.ResetSize();
	}

	internal void SetPlacementCost(Credits cost, InstallationParts parts)
	{
		bool affordable = _freeBuildMode || FactoryWorld.CanAffordPlacement(_money, cost);
		_placementMaterials.DisplayQuote(parts, _freeBuildMode ? parts : StockWorld?.AvailableParts ?? default);
		if (_displayedFunds != (cost, affordable))
		{
			_displayedFunds = (cost, affordable);
			_placementFunds.Text = $"¥{cost}";
			_placementFunds.AddThemeColorOverride("font_color", affordable ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCoral);
		}
		_placementCostPanel.ResetSize();
	}

	private static string EngineCostText(EngineStock engines) => engines switch
	{
		{ Level1: 0 } => L10n.Format("ui.engine_ii", engines.Level2),
		{ Level2: 0 } => L10n.Format("ui.engine_i", engines.Level1),
		_ => L10n.Format("ui.engine_i_ii", engines.Level1, engines.Level2),
	};

	internal static string PartsCostText(InstallationParts parts)
	{
		string text = parts.Engines.Total == 0 ? "" : EngineCostText(parts.Engines);
		if (parts.SmallEngines > 0) text += (text.Length == 0 ? "" : " + ") + L10n.Format("ui.small_folding_engine", parts.SmallEngines);
		if (parts.Transceivers > 0) text += (text.Length == 0 ? "" : " + ") + L10n.Format("ui.gravitational_wave_transceiver", parts.Transceivers);
		return text;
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
		_cursorTelemetry = (coordinate, building, totalBuildings);
		if (coordinate is { } position)
		{
			_cursorCoordLabel.Text = position.ToString();
			_cursorCoordLabel.Visible = true;
			_cursorTargetLabel.Text = $"· {(building != null ? building.Definition.Name : L10n.Text("ui.empty_tile"))}";
			_cursorTargetLabel.AddThemeColorOverride(
				"font_color",
				building != null ? StyleManager.Instance.InkPrimary : StyleManager.Instance.InkSecondary);
		}
		else
		{
			_cursorCoordLabel.Visible = false;
			_cursorTargetLabel.Text = L10n.Format("ui.machines", totalBuildings);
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
			_pauseKeyChip.ActionText = paused ? "ui.paused" : "ui.pause";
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


	internal void ShowNotice(string text)
	{
		_noticeTimer?.Kill();
		_notice.Text = L10n.Text(text);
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
		if (!wasVisible)
			AnimateAnchorIn(_inspectorAnchor, ref _inspectorTween, -280f, InspectorTop, -16f, InspectorTop, new Vector2(8f, 0f));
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
		_inspectPower.Hide();
		_inspectorBody.AddChild(settings);
		_inspectorDynamic.Add(settings);
		FitInspector();
		AnimateAnchorIn(_inspectorAnchor, ref _inspectorTween, -280f, InspectorTop, -16f, InspectorTop, new Vector2(8f, 0f));
	}

	internal static Rect2? TutorialRect(Control? control) => control is { } c && c.IsVisibleInTree()
		? c.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, c.Size) : null;

	internal Rect2? TutorialObstruction
	{
		get
		{
			var panel = TutorialRect(_inspectorAnchor);
			if (_openPicker?.TutorialPanel is { } picker) return panel?.Merge(picker) ?? picker;
			return panel;
		}
	}

	internal Rect2? TutorialModeTarget(HudMode mode) => mode == _mode ? null : TutorialRect(mode switch
	{
		HudMode.Build => _buildKeyChip,
		HudMode.Power => _powerKeyChip,
		HudMode.Demolish => _demolishKeyChip,
		_ => _mode == HudMode.Build ? _buildKeyChip : _returnKeyChip
	});

	private static int BuildCategory(BuildingKind kind)
	{
		for (int i = 0; i < Categories.Length; i++)
			if (Array.IndexOf(Categories[i], kind) >= 0) return i;
		return -1;
	}

	internal void ShowTutorialBuildCategory(BuildingKind kind)
	{
		int category = BuildCategory(kind);
		if (category < 0 || _categoryButtons[category].Disabled) return;
		SelectCategory(category);
		foreach (var card in _cards)
			if (card.Kind == kind && card.Blueprint == null)
			{
				ScrollTutorialCard(card);
				break;
			}
	}

	private void ScrollTutorialCard(Control card) =>
		// Newly built cards receive their sizes from the container after this input event.
		Callable.From(() =>
		{
			if (GodotObject.IsInstanceValid(card) && card.IsVisibleInTree()) _cardScroll.EnsureControlVisible(card);
		}).CallDeferred();

	internal Rect2? TutorialBuildTarget(BuildingKind kind)
	{
		if (_mode != HudMode.Build) return TutorialModeTarget(HudMode.Build);
		if (_selectedKind.HasValue) return _selectedKind == kind ? null : TutorialRect(_reselectChip);
		int category = BuildCategory(kind);
		if (category >= 0 && category != _category) return TutorialRect(_categoryButtons[category]);
		foreach (var card in _cards)
			if (card.Kind == kind && card.Blueprint == null) return TutorialScrollTarget(card, _cardScroll);
		return null;
	}

	internal static Rect2? TutorialScrollTarget(Control? control, ScrollContainer scroll)
	{
		if (TutorialRect(control) is not { } rect || TutorialRect(scroll) is not { } visible) return null;
		var clipped = rect.Intersection(visible);
		if (clipped.HasArea()) return clipped;
		// Point at the scrollable edge without taking control of the player's scroll position.
		if (rect.Position.X >= visible.End.X) return new Rect2(visible.End.X - 16, visible.Position.Y, 16, visible.Size.Y);
		if (rect.End.X <= visible.Position.X) return new Rect2(visible.Position, new Vector2(16, visible.Size.Y));
		float y = rect.Position.Y >= visible.End.Y ? visible.End.Y - 16 : visible.Position.Y;
		return new Rect2(visible.Position.X, y, visible.Size.X, 16);
	}

	internal Rect2? TutorialRotateTarget => TutorialRect(_rotateChip);
	internal Rect2? TutorialVariantTarget => TutorialRect(_variantChip);
	internal Rect2? TutorialReselectTarget => TutorialRect(_reselectChip);
	internal Rect2? TutorialPauseTarget => TutorialRect(_pauseKeyChip);
	internal Rect2? TutorialRecipeTarget => _openPicker != null ? _openPicker.TutorialOption(RecipeManager.IronSmeltingId)
		: TutorialScrollTarget(_recipeSelector, _inspectorScroll);
	internal Rect2? TutorialInstallTarget(string? blueprintId) => _boxBrowser?.Visible == true ? _boxBrowser.TutorialInstallTarget(blueprintId)
		: TutorialScrollTarget(_boxSelector, _inspectorScroll);
	internal Rect2? TutorialStockTarget(FactoryWorld world) => IsPickerOpen ? null : ItemInfo.FindTutorialStockTarget(_inspectorBody, world);

	public bool BlocksWorld(Vector2 viewportPosition) =>
		IsVisibleInTree() &&
		ContainsPoint(this, viewportPosition) &&
		(IsPickerOpen || SessionUI?.BlocksWorld(viewportPosition) == true ||
		 ContainsPoint(_cardPanel, viewportPosition) || ContainsPoint(_categoryPanel, viewportPosition) ||
		 (_placementStripAnchor.Visible && ContainsPoint(_placementStrip, viewportPosition)) ||
		 ContainsPoint(_inspector, viewportPosition) || ContainsPoint(_subInfo, viewportPosition) ||
		 ContainsPoint(_bottomRightAnchor, viewportPosition));


	private void FitInspector()
	{
		const float panelGap = 8f;
		float top = InspectorTop;
		if (_inspectorAnchor.OffsetTop != top) _inspectorAnchor.OffsetTop = _inspectorAnchor.OffsetBottom = top;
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
			float height = Size.Y - top - 16 - _subInfo.GetTabBar().GetCombinedMinimumSize().Y - frame.Y;
			_boxPortInspector.FitGraphPage(Mathf.Clamp(width, 1, 480), height);
		}
	}

	private void ClearInspectorContent()
	{
		_subInfo.ClearPages();
		foreach (var node in _inspectorDynamic)
		{
			node.GetParent().RemoveChild(node);
			node.QueueFree();
		}
		_inspectorDynamic.Clear();
		_inspectorScroll.ScrollVertical = 0;
		_missingParts = null;
		_missingFunds = _missingPartsHeading = _constructionNotice = null;
		_shownShortfall = null;
		_stockView = null;
		_stockHeading = null;
		_purchaseSelector = null;
		_recipeSelector = _boxSelector = null;
		_productionView = null;
		_boxPortInspector = null;
		_warehouseView = null;
		_splitterView = null;
		_portOutputView = null;
		_crossingView = null;
		_uploaderTargetPicker = null;
	}

	private void RebuildInspectorContent(PlacedBuilding building)
	{
		ItemInfo.StockInteraction? interact = !_freeBuildMode && StockWorld is { FreeBuild: false } ? InteractWithStock : null;
		_inspectTitle.Text = building.Definition.Name;
		_inspectTitle.TooltipText = building.Kind == BuildingKind.Belt ? "" : building.Definition.HoverDescription;
		ClearInspectorContent();

		_inspectedRecipeKey = building.SelectedRecipeId;
		_inspectedBlueprint = building.Blueprint;
		_inspectedCompiledBox = building.CompiledBox;
		_inspectedBox = building.Box;
		_boxBlueprintOptionsDirty = false;

		RefreshProductionLight();
		if (building.PendingPurchase)
		{
			var site = ConstructionSiteScene.Instantiate<VBoxContainer>();
			_missingFunds = site.GetNode<Label>("Funds");
			_missingPartsHeading = site.GetNode<Label>("MaterialsHeading");
			_constructionNotice = site.GetNode<Label>("Notice");
			_missingParts = site.GetNode<ConstructionMaterials>("MissingParts");
			foreach (ItemInfo slot in _missingParts.GetChildren())
			{
				slot.Disabled = true;
				slot.MouseFilter = MouseFilterEnum.Pass; // Read-only, but expose the normal item tooltip.
			}
			_inspectorBody.AddChild(site);
			_inspectorDynamic.Add(site);
			RefreshConstructionSite(building);
			return;
		}

		if (building.Definition.RequiresRecipeSelection)
		{
			var selector = CreateMachineRecipeSelector(building);
			_inspectorBody.AddChild(selector);
			_inspectorDynamic.Add(selector);
			if (_inspectedRecipeKey == null) return;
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
			_uploaderTargetPicker = UploaderTargetPicker.Create(building.Machine!, inventory, () => ConfigurationChanged?.Invoke());
			_inspectorBody.AddChild(_uploaderTargetPicker);
			_inspectorDynamic.Add(_uploaderTargetPicker);
		}

		if (building.Definition.IsBox && building.Blueprint != null)
		{
			_boxPortInspector = BoxPortInspector.Create(building, interact, _subInfo);
			_productionView = _boxPortInspector.Production;
			_inspectorBody.AddChild(_boxPortInspector);
			_inspectorDynamic.Add(_boxPortInspector);
			BuildBoxBlueprintSelector(building);
			return;
		}

		if (!building.Definition.RequiresRecipeSelection && building.ProcessingCores.Length <= 1 && building.Kind != BuildingKind.Splitter)
		{
			_stockHeading = InspectorReadoutScene.Instantiate<Label>();
			_stockHeading.Text = StockHeading(building);
			_inspectorBody.AddChild(_stockHeading);
			_inspectorDynamic.Add(_stockHeading);
		}
		if (building.Definition.SourceItemId != null)
		{
			var rate = InspectorReadoutScene.Instantiate<Label>();
			rate.Text = L10n.Format("ui.logistics_limit_items_min", BuildingManager.TicksPerSecond * 60);
			_inspectorBody.AddChild(rate);
			_inspectorDynamic.Add(rate);
		}
		Control stock;
		if (building.Kind == BuildingKind.Buyer || building.Definition.SourceItemId != null)
			stock = _portOutputView = PortOutputView.Create(building, TrackPicker, interact, () => ConfigurationChanged?.Invoke());
		else if (building.Definition.ProcessingLevel.HasValue || building.Definition.IsBox)
			stock = _productionView = ProductionStockView.Create(building, interact);
		else if (building.Kind == BuildingKind.Warehouse)
			stock = _warehouseView = WarehouseView.Create(building, TrackPicker, interact, () => ConfigurationChanged?.Invoke());
		else if (building.Kind == BuildingKind.Splitter)
			stock = _splitterView = SplitterView.Create(building, TrackPicker, interact,
				() => ConfigurationChanged?.Invoke());
		else if (building.Kind == BuildingKind.CorridorPort)
		{
			var diagram = PortDiagram.Create(building, (facing, port) =>
			{
				var toggle = VerticalSwitch.Create();
				toggle.TooltipText = $"{PortSide(facing)} · {L10n.Text("ui.two_way_port")}";
				toggle.SetPressedNoSignal(building.IsOutputConfigured(port));
				toggle.Toggled += enabled =>
				{
					building.SetOutputEnabled(port, enabled);
					SoundTriggers.Pulse(SoundCue.Configure);
					ConfigurationChanged?.Invoke();
				};
				return toggle;
			});
			_inspectorBody.AddChild(diagram);
			_inspectorDynamic.Add(diagram);
			stock = _stockView = InspectorStockView.Create(building, interact);
		}
		else if (building.Kind == BuildingKind.Crossing)
			stock = _crossingView = CrossingView.Create(building, interact, () =>
			{
				if (_inspected != building || StockWorld?.TryCycleCrossingRoute(building) != true) return;
				UpdateInspectionReadouts(building);
				ConfigurationChanged?.Invoke();
			});
		else
			stock = _stockView = InspectorStockView.Create(building, interact);
		_inspectorBody.AddChild(stock);
		_inspectorDynamic.Add(stock);
		_warehouseView?.Refresh(building, _warehouseInputMask);

        if (building.Definition.IsBox)
            BuildBoxBlueprintSelector(building);
        else if (building.Kind == BuildingKind.Belt)
        {
            var inputOnly = BeltConfigurationScene.Instantiate<SquareToggle>();
            inputOnly.ButtonPressed = building.LogisticsInputOnly;
            InfoManager.Instance.Register(inputOnly, "ui.logistics_inputs_only",
                "ui.accept_deliveries_only_from_belts_crossings_and_splitters");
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
		var inventory = world.Inventory;
		bool changed = click.ButtonIndex == MouseButton.Right
			? inventory.Hand.Item != null && inventory.Sell(world, location.Owner.Cell)
			: inventory.Hand.Item == null
				? inventory.TakeStock(world, location, displayedId, packingLevel, bulk: click.ShiftPressed)
				: inventory.PutStock(world, location);
		if (changed) StockChanged?.Invoke();
	}

	private void BuildBoxBlueprintSelector(PlacedBuilding building)
	{
		var selector = BoxConfigurationScene.Instantiate<VBoxContainer>();
		_boxSelector = selector.GetNode<Button>("ChooseBoxBlueprint");
		_boxSelector.Pressed += OpenBoxBlueprintBrowser;
		var clear = selector.GetNode<Button>("ClearBoxBlueprint");
		clear.Visible = building.Blueprint != null;
		clear.Pressed += () => BoxBlueprintSelected?.Invoke(building, null);
		_inspectorBody.AddChild(selector);
		_inspectorDynamic.Add(selector);
	}

	private void OpenBoxBlueprintBrowser()
	{
		if (_inspected is not { Definition.IsBox: true } box) return;
		if (_boxBrowser == null)
		{
			_boxBrowser = BlueprintLibraryWindow.Create(candidate =>
			{
				if (_inspected is { } target)
					BoxBlueprintSelected?.Invoke(target, candidate);
			}, candidate => _inspected is { } target && target.Definition.BoxLevel == candidate.Level &&
				(BlueprintFilter?.Invoke(candidate) ?? true), showPrice: !_freeBuildMode,
				(id, oldName, newName) => LibraryBlueprintRenamed?.Invoke(id, oldName, newName),
				deletion => LibraryDeletionRequested?.Invoke(deletion));
			GetNode<CanvasLayer>("BrowserLayer").AddChild(_boxBrowser);
			VisibilityChanged += () => { if (!IsVisibleInTree()) _boxBrowser.Close(); };
		}
		_boxBrowser.Open(box);
	}

	internal void ShowLoadWarnings(IReadOnlyList<string> warnings)
	{
		if (warnings.Count == 0) return;
		var dialog = LoadWarningsScene.Instantiate<AcceptDialog>();
		dialog.Confirmed += dialog.QueueFree;
		dialog.Canceled += dialog.QueueFree;
		dialog.GetNode<Label>("Scroll/Warnings").Text = string.Join("\n\n", warnings.Select(warning => L10n.Text(warning)));
		AddChild(dialog);
		Callable.From(() => dialog.PopupCentered()).CallDeferred();
	}

	internal static string PortSide(Vector2I facing) => facing switch
	{
		{ X: 1 } => L10n.Text("game.right"), { X: -1 } => L10n.Text("game.left"), { Y: 1 } => L10n.Text("game.bottom"), _ => L10n.Text("game.top")
	};

	private void RefreshConstructionSite(PlacedBuilding building)
	{
		if (building.PendingPurchasePrice is not Credits price || StockWorld is not { } world) return;
		var demand = building.PendingPartsDemand;
		var missing = demand.IsEmpty ? default : demand.MissingFrom(world.AvailableParts);
		Credits funds = FactoryWorld.CanAffordPlacement(world.Money, price) ? 0 : price - world.Money;
		var shortfall = (funds, missing, building.BlueprintLocked);
		if (_shownShortfall == shortfall) return;
		_shownShortfall = shortfall;
		_missingFunds!.Visible = funds > 0;
		if (funds > 0) _missingFunds.Text = L10n.Format("ui.credits_short", funds);
		_missingPartsHeading!.Visible = !missing.IsEmpty;
		_missingParts!.Display(missing);
		_constructionNotice!.Visible = building.BlueprintLocked || funds == 0 && missing.IsEmpty;
		if (_constructionNotice.Visible) _constructionNotice.Text = building.BlueprintLocked ? "ui.waiting_for_the_technology_required_by_this_blueprint" : "ui.awaiting_settlement";
	}

	private void UpdateInspectionReadouts(PlacedBuilding building)
	{
		if ((_missingParts != null) != building.PendingPurchase || _inspectedRecipeKey != building.SelectedRecipeId || _boxBlueprintOptionsDirty || _inspectedBlueprint != building.Blueprint ||
			_inspectedCompiledBox != building.CompiledBox || _inspectedBox != building.Box)
		{
			RebuildInspectorContent(building);
			FitInspector();
			return;
		}
		if (building.PendingPurchase) { RefreshConstructionSite(building); return; }
		RefreshProductionLight();
		if (_stockHeading != null) _stockHeading.Text = StockHeading(building);
		_productionView?.Refresh();
		_boxPortInspector?.Refresh();
		_stockView?.Refresh(building);
		_warehouseView?.Refresh(building, _warehouseInputMask);
		_splitterView?.Refresh();
		_portOutputView?.Refresh();
		_crossingView?.Refresh();
		_uploaderTargetPicker?.RefreshTarget();
	}

	private static string StockHeading(PlacedBuilding building)
	{
		if (building.Definition.IsBox)
			return building.Box != null
				? L10n.Format("ui.box_lv_processing_cores", building.Definition.BoxLevel, building.ProcessingCores.Length)
				: L10n.Format("ui.box_lv", building.Definition.BoxLevel);
		if (building.Definition.SourceItemId is string id)
		{
			var item = ItemManager.Instance.GetInfo(id);
			return L10n.Format("ui.reserves_difficulty", L10n.Text(item.Name), building.RemainingStock, building.InputCapacity, item.ProcessingDifficulty);
		}
		if (building.Kind is BuildingKind.ResearchLab or BuildingKind.Uploader)
			return L10n.Format("ui.feed", building.InputCount, building.InputCapacity);
		if (building.Definition.ProcessingLevel is int level)
			return L10n.Format("ui.processing_lv_in_out", level, building.InputCount, building.InputCapacity,
				building.OutputCount, building.OutputCapacity);
		return building.Kind switch
		{
			BuildingKind.Warehouse => L10n.Format("ui.stock", building.InputCount, building.InputCapacity),
			BuildingKind.Market => L10n.Text("ui.trade_status"),
			BuildingKind.CorridorPort => L10n.Text("ui.two_way_port"),
			BuildingKind.Crossing => L10n.Format("ui.route_3", building.Definition.Variant % 3 + 1, building.Definition.TransportRate),
			BuildingKind.Belt => L10n.Format("ui.capacity_items_min", building.Definition.ItemsPerMinute),
			_ => L10n.Text("ui.cargo")
		};
	}

	public override void _Process(double delta)
	{
		if (!_inspectorAnchor.IsVisibleInTree()) return;
		if (_inspectorAnchor.OffsetTop != InspectorTop) FitInspector();
		if (_inspected == null || _productionView == null) return;
		var research = ResearchManager.Instance;
		int stored = research.StoredData, capacity = research.StoredDataCapacity;
		bool hasProject = research.Queue.Count > 0;
		if (_inspectionData == stored && _inspectionCapacity == capacity && _inspectionHasProject == hasProject) return;
		(_inspectionData, _inspectionCapacity, _inspectionHasProject) = (stored, capacity, hasProject);
		RefreshProductionLight();
		_productionView.RefreshProgress();
	}

	public void RefreshProcessingProgress()
	{
		_productionView?.RefreshProgress();
	}

	private void OnBuildingPowerChanged(PlacedBuilding building)
	{
		if (building == _inspected) UpdateInspectionReadouts(building);
	}

	private void RefreshProductionLight()
	{
		if (_inspected is not { } building) return;
		if (building.PendingPurchase)
		{
			_inspectStatusText.Text = "ui.under_construction";
			_inspectStatusText.Show();
			_inspectStatusDot.Hide();
			return;
		}
		var cores = building.ProcessingCores;
		_inspectPower.Show();
		_inspectPower.SetPressedNoSignal(building.PoweredOn);
		_inspectStatusText.Visible = !building.PoweredOn || !cores.IsEmpty;
		_inspectStatusDot.Visible = GameManager.Instance.Settings.ShowsProductionLight(building);
		bool running = building.IsProducing;
		_inspectStatusDot.StatusColor = StyleManager.Instance.ProductionLightColor(building.PoweredOn, running);
		if (!building.PoweredOn)
		{
			_inspectStatusText.Text = L10n.Text("ui.powered_off");
			return;
		}
		if (cores.IsEmpty) return;
		if (building.Kind == BuildingKind.Uploader)
		{
			var uploader = building.Machine!;
			_inspectStatusText.Text = _freeBuildMode ? L10n.Text("ui.uploads_in_factory_only") : uploader.UploadTargetSlot == null ? L10n.Text("ui.select_a_target_slot")
				: uploader.IsOutputBlocked ? L10n.Text("ui.waiting_for_target_slot") : L10n.Text("ui.waiting_for_items");
		}
		else _inspectStatusText.Text = running ? L10n.Text("ui.running") : building.Machine is { } machine && ProductionStockView.HasStudyRecipe(machine)
			? ProductionStockView.ResearchWaitingStatus(machine) : IdleCoreStatus(cores);
	}

	private static string IdleCoreStatus(ReadOnlySpan<ProcessingCore> cores)
	{
		bool blocked = false;
		foreach (var core in cores)
			foreach (var (_, stage) in core.Stages)
			{
				if (stage.StudyPausedForStorage) return ProductionStockView.StudyStoragePause;
				if (stage.AccelerationPaused) return L10n.Text("ui.acceleration_queue_empty");
				blocked |= stage.IsOutputBlocked;
			}
		return blocked ? L10n.Text("ui.output_blocked") : L10n.Text("ui.waiting_for_inputs");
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
			bool available = i == BlueprintCategory ? HasFavoriteBlueprint(blueprints) : HasBuildings(Categories[i]);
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
			foreach (var kind in Categories[_category])
				if (ShowsBuilding(kind)) AddCard(MachineManager.Instance.Create(kind), slot++);

		for (int i = 0; i < _categoryButtons.Count; i++)
			_categoryButtons[i].Active = i == _category;
	}

	private void AddCard(BuildingDefinition def, int slotNumber, BoxBlueprint? blueprint = null)
	{
		var kind = def.Kind;
		bool locked = blueprint != null && (!blueprint.CanInstall || !_freeBuildMode &&
			(def.Locked || ResearchManager.Instance.IsBlueprintLocked(blueprint)));
		var card = BuildCard.Create(kind, slotNumber, blueprint);
		card.Name = blueprint == null ? kind.ToString() : "Favorite_" + blueprint.Id;
		card.Disabled = locked;
		UpdateCardResources(card, StockWorld?.AvailableParts ?? default);
		string description = def.HoverDescription;
		if (locked) description += L10n.Text(blueprint!.CanInstall ? "ui.contains_locked_buildings_0a9c03" : "ui.blueprint_failed_validation");
		InfoManager.Instance.Register(card, blueprint == null ? def.Name : $"{blueprint.DisplayName} (Lv.{blueprint.Level})", description);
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
				const float left = 16f;
				float bottom = _bottomRightAnchor.OffsetBottom - _bottomRightAnchor.GetCombinedMinimumSize().Y - 8f;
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
		if (slideOffset.Y != 0)
		{
			tween.TweenProperty(anchor, "offset_top", baseTop, 0.11);
			tween.TweenProperty(anchor, "offset_bottom", baseBottom, 0.11);
		}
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
			var tile = ProductTileScene.Instantiate<ItemInfo>();
			tile.SetItem(product.ResourceId, product.Amount);
			return tile;
		}
		var section = MachineRecipeScene.Instantiate<VBoxContainer>();
		var current = building.SelectedRecipeId is { } id ? building.Definition.FindRecipe(id) : null;
		var anchor = _recipeSelector = section.GetNode<BlueprintActionButton>("MachineRecipeSelector");
		var content = section.GetNode<HBoxContainer>("Products");
		content.Visible = current is { Outputs.Count: > 0 };
		if (content.Visible && current != null)
		{
			if (current.ResearchOutputMultiplier > 0)
			{
				var study = content.GetNode<Label>("Study");
				study.Text = L10n.Format("ui.research_recipe", RecipeInfo.ProductName(current));
				study.Show();
			}
			else
			{
				content.GetNode<Label>("Production").Show();
				foreach (var product in current.Outputs) content.AddChild(ProductTile(product));
			}
		}
		void Select(Recipe? recipe)
		{
			string? next = recipe?.Id;
			if (_inspected != building || recipe != null && !building.Definition.CanSelectRecipe(recipe)) return;
			if (next == building.SelectedRecipeId)
			{
				if (next != null) RecipeChosen?.Invoke(building, next);
				return;
			}
			if (!building.TrySelectRecipe(next))
			{
				var dialog = RecipeBlockedScene.Instantiate<AcceptDialog>();
				dialog.Confirmed += dialog.QueueFree;
				dialog.Canceled += dialog.QueueFree;
				AddChild(dialog);
				dialog.PopupCentered();
				return;
			}
			UpdateInspectionReadouts(building);
			SoundTriggers.Pulse(SoundCue.Configure);
			if (next != null) RecipeChosen?.Invoke(building, next);
			ConfigurationChanged?.Invoke();
		}
		var picker = SearchDropdown.Create(menu =>
		{
			if (current != null)
			{
				var clear = ClearRecipeScene.Instantiate<BlueprintActionButton>();
				menu.AddOption(clear, () => Select(null));
			}
			foreach (var recipe in building.Definition.Recipes)
			{
				if (!building.Definition.CanSelectRecipe(recipe)) continue;
				var row = RecipeOptionScene.Instantiate<BlueprintActionButton>();
				row.Name = recipe.Id;
				if (current == recipe) row.Accent = BlueprintActionButton.AccentKind.Primary;
				var strip = row.GetNode<RecipeInfo>("Recipe");
				strip.SetRecipe(recipe);
				row.TooltipText = L10n.Format("ui.base_time", RecipeInfo.ProductName(recipe), GameManager.FormatDuration(recipe.DurationTicks));
				string names = "";
				foreach (var product in recipe.Outputs)
				{
					string name = product.ResourceId == RecipeManager.ResearchDataId ? L10n.Text("ui.research_data") : L10n.Text(ItemManager.Instance.GetInfo(product.ResourceId).Name);
					names = names.Length == 0 ? name : $"{names} {name}";
				}
				menu.AddOption(row, () => Select(recipe), names, recipe.Id);
				row.CustomMinimumSize = row.CustomMinimumSize.Max(strip.GetCombinedMinimumSize() + new Vector2(4, 4));
			}
		}, 1, L10n.Text("ui.search_products"), refreshOnCatalogChange: true, heading: L10n.Text("ui.select_recipe"));
		TrackPicker(picker);
		anchor.AddChild(picker);
		return section;
	}

	private Control CreatePurchaseSelector(PlacedBuilding building)
	{
		var section = MachineRecipeScene.Instantiate<VBoxContainer>();
		var anchor = _purchaseSelector = section.GetNode<BlueprintActionButton>("MachineRecipeSelector");
		anchor.Text = L10n.Text("ui.select_purchase_recipe");
		var content = section.GetNode<HBoxContainer>("Products");
		var strip = RecipeInfo.Create();
		content.AddChild(strip);
		void RefreshCurrent()
		{
			var recipe = building.GetInputSlotFilter(0) is { } itemId
				? building.Definition.FindRecipe(RecipeManager.PurchaseId(itemId)) : null;
			content.Visible = recipe != null;
			if (recipe != null) strip.SetRecipe(recipe);
		}
		RefreshCurrent();
		void Select(Recipe? recipe)
		{
			if (_inspected != building) return;
			string? item = recipe?.Outputs[0].ResourceId;
			if (building.GetInputSlotFilter(0) == item) return;
			building.SetInputSlotFilter(0, item);
			RefreshCurrent();
			UpdateInspectionReadouts(building);
			SoundTriggers.Pulse(SoundCue.Configure);
			ConfigurationChanged?.Invoke();
		}
		var picker = SearchDropdown.Create(menu =>
		{
			if (building.GetInputSlotFilter(0) != null)
				menu.AddOption(DisablePurchaseScene.Instantiate<BlueprintActionButton>(), () => Select(null));
			foreach (var recipe in building.Definition.Recipes)
			{
				string productId = recipe.Outputs[0].ResourceId;
				if (!RecipeManager.Instance.IsUnlocked(recipe.Id) || !ItemManager.Instance.IsUnlocked(productId)) continue;
				var row = RecipeOptionScene.Instantiate<BlueprintActionButton>();
				row.Name = productId;
				var rowStrip = row.GetNode<RecipeInfo>("Recipe");
				rowStrip.SetRecipe(recipe);
				row.TooltipText = L10n.Format("ui.base_time", RecipeInfo.ProductName(recipe), GameManager.FormatDuration(recipe.DurationTicks));
				menu.AddOption(row, () => Select(recipe), L10n.Text(ItemManager.Instance.GetInfo(productId).Name), recipe.Id);
				row.CustomMinimumSize = row.CustomMinimumSize.Max(rowStrip.GetCombinedMinimumSize() + new Vector2(4, 4));
			}
		}, 1, L10n.Text("ui.search_purchase_items"), refreshOnCatalogChange: true, heading: L10n.Text("ui.select_purchase_recipe"));
		TrackPicker(picker);
		anchor.AddChild(picker);
		return section;
	}

	internal void TrackPicker(SearchDropdown picker) =>
		picker.OpenChanged += open => _openPicker = open ? picker : null;

	private static bool ContainsPoint(Control control, Vector2 point) =>
		control.IsVisibleInTree() &&
		new Rect2(Vector2.Zero, control.Size).HasPoint(control.GetGlobalTransformWithCanvas().AffineInverse() * point);

}
