#nullable enable
using System;
using Godot;

/// <summary>
/// Tactile Blueprint modal for managing the 3 JSON save slots:
/// - In MainMenu (StartOrLoad mode): load an existing save, start a new game in an empty slot (or overwrite), or delete a slot.
/// - In EscapeMenu (SaveOnly mode): save current session into slot 1..3 (with optional name edit).
/// </summary>
public sealed partial class SaveSelectPanel : Control
{
	public enum PanelMode { StartOrLoad, SaveCurrent }

	public event Action? Closed;
	public event Action<int>? SessionLaunched;
	public event Action<int>? SessionSaved;

	private PanelMode _mode = PanelMode.StartOrLoad;
	private Label _headerTagLabel = null!;
	private Label _headerTitleLabel = null!;
	private Label _feedbackLabel = null!;
	private readonly SlotCardWidgets[] _cards = new SlotCardWidgets[SaveManager.MaxSlots];
	private int _pendingConfirmOverwriteSlot;
	private int _pendingConfirmDeleteSlot;

	private sealed class SlotCardWidgets
	{
		public SaveSlotSummary Summary = null!;
		public ChamferPanelContainer Card = null!;
		public Label SlotCodeLabel = null!;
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

		var backdrop = new ColorRect
		{
			Color = new Color(0.02f, 0.04f, 0.06f, 0.82f),
			MouseFilter = MouseFilterEnum.Stop
		};
		backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(backdrop);

		var center = new CenterContainer();
		center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(center);

		var panel = new ChamferPanelContainer
		{
			Cut = 10f,
			AccentSpine = sm.SignalCyan,
			CustomMinimumSize = new Vector2(880, 0)
		};
		center.AddChild(panel);

		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 24);
		margin.AddThemeConstantOverride("margin_right", 24);
		margin.AddThemeConstantOverride("margin_top", 20);
		margin.AddThemeConstantOverride("margin_bottom", 20);
		panel.AddChild(margin);

		var rootCol = new VBoxContainer();
		rootCol.AddThemeConstantOverride("separation", 14);
		margin.AddChild(rootCol);

		// Header
		var headerRow = new HBoxContainer();
		rootCol.AddChild(headerRow);

		var titleBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		titleBox.AddThemeConstantOverride("separation", 2);
		headerRow.AddChild(titleBox);

		_headerTagLabel = sm.ApplyLabelStyle(new Label { Text = "ARCHIVE // JSON SLOTS (MAX 3)" }, sm.MonoFont, sm.SizeMicroTag, sm.SignalCyan);
		titleBox.AddChild(_headerTagLabel);

		_headerTitleLabel = sm.ApplyLabelStyle(new Label { Text = "选择存档槽位" }, sm.UiBoldFont, 18, sm.InkPrimary);
		titleBox.AddChild(_headerTitleLabel);

		var backBtn = new BlueprintActionButton("返回", BlueprintActionButton.AccentKind.Neutral, new Vector2(88, 34));
		backBtn.Pressed += Close;
		headerRow.AddChild(backBtn);

		rootCol.AddChild(new ColorRect { Color = sm.BorderStruct, CustomMinimumSize = new Vector2(0, 1) });

		// 3 Slot Cards Row
		var slotsRow = new HBoxContainer();
		slotsRow.AddThemeConstantOverride("separation", 14);
		rootCol.AddChild(slotsRow);

		for (int i = 0; i < SaveManager.MaxSlots; i++)
		{
			int slotIndex = i + 1;
			var card = BuildSlotCard(slotIndex);
			_cards[i] = card;
			slotsRow.AddChild(card.Card);
		}

		// Footer / Status line
		var footerRow = new HBoxContainer();
		rootCol.AddChild(footerRow);

		_feedbackLabel = sm.ApplyLabelStyle(
			new Label { Text = $"存档格式: JSON ({GameDataPaths.SaveDirectory}/save_slot_1..3.json)", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.MonoFont, sm.SizeMicroTag, sm.InkSecondary);
		footerRow.AddChild(_feedbackLabel);

		RefreshSlots();
	}

	private SlotCardWidgets BuildSlotCard(int slotIndex)
	{
		var sm = StyleManager.Instance;
		var widgets = new SlotCardWidgets();

		widgets.Card = new ChamferPanelContainer
		{
			Cut = 8f,
			AllCorners = false,
			AccentSpine = sm.BorderStruct,
			CustomMinimumSize = new Vector2(264, 320),
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};

		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 16);
		margin.AddThemeConstantOverride("margin_right", 14);
		margin.AddThemeConstantOverride("margin_top", 14);
		margin.AddThemeConstantOverride("margin_bottom", 14);
		widgets.Card.AddChild(margin);

		var col = new VBoxContainer();
		col.AddThemeConstantOverride("separation", 10);
		margin.AddChild(col);

		// Top slot index + status
		var topRow = new HBoxContainer();
		col.AddChild(topRow);

		widgets.SlotCodeLabel = sm.ApplyLabelStyle(
			new Label { Text = $"SLOT 0{slotIndex}", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.MonoBoldFont, sm.SizeLabelControl, sm.SignalCyan);
		topRow.AddChild(widgets.SlotCodeLabel);

		widgets.StatusBadgeLabel = sm.ApplyLabelStyle(
			new Label { Text = "空槽位" },
			sm.MonoFont, sm.SizeMicroTag, sm.InkMuted);
		topRow.AddChild(widgets.StatusBadgeLabel);

		// Editable save name
		widgets.NameEdit = new LineEdit
		{
			Text = $"存档 {slotIndex:00}",
			PlaceholderText = "输入存档名称...",
			MaxLength = 24,
			CustomMinimumSize = new Vector2(0, 30)
		};
		widgets.NameEdit.AddThemeFontOverride("font", sm.UiBoldFont);
		widgets.NameEdit.AddThemeFontSizeOverride("font_size", sm.SizeLabelControl);
		widgets.NameEdit.AddThemeColorOverride("font_color", sm.InkPrimary);
		widgets.NameEdit.AddThemeColorOverride("font_placeholder_color", sm.InkMuted);
		widgets.NameEdit.AddThemeStyleboxOverride("normal", sm.MakeFlatBox(sm.SurfaceRecessed, sm.BorderStruct, 1, 8, 4));
		widgets.NameEdit.AddThemeStyleboxOverride("focus", sm.MakeFlatBox(sm.SurfaceRecessed, sm.SignalCyan, 1, 8, 4));
		col.AddChild(widgets.NameEdit);

		widgets.SavedTimeLabel = sm.ApplyLabelStyle(
			new Label { Text = "尚未保存" },
			sm.MonoFont, sm.SizeMicroTag, sm.InkMuted);
		col.AddChild(widgets.SavedTimeLabel);

		col.AddChild(new ColorRect { Color = sm.BorderStruct, CustomMinimumSize = new Vector2(0, 1) });

		// Telemetry Grid
		var metricsCol = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		metricsCol.AddThemeConstantOverride("separation", 6);
		col.AddChild(metricsCol);

		widgets.FundsValueLabel = AddMetricRow(metricsCol, "持有资金", "¥100", sm.SignalAmber);
		widgets.EarnedValueLabel = AddMetricRow(metricsCol, "累计收益", "+¥0", sm.InkPrimary);
		widgets.PlayTimeValueLabel = AddMetricRow(metricsCol, "游玩时长", GameManager.FormatPlayTime(0), sm.SignalCyan);
		widgets.BuildingsValueLabel = AddMetricRow(metricsCol, "建筑数量", "0 座", sm.InkSecondary);

		// Action Buttons
		var btnCol = new VBoxContainer();
		btnCol.AddThemeConstantOverride("separation", 6);
		col.AddChild(btnCol);

		widgets.PrimaryBtn = new BlueprintActionButton("新建游戏", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 36));
		widgets.PrimaryBtn.Pressed += () => OnPrimarySlotAction(slotIndex);
		btnCol.AddChild(widgets.PrimaryBtn);

		var subRow = new HBoxContainer();
		subRow.AddThemeConstantOverride("separation", 6);
		btnCol.AddChild(subRow);

		widgets.SecondaryBtn = new BlueprintActionButton("重新开局", BlueprintActionButton.AccentKind.Amber, new Vector2(0, 30))
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		widgets.SecondaryBtn.Pressed += () => OnSecondarySlotAction(slotIndex);
		subRow.AddChild(widgets.SecondaryBtn);

		widgets.DeleteBtn = new BlueprintActionButton("删除", BlueprintActionButton.AccentKind.Danger, new Vector2(72, 30));
		widgets.DeleteBtn.Pressed += () => OnDeleteSlotAction(slotIndex);
		subRow.AddChild(widgets.DeleteBtn);

		return widgets;
	}

	private static Label AddMetricRow(VBoxContainer parent, string key, string initialVal, Color valueColor)
	{
		var sm = StyleManager.Instance;
		var row = new HBoxContainer();
		parent.AddChild(row);

		row.AddChild(sm.ApplyLabelStyle(
			new Label { Text = key, SizeFlagsHorizontal = SizeFlags.ExpandFill },
			sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary));

		var valLabel = sm.ApplyLabelStyle(
			new Label { Text = initialVal, HorizontalAlignment = HorizontalAlignment.Right },
			sm.MonoBoldFont, sm.SizeBodyMeta, valueColor);
		row.AddChild(valLabel);
		return valLabel;
	}

	public void Open(PanelMode mode)
	{
		_mode = mode;
		_pendingConfirmOverwriteSlot = 0;
		_pendingConfirmDeleteSlot = 0;
		RefreshSlots();
		Visible = true;
		_cards[0].NameEdit.GrabFocus();
	}

	public void Close()
	{
		if (!Visible) return;
		Visible = false;
		Closed?.Invoke();
	}

	private void RefreshSlots()
	{
		var sm = StyleManager.Instance;
		var gm = GameManager.Instance;

		if (_mode == PanelMode.StartOrLoad)
		{
			_headerTagLabel.Text = "LAUNCH // SELECT SAVE SLOT (1-3)";
			_headerTitleLabel.Text = "选择存档开始游戏";
		}
		else
		{
			_headerTagLabel.Text = "PERSIST // WRITE JSON ARCHIVE (1-3)";
			_headerTitleLabel.Text = "保存当前游戏进度";
		}

		var summaries = SaveManager.Instance.GetAllSlotSummaries();
		for (int i = 0; i < SaveManager.MaxSlots; i++)
		{
			int slot = i + 1;
			var summary = summaries[i];
			var card = _cards[i];
			card.Summary = summary;
			bool isActiveSlot = gm.IsInSession && gm.CurrentSaveSlot == slot;

			card.Card.AccentSpine = summary.Exists
				? (isActiveSlot ? sm.SignalAmber : sm.SignalCyan)
				: sm.BorderStruct;
			card.Card.QueueRedraw();

			card.StatusBadgeLabel.Text = summary.IsCorrupted
				? "损坏"
				: (summary.Exists ? (isActiveSlot ? "当前槽位" : "已存档") : "空槽位");
			card.StatusBadgeLabel.AddThemeColorOverride(
				"font_color",
				summary.IsCorrupted ? sm.SignalCoral : (summary.Exists ? (isActiveSlot ? sm.SignalAmber : sm.SignalCyan) : sm.InkMuted));

			if (_mode == PanelMode.SaveCurrent && isActiveSlot && !summary.Exists)
				card.NameEdit.Text = gm.CurrentSaveName;
			else
				card.NameEdit.Text = summary.SaveName;

			card.SavedTimeLabel.Text = summary.Exists ? $"保存于 {summary.SavedAtDisplay}" : (summary.IsCorrupted ? "JSON 解析失败" : "空白存档槽");

			if (summary.Exists)
			{
				card.FundsValueLabel.Text = $"¥{summary.Funds}";
				card.EarnedValueLabel.Text = $"+¥{summary.TotalEarned}";
				card.PlayTimeValueLabel.Text = GameManager.FormatPlayTime(summary.PlayTimeTicks);
				card.BuildingsValueLabel.Text = $"{summary.BuildingCount} 座";
			}
			else
			{
				card.FundsValueLabel.Text = $"¥{gm.StartingFunds} (初始)";
				card.EarnedValueLabel.Text = "—";
				card.PlayTimeValueLabel.Text = GameManager.FormatPlayTime(0);
				card.BuildingsValueLabel.Text = "0 座";
			}

		}
		RefreshActions();
	}

	private void RefreshActions()
	{
		foreach (var card in _cards)
		{
			var summary = card.Summary;
			int slot = summary.SlotIndex;
			bool isActiveSlot = GameManager.Instance.IsInSession && GameManager.Instance.CurrentSaveSlot == slot;
			bool confirmOverwrite = _pendingConfirmOverwriteSlot == slot;
			bool confirmDelete = _pendingConfirmDeleteSlot == slot;
			if (_mode == PanelMode.StartOrLoad)
			{
				card.PrimaryBtn.LabelText = summary.Exists ? "读取存档" : "新建游戏";
				card.PrimaryBtn.Accent = BlueprintActionButton.AccentKind.Primary;
				card.SecondaryBtn.Visible = summary.Exists;
				card.SecondaryBtn.LabelText = confirmOverwrite ? "确认重开?" : "覆盖新开";
				card.DeleteBtn.Visible = summary.Exists || summary.IsCorrupted;
				card.DeleteBtn.LabelText = confirmDelete ? "确认?" : (summary.IsCorrupted ? "清理" : "删除");
			}
			else
			{
				card.PrimaryBtn.LabelText = summary.Exists
					? (isActiveSlot ? "覆盖当前存档" : (confirmOverwrite ? "确认覆盖保存?" : "保存到此槽位"))
					: "保存到此槽位";
				card.PrimaryBtn.Accent = isActiveSlot || !summary.Exists ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Amber;
				card.SecondaryBtn.Visible = false;
				card.DeleteBtn.Visible = summary.Exists && !isActiveSlot;
				card.DeleteBtn.LabelText = confirmDelete ? "确认?" : "删除";
			}
		}
	}

	private void OnPrimarySlotAction(int slotIndex)
	{
		_pendingConfirmDeleteSlot = 0;
		var card = _cards[slotIndex - 1];
		string chosenName = string.IsNullOrWhiteSpace(card.NameEdit.Text) ? $"存档 {slotIndex:00}" : card.NameEdit.Text.Trim();
		bool exists = card.Summary.Exists;

		if (_mode == PanelMode.StartOrLoad)
		{
			if (exists)
			{
				if (SaveManager.Instance.TryLoadGame(slotIndex, out _))
				{
					if (GameManager.Instance.CurrentSaveName != chosenName)
					{
						GameManager.Instance.CurrentSaveName = chosenName;
					}
					_feedbackLabel.Text = $"已读取槽位 {slotIndex} ({chosenName})";
					SessionLaunched?.Invoke(slotIndex);
					GameManager.Instance.LaunchSessionInWorkshop();
				}
				else
				{
					_feedbackLabel.Text = $"读取槽位 {slotIndex} 失败：存档文件损坏或格式不兼容";
					RefreshSlots();
				}
			}
			else
			{
				StartSavedSession(slotIndex, chosenName);
			}
		}
		else
		{
			bool isCurrentSlot = GameManager.Instance.CurrentSaveSlot == slotIndex;
			if (exists && !isCurrentSlot && _pendingConfirmOverwriteSlot != slotIndex)
			{
				_pendingConfirmOverwriteSlot = slotIndex;
				_feedbackLabel.Text = $"槽位 {slotIndex} 已有其他存档，再次点击以确认覆盖保存";
				RefreshActions();
				return;
			}

			_pendingConfirmOverwriteSlot = 0;
			if (!SaveManager.Instance.TrySaveCurrentGameAs(slotIndex, chosenName))
			{
				_feedbackLabel.Text = $"保存到槽位 {slotIndex} 失败，当前存档未更改";
				RefreshActions();
				return;
			}
			_feedbackLabel.Text = $"已保存至槽位 {slotIndex} ({chosenName})";
			RefreshSlots();
			SessionSaved?.Invoke(slotIndex);
		}
	}

	private void OnSecondarySlotAction(int slotIndex)
	{
		if (_mode != PanelMode.StartOrLoad) return;
		_pendingConfirmDeleteSlot = 0;

		if (_pendingConfirmOverwriteSlot != slotIndex)
		{
			_pendingConfirmOverwriteSlot = slotIndex;
			_feedbackLabel.Text = $"再次点击“确认重开?”将覆盖槽位 {slotIndex} 并开始新游戏";
			RefreshActions();
			return;
		}

		_pendingConfirmOverwriteSlot = 0;
		string chosenName = string.IsNullOrWhiteSpace(_cards[slotIndex - 1].NameEdit.Text)
			? $"存档 {slotIndex:00}"
			: _cards[slotIndex - 1].NameEdit.Text.Trim();

		StartSavedSession(slotIndex, chosenName);
	}

	private void StartSavedSession(int slotIndex, string chosenName)
	{
		if (!SaveManager.Instance.TryStartNewSavedSession(slotIndex, chosenName))
		{
			_feedbackLabel.Text = $"无法在槽位 {slotIndex} 创建存档，请检查磁盘空间和写入权限";
			RefreshActions();
			return;
		}
		_feedbackLabel.Text = $"已在槽位 {slotIndex} 创建新存档 ({chosenName})";
		SessionLaunched?.Invoke(slotIndex);
		GameManager.Instance.LaunchSessionInWorkshop();
	}

	private void OnDeleteSlotAction(int slotIndex)
	{
		_pendingConfirmOverwriteSlot = 0;
		if (_pendingConfirmDeleteSlot != slotIndex)
		{
			_pendingConfirmDeleteSlot = slotIndex;
			_feedbackLabel.Text = $"再次点击“确认?”将永久删除槽位 {slotIndex} 的 JSON 存档";
			RefreshActions();
			return;
		}

		_pendingConfirmDeleteSlot = 0;
		SaveManager.Instance.DeleteSave(slotIndex);
		_feedbackLabel.Text = $"已删除槽位 {slotIndex} 存档";
		RefreshSlots();
		if (GetViewport().GuiGetFocusOwner() == null)
			_cards[slotIndex - 1].NameEdit.GrabFocus();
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
