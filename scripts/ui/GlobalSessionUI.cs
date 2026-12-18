#nullable enable
using System;
using Godot;

public enum WorkspaceKind { Factory, Blueprints, Research }

public sealed partial class GlobalSessionUI : CanvasLayer
{
	internal const float HeaderHeight = 56f;
	private Control _overlay = null!;
	private Control _pauseFrame = null!;
	private Label _pausedLabel = null!;
	private Control _workspaceTabs = null!;
	private Label _modeStatus = null!;
	[Export] private string BuildCaption { get; set; } = "";
	[Export] private string DemolishCaption { get; set; } = "";
	[Export] private string PowerCaption { get; set; } = "";
	private string _inspectCaption = "";
	private HBoxContainer _resources = null!;
	private RecessedSlotContainer _fundsWell = null!;
	[Export] private Label FundsReadout { get; set; } = null!;
	private Label _netRate = null!;
	private Credits? _shownNetRate;
	[Export] private Label ResearchReadout { get; set; } = null!;
	[Export] private Label ResearchCapacityReadout { get; set; } = null!;
	[Export] private Control ResearchBalanceRow { get; set; } = null!;
	private Label _researchRate = null!;
	private Tween? _fundsFeedback;
	private Credits? _shownFunds;
	private int _shownResearchData = -1;
	private int _shownResearchCapacity = -1;
	private int _shownResearchSpeed = -1;
	private TactileTabButton _factoryTab = null!;
	private TactileTabButton _blueprintTab = null!;
	private TactileTabButton _researchTab = null!;
	internal GlobalResearchQueue ResearchQueue { get; private set; } = null!;
	internal EscapeMenu Menu { get; private set; } = null!;
	internal float ResearchContentTop => (GameManager.Instance.IsPaused ? _pausedLabel.OffsetBottom : _workspaceTabs.OffsetBottom) + 8f;
	private Control _tutorialDialog = null!;
	private EmergencyLoanDialog _loanOffer = null!;

	/// <summary>Raised when the player picks a workspace tab.</summary>
	internal event Action<WorkspaceKind>? WorkspaceRequested;

	internal bool BlocksWorld(Vector2 pointer) => _overlay.Visible &&
		(Hit(_workspaceTabs, pointer) || Hit(_resources, pointer) || Hit(ResearchQueue, pointer) ||
		 Hit(_tutorialDialog, pointer) || Hit(_loanOffer, pointer));

	private static bool Hit(Control control, Vector2 pointer) => control.IsVisibleInTree() &&
		new Rect2(Vector2.Zero, control.Size).HasPoint(control.GetGlobalTransformWithCanvas().AffineInverse() * pointer);

	public override void _EnterTree()
	{
		_overlay = GetNode<Control>("SessionOverlay");
		_pauseFrame = _overlay.GetNode<Control>("PauseFrame");
		_pausedLabel = _overlay.GetNode<Label>("PausedLabel");
		ResearchQueue = _overlay.GetNode<GlobalResearchQueue>("ResearchQueue");
		_tutorialDialog = _overlay.GetNode<Control>("TutorialDialog");
		_loanOffer = _overlay.GetNode<EmergencyLoanDialog>("EmergencyLoanDialog");
		Menu = _overlay.GetNode<EscapeMenu>("EscapeMenu");
		if (_workspaceTabs == null)
		{
			_workspaceTabs = GetNode<Control>("%WorkspaceTabs");
			_modeStatus = GetNode<Label>("%ModeStatus");
			_inspectCaption = _modeStatus.Text;
			_blueprintTab = GetNode<TactileTabButton>("%BlueprintTab");
			_factoryTab = GetNode<TactileTabButton>("%FactoryTab");
			_researchTab = GetNode<TactileTabButton>("%ResearchTab");
			_blueprintTab.Pressed += () => WorkspaceRequested?.Invoke(WorkspaceKind.Blueprints);
			_factoryTab.Pressed += () => WorkspaceRequested?.Invoke(WorkspaceKind.Factory);
			_researchTab.Pressed += () => WorkspaceRequested?.Invoke(WorkspaceKind.Research);
			_resources = GetNode<HBoxContainer>("%GlobalResources");
			_fundsWell = GetNode<RecessedSlotContainer>("%Funds");
			_netRate = GetNode<Label>("%NetRate");
			_researchRate = GetNode<Label>("%ResearchRate");
			_overlay.Hide();
			SetActiveWorkspace(WorkspaceKind.Factory);
		}
		var game = GameManager.Instance;
		game.PauseChanged += ShowPause;
		game.EconomyChanged += UpdateFunds;
		ShowPause(game.IsPaused);
	}

	public override void _ExitTree()
	{
		GameManager.Instance.PauseChanged -= ShowPause;
		GameManager.Instance.EconomyChanged -= UpdateFunds;
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) _shownResearchSpeed = -1; // Reformat the localized queue tooltip on the next refresh.
	}

	public override void _Process(double delta)
	{
		UpdateResearchBalance();
		UpdateNetRate();
	}

	private void UpdateResearchBalance()
	{
		var research = ResearchManager.Instance;
		int stored = research.StoredData, capacity = research.StoredDataCapacity, speed = research.SpeedPerTick;
		bool stockChanged = stored != _shownResearchData, capacityChanged = capacity != _shownResearchCapacity;
		bool speedChanged = speed != _shownResearchSpeed;
		if (!stockChanged && !capacityChanged && !speedChanged) return;
		bool fullChanged = research.IsDataStorageFull != (_shownResearchData >= _shownResearchCapacity);
		(_shownResearchData, _shownResearchCapacity, _shownResearchSpeed) = (stored, capacity, speed);
		if (stockChanged) ResearchReadout.Text = ((Credits)stored).ToString();
		if (capacityChanged) ResearchCapacityReadout.Text = $"/{(Credits)capacity}";
		long perSecond = (long)speed * BuildingManager.TicksPerSecond;
		if (speedChanged) _researchRate.Text = $"{(Credits)perSecond} /s";
		if (!capacityChanged && !speedChanged && !fullChanged) return;
		var style = StyleManager.Instance;
		Color balanceColor = research.IsDataStorageFull ? style.SignalAmber : style.SignalCyan;
		ResearchReadout.AddThemeColorOverride("font_color", balanceColor);
		ResearchCapacityReadout.AddThemeColorOverride("font_color", balanceColor);
		string hint = L10n.Format("ui.storage_capacity", (Credits)capacity) + "\n" + L10n.Format("ui.the_queue_advances_at_up_to_points_per_second_each_point_costs_1_researc",
			(Credits)perSecond, (Credits)(ResearchManager.BaseSpeedPerTick * BuildingManager.TicksPerSecond), (Credits)BuildingManager.TicksPerSecond);
		if (research.IsDataStorageFull) hint += L10n.Text("ui.storage_full_sample_output_paused_until_the_queue_consumes_data_accelera");
		InfoManager.Instance.Register(ResearchBalanceRow, "ui.research_data_stored_capacity_research_speed", hint);
	}

	internal void SetSessionVisible(bool visible)
	{
		_overlay.Visible = visible;
		_overlay.ProcessMode = visible ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
		SetProcess(visible);
		if (visible)
		{
			TutorialManager.Instance.RefreshVisibility();
			UpdateFunds(GameManager.Instance.Funds, GameManager.Instance.TotalEarned);
			UpdateResearchBalance();
			UpdateNetRate();
		}
		else
		{
			_shownFunds = null;
			_shownNetRate = null;
			_fundsFeedback?.Kill();
			_fundsWell.AlertBorder = null;
			if (Menu.Visible) Menu.CloseMenu();
		}
	}

	internal void SetActiveWorkspace(WorkspaceKind kind, HudMode mode = HudMode.Inspect)
	{
		_factoryTab.Active = kind == WorkspaceKind.Factory;
		_blueprintTab.Active = kind == WorkspaceKind.Blueprints;
		_researchTab.Active = kind == WorkspaceKind.Research;
		SetMode(mode);
	}

	internal void SetMode(HudMode mode)
	{
		_loanOffer.SetBuildMode(mode == HudMode.Build);
		var style = StyleManager.Instance;
		var (text, color) = mode switch
		{
			HudMode.Build => (BuildCaption, style.SignalCyan),
			HudMode.Demolish => (DemolishCaption, style.SignalCoral),
			HudMode.Power => (PowerCaption, style.SignalCyan),
			_ => (_inspectCaption, style.InkSecondary)
		};
		_modeStatus.Text = text;
		_modeStatus.AddThemeColorOverride("font_color", color);
	}

	private void UpdateNetRate()
	{
		Credits rate = GameManager.Instance.ActiveWorld?.NetCreditsPerSecond ?? 0;
		if (_shownNetRate == rate) return;
		_shownNetRate = rate;
		_netRate.Text = $"{(rate > 0 ? "+" : "")}{rate} / s";
	}

	private void UpdateFunds(Credits funds, Credits _)
	{
		if (!_overlay.Visible || _shownFunds == funds) return;
		Credits? previous = _shownFunds;
		_shownFunds = funds;
		FundsReadout.Text = funds.ToString();
		if (previous.HasValue)
			FlashFunds(funds > previous.Value ? StyleManager.Instance.SignalCyan : StyleManager.Instance.SignalAmber);
	}

	internal void PulseInsufficientFunds() => FlashFunds(StyleManager.Instance.SignalCoral);

	private void FlashFunds(Color color)
	{
		_fundsFeedback?.Kill();
		_fundsWell.AlertBorder = color;
		_fundsFeedback = CreateTween();
		_fundsFeedback.TweenInterval(0.12);
		_fundsFeedback.TweenCallback(Callable.From(() => { _fundsWell.AlertBorder = null; }));
	}

	private void ShowPause(bool paused)
	{
		_pauseFrame.Visible = paused;
		_pausedLabel.Visible = paused;
	}
}
