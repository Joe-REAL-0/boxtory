#nullable enable
using System;
using Godot;

/// <summary>
/// In-game Escape pause menu allowing players to resume, quick-save, manage save slots,
/// open settings, or return to the main menu.
/// </summary>
public sealed partial class EscapeMenu : Control
{
	public event Action? ResumeRequested;
	public event Action? ReturnToMainMenuRequested;
	public event Action? GameSaved;

	private Label _slotInfoLabel = null!;
	private Label _statsInfoLabel = null!;
	private Label _toastLabel = null!;
	private Control _mainCardAnchor = null!;
	private BlueprintActionButton _resumeBtn = null!;
	private SaveSelectPanel _savePanel = null!;
	private SettingsPanel _settingsPanel = null!;

	public bool IsSubPanelOpen => _savePanel.Visible || _settingsPanel.Visible;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;
		Visible = false;

		var sm = StyleManager.Instance;

		var backdrop = new ColorRect
		{
			Color = new Color(0.02f, 0.04f, 0.07f, 0.74f),
			MouseFilter = MouseFilterEnum.Stop
		};
		backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(backdrop);

		_mainCardAnchor = new CenterContainer();
		_mainCardAnchor.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(_mainCardAnchor);

		var panel = new ChamferPanelContainer
		{
			Cut = 10f,
			AccentSpine = sm.SignalAmber,
			CustomMinimumSize = new Vector2(360, 0)
		};
		_mainCardAnchor.AddChild(panel);

		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 24);
		margin.AddThemeConstantOverride("margin_right", 24);
		margin.AddThemeConstantOverride("margin_top", 22);
		margin.AddThemeConstantOverride("margin_bottom", 22);
		panel.AddChild(margin);

		var col = new VBoxContainer();
		col.AddThemeConstantOverride("separation", 12);
		margin.AddChild(col);

		// Title block
		var headerCol = new VBoxContainer();
		headerCol.AddThemeConstantOverride("separation", 2);
		col.AddChild(headerCol);

		headerCol.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "PAUSED // WORKSHOP INTERRUPT" },
			sm.MonoFont, sm.SizeMicroTag, sm.SignalAmber));

		headerCol.AddChild(sm.ApplyLabelStyle(
			new Label { Text = "车间暂停菜单" },
			sm.UiBoldFont, 20, sm.InkPrimary));

		_slotInfoLabel = sm.ApplyLabelStyle(
			new Label { Text = "当前存档: 槽位 01" },
			sm.MonoFont, sm.SizeBodyMeta, sm.SignalCyan);
		col.AddChild(_slotInfoLabel);

		_statsInfoLabel = sm.ApplyLabelStyle(
			new Label { Text = "资金 ¥100 · 时长 00:00 · 刻周期 0.65s" },
			sm.MonoFont, sm.SizeMicroTag, sm.InkSecondary);
		col.AddChild(_statsInfoLabel);

		col.AddChild(new ColorRect { Color = sm.BorderStruct, CustomMinimumSize = new Vector2(0, 1) });

		// Menu buttons
		_resumeBtn = new BlueprintActionButton("继续游戏", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 40), "ESC");
		_resumeBtn.Pressed += () => ResumeRequested?.Invoke();
		col.AddChild(_resumeBtn);

		var quickSaveBtn = new BlueprintActionButton("快速保存当前进度", BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 38));
		quickSaveBtn.Pressed += QuickSave;
		col.AddChild(quickSaveBtn);

		var saveSlotsBtn = new BlueprintActionButton("存档槽管理 (另存为)", BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 38));
		saveSlotsBtn.Pressed += OpenSaveSlots;
		col.AddChild(saveSlotsBtn);

		var settingsBtn = new BlueprintActionButton("游戏设置", BlueprintActionButton.AccentKind.Neutral, new Vector2(0, 38));
		settingsBtn.Pressed += OpenSettings;
		col.AddChild(settingsBtn);

		col.AddChild(new ColorRect { Color = sm.BorderStruct, CustomMinimumSize = new Vector2(0, 1) });

		var mainMenuBtn = new BlueprintActionButton("返回主菜单", BlueprintActionButton.AccentKind.Danger, new Vector2(0, 38));
		mainMenuBtn.Pressed += ReturnToMainMenu;
		col.AddChild(mainMenuBtn);

		_toastLabel = sm.ApplyLabelStyle(
			new Label { Text = "", HorizontalAlignment = HorizontalAlignment.Center },
			sm.MonoFont, sm.SizeMicroTag, sm.SignalCyan);
		col.AddChild(_toastLabel);

		// Sub-overlays
		_savePanel = new SaveSelectPanel { Visible = false };
		_savePanel.Closed += () =>
		{
			_mainCardAnchor.Visible = true;
			saveSlotsBtn.GrabFocus();
			RefreshSummary();
		};
		_savePanel.SessionSaved += slot =>
		{
			_toastLabel.Text = $"已保存到槽位 0{slot}";
			GameSaved?.Invoke();
		};
		AddChild(_savePanel);

		_settingsPanel = new SettingsPanel { Visible = false };
		_settingsPanel.Closed += () =>
		{
			_mainCardAnchor.Visible = true;
			settingsBtn.GrabFocus();
			RefreshSummary();
		};
		AddChild(_settingsPanel);
	}

	public void OpenMenu()
	{
		_savePanel.Visible = false;
		_settingsPanel.Visible = false;
		_mainCardAnchor.Visible = true;
		_toastLabel.Text = string.Empty;
		RefreshSummary();
		Visible = true;
		_resumeBtn.GrabFocus();
	}

	public void CloseMenu()
	{
		_savePanel.Visible = false;
		_settingsPanel.Visible = false;
		Visible = false;
	}

	public bool HandleEscapeKey()
	{
		if (!Visible) return false;
		if (_settingsPanel.Visible)
		{
			_settingsPanel.Close();
			return true;
		}
		if (_savePanel.Visible)
		{
			_savePanel.Close();
			return true;
		}
		ResumeRequested?.Invoke();
		return true;
	}

	public void RefreshSummary()
	{
		var gm = GameManager.Instance;
		_slotInfoLabel.Text = $"当前存档: 槽位 0{gm.CurrentSaveSlot} · {gm.CurrentSaveName}";
		_statsInfoLabel.Text = $"资金 ¥{gm.Funds} · 时长 {GameManager.FormatPlayTime(gm.PlayTimeSeconds)} · 刻 {gm.TickDurationSeconds:0.00}s";
	}

	private void QuickSave()
	{
		if (SaveManager.Instance.SaveCurrentGame())
		{
			var gm = GameManager.Instance;
			_toastLabel.Text = $"已保存至槽位 0{gm.CurrentSaveSlot} ({DateTime.Now:HH:mm:ss})";
			RefreshSummary();
			GameSaved?.Invoke();
		}
		else
		{
			_toastLabel.Text = GameManager.Instance.ActiveWorld == null
				? "保存失败：未找到活动世界"
				: "保存失败：无法写入存档，请检查磁盘空间和权限后重试";
		}
	}

	private void OpenSaveSlots()
	{
		_mainCardAnchor.Visible = false;
		_savePanel.Open(SaveSelectPanel.PanelMode.SaveCurrent);
	}

	private void OpenSettings()
	{
		_mainCardAnchor.Visible = false;
		_settingsPanel.Open();
	}

	private void ReturnToMainMenu()
	{
		var gm = GameManager.Instance;
		if (gm.Settings.AutoSaveOnExit && gm.ActiveWorld != null && !SaveManager.Instance.SaveCurrentGame())
		{
			_toastLabel.Text = "自动保存失败：未返回主菜单，请检查磁盘空间和权限后重试";
			return;
		}
		CloseMenu();
		ReturnToMainMenuRequested?.Invoke();
	}
}
