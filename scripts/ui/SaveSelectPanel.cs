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
	private Label _confirmationDetail = null!;
	private BlueprintActionButton _cancelConfirmation = null!;
	private BlueprintActionButton _confirmActionButton = null!;
	private Control? _confirmationTrigger;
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

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var sm = StyleManager.Instance;
		var archiveCenter = SessionMenuLayout.AddModalCenter(this, out _archive);
		var panel = new ChamferPanelContainer { AccentSpine = sm.BorderStruct };
		archiveCenter.AddChild(panel);
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 12);
		SessionMenuLayout.Pad(panel, 18, 16).AddChild(body);

		var header = new HBoxContainer();
		body.AddChild(header);
		_headerTitleLabel = sm.ApplyLabelStyle(new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill }, sm.UiBoldFont, 22, sm.InkPrimary);
		header.AddChild(_headerTitleLabel);
		var back = new BlueprintActionButton("返回", minSize: new Vector2(118, 32), shortcutTag: "ESC");
		back.Pressed += Close;
		header.AddChild(back);

		var slots = new HBoxContainer();
		slots.AddThemeConstantOverride("separation", 10);
		body.AddChild(slots);
		for (int i = 0; i < _cards.Length; i++)
		{
			var card = BuildSlotCard(i + 1);
			_cards[i] = card;
			slots.AddChild(card.Card);
		}

		_feedbackLabel = SessionMenuLayout.StatusLine(body);
		var confirmationCenter = SessionMenuLayout.AddModalCenter(this, out _confirmation);
		_confirmation.Hide();
		BuildConfirmation(confirmationCenter);
		RefreshSlots();
	}

	private void BuildConfirmation(CenterContainer center)
	{
		var sm = StyleManager.Instance;
		var panel = new ChamferPanelContainer { AccentSpine = sm.SignalCoral, CustomMinimumSize = new Vector2(444, 0) };
		center.AddChild(panel);
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 12);
		SessionMenuLayout.Pad(panel, 18, 16).AddChild(body);
		_confirmationTitle = sm.ApplyLabelStyle(new Label(), sm.UiBoldFont, 22, sm.InkPrimary);
		body.AddChild(_confirmationTitle);
		_confirmationDetail = sm.ApplyLabelStyle(new Label(), sm.UiFont, sm.SizeLabelControl, sm.InkSecondary);
		body.AddChild(_confirmationDetail);
		body.AddChild(SessionMenuLayout.Divider());

		var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
		buttons.AddThemeConstantOverride("separation", 8);
		body.AddChild(buttons);
		_cancelConfirmation = new BlueprintActionButton("取消", minSize: new Vector2(118, 34), shortcutTag: "ESC");
		_cancelConfirmation.Pressed += CancelConfirmation;
		buttons.AddChild(_cancelConfirmation);
		_confirmActionButton = new BlueprintActionButton("确认", BlueprintActionButton.AccentKind.Danger, new Vector2(118, 34));
		_confirmActionButton.Pressed += () =>
		{
			var action = _confirmedAction;
			CancelConfirmation();
			action?.Invoke();
		};
		buttons.AddChild(_confirmActionButton);
	}

	private void Confirm(Control trigger, int slot, string actionLabel, string detail, Action action)
	{
		_confirmationTrigger = trigger;
		_confirmedAction = action;
		_confirmationTitle.Text = L10n.Format("{0} · 槽位 {1:00}", L10n.Text(actionLabel), slot);
		_confirmationDetail.Text = detail;
		_confirmActionButton.LabelText = actionLabel;
		_archive.Hide();
		_confirmation.Show();
		_cancelConfirmation.GrabFocus();
	}

	private void CancelConfirmation()
	{
		_confirmation.Hide();
		_archive.Show();
		_confirmationTrigger?.GrabFocus();
		_confirmationTrigger = null;
		_confirmedAction = null;
	}

	private SlotCardWidgets BuildSlotCard(int slotIndex)
	{
		var sm = StyleManager.Instance;
		var widgets = new SlotCardWidgets
		{
			Card = new ChamferPanelContainer
			{
				Cut = 6f,
				AccentSpine = sm.BorderStruct,
				CustomMinimumSize = new Vector2(232, 0),
				SizeFlagsHorizontal = SizeFlags.ExpandFill
			}
		};
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 8);
		SessionMenuLayout.Pad(widgets.Card, 12, 10).AddChild(body);

		var top = new HBoxContainer();
		body.AddChild(top);
		top.AddChild(sm.ApplyLabelStyle(new Label { Text = $"{slotIndex:00}", SizeFlagsHorizontal = SizeFlags.ExpandFill }, sm.MonoBoldFont, 24, sm.InkPrimary));
		widgets.StatusBadgeLabel = sm.ApplyLabelStyle(new Label(), sm.UiBoldFont, sm.SizeBodyMeta, sm.InkSecondary);
		var badge = SessionMenuLayout.Well(top);
		badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		SessionMenuLayout.Pad(badge, 8, 3).AddChild(widgets.StatusBadgeLabel);

		widgets.NameEdit = new LineEdit
		{
			PlaceholderText = "存档名称",
			MaxLength = 24,
			CustomMinimumSize = new Vector2(0, 34)
		};
		widgets.NameEdit.AddThemeFontOverride("font", sm.UiBoldFont);
		widgets.NameEdit.AddThemeFontSizeOverride("font_size", sm.SizeLabelControl);
		widgets.NameEdit.AddThemeColorOverride("font_color", sm.InkPrimary);
		widgets.NameEdit.AddThemeColorOverride("font_placeholder_color", sm.InkSecondary);
		widgets.NameEdit.AddThemeColorOverride("caret_color", sm.InkPrimary);
		widgets.NameEdit.AddThemeColorOverride("selection_color", sm.BorderStruct);
		widgets.NameEdit.AddThemeStyleboxOverride("normal", sm.MakeFlatBox(sm.SurfaceRecessed, sm.BorderStruct, 1, 8, 4));
		widgets.NameEdit.AddThemeStyleboxOverride("focus", sm.MakeFlatBox(sm.SurfaceRecessed, sm.SignalCyan, 1, 8, 4));
		body.AddChild(widgets.NameEdit);

		widgets.SavedTimeLabel = sm.ApplyLabelStyle(new Label { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis }, sm.MonoFont, sm.SizeBodyMeta, sm.InkSecondary);
		body.AddChild(widgets.SavedTimeLabel);

		var metrics = new GridContainer { Columns = 2 };
		metrics.AddThemeConstantOverride("h_separation", 12);
		metrics.AddThemeConstantOverride("v_separation", 6);
		SessionMenuLayout.Pad(SessionMenuLayout.Well(body), 10, 8).AddChild(metrics);
		widgets.FundsValueLabel = SessionMenuLayout.Readout(metrics, "持有资金", sm.SignalAmber);
		widgets.EarnedValueLabel = SessionMenuLayout.Readout(metrics, "累计收入", sm.InkPrimary);
		widgets.PlayTimeValueLabel = SessionMenuLayout.Readout(metrics, "游玩时长", sm.InkPrimary);
		widgets.BuildingsValueLabel = SessionMenuLayout.Readout(metrics, "建筑数量", sm.InkPrimary);

		widgets.PrimaryBtn = new BlueprintActionButton("新建游戏", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 36));
		widgets.PrimaryBtn.Pressed += () => OnPrimarySlotAction(slotIndex);
		body.AddChild(widgets.PrimaryBtn);

		var secondary = new HBoxContainer { CustomMinimumSize = new Vector2(0, 30) };
		secondary.AddThemeConstantOverride("separation", 6);
		body.AddChild(secondary);
		widgets.SecondaryBtn = new BlueprintActionButton("覆盖新开", minSize: new Vector2(0, 30)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		widgets.SecondaryBtn.Pressed += () => OnSecondarySlotAction(slotIndex);
		secondary.AddChild(widgets.SecondaryBtn);
		widgets.DeleteBtn = new BlueprintActionButton("删除", minSize: new Vector2(80, 30)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		widgets.DeleteBtn.Pressed += () => OnDeleteSlotAction(slotIndex);
		secondary.AddChild(widgets.DeleteBtn);
		return widgets;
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

	private void RefreshSlots()
	{
		var sm = StyleManager.Instance;
		var gm = GameManager.Instance;

		_headerTitleLabel.Text = _mode == PanelMode.StartOrLoad ? "车间存档" : "保存车间进度";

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
			card.Card.AccentSpine = unavailable || isActiveSlot ? statusColor : sm.BorderStruct;
			card.Card.QueueRedraw();
			card.StatusBadgeLabel.Text = summary.IsIncompatible ? "旧版存档" : summary.IsCorrupted ? "已损坏" : isActiveSlot ? "当前槽位" : summary.Exists ? "已存档" : "空槽位";
			card.StatusBadgeLabel.AddThemeColorOverride("font_color", statusColor);

			if (_mode == PanelMode.SaveCurrent && isActiveSlot && !summary.Exists)
				card.NameEdit.Text = gm.CurrentSaveName;
			else
				card.NameEdit.Text = summary.SaveName;

			card.SavedTimeLabel.Text = summary.Exists ? summary.SavedAtDisplay : summary.IsCorrupted ? "无法读取存档" : "尚未保存";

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
				card.PrimaryBtn.LabelText = canLoad ? "读取存档" : occupied ? "覆盖新开" : "新建游戏";
				card.PrimaryBtn.Accent = occupied && !canLoad ? BlueprintActionButton.AccentKind.Neutral : BlueprintActionButton.AccentKind.Primary;
				card.SecondaryBtn.Visible = canLoad;
				card.DeleteBtn.Visible = occupied;
				card.DeleteBtn.LabelText = summary.IsCorrupted ? "清理" : "删除";
			}
			else
			{
				card.PrimaryBtn.LabelText = summary.Exists && active ? "保存当前进度" : occupied ? "覆盖保存" : "保存到此槽位";
				card.PrimaryBtn.Accent = active || !occupied ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Neutral;
				card.SecondaryBtn.Visible = false;
				card.DeleteBtn.Visible = summary.Exists && !active;
				card.DeleteBtn.LabelText = "删除";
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
				Confirm(card.PrimaryBtn, slotIndex, "覆盖新开", "此存档将被新游戏替换，此操作无法撤销。", () => StartSavedSession(slotIndex, name));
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
			Confirm(card.PrimaryBtn, slotIndex, "覆盖保存", "此槽位原有的进度将被当前车间替换。", () => SaveToSlot(slotIndex, name));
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
		Confirm(_cards[slotIndex - 1].SecondaryBtn, slotIndex, "覆盖新开", "此槽位原有的进度将被新游戏替换。", () => StartSavedSession(slotIndex, name));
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
		Confirm(card.DeleteBtn, slotIndex, "删除存档", "此槽位的存档将永久删除，无法恢复。", () =>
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
