#nullable enable
using System;
using Godot;

/// <summary>Workshop archive terminal for opening or saving a session.</summary>
public sealed partial class SaveSelectPanel : Control
{
	public enum PanelMode { StartOrLoad, SaveCurrent }

	public event Action? Closed;
	public event Action<int>? SessionLaunched;
	public event Action<int>? SessionSaved;

	private PanelMode _mode = PanelMode.StartOrLoad;
	private Label _headerTitleLabel = null!;
	private Label _feedbackLabel = null!;
	private readonly SlotCardWidgets[] _cards = new SlotCardWidgets[SaveManager.MaxSlots];
	private Control _archive = null!;
	private Control _confirmation = null!;
	private Label _confirmationTitle = null!;
	private VBoxContainer _confirmationDetails = null!;
	private BlueprintActionButton _cancelConfirmation = null!;
	private BlueprintActionButton _confirmActionButton = null!;
	private Control? _confirmationTrigger;
	private int _confirmationSlot;
	private Action? _confirmedAction;

	private sealed class SlotCardWidgets
	{
		public SaveSlotSummary Summary = null!;
		public ChamferPanelContainer Card = null!;
		public Label StatusBadgeLabel = null!;
		public LineEdit NameEdit = null!;
		public Label SavedTimeLabel = null!;
		public Label FundsValueLabel = null!;
		public Label EarnedValueLabel = null!;
		public Label PlayTimeValueLabel = null!;
		public Label BuildingsValueLabel = null!;
		public BlueprintActionButton PrimaryBtn = null!;
		public BlueprintActionButton SecondaryBtn = null!;
		public BlueprintActionButton DeleteBtn = null!;
	}

	private static readonly PackedScene SlotTemplate = GD.Load<PackedScene>("res://scene/prefab/menu/save_slot_card.tscn");

	public override void _Ready()
	{
		_archive = GetNode<Control>("%Archive");
		_confirmation = GetNode<Control>("%Confirmation");
		_headerTitleLabel = GetNode<Label>("%Title");
		_feedbackLabel = GetNode<Label>("%Status");
		_confirmationTitle = GetNode<Label>("%ConfirmationTitle");
		_confirmationDetails = GetNode<VBoxContainer>("%Details");
		_cancelConfirmation = GetNode<BlueprintActionButton>("%Cancel");
		_confirmActionButton = GetNode<BlueprintActionButton>("%Confirm");
		var slots = GetNode<HBoxContainer>("%Slots");
		GetNode<Button>("%Back").Pressed += Close;
		_cancelConfirmation.Pressed += CancelConfirmation;
		_confirmActionButton.Pressed += () =>
		{
			var action = _confirmedAction;
			CancelConfirmation();
			action?.Invoke();
		};
		for (int i = 0; i < _cards.Length; i++)
		{
			int slot = i + 1;
			var card = SlotTemplate.Instantiate<ChamferPanelContainer>();
			slots.AddChild(card);
			card.GetNode<Label>("%Number").Text = $"{slot:00}";
			var widgets = new SlotCardWidgets
			{
				Card = card,
				NameEdit = card.GetNode<LineEdit>("%SaveName"),
				StatusBadgeLabel = card.GetNode<Label>("%BadgeLabel"),
				SavedTimeLabel = card.GetNode<Label>("%SavedTime"),
				FundsValueLabel = card.GetNode<Label>("%Funds"),
				EarnedValueLabel = card.GetNode<Label>("%Earned"),
				PlayTimeValueLabel = card.GetNode<Label>("%PlayTime"),
				BuildingsValueLabel = card.GetNode<Label>("%Buildings"),
				PrimaryBtn = card.GetNode<BlueprintActionButton>("%Primary"),
				SecondaryBtn = card.GetNode<BlueprintActionButton>("%Secondary"),
				DeleteBtn = card.GetNode<BlueprintActionButton>("%Delete"),
			};
			widgets.PrimaryBtn.Pressed += () => OnPrimarySlotAction(slot);
			widgets.SecondaryBtn.Pressed += () => OnSecondarySlotAction(slot);
			widgets.DeleteBtn.Pressed += () => OnDeleteSlotAction(slot);
			_cards[i] = widgets;
		}
		RefreshSlots();
	}

	private void Confirm(Control trigger, int slot, string actionLabel, string detail, Action action)
	{
		_confirmationTrigger = trigger;
		_confirmedAction = action;
		_confirmationSlot = slot;
		_confirmActionButton.Text = actionLabel;
		RefreshConfirmationTitle();
		foreach (Label description in _confirmationDetails.GetChildren())
			description.Visible = description.Name == detail;
		_archive.Hide();
		_confirmation.Show();
		_cancelConfirmation.GrabFocus();
	}

	private void RefreshConfirmationTitle() =>
		_confirmationTitle.Text = L10n.Format("{0} · 槽位 {1:00}", L10n.Text(_confirmActionButton.Text), _confirmationSlot);

	private void CancelConfirmation()
	{
		_confirmation.Hide();
		_archive.Show();
		_confirmationTrigger?.GrabFocus();
		_confirmationTrigger = null;
		_confirmedAction = null;
	}

	public void Open(PanelMode mode)
	{
		_mode = mode;
		CancelConfirmation();
		SessionMenuLayout.SetStatus(_feedbackLabel, string.Empty);
		RefreshSlots();
		Visible = true;
		_cards[0].NameEdit.GrabFocus();
	}

	public void Close()
	{
		if (!Visible) return;
		if (_confirmation.Visible)
		{
			CancelConfirmation();
			return;
		}
		Visible = false;
		Closed?.Invoke();
	}
	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || !Visible) return;
		RefreshSlots(preserveNames: true);
		if (_confirmation.Visible) RefreshConfirmationTitle();
	}


	private void RefreshSlots(bool preserveNames = false)
	{
		var sm = StyleManager.Instance;
		var gm = GameManager.Instance;

		_headerTitleLabel.Text = L10n.Text(_mode == PanelMode.StartOrLoad ? "车间存档" : "保存车间进度");

		var summaries = SaveManager.Instance.GetAllSlotSummaries();
		for (int i = 0; i < SaveManager.MaxSlots; i++)
		{
			int slot = i + 1;
			var summary = summaries[i];
			var card = _cards[i];
			card.Summary = summary;
			bool isActiveSlot = gm.IsInSession && gm.CurrentSaveSlot == slot;

			bool unavailable = summary.IsCorrupted || summary.IsIncompatible;
			Color statusColor = unavailable ? sm.SignalCoral : isActiveSlot ? sm.SignalCyan : summary.Exists ? sm.InkPrimary : sm.InkSecondary;
			card.Card.SpineColor = unavailable || isActiveSlot ? statusColor : sm.BorderStruct;
			card.Card.QueueRedraw();
			card.StatusBadgeLabel.Text = L10n.Text(summary.IsIncompatible ? "旧版存档" : summary.IsCorrupted ? "已损坏" : isActiveSlot ? "当前槽位" : summary.Exists ? "已存档" : "空槽位");
			card.StatusBadgeLabel.AddThemeColorOverride("font_color", statusColor);

			if (!preserveNames)
				card.NameEdit.Text = _mode == PanelMode.SaveCurrent && isActiveSlot && !summary.Exists
					? gm.CurrentSaveName : summary.SaveName;

			card.SavedTimeLabel.Text = summary.Exists ? summary.SavedAtDisplay : L10n.Text(summary.IsCorrupted ? "无法读取存档" : "尚未保存");

			if (summary.Exists)
			{
				card.FundsValueLabel.Text = $"¥{summary.Funds}";
				card.EarnedValueLabel.Text = $"+¥{summary.TotalEarned}";
				card.PlayTimeValueLabel.Text = GameManager.FormatPlayTime(summary.PlayTimeTicks);
				card.BuildingsValueLabel.Text = L10n.Format("{0} 座", summary.BuildingCount);
			}
			else
			{
				card.FundsValueLabel.Text = summary.IsCorrupted ? "—" : $"¥{(Credits)gm.StartingFunds}";
				card.EarnedValueLabel.Text = "—";
				card.PlayTimeValueLabel.Text = summary.IsCorrupted ? "—" : GameManager.FormatPlayTime(0);
				card.BuildingsValueLabel.Text = summary.IsCorrupted ? "—" : L10n.Format("{0} 座", 0);
			}
		}
		RefreshActions();
	}

	private void RefreshActions()
	{
		var gm = GameManager.Instance;
		foreach (var card in _cards)
		{
			var summary = card.Summary;
			bool active = gm.IsInSession && gm.CurrentSaveSlot == summary.SlotIndex;
			bool occupied = summary.Exists || summary.IsCorrupted;
			if (_mode == PanelMode.StartOrLoad)
			{
				bool canLoad = summary.Exists && !summary.IsIncompatible;
				card.PrimaryBtn.Text = canLoad ? "读取存档" : occupied ? "覆盖新开" : "新建游戏";
				card.PrimaryBtn.Accent = occupied && !canLoad ? BlueprintActionButton.AccentKind.Neutral : BlueprintActionButton.AccentKind.Primary;
				card.SecondaryBtn.Visible = canLoad;
				card.DeleteBtn.Visible = occupied;
				card.DeleteBtn.Text = summary.IsCorrupted ? "清理" : "删除";
			}
			else
			{
				card.PrimaryBtn.Text = summary.Exists && active ? "保存当前进度" : occupied ? "覆盖保存" : "保存到此槽位";
				card.PrimaryBtn.Accent = active || !occupied ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Neutral;
				card.SecondaryBtn.Visible = false;
				card.DeleteBtn.Visible = summary.Exists && !active;
				card.DeleteBtn.Text = "删除";
			}
		}
	}

	private void OnPrimarySlotAction(int slotIndex)
	{
		var card = _cards[slotIndex - 1];
		var summary = card.Summary;
		string name = SlotName(slotIndex);
		if (_mode == PanelMode.StartOrLoad)
		{
			if (summary.Exists && !summary.IsIncompatible)
			{
				if (!SaveManager.Instance.TryLoadGame(slotIndex, out _))
				{
					SessionMenuLayout.SetStatus(_feedbackLabel, L10n.Format("读取槽位 {0:00} 失败：存档损坏或格式不兼容。", slotIndex), error: true);
					RefreshSlots();
					return;
				}
				GameManager.Instance.CurrentSaveName = name;
				SessionLaunched?.Invoke(slotIndex);
				GameManager.Instance.LaunchSessionInWorkshop();
			}
			else if (summary.IsCorrupted || summary.IsIncompatible)
			{
				Confirm(card.PrimaryBtn, slotIndex, "覆盖新开", "ReplaceUnreadable", () => StartSavedSession(slotIndex, name));
			}
			else
			{
				StartSavedSession(slotIndex, name);
			}
			return;
		}

		bool otherSlot = GameManager.Instance.CurrentSaveSlot != slotIndex;
		if (otherSlot && (summary.Exists || summary.IsCorrupted))
		{
			Confirm(card.PrimaryBtn, slotIndex, "覆盖保存", "Overwrite", () => SaveToSlot(slotIndex, name));
			return;
		}
		SaveToSlot(slotIndex, name);
	}

	private string SlotName(int slotIndex)
	{
		string text = _cards[slotIndex - 1].NameEdit.Text.Trim();
		return text.Length == 0 ? GameManager.DefaultSaveName(slotIndex) : text;
	}

	private void SaveToSlot(int slotIndex, string name)
	{
		bool saved = SaveManager.Instance.TrySaveCurrentGameAs(slotIndex, name);
		SoundTriggers.Pulse(saved ? SoundCue.SaveSuccess : SoundCue.SaveFailure);
		if (!saved)
		{
			SessionMenuLayout.SetStatus(_feedbackLabel, L10n.Format("保存到槽位 {0:00} 失败，当前存档未更改。", slotIndex), error: true);
			return;
		}
		SessionMenuLayout.SetStatus(_feedbackLabel, L10n.Format("已保存至槽位 {0:00} · {1}", slotIndex, name));
		RefreshSlots();
		SessionSaved?.Invoke(slotIndex);
	}

	private void OnSecondarySlotAction(int slotIndex)
	{
		if (_mode != PanelMode.StartOrLoad) return;
		string name = SlotName(slotIndex);
		Confirm(_cards[slotIndex - 1].SecondaryBtn, slotIndex, "覆盖新开", "Replace", () => StartSavedSession(slotIndex, name));
	}

	private void StartSavedSession(int slotIndex, string chosenName)
	{
		if (!SaveManager.Instance.TryStartNewSavedSession(slotIndex, chosenName))
		{
			SessionMenuLayout.SetStatus(_feedbackLabel, L10n.Format("无法在槽位 {0:00} 创建存档，请检查磁盘空间和写入权限。", slotIndex), error: true);
			return;
		}
		SessionLaunched?.Invoke(slotIndex);
		GameManager.Instance.LaunchSessionInWorkshop();
	}

	private void OnDeleteSlotAction(int slotIndex)
	{
		var card = _cards[slotIndex - 1];
		Confirm(card.DeleteBtn, slotIndex, "删除存档", "DeleteSlot", () =>
		{
			if (!SaveManager.Instance.DeleteSave(slotIndex))
			{
				SessionMenuLayout.SetStatus(_feedbackLabel, L10n.Format("槽位 {0:00} 已无存档。", slotIndex), error: true);
				RefreshSlots();
				card.NameEdit.GrabFocus();
				return;
			}
			SessionMenuLayout.SetStatus(_feedbackLabel, L10n.Format("已删除槽位 {0:00} 的存档。", slotIndex));
			RefreshSlots();
			card.NameEdit.GrabFocus();
		});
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
