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
	public event Action? GameSaved;

	private Label _slotInfoLabel = null!;
	private Label _fundsLabel = null!;
	private Label _earnedLabel = null!;
	private Label _playTimeLabel = null!;
	private Label _tickRateLabel = null!;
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
		var center = SessionMenuLayout.AddModalCenter(this, out _mainCardAnchor);
		var panel = new ChamferPanelContainer { AccentSpine = sm.BorderStruct, CustomMinimumSize = new Vector2(420, 0) };
		center.AddChild(panel);
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 12);
		SessionMenuLayout.Pad(panel, 18, 16).AddChild(body);

		body.AddChild(sm.ApplyLabelStyle(new Label { Text = "车间已暂停" }, sm.UiBoldFont, 22, sm.InkPrimary));

		var summary = new VBoxContainer();
		summary.AddThemeConstantOverride("separation", 8);
		SessionMenuLayout.Pad(SessionMenuLayout.Well(body), 12, 10).AddChild(summary);
		_slotInfoLabel = sm.ApplyLabelStyle(new Label { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis }, sm.UiBoldFont, sm.SizeLabelControl, sm.InkPrimary);
		summary.AddChild(_slotInfoLabel);
		summary.AddChild(SessionMenuLayout.Divider());
		var metrics = new GridContainer { Columns = 2 };
		metrics.AddThemeConstantOverride("v_separation", 5);
		summary.AddChild(metrics);
		_fundsLabel = SessionMenuLayout.Readout(metrics, "持有资金", sm.SignalAmber);
		_earnedLabel = SessionMenuLayout.Readout(metrics, "累计收入", sm.InkPrimary);
		_playTimeLabel = SessionMenuLayout.Readout(metrics, "游玩时长", sm.InkPrimary);
		_tickRateLabel = SessionMenuLayout.Readout(metrics, "模拟速率", sm.InkPrimary);

		_resumeBtn = new BlueprintActionButton("继续游戏", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 42), "ESC");
		_resumeBtn.Pressed += () => ResumeRequested?.Invoke();
		body.AddChild(_resumeBtn);

		var commands = new GridContainer { Columns = 2 };
		commands.AddThemeConstantOverride("h_separation", 8);
		commands.AddThemeConstantOverride("v_separation", 8);
		body.AddChild(commands);
		AddCommand(commands, "快速保存", QuickSave);
		var saveSlotsBtn = AddCommand(commands, "另存为", OpenSaveSlots);
		var settingsBtn = AddCommand(commands, "系统设置", OpenSettings);
		AddCommand(commands, "返回主菜单", ReturnToMainMenu);
		_toastLabel = SessionMenuLayout.StatusLine(body);
		_savePanel = new SaveSelectPanel { Visible = false };
		_savePanel.Closed += () =>
		{
			_mainCardAnchor.Visible = true;
			saveSlotsBtn.GrabFocus();
			RefreshSummary();
		};
		_savePanel.SessionSaved += slot =>
		{
			SessionMenuLayout.SetStatus(_toastLabel, $"已保存至槽位 {slot:00}。");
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

	private static BlueprintActionButton AddCommand(Control parent, string caption, Action action)
	{
		var button = new BlueprintActionButton(caption, minSize: new Vector2(0, 36)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		button.Pressed += action;
		parent.AddChild(button);
		return button;
	}

	public void OpenMenu()
	{
		_savePanel.Visible = false;
		_settingsPanel.Visible = false;
		_mainCardAnchor.Visible = true;
		SessionMenuLayout.SetStatus(_toastLabel, string.Empty);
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
		_slotInfoLabel.Text = $"槽位 {gm.CurrentSaveSlot:00} · {gm.CurrentSaveName}";
		_slotInfoLabel.TooltipText = _slotInfoLabel.Text;
		_fundsLabel.Text = $"¥{gm.Funds}";
		_earnedLabel.Text = $"¥{gm.TotalEarned}";
		_playTimeLabel.Text = GameManager.FormatPlayTime(gm.PlayTimeTicks);
		_tickRateLabel.Text = $"{BuildingManager.TicksPerSecond} 刻/秒";
	}

	private void QuickSave()
	{
		if (SaveManager.Instance.SaveCurrentGame())
		{
			var gm = GameManager.Instance;
			SessionMenuLayout.SetStatus(_toastLabel, $"已保存至槽位 {gm.CurrentSaveSlot:00} · {DateTime.Now:HH:mm:ss}");
			RefreshSummary();
			GameSaved?.Invoke();
		}
		else
		{
			SessionMenuLayout.SetStatus(_toastLabel, GameManager.Instance.ActiveWorld == null
				? "保存失败：未找到活动世界。"
				: "保存失败：请检查磁盘空间和写入权限。", error: true);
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
		if (!GameManager.Instance.OpenMainMenu())
			SessionMenuLayout.SetStatus(_toastLabel, "保存失败，未返回主菜单。", error: true);
	}
}
