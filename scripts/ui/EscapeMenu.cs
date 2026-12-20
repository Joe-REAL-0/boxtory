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
	private Label _toastLabel = null!;
	private Control _mainCardAnchor = null!;
	private BlueprintActionButton _resumeBtn = null!;
	private SaveSelectPanel _savePanel = null!;
	private SettingsPanel _settingsPanel = null!;

	public bool IsSubPanelOpen => _savePanel.Visible || _settingsPanel.Visible;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_mainCardAnchor = GetNode<Control>("%Pause");
		_slotInfoLabel = GetNode<Label>("%Slot");
		_fundsLabel = GetNode<Label>("%Funds");
		_earnedLabel = GetNode<Label>("%Earned");
		_playTimeLabel = GetNode<Label>("%PlayTime");
		_toastLabel = GetNode<Label>("%Status");
		_resumeBtn = GetNode<BlueprintActionButton>("%Resume");
		_savePanel = GetNode<SaveSelectPanel>("SaveSelectPanel");
		_settingsPanel = GetNode<SettingsPanel>("SettingsPanel");
		var saveSlotsBtn = GetNode<Button>("%SaveAs");
		var settingsBtn = GetNode<Button>("%Settings");
		_resumeBtn.Pressed += () => ResumeRequested?.Invoke();
		saveSlotsBtn.Pressed += OpenSaveSlots;
		settingsBtn.Pressed += OpenSettings;
		GetNode<Button>("%QuickSave").Pressed += QuickSave;
		GetNode<Button>("%Return").Pressed += ReturnToMainMenu;
		GetNode<Button>("%Quit").Pressed += GameManager.Instance.QuitGame;
		_savePanel.Closed += () =>
		{
			_mainCardAnchor.Visible = true;
			saveSlotsBtn.GrabFocus();
			RefreshSummary();
		};
		_savePanel.SessionSaved += slot =>
		{
			SessionMenuLayout.SetStatus(_toastLabel, L10n.Format("ui.saved_to_slot_4093f1", slot));
			GameSaved?.Invoke();
		};
		_settingsPanel.Closed += () =>
		{
			_mainCardAnchor.Visible = true;
			settingsBtn.GrabFocus();
			RefreshSummary();
		};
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

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady() && Visible) RefreshSummary();
	}

	public void RefreshSummary()
	{
		var gm = GameManager.Instance;
		_slotInfoLabel.Text = L10n.Format("ui.slot_89e8f8", gm.CurrentSaveSlot, gm.CurrentSaveName);
		_slotInfoLabel.TooltipText = _slotInfoLabel.Text;
		_fundsLabel.Text = $"¥{gm.Funds}";
		_earnedLabel.Text = $"¥{gm.TotalEarned}";
		_playTimeLabel.Text = GameManager.FormatPlayTime(gm.PlayTimeTicks);
	}

	private void QuickSave()
	{
		bool saved = SaveManager.Instance.SaveCurrentGame();
		SoundTriggers.Pulse(saved ? SoundCue.SaveSuccess : SoundCue.SaveFailure);
		if (saved)
		{
			var gm = GameManager.Instance;
			SessionMenuLayout.SetStatus(_toastLabel, L10n.Format("ui.saved_to_slot", gm.CurrentSaveSlot, DateTime.Now));
			RefreshSummary();
			GameSaved?.Invoke();
		}
		else
		{
			SessionMenuLayout.SetStatus(_toastLabel, L10n.Text(GameManager.Instance.ActiveWorld == null
				? "ui.save_failed_no_active_world"
				: "ui.save_failed_check_disk_space_and_write_permissions"), error: true);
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
			SessionMenuLayout.SetStatus(_toastLabel, L10n.Text("ui.save_failed_the_workshop_is_still_open"), error: true);
	}
}
