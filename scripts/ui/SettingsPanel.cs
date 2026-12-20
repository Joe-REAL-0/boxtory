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

	private OptionButton _language = null!;
	private OptionButton _resolution = null!;
	private HSlider _volumeSlider = null!;
	private Label _volumeValueLabel = null!;
	private SquareToggle _fullscreenToggle = null!;
	private SpinBox _autosaveInterval = null!;
	private SquareToggle _productionLightsToggle = null!;
	private Label _statusFeedbackLabel = null!;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_volumeSlider = GetNode<HSlider>("%Volume");
		_language = GetNode<OptionButton>("%Language");
		_language.AddItem("简体中文");
		_language.SetItemMetadata(0, L10n.Chinese);
		_language.AddItem("English");
		_language.SetItemMetadata(1, L10n.English);
		_volumeValueLabel = GetNode<Label>("%VolumeValue");
		_fullscreenToggle = GetNode<SquareToggle>("%Fullscreen");
		_resolution = GetNode<OptionButton>("%Resolution");
		foreach (var size in GameSettingsData.WindowSizes)
			_resolution.AddItem($"{size.X} × {size.Y}");
		_fullscreenToggle.Toggled += fullscreen => _resolution.Disabled = fullscreen;
		_productionLightsToggle = GetNode<SquareToggle>("%ProductionLights");
		_autosaveInterval = GetNode<SpinBox>("%AutosaveInterval");
		_statusFeedbackLabel = GetNode<Label>("%Status");
		_volumeSlider.ValueChanged += val => _volumeValueLabel.Text = $"{Mathf.RoundToInt((float)val * 100f)}%";
		GetNode<Button>("%Back").Pressed += Close;
		GetNode<Button>("%Reset").Pressed += ResetDefaults;
		GetNode<Button>("%ResetTutorial").Pressed += ResetTutorials;
		GetNode<Button>("%Apply").Pressed += ApplyAndSave;
		SyncFromGameManager();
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
		_resolution.Select(Array.IndexOf(GameSettingsData.WindowSizes, new Vector2I(settings.WindowWidth, settings.WindowHeight)));
		_resolution.Disabled = settings.Fullscreen;
		_autosaveInterval.Value = settings.AutoSaveIntervalMinutes;
		_productionLightsToggle.SetPressedNoSignal(settings.ShowProductionLights);
	}

	private void ResetDefaults()
	{
		SetDraft(new GameSettingsData());
		SessionMenuLayout.SetStatus(_statusFeedbackLabel, L10n.Text("ui.defaults_restored_apply_to_save_them"));
	}

	private void ApplyAndSave()
	{
		var size = GameSettingsData.WindowSizes[_resolution.Selected];
		var data = new GameSettingsData
		{
			Locale = _language.GetItemMetadata(_language.Selected).AsString(),
			MasterVolume = Math.Round(_volumeSlider.Value, 2),
			Fullscreen = _fullscreenToggle.ButtonPressed,
			WindowWidth = size.X,
			WindowHeight = size.Y,
			AutoSaveIntervalMinutes = (int)_autosaveInterval.Value,
			ShowProductionLights = _productionLightsToggle.ButtonPressed
		};
		GameManager.Instance.ApplySettings(data, persist: true);
		SessionMenuLayout.SetStatus(_statusFeedbackLabel, L10n.Text("ui.settings_applied"));
	}

	private void ResetTutorials()
	{
		TutorialManager.Instance.ResetAll();
		SessionMenuLayout.SetStatus(_statusFeedbackLabel, L10n.Text("ui.tutorial_tips_reset_they_will_play_again_from_the_start"));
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
