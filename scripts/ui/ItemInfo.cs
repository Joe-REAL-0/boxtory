#nullable enable
using System.Collections.Generic;
using System.Text;
using Godot;

public partial class ItemInfo : BaseButton
{
	private const double GhostInterval = 1.0;
	private static PackedScene? _prefab;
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
	private int _studySnapshot;
	private int _studySnapshotLevel = -1;
	internal delegate void StockInteraction(StockLocation location, InputEventMouseButton click, string? displayedId, int packingLevel);

	private StockLocation _stockLocation;
	private StockInteraction? _interact;
	internal string? ItemId => _itemId;
	[Export] public bool ShowSlotBackground { get; set; } = true;
	[Export] public bool AlwaysShowQuantity { get; set; }

	internal void BindStock(StockLocation location, StockInteraction? interact)
	{
		_stockLocation = location;
		bool controlsChanged = (_interact == null) != (interact == null);
		_interact = interact;
		MouseDefaultCursorShape = interact == null ? CursorShape.Arrow : CursorShape.PointingHand;
		if (controlsChanged) RefreshDisplay();
	}

	internal static Rect2? FindTutorialStockTarget(Control parent, FactoryWorld world)
	{
		if (!parent.IsVisibleInTree()) return null;
		if (parent is ItemInfo slot)
		{
			if (slot._interact == null || slot.Disabled || slot._itemId == null || slot._reserved || slot._quantity <= 0 ||
				!world.Inventory.CanTakeStock(world, slot._stockLocation)) return null;
			for (var ancestor = slot.GetParent(); ancestor is Control; ancestor = ancestor.GetParent())
				if (ancestor is ScrollContainer scroll) return WorkshopHud.TutorialScrollTarget(slot, scroll);
			return WorkshopHud.TutorialRect(slot);
		}
		for (int i = 0, n = parent.GetChildCount(); i < n; i++)
			if (parent.GetChild(i) is Control child && FindTutorialStockTarget(child, world) is { } target) return target;
		return null;
	}

	internal void ShowCapacity(int capacity)
	{
		if (_capacity == capacity) return;
		_capacity = capacity;
		UpdateIconLayout();
		RefreshQuantity();
		QueueRedraw();
	}

	[Export] public string EmptyMark { get => _emptyMark; set => SetEmptyMark(value); }

	internal void SetEmptyMark(string mark)
	{
		if (_emptyMark == mark) return;
		_emptyMark = mark;
		QueueRedraw();
	}

	public static ItemInfo Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/common/item_info.tscn")).Instantiate<ItemInfo>();

	public override void _Ready()
	{
		_icon ??= GetNode<TextureRect>("Icon");
		_badge ??= GetNode<Label>("Quantity");
		_packingBadge ??= GetNode<Label>("PackingLevel");
		// Inherited item scenes can lose their layout during binary export.
		_icon.SetAnchorsPreset(LayoutPreset.Center);
		_badge.GrowHorizontal = _packingBadge.GrowHorizontal = GrowDirection.Begin;
		_badge.GrowVertical = GrowDirection.Begin;
		_badge.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomRight, margin: 2);
		_packingBadge.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, margin: 2);
		Resized += UpdateIconLayout;
		UpdateIconLayout();
		UpdateProcessing();
		VisibilityChanged += UpdateProcessing;
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		FocusEntered += QueueRedraw;
		FocusExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
		Toggled += _ => QueueRedraw();
		PrototypeCatalog.Changed += RefreshDisplay;
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (_interact == null || @event is not InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } click) return;
		AcceptEvent();
		if (!click.Pressed || Disabled || !IsVisibleInTree()) return;
		_interact(_stockLocation, click, _reserved || _quantity <= 0 ? null : _itemId, _packingLevel);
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
		else RefreshTooltip();
	}

	internal void SetStudyRecipe(Recipe? recipe)
	{
		if (ReferenceEquals(_studyRecipe, recipe)) return;
		_studyRecipe = recipe;
		RefreshTooltip();
	}

	internal void SetStudySnapshot(int ticks)
	{
		if (_studySnapshot == ticks && _studySnapshotLevel == _packingLevel) return;
		_studySnapshot = ticks;
		_studySnapshotLevel = _packingLevel;
		RefreshTooltip();
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion()) return;
		RefreshDisplay();
	}

	private string WithSlotDetails(string body)
	{
		if (_slotDetails.Length != 0) body = body.Length == 0 ? L10n.Text(_slotDetails) : $"{L10n.Text(_slotDetails)}\n{body}";
		if (_interact == null) return body;
		string controls = L10n.Text("ui.inventory_click_controls");
		return body.Length == 0 ? controls : $"{body}\n{controls}";
	}

	private void RegisterTooltip(string title, string body) => InfoManager.Instance.Register(this, title, WithSlotDetails(body));

	private void RefreshDisplay()
	{
		_ghostIndex = 0;
		_ghostElapsed = 0;
		string? itemId = _itemId;
		bool ghost = _reserved;
		if (itemId != null) RefreshTooltip();
		else if (_slotFilter is { } filter)
		{
			itemId = filter;
			ghost = true;
			RegisterTooltip("ui.accepts", L10n.Text(ItemManager.Instance.GetInfo(filter).Name));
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
			RegisterTooltip("ui.accepts", text.ToString());
		}
		else if (_interact != null || _slotDetails.Length != 0) RegisterTooltip("ui.buffer_slot", L10n.Text("ui.any_item"));
		else RegisterTooltip("", "");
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

	private void UpdateProcessing() => SetProcess(IsVisibleInTree() && _itemId == null && _acceptedItemIds is { Count: > 1 });

	public override void _Process(double delta)
	{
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
		var item = ItemManager.Instance.Create(_itemId, _packingLevel);
		string title = L10n.Text(item.Name);
		string attributes = L10n.Format("ui.value_processing_difficulty_packing_level", (Credits)item.Value, item.ProcessingDifficulty, _packingLevel);
		if (_itemId == ResearchManager.TransceiverId)
		{
			string description = L10n.Format("ui.gravitational_wave_transceivers_can_accelerate_research_send_spare_trans", (Credits)BuildingManager.TicksPerSecond);
			InfoManager.Instance.RegisterRich(this, title, WithSlotDetails(attributes).Replace("[", "[lb]") + "\n[hr]\n" + description);
			return;
		}
		var study = _studyRecipe ?? RecipeManager.Instance.StudyRecipe;
		Credits? value = _studySnapshot > 0 ? _studySnapshot : ResearchManager.Instance.GetSampleYield(_itemId, _packingLevel, study.ResearchOutputMultiplier);
		string research = value.HasValue ? L10n.Format("ui.research_value", value.Value) : L10n.Text("ui.research_value_too_high_unpack_first");
		RegisterTooltip(title, attributes + "\n" + research);
	}

	private void DrawSlotBackground()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;
		bool selected = ToggleMode && ButtonPressed;
		bool hovered = !Disabled && IsHovered();
		bool focused = HasFocus();
		// Selected slot: 2px semantic border replaces the 1px structural border; never a second fill layer.
		Color border = Disabled ? style.BorderStruct
			: selected ? style.SignalCyan
			: hovered || focused ? style.BorderStrong
			: style.BorderStruct;
		style.DrawRecessedWell(this, rect, borderOverride: border);
		if (selected) DrawRect(rect.Grow(-1), style.SignalCyan, false, 2f);
		else if (focused) DrawRect(rect.Grow(-2), style.SignalCyan, false, 2f);
		if (_itemId == null && _acceptedItemIds is not { Count: > 0 } && _emptyMark.Length > 0)
		{
			int fontSize = style.SizeTitlePanel;
			float baseline = Mathf.Round((Size.Y + style.UiBoldFont.GetAscent(fontSize) - style.UiBoldFont.GetDescent(fontSize)) / 2f);
			DrawString(style.UiBoldFont, new Vector2(0, baseline), _emptyMark, HorizontalAlignment.Center, Size.X,
				fontSize, hovered || focused ? style.InkPrimary : style.InkSecondary);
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
