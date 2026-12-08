#nullable enable
using Godot;

/// <summary>
/// Tactile Blueprint Main Menu scene providing the complete game entry flow:
/// - Start Game -> opens SaveSelectPanel (3 JSON save slots)
/// - Settings -> opens SettingsPanel (volume, display, auto-save)
/// - Exit Game -> quits application cleanly
/// </summary>
public sealed partial class MainMenu : Control
{
	private Control _heroAnchor = null!;
	private SaveSelectPanel _saveSelectPanel = null!;
	private SettingsPanel _settingsPanel = null!;
	private Label _summaryBannerLabel = null!;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var sm = StyleManager.Instance;

		_heroAnchor = new CenterContainer();
		_heroAnchor.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(_heroAnchor);

		var mainCard = new ChamferPanelContainer
		{
			Cut = 12f,
			AccentSpine = sm.SignalCyan,
			CustomMinimumSize = new Vector2(440, 0)
		};
		_heroAnchor.AddChild(mainCard);

		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 32);
		margin.AddThemeConstantOverride("margin_right", 32);
		margin.AddThemeConstantOverride("margin_top", 28);
		margin.AddThemeConstantOverride("margin_bottom", 26);
		mainCard.AddChild(margin);

		var col = new VBoxContainer();
		col.AddThemeConstantOverride("separation", 16);
		margin.AddChild(col);

		// Title & Blueprint Header
		var brandBox = new VBoxContainer();
		brandBox.AddThemeConstantOverride("separation", 4);
		col.AddChild(brandBox);

		brandBox.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "TACTILE BLUEPRINT // 5x5 MICRO-FACTORY" },
			sm.MonoFont, sm.SizeMicroTag, sm.SignalCyan));

		brandBox.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "BOXTORY" },
			sm.MonoBoldFont, 34, sm.InkPrimary));

		brandBox.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "在 5×5 微缩车间内规划原料、加工与物流产线" },
			sm.UiFont, sm.SizeLabelControl, sm.InkSecondary));

		col.AddChild(new ColorRect { Color = sm.BorderStruct, CustomMinimumSize = new Vector2(0, 1) });

		// Save status readout pill
		_summaryBannerLabel = sm.ApplyLabelStyle(
			new Label { Text = "" },
			sm.MonoFont, sm.SizeMicroTag, sm.SignalAmber);
		col.AddChild(_summaryBannerLabel);

		// Primary Menu Buttons
		var btnCol = new VBoxContainer();
		btnCol.AddThemeConstantOverride("separation", 10);
		col.AddChild(btnCol);

		var startBtn = new BlueprintActionButton("开始游戏 (选择存档)", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 46));
		startBtn.Pressed += OpenSaveSelection;
		btnCol.AddChild(startBtn);

		var settingsBtn = new BlueprintActionButton("系统设置", BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 42));
		settingsBtn.Pressed += OpenSettings;
		btnCol.AddChild(settingsBtn);

		var quitBtn = new BlueprintActionButton("退出游戏", BlueprintActionButton.AccentKind.Danger, new Vector2(0, 40));
		quitBtn.Pressed += () => GetTree().Quit();
		btnCol.AddChild(quitBtn);

		col.AddChild(new ColorRect { Color = sm.BorderStruct, CustomMinimumSize = new Vector2(0, 1) });

		// Footer metadata
		var footerRow = new HBoxContainer();
		col.AddChild(footerRow);

		footerRow.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "BUILD v0.2 · JSON ARCHIVE", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.MonoFont, sm.SizeMicroTag, sm.InkMuted));

		footerRow.AddChild(sm.ApplyLabelStyle(
			new Label { Text = $"TICK {GameManager.Instance.TickDurationSeconds:0.00}s" },
			sm.MonoFont, sm.SizeMicroTag, sm.InkSecondary));

		// Modal Overlays
		_saveSelectPanel = new SaveSelectPanel { Visible = false };
		_saveSelectPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			startBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		AddChild(_saveSelectPanel);

		_settingsPanel = new SettingsPanel { Visible = false };
		_settingsPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			settingsBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		AddChild(_settingsPanel);

		RefreshArchiveBanner();
		startBtn.GrabFocus();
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

	private void RefreshArchiveBanner()
	{
		int used = 0;
		var summaries = SaveManager.Instance.GetAllSlotSummaries();
		for (int i = 0; i < summaries.Count; i++)
		{
			if (summaries[i].Exists) used++;
		}
		_summaryBannerLabel.Text = $"存档槽状态: {used} / {SaveManager.MaxSlots} 已使用 · 单轮游戏刻 {GameManager.Instance.TickDurationSeconds:0.00}s";
	}

	public override void _Draw()
	{
		var sm = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, Size);
		DrawRect(rect, sm.BgCanvas);

		// Subtle blueprint grid background matching FactoryPlot aesthetic
		const float step = 48f;
		var gridCol = new Color(sm.BoardGridLine, 0.35f);
		for (float x = (Size.X % step) * 0.5f; x < Size.X; x += step)
			DrawLine(new Vector2(x, 0), new Vector2(x, Size.Y), gridCol, 1f);
		for (float y = (Size.Y % step) * 0.5f; y < Size.Y; y += step)
			DrawLine(new Vector2(0, y), new Vector2(Size.X, y), gridCol, 1f);

		// Outer blueprint frame calibration brackets
		var frameRect = rect.Grow(-24f);
		if (frameRect.Size.X > 64 && frameRect.Size.Y > 64)
		{
			DrawRect(frameRect, new Color(sm.BorderStruct, 0.4f), false, 1f);
			sm.DrawCornerBrackets(this, frameRect, sm.SignalCyan, 18f, 2f);
		}
	}
}
