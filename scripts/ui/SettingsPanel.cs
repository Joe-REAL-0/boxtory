#nullable enable
using System;
using Godot;

/// <summary>
/// Tactile Blueprint modal settings overlay reusable in both MainMenu and Workshop EscapeMenu.
/// Configures TickDurationSeconds, MasterVolume, Fullscreen, and AutoSaveOnExit via GameManager.
/// </summary>
public sealed partial class SettingsPanel : Control
{
	public event Action? Closed;

	private HSlider _tickSlider = null!;
	private Label _tickValueLabel = null!;
	private Label _travelValueLabel = null!;
	private HSlider _volumeSlider = null!;
	private Label _volumeValueLabel = null!;
	private BlueprintActionButton _fullscreenToggleBtn = null!;
	private BlueprintActionButton _autoSaveToggleBtn = null!;
	private Label _statusFeedbackLabel = null!;

	private bool _draftFullscreen;
	private bool _draftAutoSave;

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

		var titleLabel = sm.ApplyLabelStyle(new Label { Text = "系统与模拟设置" }, sm.UiBoldFont, 18, sm.InkPrimary);
		titleCol.AddChild(titleLabel);

		var closeBtn = new BlueprintActionButton("关闭", BlueprintActionButton.AccentKind.Neutral, new Vector2(78, 32));
		closeBtn.Pressed += Close;
		headerRow.AddChild(closeBtn);

		rootCol.AddChild(MakeDivider());

		// 1. Tick Duration setting
		var tickSection = new VBoxContainer();
		tickSection.AddThemeConstantOverride("separation", 6);
		rootCol.AddChild(tickSection);

		var tickHeader = new HBoxContainer();
		tickSection.AddChild(tickHeader);
		tickHeader.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "单轮游戏刻时长 (Tick 周期)", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.UiBoldFont, sm.SizeLabelControl, sm.InkPrimary));

		_tickValueLabel = sm.ApplyLabelStyle(new Label { Text = "0.65 s" }, sm.MonoBoldFont, sm.SizeLabelControl, sm.SignalAmber);
		tickHeader.AddChild(_tickValueLabel);

		_tickSlider = new HSlider
		{
			MinValue = GameManager.MinTickDurationSeconds,
			MaxValue = GameManager.MaxTickDurationSeconds,
			Step = 0.05,
			Value = GameManager.DefaultTickDurationSeconds,
			CustomMinimumSize = new Vector2(0, 24)
		};
		_tickSlider.ValueChanged += OnTickSliderChanged;
		tickSection.AddChild(_tickSlider);

		var tickHintRow = new HBoxContainer();
		tickSection.AddChild(tickHintRow);
		tickHintRow.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "控制市场结算、资源箱出货与采购站的周期节奏", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.UiFont, sm.SizeMicroTag, sm.InkMuted));
		_travelValueLabel = sm.ApplyLabelStyle(new Label { Text = "物流耗时 0.45 s" }, sm.MonoFont, sm.SizeMicroTag, sm.InkSecondary);
		tickHintRow.AddChild(_travelValueLabel);

		// Quick presets for tick duration
		var presetRow = new HBoxContainer();
		presetRow.AddThemeConstantOverride("separation", 8);
		tickSection.AddChild(presetRow);

		AddTickPresetButton(presetRow, "极速 0.30s", 0.30);
		AddTickPresetButton(presetRow, "标准 0.65s", 0.65);
		AddTickPresetButton(presetRow, "舒缓 1.00s", 1.00);
		AddTickPresetButton(presetRow, "慢速 1.50s", 1.50);

		rootCol.AddChild(MakeDivider());

		// 2. Audio Master Volume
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

		// 3. Window & Save Toggles
		var toggleGrid = new HBoxContainer();
		toggleGrid.AddThemeConstantOverride("separation", 10);
		rootCol.AddChild(toggleGrid);

		_fullscreenToggleBtn = new BlueprintActionButton("显示: 窗口化", BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 36))
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		_fullscreenToggleBtn.Pressed += () =>
		{
			_draftFullscreen = !_draftFullscreen;
			RefreshToggleLabels();
		};
		toggleGrid.AddChild(_fullscreenToggleBtn);

		_autoSaveToggleBtn = new BlueprintActionButton("退出自动保存: 开", BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 36))
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		_autoSaveToggleBtn.Pressed += () =>
		{
			_draftAutoSave = !_draftAutoSave;
			RefreshToggleLabels();
		};
		toggleGrid.AddChild(_autoSaveToggleBtn);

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

	private void AddTickPresetButton(HBoxContainer row, string label, double seconds)
	{
		var btn = new BlueprintActionButton(label, BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 28))
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		btn.Pressed += () => _tickSlider.Value = seconds;
		row.AddChild(btn);
	}

	public void Open()
	{
		SyncFromGameManager();
		_statusFeedbackLabel.Text = string.Empty;
		Visible = true;
	}

	public void Close()
	{
		if (!Visible) return;
		Visible = false;
		Closed?.Invoke();
	}

	public void SyncFromGameManager()
	{
		var gm = GameManager.Instance;
		_tickSlider.Value = gm.TickDurationSeconds;
		OnTickSliderChanged(_tickSlider.Value);
		_volumeSlider.Value = gm.Settings.MasterVolume;
		_volumeValueLabel.Text = $"{Mathf.RoundToInt((float)gm.Settings.MasterVolume * 100f)}%";
		_draftFullscreen = gm.Settings.Fullscreen;
		_draftAutoSave = gm.Settings.AutoSaveOnExit;
		RefreshToggleLabels();
	}

	private void OnTickSliderChanged(double val)
	{
		double travel = Math.Round(val * (GameManager.DefaultTravelDurationSeconds / GameManager.DefaultTickDurationSeconds), 2);
		_tickValueLabel.Text = $"{val:0.00} s / 刻";
		_travelValueLabel.Text = $"物流耗时 {travel:0.00} s";
	}

	private void RefreshToggleLabels()
	{
		_fullscreenToggleBtn.LabelText = _draftFullscreen ? "显示: 全屏模式" : "显示: 窗口模式";
		_fullscreenToggleBtn.Accent = _draftFullscreen ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Neutral;

		_autoSaveToggleBtn.LabelText = _draftAutoSave ? "退出自动保存: 开启" : "退出自动保存: 关闭";
		_autoSaveToggleBtn.Accent = _draftAutoSave ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Neutral;
	}

	private void ResetDefaults()
	{
		_tickSlider.Value = GameManager.DefaultTickDurationSeconds;
		_volumeSlider.Value = 0.8;
		_draftFullscreen = false;
		_draftAutoSave = true;
		RefreshToggleLabels();
		_statusFeedbackLabel.Text = "已恢复默认参数（点击“保存并应用”生效）";
	}

	private void ApplyAndSave()
	{
		double tick = Math.Round(_tickSlider.Value, 2);
		double travel = Math.Round(tick * (GameManager.DefaultTravelDurationSeconds / GameManager.DefaultTickDurationSeconds), 3);
		var data = new GameSettingsData
		{
			TickDurationSeconds = tick,
			TravelDurationSeconds = travel,
			MasterVolume = Math.Round(_volumeSlider.Value, 2),
			Fullscreen = _draftFullscreen,
			AutoSaveOnExit = _draftAutoSave
		};
		GameManager.Instance.ApplySettings(data, persist: true);
		_statusFeedbackLabel.Text = $"已应用设置 · 当前单轮游戏刻 {GameManager.Instance.TickDurationSeconds:0.00}s";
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
