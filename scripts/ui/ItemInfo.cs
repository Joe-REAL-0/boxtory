#nullable enable
using System.Collections.Generic;
using System.Text;
using Godot;

public partial class ItemInfo : BaseButton
{
	private const double GhostInterval = 1.0;
	private static PackedScene? _prefab;
	private static StyleBoxFlat? _badgeStyle;
	private static StyleBoxFlat? _packingBadgeStyle;
	private static Texture2D? _packingBoxTexture;
	private TextureRect? _icon;
	private Label? _badge;
	private Label? _packingBadge;
	private string? _itemId;
	private int _quantity = 1;
	private int _packingLevel;
	private bool _reserved;
	private int _capacity;
	private string _emptyMark = "";
	private string _slotDetails = "";
	private string? _slotFilter;
	private IReadOnlyList<string>? _acceptedItemIds;
	private int _ghostIndex;
	private double _ghostElapsed;
	private Recipe? _studyRecipe;
	private long? _sampleYield;
	private bool _researchCanSettle;
	private bool _researchStorageFull, _tooltipHovered;
	private long _prototypeRevision = -1;
	internal delegate void StockInteraction(StockLocation location, InputEventMouseButton click, string? displayedId, int packingLevel);

	private StockLocation _stockLocation;
	private StockInteraction? _interact;
	internal string? ItemId => _itemId;
	internal bool ShowSlotBackground { get; set; } = true;
	internal bool AlwaysShowQuantity { get; set; }

	internal void BindStock(StockLocation location, StockInteraction? interact)
	{
		_stockLocation = location;
		_interact = interact;
		MouseDefaultCursorShape = interact == null ? CursorShape.Arrow : CursorShape.PointingHand;
	}

	internal void ShowCapacity(int capacity)
	{
		if (_capacity == capacity) return;
		_capacity = capacity;
		UpdateIconLayout();
		RefreshQuantity();
		QueueRedraw();
	}

	internal void SetEmptyMark(string mark)
	{
		if (_emptyMark == mark) return;
		_emptyMark = mark;
		QueueRedraw();
	}

	public static ItemInfo Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/item_info.tscn")).Instantiate<ItemInfo>();

	public override void _Ready()
	{
		_badge ??= GetNode<Label>("Quantity");
		_badge.AddThemeFontOverride("font", StyleManager.Instance.MonoBoldFont);
		_badge.AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeMicroTag);
		_badge.AddThemeColorOverride("font_color", StyleManager.Instance.InkPrimary);
		_badge.AddThemeStyleboxOverride("normal", _badgeStyle ??= StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, 1, 3, 0));
		_packingBadge ??= GetNode<Label>("PackingLevel");
		_packingBadge.AddThemeFontOverride("font", StyleManager.Instance.MonoBoldFont);
		_packingBadge.AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeMicroTag);
		_packingBadge.AddThemeColorOverride("font_color", StyleManager.Instance.SignalAmber);
		_packingBadge.AddThemeStyleboxOverride("normal", _packingBadgeStyle ??= StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceKeycap, StyleManager.Instance.BorderStruct, 1, 2, 0));
		Resized += UpdateIconLayout;
		UpdateIconLayout();
		UpdateProcessing();
		VisibilityChanged += UpdateProcessing;
		MouseEntered += () => { _tooltipHovered = true; RefreshTooltip(); UpdateProcessing(); QueueRedraw(); };
		MouseExited += () => { _tooltipHovered = false; UpdateProcessing(); QueueRedraw(); };
		FocusEntered += QueueRedraw;
		FocusExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
		Toggled += _ => QueueRedraw();
		PrototypeCatalog.Changed += RefreshDisplay;
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion()) return;
		if (_itemId != null || _slotFilter != null || _acceptedItemIds is { Count: > 0 } || _slotDetails.Length > 0)
			RefreshDisplay();
		else QueueRedraw();
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (_interact == null || @event is not InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } click) return;
		AcceptEvent();
		if (!click.Pressed || Disabled || !IsVisibleInTree()) return;
		if (click.ButtonIndex == MouseButton.Right && (_itemId == null || _reserved || _quantity <= 0)) return;
		_interact(_stockLocation, click, _itemId, _packingLevel);
	}

	public override void _ExitTree() => PrototypeCatalog.Changed -= RefreshDisplay;

	public void SetItem(string? itemId, int quantity = 1, bool reserved = false, int packingLevel = 0)
	{
		if (_itemId != itemId || _reserved != reserved || _packingLevel != packingLevel)
		{
			(_itemId, _quantity, _reserved, _packingLevel) = (itemId, quantity, reserved, packingLevel);
			RefreshDisplay();
			return;
		}
		if (_quantity == quantity) return;
		_quantity = quantity;
		RefreshQuantity();
	}

	internal void SetSlotFilter(string? id)
	{
		if (_slotFilter == id) return;
		_slotFilter = id;
		if (_itemId == null) RefreshDisplay();
	}

	internal void SetAcceptedItems(IReadOnlyList<string>? itemIds)
	{
		if (ReferenceEquals(_acceptedItemIds, itemIds)) return;
		_acceptedItemIds = itemIds;
		if (_itemId == null) RefreshDisplay();
	}

	internal void SetSlotDetails(string details)
	{
		if (_slotDetails == details) return;
		_slotDetails = details;
		if (_itemId == null) RefreshDisplay();
		else
		{
			_prototypeRevision = -1;
			RefreshTooltip();
		}
	}

	internal void SetStudyRecipe(Recipe? recipe)
	{
		if (ReferenceEquals(_studyRecipe, recipe)) return;
		_studyRecipe = recipe;
		_prototypeRevision = -1;
		RefreshTooltip();
	}

	private void RegisterTooltip(string title, string body) => InfoManager.Instance.Register(this, title,
		_slotDetails.Length == 0 ? body : body.Length == 0 ? L10n.Text(_slotDetails) : $"{L10n.Text(_slotDetails)}\n{body}");

	private void RefreshDisplay()
	{
		_ghostIndex = 0;
		_ghostElapsed = 0;
		string? itemId = _itemId;
		bool ghost = _reserved;
		if (itemId != null)
		{
			_prototypeRevision = -1;
			RefreshTooltip();
		}
		else if (_slotFilter is { } filter)
		{
			itemId = filter;
			ghost = true;
			RegisterTooltip(L10n.Text("可放入"), L10n.Text(ItemManager.Instance.GetInfo(filter).Name));
		}
		else if (_acceptedItemIds is { Count: > 0 } accepted)
		{
			itemId = accepted[0];
			ghost = true;
			var text = new StringBuilder();
			for (int i = 0; i < accepted.Count; i++)
			{
				if (i > 0) text.Append('\n');
				text.Append(L10n.Text(ItemManager.Instance.GetInfo(accepted[i]).Name));
			}
			RegisterTooltip(L10n.Text("可放入"), text.ToString());
		}
		else RegisterTooltip(_slotDetails.Length == 0 ? "" : L10n.Text("缓存槽"), _slotDetails.Length == 0 ? "" : L10n.Text("不限物品"));
		_icon ??= GetNode<TextureRect>("Icon");
		_icon.Texture = itemId == null ? null : FactoryBoard.GetItemTexture(itemId);
		_icon.SelfModulate = ghost ? new Color(1f, 1f, 1f, 0.36f) : Colors.White;
		UpdateIconLayout();
		RefreshPackingBadge();
		RefreshQuantity();
		UpdateProcessing();
		QueueRedraw();
	}

	private void UpdateIconLayout()
	{
		_icon ??= GetNode<TextureRect>("Icon");
		bool packed = _itemId != null && _packingLevel > 0;
		float side = Mathf.Min(Size.X, Size.Y);
		bool compact = side < 40f;
		float half = packed ? Mathf.Max(7f, Mathf.Round(side * 0.27f)) : compact || _capacity > 0 ? 12f : 16f;
		float yShift = _capacity > 0 ? -5f : packed ? Mathf.Round(side * 0.04f) : compact ? -1f : 0f;
		_icon.OffsetLeft = -half;
		_icon.OffsetRight = half;
		_icon.OffsetTop = -half + yShift;
		_icon.OffsetBottom = half + yShift;
	}

	private void RefreshPackingBadge()
	{
		_packingBadge ??= GetNode<Label>("PackingLevel");
		_packingBadge.Visible = _itemId != null && _packingLevel >= 2;
		if (!_packingBadge.Visible) return;
		_packingBadge.Text = $"*{_packingLevel}";
		_packingBadge.SelfModulate = _reserved ? new Color(1f, 1f, 1f, 0.5f) : Colors.White;
	}

	private void RefreshQuantity()
	{
		_badge ??= GetNode<Label>("Quantity");
		_badge.Visible = _itemId != null && (AlwaysShowQuantity || _capacity > 0 || _quantity != 1) && !_reserved;
		if (_badge.Visible) _badge.Text = _capacity > 0 ? $"{_quantity}/{_capacity}" : $"×{_quantity}";
	}

	private void UpdateProcessing() => SetProcess(IsVisibleInTree() &&
		(_itemId == null ? _acceptedItemIds is { Count: > 1 } : _tooltipHovered));

	public override void _Process(double delta)
	{
		if (_itemId != null) { RefreshTooltip(); return; }
		_ghostElapsed += delta;
		if (_ghostElapsed < GhostInterval) return;
		var accepted = _acceptedItemIds!;
		int steps = (int)(_ghostElapsed / GhostInterval);
		_ghostElapsed %= GhostInterval;
		_ghostIndex = (_ghostIndex + steps) % accepted.Count;
		_icon!.Texture = FactoryBoard.GetItemTexture(accepted[_ghostIndex]);
	}

	private void RefreshTooltip()
	{
		if (_itemId == null) return;
		var manager = ResearchManager.Instance;
		var study = _studyRecipe ?? RecipeManager.Instance.StudyRecipe;
		bool changed = _prototypeRevision != PrototypeCatalog.Revision;
		if (changed) _sampleYield = manager.GetSampleYield(_itemId, _packingLevel, study.ResearchOutputMultiplier);
		bool full = manager.IsDataStorageFull;
		bool canSettle = !full && manager.CanApplySample(_sampleYield);
		if (!changed && _researchCanSettle == canSettle && _researchStorageFull == full) return;
		_researchCanSettle = canSettle;
		_researchStorageFull = full;
		_prototypeRevision = PrototypeCatalog.Revision;
		var item = ItemManager.Instance.Create(_itemId, _packingLevel);
		string research = _sampleYield switch
		{
			0 => L10n.Text("这类样品已不能产出研究数据，请换一种样品。"),
			null => L10n.Text("样品包过大，请先解包。"),
			_ => L10n.Format("每{0}预计产出 {1} 研究数据 · {2}", (_packingLevel == 0 ? L10n.Text("件") : L10n.Text("包")), _sampleYield, RecipeInfo.StudyDurationText(study, _packingLevel))
		};
		if (_sampleYield is > 0 && full) research += L10n.Text("\n研究数据已存满，工厂研究暂停。请将科研项目加入队列。");
		else if (_sampleYield is > 0 && !canSettle) research += L10n.Text("\n工厂放不下这批数据。请将科研项目加入队列或换一种样品。");
		RegisterTooltip(L10n.Text(item.Name), L10n.Format("价值 ¥{0} · 加工难度 {1} · 打包等级 {2}\n{3}", (Credits)item.Value, item.ProcessingDifficulty, _packingLevel, research));
	}

	private void DrawSlotBackground()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;
		bool selected = ToggleMode && ButtonPressed;
		bool highlighted = (!Disabled && IsHovered()) || HasFocus();
		Color? fill = selected ? style.SignalCyanBacking : highlighted ? style.SurfaceActive : null;
		style.DrawRecessedWell(this, rect, fillOverride: fill);
		if (selected || highlighted)
			DrawRect(rect.Grow(-1), style.SignalCyan, false, selected ? 2f : 1f);
		else
		{
			DrawRect(new Rect2(2, 3, 4, 1), style.BorderStruct);
			DrawRect(new Rect2(2, 3, 1, 4), style.BorderStruct);
		}
		if (_itemId == null && _acceptedItemIds is not { Count: > 0 } && _emptyMark.Length > 0)
		{
			int fontSize = style.SizeTitlePanel;
			float baseline = Mathf.Round((Size.Y + style.UiBoldFont.GetAscent(fontSize) - style.UiBoldFont.GetDescent(fontSize)) / 2f);
			DrawString(style.UiBoldFont, new Vector2(0, baseline), L10n.Text(_emptyMark), HorizontalAlignment.Center, Size.X,
				fontSize, highlighted ? style.InkPrimary : style.InkSecondary);
		}
	}

	public override void _Draw()
	{
		if (ShowSlotBackground) DrawSlotBackground();
		if (_itemId != null && _packingLevel > 0)
		{
			float boxSide = Mathf.Max(16f, Mathf.Min(Size.X, Size.Y) - (_capacity > 0 ? 12f : 6f));
			var origin = ((Size - Vector2.One * boxSide) * 0.5f).Round();
			if (_capacity > 0) origin.Y -= 5f;
			var boxRect = new Rect2(origin, Vector2.One * boxSide);
			var modulate = _reserved ? new Color(1f, 1f, 1f, 0.36f) : Colors.White;
			DrawTextureRect(GetPackingBoxTexture(), boxRect, false, modulate);
		}
	}

	private static Texture2D GetPackingBoxTexture() => _packingBoxTexture ??= CreatePackingBoxTexture();

	private static Texture2D CreatePackingBoxTexture()
	{
		const string shape =
			"................" +
			"..############.." +
			".#LLLLLTTLLLLL#." +
			"#LLLLLLTTLLLLLL#" +
			"################" +
			"#MMDDDDTTDDDDMM#" +
			"#MDDDDDTTDDDDDM#" +
			"#MDDDDDDDDDDDDM#" +
			"#MDDDDDDDDDDDDM#" +
			"#MDDDDDDDDDDDDM#" +
			"#MDDDDDDDDDDDDM#" +
			"#MDDDDDDDDDDDDM#" +
			"#MDDDDDDDDDDDDM#" +
			"#MMDDDDDDDDDDMM#" +
			"#SSSSSSSSSSSSSS#" +
			".##############.";
		using var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
		image.Fill(Colors.Transparent);
		var outline = StyleManager.Instance.OutlineHard;
		var lid = new Color("CCA067");
		var tape = new Color("E8D0A1");
		var trim = new Color("9A7045");
		var face = new Color("5E452E");
		var bottom = new Color("745233");
		for (int i = 0; i < shape.Length; i++)
		{
			Color? color = shape[i] switch
			{
				'#' => outline,
				'L' => lid,
				'T' => tape,
				'M' => trim,
				'D' => face,
				'S' => bottom,
				_ => null
			};
			if (color.HasValue) image.SetPixel(i % 16, i / 16, color.Value);
		}
		return ImageTexture.CreateFromImage(image);
	}
}
