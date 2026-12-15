#nullable enable
using System;
using Godot;

public enum WorkspaceKind { Factory, Blueprints, Research }

public sealed partial class GlobalSessionUI : CanvasLayer
{
	private const float TabWidth = 52f;
	private const float TabHeight = 24f;
	private const float TabPaddingY = 4f;
	private const float TabsHeight = TabHeight + 2 * TabPaddingY;
	internal const float HeaderHeight = TabsHeight + 24f;
	private const float TabGap = 8f;
	private const float HeaderWidth = 224f;
	private const float HeaderTaper = 25f;
	private const float PauseLabelTop = 102f;
	private const float PauseLabelHeight = 26f;
	private Control _overlay = null!;
	private Control _pauseFrame = null!;
	private Label _pausedLabel = null!;
	private Control _workspaceTabs = null!;
	private Label _modeStatus = null!;
	private HBoxContainer _resources = null!;
	private RecessedSlotContainer _fundsWell = null!;
	private Label _funds = null!;
	private Label _researchData = null!;
	private Tween? _fundsFeedback;
	private Credits? _shownFunds;
	private int _shownResearchData = -1;
	private int _shownResearchCapacity = -1;
	private TactileTabButton _factoryTab = null!;
	private TactileTabButton _blueprintTab = null!;
	private TactileTabButton _researchTab = null!;
	internal GlobalResearchQueue ResearchQueue { get; private set; } = null!;
	internal EscapeMenu Menu { get; private set; } = null!;
	internal float QueueBottom => ResearchManager.Instance.Queue.Count == 0 ? 0 : ResearchQueue.OffsetTop + GlobalResearchQueue.TileHeight;
	internal float ResearchContentTop => Mathf.Max(HeaderHeight, GameManager.Instance.IsPaused
		? Mathf.Max(PauseLabelTop, QueueBottom + 8f) + PauseLabelHeight : QueueBottom) + 8f;

	/// <summary>Raised when the player picks a workspace tab. The active scene
	/// (workshop or research tree) handles the request while it is inside the tree.</summary>
	internal event Action<WorkspaceKind>? WorkspaceRequested;

	internal bool BlocksWorld(Vector2 pointer) => _overlay.Visible &&
		(Hit(_workspaceTabs, pointer) || Hit(_resources, pointer) || Hit(ResearchQueue, pointer));

	private static bool Hit(Control control, Vector2 pointer) => control.IsVisibleInTree() &&
		new Rect2(Vector2.Zero, control.Size).HasPoint(control.GetGlobalTransformWithCanvas().AffineInverse() * pointer);

	public override void _EnterTree()
	{
		_overlay = GetNode<Control>("SessionOverlay");
		_pauseFrame = _overlay.GetNode<Control>("PauseFrame");
		_pausedLabel = _overlay.GetNode<Label>("PausedLabel");
		ResearchQueue = _overlay.GetNode<GlobalResearchQueue>("ResearchQueue");
		Menu = _overlay.GetNode<EscapeMenu>("EscapeMenu");
		if (_workspaceTabs == null)
		{
			_pauseFrame.Draw += DrawPauseFrame;
			_pauseFrame.Resized += _pauseFrame.QueueRedraw;
			ResearchQueue.VisibilityChanged += LayoutPauseLabel;
			BuildWorkspaceTabs();
			BuildResources();
			_overlay.MoveChild(Menu, -1);
		}
		var game = GameManager.Instance;
		game.PauseChanged += ShowPause;
		game.EconomyChanged += UpdateFunds;
		ShowPause(game.IsPaused);
	}

	public override void _Ready()
	{
		var style = StyleManager.Instance;
		style.ApplyLabelStyle(_pausedLabel, style.UiBoldFont, style.SizeBodyMeta, style.SignalAmber);
		_pausedLabel.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.SignalAmberBacking, 1, 10, 2));
	}

	public override void _ExitTree()
	{
		GameManager.Instance.PauseChanged -= ShowPause;
		GameManager.Instance.EconomyChanged -= UpdateFunds;
	}

	public override void _Process(double delta) => UpdateResearchBalance();

	private void UpdateResearchBalance()
	{
		var research = ResearchManager.Instance;
		int stored = research.StoredData, capacity = research.StoredDataCapacity;
		if (stored == _shownResearchData && capacity == _shownResearchCapacity) return;
		(_shownResearchData, _shownResearchCapacity) = (stored, capacity);
		_researchData.Text = $"{stored} / {capacity}";
		var style = StyleManager.Instance;
		_researchData.AddThemeColorOverride("font_color", research.IsDataStorageFull ? style.SignalAmber : style.SignalCyan);
		string hint = research.IsDataStorageFull ? "库存已满，工厂研究暂停。请将科研项目加入队列。"
			: "将科研项目加入队列，即可使用库存中的数据。";
		InfoManager.Instance.Register((Control)_researchData.GetParent(), "研究数据（库存 / 容量）", hint);
	}

	internal void SetSessionVisible(bool visible)
	{
		_overlay.Visible = visible;
		_overlay.ProcessMode = visible ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
		SetProcess(visible);
		if (visible)
		{
			UpdateFunds(GameManager.Instance.Funds, GameManager.Instance.TotalEarned);
			UpdateResearchBalance();
		}
		else
		{
			_shownFunds = null;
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

	private void BuildWorkspaceTabs()
	{
		_workspaceTabs = new Control
		{
			Name = "WorkspaceTabs",
			AnchorLeft = 0.5f, AnchorRight = 0.5f,
			OffsetLeft = -HeaderWidth * 0.5f, OffsetRight = HeaderWidth * 0.5f, OffsetBottom = HeaderHeight,
			MouseFilter = Control.MouseFilterEnum.Stop
		};
		_workspaceTabs.Draw += DrawWorkspaceTabs;
		_overlay.AddChild(_workspaceTabs);

		var row = new HBoxContainer
		{
			Position = new Vector2((HeaderWidth - (3 * TabWidth + 2 * TabGap)) * 0.5f, TabPaddingY),
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		row.AddThemeConstantOverride("separation", (int)TabGap);
		_blueprintTab = AddTab("BlueprintTab", "蓝图", WorkspaceKind.Blueprints, "蓝图 (G)");
		_factoryTab = AddTab("FactoryTab", "世界", WorkspaceKind.Factory, "世界 (H)");
		_researchTab = AddTab("ResearchTab", "科研", WorkspaceKind.Research, "科研 (Y)");

		_modeStatus = new Label
		{
			Name = "ModeStatus", Position = new Vector2(HeaderTaper, TabsHeight),
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		var style = StyleManager.Instance;
		style.ApplyLabelStyle(_modeStatus, style.UiBoldFont, style.SizeMicroTag, style.InkSecondary);
		_modeStatus.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 0, 0));
		_workspaceTabs.AddChild(_modeStatus);
		// Draw the active underline over the shared edge, not behind the mode strip.
		_workspaceTabs.AddChild(row);
		SetActiveWorkspace(WorkspaceKind.Factory);
		_modeStatus.Size = new Vector2(HeaderWidth - 2 * HeaderTaper, HeaderHeight - TabsHeight);

		TactileTabButton AddTab(string name, string label, WorkspaceKind kind, string hint)
		{
			var tab = new TactileTabButton
			{
				Name = name, LabelText = label, SquareStyle = true, CustomMinimumSize = new Vector2(TabWidth, TabHeight),
				UnderlineOffsetY = TabPaddingY + 1f
			};
			tab.Pressed += () => WorkspaceRequested?.Invoke(kind);
			InfoManager.Instance.Register(tab, hint);
			row.AddChild(tab);
			return tab;
		}
	}

	internal void SetMode(HudMode mode)
	{
		var style = StyleManager.Instance;
		var (text, color) = mode switch
		{
			HudMode.Build => ("建筑模式", style.SignalCyan),
			HudMode.Demolish => ("拆除模式", style.SignalCoral),
			_ => ("查看模式", style.InkSecondary)
		};
		_modeStatus.Text = text;
		_modeStatus.AddThemeColorOverride("font_color", color);
	}

	private void DrawWorkspaceTabs()
	{
		var style = StyleManager.Instance;
		float width = _workspaceTabs.Size.X;
		Vector2[] corners = [new(1, 0), new(width - 1, 0), new(width - HeaderTaper, TabsHeight), new(HeaderTaper, TabsHeight)];
		_workspaceTabs.DrawColoredPolygon(corners, style.SurfacePanelSolid);
		for (int i = 0; i < corners.Length; i++)
			_workspaceTabs.DrawLine(corners[i], corners[(i + 1) % corners.Length], style.BorderStruct, 1f, true);
	}

	private void BuildResources()
	{
		_resources = new HBoxContainer
		{
			Name = "GlobalResources", Position = new Vector2(16, 12), MouseFilter = Control.MouseFilterEnum.Stop
		};
		_resources.AddThemeConstantOverride("separation", 6);
		_overlay.AddChild(_resources);
		var style = StyleManager.Instance;
		(_fundsWell, _funds) = AddResource("Funds", "信用点", "res://assets/funds.svg", style.SignalAmber);
		(_, _researchData) = AddResource("ResearchData", "研究数据（库存 / 容量）", "res://assets/research_data.svg", style.SignalCyan);

		(RecessedSlotContainer, Label) AddResource(string name, string title, string asset, Color color)
		{
			var well = new RecessedSlotContainer { Name = name, CustomMinimumSize = new Vector2(109, 26) };
			var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
			margin.AddThemeConstantOverride("margin_left", 6);
			margin.AddThemeConstantOverride("margin_right", 6);
			var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
			row.AddThemeConstantOverride("separation", 6);
			var icon = new TextureRect
			{
				Name = "Icon", Texture = GD.Load<Texture2D>(asset), StretchMode = TextureRect.StretchModeEnum.KeepCentered,
				TextureFilter = CanvasItem.TextureFilterEnum.Nearest, MouseFilter = Control.MouseFilterEnum.Ignore
			};
			var value = new Label
			{
				Name = "Value", Text = "0", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
				HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
				MouseFilter = Control.MouseFilterEnum.Ignore
			};
			style.ApplyLabelStyle(value, style.MonoBoldFont, 14, color);
			InfoManager.Instance.Register(row, title);
			row.AddChild(icon);
			row.AddChild(value);
			margin.AddChild(row);
			well.AddChild(margin);
			_resources.AddChild(well);
			return (well, value);
		}
	}

	private void UpdateFunds(Credits funds, Credits _)
	{
		if (!_overlay.Visible || _shownFunds == funds) return;
		Credits? previous = _shownFunds;
		_shownFunds = funds;
		_funds.Text = funds.ToString();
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
		if (paused) LayoutPauseLabel();
	}

	private void LayoutPauseLabel()
	{
		float top = Mathf.Max(PauseLabelTop, QueueBottom + 8f);
		_pausedLabel.OffsetTop = top;
		_pausedLabel.OffsetBottom = top + PauseLabelHeight;
	}

	private void DrawPauseFrame()
	{
		var style = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, _pauseFrame.Size).Grow(-4);
		if (rect.Size.X < 32 || rect.Size.Y < 32) return;
		_pauseFrame.DrawRect(rect, style.SignalAmberBacking, false, 2);
		style.DrawCornerBrackets(_pauseFrame, rect, style.SignalAmber.Darkened(0.30f), 24, 2);
	}
}
