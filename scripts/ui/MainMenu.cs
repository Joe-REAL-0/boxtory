#nullable enable
using Godot;

/// <summary>Workshop entry terminal with an in-world containment fixture.</summary>
public sealed partial class MainMenu : Control
{
	private const string GitHubUrl = "https://github.com/Joe-REAL-0";
	private const string ItchUrl = "https://joe-real-0.itch.io/";

	private Control _heroAnchor = null!;
	private SaveSelectPanel _saveSelectPanel = null!;
	private SettingsPanel _settingsPanel = null!;
	private CreditsPanel _creditsPanel = null!;
	private Label _summaryBannerLabel = null!;

	public override void _Ready()
	{
		MusicManager.Instance.SetMenu(true);
		_heroAnchor = GetNode<Control>("%Hero");
		GetNode<Label>("%Version").Text = "v" + ProjectSettings.GetSetting("application/config/version").AsString();
		_summaryBannerLabel = GetNode<Label>("%Summary");
		_saveSelectPanel = GetNode<SaveSelectPanel>("SaveSelectPanel");
		_settingsPanel = GetNode<SettingsPanel>("SettingsPanel");
		_creditsPanel = GetNode<CreditsPanel>("CreditsPanel");
		var startBtn = GetNode<Button>("%Start");
		var settingsBtn = GetNode<Button>("%Settings");
		var creditsBtn = GetNode<Button>("%Credits");
		startBtn.Pressed += OpenSaveSelection;
		settingsBtn.Pressed += OpenSettings;
		creditsBtn.Pressed += OpenCredits;
		_saveSelectPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			startBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		_settingsPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			settingsBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		_creditsPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			creditsBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		RefreshArchiveBanner();
		startBtn.GrabFocus();

		var languageButton = new BlueprintActionButton
		{
			Name = "LanguageShortcut", Text = "ui.text_734a78", AccessibilityName = "ui.switch_to",
			CustomMinimumSize = new Vector2(48, 36)
		};
		languageButton.Pressed += () =>
		{
			var game = GameManager.Instance;
			game.Settings.Locale = game.Settings.Locale == L10n.English ? L10n.Chinese : L10n.English;
			game.ApplySettings(game.Settings);
		};
		var links = new HBoxContainer { Name = "SocialLinks" };
		links.AddThemeConstantOverride("separation", 8);
		AddChild(links);
		links.AddChild(CreateLinkButton("GitHub", GitHubUrl));
		links.AddChild(CreateLinkButton("itch.io", ItchUrl));
		links.AddChild(languageButton);
		links.Size = links.GetCombinedMinimumSize();
		links.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomRight, LayoutPresetMode.KeepSize, margin: 16);
		_heroAnchor.VisibilityChanged += () => links.Visible = _heroAnchor.Visible;
	}

	public void OpenSaveSelection()
	{
		_heroAnchor.Visible = false;
		_saveSelectPanel.Open(SaveSelectPanel.PanelMode.StartOrLoad);
	}

	public void OpenSettings()
	{
		_heroAnchor.Visible = false;
		_settingsPanel.Open();
	}

	public void OpenCredits()
	{
		_heroAnchor.Visible = false;
		_creditsPanel.Open();
	}

	private static BlueprintActionButton CreateLinkButton(string label, string url)
	{
		var button = new BlueprintActionButton
		{
			Name = label.Replace(".", string.Empty) + "Link", Text = label, AccessibilityName = label,
			TooltipText = url, CustomMinimumSize = new Vector2(72, 36)
		};
		button.Pressed += () => OS.ShellOpen(url);
		return button;
	}

	private void RefreshArchiveBanner()
	{
		int used = 0;
		var summaries = SaveManager.Instance.GetAllSlotSummaries();
		for (int i = 0; i < summaries.Count; i++)
		{
			if (summaries[i].Exists) used++;
		}
		_summaryBannerLabel.Text = $"{used:00} / {SaveManager.MaxSlots:00}";
	}
}

internal static class SessionMenuLayout
{
	internal static void SetStatus(Label label, string text, bool error = false)
	{
		var sm = StyleManager.Instance;
		label.Text = text;
		label.AddThemeColorOverride("font_color", error ? sm.SignalCoral : sm.InkSecondary);
	}
}
