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

	private readonly OptionButton _language = new() { Name = "Language", AutoTranslateMode = AutoTranslateModeEnum.Disabled };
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

		var sm = StyleManager.Instance;
		var center = SessionMenuLayout.AddModalCenter(this, out _);
		var card = new ChamferPanelContainer { AccentSpine = sm.BorderStruct, CustomMinimumSize = new Vector2(468, 0) };
		center.AddChild(card);
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 12);
		SessionMenuLayout.Pad(card, 18, 16).AddChild(body);

		var header = new HBoxContainer();
		body.AddChild(header);
		header.AddChild(sm.ApplyLabelStyle(new Label { Text = "系统设置", SizeFlagsHorizontal = SizeFlags.ExpandFill }, sm.UiBoldFont, 22, sm.InkPrimary));
		var close = new BlueprintActionButton("返回", minSize: new Vector2(118, 32), shortcutTag: "ESC");
		close.Pressed += Close;
		header.AddChild(close);

		var languageRow = new HBoxContainer();
		SessionMenuLayout.Pad(SessionMenuLayout.Well(body), 12, 8).AddChild(languageRow);
		languageRow.AddChild(sm.ApplyLabelStyle(new Label { Text = "语言 / Language", SizeFlagsHorizontal = SizeFlags.ExpandFill }, sm.UiFont, sm.SizeLabelControl, sm.InkPrimary));
		_language.AddItem("简体中文");
		_language.SetItemMetadata(0, L10n.Chinese);
		_language.AddItem("English");
		_language.SetItemMetadata(1, L10n.English);
		languageRow.AddChild(_language);

		var audio = new VBoxContainer();
		audio.AddThemeConstantOverride("separation", 2);
		SessionMenuLayout.Pad(SessionMenuLayout.Well(body), 12, 8).AddChild(audio);
		var volumeHeader = new HBoxContainer();
		audio.AddChild(volumeHeader);
		_volumeValueLabel = SessionMenuLayout.Readout(volumeHeader, "主音量", sm.InkPrimary);
		_volumeSlider = new HSlider
		{
			MinValue = 0.0,
			MaxValue = 1.0,
			Step = 0.05,
			CustomMinimumSize = new Vector2(0, 28),
			FocusMode = FocusModeEnum.All,
			MouseDefaultCursorShape = CursorShape.PointingHand
		};
		StyleSlider(_volumeSlider, sm);
		_volumeSlider.ValueChanged += val => _volumeValueLabel.Text = $"{Mathf.RoundToInt((float)val * 100f)}%";
		audio.AddChild(_volumeSlider);

		var switches = new VBoxContainer();
		switches.AddThemeConstantOverride("separation", 0);
		SessionMenuLayout.Pad(SessionMenuLayout.Well(body), 6, 4).AddChild(switches);
		_fullscreenToggle = AddSwitch(switches, "全屏模式");
		switches.AddChild(SessionMenuLayout.Divider());
		_productionLightsToggle = AddSwitch(switches, "显示生产指示灯");
		switches.AddChild(SessionMenuLayout.Divider());
		_autoSaveToggle = AddSwitch(switches, "退出时自动保存");

		_statusFeedbackLabel = SessionMenuLayout.StatusLine(body);
		var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
		buttons.AddThemeConstantOverride("separation", 8);
		body.AddChild(buttons);
		var reset = new BlueprintActionButton("恢复默认", minSize: new Vector2(116, 36));
		reset.Pressed += ResetDefaults;
		buttons.AddChild(reset);
		var apply = new BlueprintActionButton("保存并应用", BlueprintActionButton.AccentKind.Primary, new Vector2(148, 36));
		apply.Pressed += ApplyAndSave;
		buttons.AddChild(apply);
		SyncFromGameManager();
	}

	private static SquareToggle AddSwitch(Control parent, string caption)
	{
		var sm = StyleManager.Instance;
		var toggle = new SquareToggle { Text = caption, CustomMinimumSize = new Vector2(0, 34) };
		var normal = sm.MakeFlatBox(sm.SurfaceRecessed, sm.SurfaceRecessed, 0, 6, 4);
		var hover = sm.MakeFlatBox(sm.SurfaceKeycap, sm.BorderStruct, 1, 6, 4);
		toggle.AddThemeStyleboxOverride("normal", normal);
		toggle.AddThemeStyleboxOverride("pressed", normal);
		toggle.AddThemeStyleboxOverride("hover", hover);
		toggle.AddThemeStyleboxOverride("hover_pressed", hover);
		var focus = sm.MakeFlatBox(sm.SurfaceRecessed, sm.SignalCyan, 1, 6, 4);
		focus.DrawCenter = false;
		toggle.AddThemeStyleboxOverride("focus", focus);
		parent.AddChild(toggle);
		return toggle;
	}

	private static void StyleSlider(HSlider slider, StyleManager sm)
	{
		var rail = sm.MakeFlatBox(sm.SurfaceRecessed, sm.BorderStruct, 1, 0, 5);
		slider.AddThemeStyleboxOverride("slider", rail);
		slider.AddThemeStyleboxOverride("grabber_area", sm.MakeFlatBox(sm.SignalCyanBacking, sm.BorderStruct, 1, 0, 5));
		slider.AddThemeStyleboxOverride("grabber_area_highlight", sm.MakeFlatBox(sm.SignalCyanBacking, sm.SignalCyan, 1, 0, 5));
		slider.AddThemeIconOverride("grabber", MakeSliderCap(sm, sm.BevelLight));
		slider.AddThemeIconOverride("grabber_highlight", MakeSliderCap(sm, sm.SignalCyan));
	}

	private static Texture2D MakeSliderCap(StyleManager sm, Color edge)
	{
		using var image = Image.CreateEmpty(12, 18, false, Image.Format.Rgba8);
		image.Fill(sm.OutlineHard);
		image.FillRect(new Rect2I(1, 1, 10, 16), sm.SurfaceHover);
		image.FillRect(new Rect2I(1, 1, 10, 2), edge);
		image.FillRect(new Rect2I(1, 15, 10, 2), sm.BevelDark);
		return ImageTexture.CreateFromImage(image);
	}

	public void Open()
	{
		SyncFromGameManager();
		SessionMenuLayout.SetStatus(_statusFeedbackLabel, string.Empty);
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
		_language.Select(settings.Locale == L10n.English ? 1 : 0);
		_volumeSlider.Value = settings.MasterVolume;
		_volumeValueLabel.Text = $"{Mathf.RoundToInt((float)settings.MasterVolume * 100f)}%";
		_fullscreenToggle.SetPressedNoSignal(settings.Fullscreen);
		_autoSaveToggle.SetPressedNoSignal(settings.AutoSaveOnExit);
		_productionLightsToggle.SetPressedNoSignal(settings.ShowProductionLights);
	}

	private void ResetDefaults()
	{
		SetDraft(new GameSettingsData());
		SessionMenuLayout.SetStatus(_statusFeedbackLabel, "已恢复默认参数，等待应用。");
	}

	private void ApplyAndSave()
	{
		var data = new GameSettingsData
		{
			Locale = _language.GetItemMetadata(_language.Selected).AsString(),
			MasterVolume = Math.Round(_volumeSlider.Value, 2),
			Fullscreen = _fullscreenToggle.ButtonPressed,
			AutoSaveOnExit = _autoSaveToggle.ButtonPressed,
			ShowProductionLights = _productionLightsToggle.ButtonPressed
		};
		GameManager.Instance.ApplySettings(data, persist: true);
		SessionMenuLayout.SetStatus(_statusFeedbackLabel, "已应用设置。");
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
}
