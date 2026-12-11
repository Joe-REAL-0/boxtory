#nullable enable
using System;
using Godot;

/// <summary>
/// Tactile Blueprint modal settings overlay reusable in both MainMenu and Workshop EscapeMenu.
/// Configures player preferences via GameManager.
/// </summary>
public sealed partial class SettingsPanel : Control
{
	public event Action? Closed;

	private HSlider _volumeSlider = null!;
	private Label _volumeValueLabel = null!;
	private SquareToggle _fullscreenToggle = null!;
	private SquareToggle _autoSaveToggle = null!;
	private SquareToggle _productionLightsToggle = null!;
	private Label _statusFeedbackLabel = null!;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var backdrop = new ColorRect
		{
			Color = new Color(0.02f, 0.04f, 0.06f, 0.78f),
			MouseFilter = MouseFilterEnum.Stop
		};
		backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(backdrop);

		var center = new CenterContainer();
		center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(center);

		var card = new ChamferPanelContainer
		{
			Cut = 10f,
			AccentSpine = StyleManager.Instance.SignalCyan,
			CustomMinimumSize = new Vector2(480, 0)
		};
		center.AddChild(card);

		var sm = StyleManager.Instance;
		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 24);
		margin.AddThemeConstantOverride("margin_right", 24);
		margin.AddThemeConstantOverride("margin_top", 20);
		margin.AddThemeConstantOverride("margin_bottom", 20);
		card.AddChild(margin);

		var rootCol = new VBoxContainer();
		rootCol.AddThemeConstantOverride("separation", 14);
		margin.AddChild(rootCol);

		// Header
		var headerRow = new HBoxContainer();
		rootCol.AddChild(headerRow);

		var titleCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		titleCol.AddThemeConstantOverride("separation", 2);
		headerRow.AddChild(titleCol);

		var tagLabel = sm.ApplyLabelStyle(new Label { Text = "SYS // CONFIGURATION" }, sm.MonoFont, sm.SizeMicroTag, sm.SignalCyan);
		titleCol.AddChild(tagLabel);

		var titleLabel = sm.ApplyLabelStyle(new Label { Text = "系统设置" }, sm.UiBoldFont, 18, sm.InkPrimary);
		titleCol.AddChild(titleLabel);

		var closeBtn = new BlueprintActionButton("关闭", BlueprintActionButton.AccentKind.Neutral, new Vector2(78, 32));
		closeBtn.Pressed += Close;
		headerRow.AddChild(closeBtn);

		rootCol.AddChild(MakeDivider());

		// Audio Master Volume
		var volSection = new VBoxContainer();
		volSection.AddThemeConstantOverride("separation", 6);
		rootCol.AddChild(volSection);

		var volHeader = new HBoxContainer();
		volSection.AddChild(volHeader);
		volHeader.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "主音量 (Master Volume)", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.UiBoldFont, sm.SizeLabelControl, sm.InkPrimary));
		_volumeValueLabel = sm.ApplyLabelStyle(new Label { Text = "80%" }, sm.MonoBoldFont, sm.SizeLabelControl, sm.SignalCyan);
		volHeader.AddChild(_volumeValueLabel);

		_volumeSlider = new HSlider
		{
			MinValue = 0.0,
			MaxValue = 1.0,
			Step = 0.05,
			Value = 0.8,
			CustomMinimumSize = new Vector2(0, 24)
		};
		_volumeSlider.ValueChanged += val => _volumeValueLabel.Text = $"{Mathf.RoundToInt((float)val * 100f)}%";
		volSection.AddChild(_volumeSlider);

		rootCol.AddChild(MakeDivider());

		// Window & Save Toggles
		var toggleGrid = new HBoxContainer();
		toggleGrid.AddThemeConstantOverride("separation", 10);
		rootCol.AddChild(toggleGrid);

		_fullscreenToggle = new SquareToggle { Text = "全屏模式", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		toggleGrid.AddChild(_fullscreenToggle);
		_autoSaveToggle = new SquareToggle { Text = "退出时自动保存", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		toggleGrid.AddChild(_autoSaveToggle);
		_productionLightsToggle = new SquareToggle { Text = "显示生产指示灯" };
		rootCol.AddChild(_productionLightsToggle);

		_statusFeedbackLabel = sm.ApplyLabelStyle(
			new Label { Text = "", HorizontalAlignment = HorizontalAlignment.Right },
			sm.MonoFont, sm.SizeMicroTag, sm.SignalCyan);
		rootCol.AddChild(_statusFeedbackLabel);

		// Footer Buttons
		var footerRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
		footerRow.AddThemeConstantOverride("separation", 10);
		rootCol.AddChild(footerRow);

		var resetBtn = new BlueprintActionButton("恢复默认", BlueprintActionButton.AccentKind.Neutral, new Vector2(116, 38));
		resetBtn.Pressed += ResetDefaults;
		footerRow.AddChild(resetBtn);

		var applyBtn = new BlueprintActionButton("保存并应用", BlueprintActionButton.AccentKind.Primary, new Vector2(150, 38));
		applyBtn.Pressed += ApplyAndSave;
		footerRow.AddChild(applyBtn);

		SyncFromGameManager();
	}

	public void Open()
	{
		SyncFromGameManager();
		_statusFeedbackLabel.Text = string.Empty;
		Visible = true;
		_volumeSlider.GrabFocus();
	}

	public void Close()
	{
		if (!Visible) return;
		Visible = false;
		Closed?.Invoke();
	}

	public void SyncFromGameManager()
	{
		SetDraft(GameManager.Instance.Settings);
	}

	private void SetDraft(GameSettingsData settings)
	{
		_volumeSlider.Value = settings.MasterVolume;
		_volumeValueLabel.Text = $"{Mathf.RoundToInt((float)settings.MasterVolume * 100f)}%";
		_fullscreenToggle.SetPressedNoSignal(settings.Fullscreen);
		_autoSaveToggle.SetPressedNoSignal(settings.AutoSaveOnExit);
		_productionLightsToggle.SetPressedNoSignal(settings.ShowProductionLights);
	}

	private void ResetDefaults()
	{
		SetDraft(new GameSettingsData());
		_statusFeedbackLabel.Text = "已恢复默认参数（点击“保存并应用”生效）";
	}

	private void ApplyAndSave()
	{
		var data = new GameSettingsData
		{
			MasterVolume = Math.Round(_volumeSlider.Value, 2),
			Fullscreen = _fullscreenToggle.ButtonPressed,
			AutoSaveOnExit = _autoSaveToggle.ButtonPressed,
			ShowProductionLights = _productionLightsToggle.ButtonPressed
		};
		GameManager.Instance.ApplySettings(data, persist: true);
		_statusFeedbackLabel.Text = "已应用设置";
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (!Visible || GetParent() is EscapeMenu) return;
		if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
		{
			GetViewport().SetInputAsHandled();
			Close();
		}
	}

	private static ColorRect MakeDivider() => new()
	{
		Color = StyleManager.Instance.BorderStruct,
		CustomMinimumSize = new Vector2(0, 1),
		MouseFilter = MouseFilterEnum.Ignore
	};
}
