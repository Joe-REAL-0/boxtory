#nullable enable
using System;
using Godot;

public enum WorkspaceKind { Factory, Blueprints, Research }

public sealed partial class GlobalSessionUI : CanvasLayer
{
	private Control _overlay = null!;
	private ColorRect _glow = null!;
	private Label _pausedLabel = null!;
	private ChamferPanelContainer _workspaceTabs = null!;
	private TactileTabButton _factoryTab = null!;
	private TactileTabButton _blueprintTab = null!;
	private TactileTabButton _researchTab = null!;
	internal GlobalResearchQueue ResearchQueue { get; private set; } = null!;
	internal EscapeMenu Menu { get; private set; } = null!;

	/// <summary>Raised when the player picks a workspace tab. The active scene
	/// (workshop or research tree) handles the request while it is inside the tree.</summary>
	internal event Action<WorkspaceKind>? WorkspaceRequested;

	/// <summary>The top-center tab pod, shared by the workshop HUDs for pointer blocking.</summary>
	internal Control WorkspaceTabs => _workspaceTabs;

	public override void _EnterTree()
	{
		_overlay = GetNode<Control>("SessionOverlay");
		_glow = _overlay.GetNode<ColorRect>("PauseGlow");
		_pausedLabel = _overlay.GetNode<Label>("PausedLabel");
		ResearchQueue = _overlay.GetNode<GlobalResearchQueue>("ResearchQueue");
		Menu = _overlay.GetNode<EscapeMenu>("EscapeMenu");
		BuildWorkspaceTabs();
		GameManager.Instance.PauseChanged += ShowPause;
		ShowPause(GameManager.Instance.IsPaused);
	}

	public override void _Ready()
	{
		var style = StyleManager.Instance;
		style.ApplyLabelStyle(_pausedLabel, style.UiBoldFont, 18, style.InkPrimary);
		_pausedLabel.AddThemeColorOverride("font_outline_color", style.OutlineHard);
		_pausedLabel.AddThemeConstantOverride("outline_size", 4);
	}

	public override void _ExitTree() => GameManager.Instance.PauseChanged -= ShowPause;

	internal void SetSessionVisible(bool visible)
	{
		_overlay.Visible = visible;
		_overlay.ProcessMode = visible ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
		if (!visible && Menu.Visible) Menu.CloseMenu();
	}

	internal void SetActiveWorkspace(WorkspaceKind kind)
	{
		_factoryTab.Active = kind == WorkspaceKind.Factory;
		_blueprintTab.Active = kind == WorkspaceKind.Blueprints;
		_researchTab.Active = kind == WorkspaceKind.Research;
	}

	private void BuildWorkspaceTabs()
	{
		var anchor = new HBoxContainer
		{
			Name = "WorkspaceTabsAnchor",
			Alignment = BoxContainer.AlignmentMode.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		anchor.AnchorLeft = 0f;
		anchor.AnchorRight = 1f;
		anchor.OffsetTop = 12f;
		anchor.OffsetBottom = 50f;
		anchor.GrowVertical = Control.GrowDirection.End;
		_overlay.AddChild(anchor);

		_workspaceTabs = new ChamferPanelContainer
		{
			Name = "WorkspaceTabs",
			Cut = 8f,
			AllCorners = true,
			SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
			SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
			MouseFilter = Control.MouseFilterEnum.Stop
		};
		anchor.AddChild(_workspaceTabs);

		var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		margin.AddThemeConstantOverride("margin_left", 8);
		margin.AddThemeConstantOverride("margin_top", 4);
		margin.AddThemeConstantOverride("margin_right", 8);
		margin.AddThemeConstantOverride("margin_bottom", 4);
		_workspaceTabs.AddChild(margin);

		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 6);
		margin.AddChild(row);

		_factoryTab = AddTab("FactoryTab", "工厂车间", WorkspaceKind.Factory, 88f, "工厂车间 (H)：返回生产车间");
		_blueprintTab = AddTab("BlueprintTab", "蓝图工作台", WorkspaceKind.Blueprints, 100f, "蓝图工作台 (G)：设计工厂盒子蓝图");
		_researchTab = AddTab("ResearchTab", "科技树", WorkspaceKind.Research, 88f, "科技树 (Y)：安排研究顺序");

		TactileTabButton AddTab(string name, string label, WorkspaceKind kind, float width, string hint)
		{
			var tab = new TactileTabButton { Name = name, LabelText = label, CustomMinimumSize = new Vector2(width, 30) };
			tab.Pressed += () => WorkspaceRequested?.Invoke(kind);
			InfoManager.Instance.Register(tab, hint);
			row.AddChild(tab);
			return tab;
		}
	}

	private void ShowPause(bool paused)
	{
		_glow.Visible = paused;
		_pausedLabel.Visible = paused;
	}
}
