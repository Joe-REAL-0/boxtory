#nullable enable
using System.Collections.Generic;
using System.Text;
using Godot;

public partial class ItemInfo : BaseButton
{
	private const double GhostInterval = 1.0;
	private static PackedScene? _prefab;
	private static StyleBoxFlat? _badgeStyle;
	private TextureRect? _icon;
	private Label? _badge;
	private string? _itemId;
	private int _quantity = 1;
	private int _packingLevel;
	private bool _reserved;
	private string _slotDetails = "";
	private IReadOnlyList<string>? _acceptedItemIds;
	private int _ghostIndex;
	private double _ghostElapsed;
	private int _researchValue = int.MinValue;
	private long _prototypeRevision = -1;
	private StockLocation? _stockLocation;
	private System.Action<ItemInfo, StockLocation>? _sellRequested;
	internal string? ItemId => _itemId;

	internal void BindStock(StockLocation location, System.Action<ItemInfo, StockLocation> sellRequested)
	{
		_stockLocation = location;
		_sellRequested = sellRequested;
		MouseDefaultCursorShape = CursorShape.PointingHand;
	}

	public static ItemInfo Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/item_info.tscn")).Instantiate<ItemInfo>();

	public override void _Ready()
	{
		_badge ??= GetNode<Label>("Quantity");
		_badge.AddThemeFontOverride("font", StyleManager.Instance.MonoBoldFont);
		_badge.AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeMicroTag);
		_badge.AddThemeColorOverride("font_color", StyleManager.Instance.InkPrimary);
		_badge.AddThemeStyleboxOverride("normal", _badgeStyle ??= StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceKeycap, StyleManager.Instance.BorderStruct, 1, 3, 0));
		UpdateGhostProcessing();
		VisibilityChanged += UpdateGhostProcessing;
		MouseEntered += RefreshTooltip;
		PrototypeCatalog.Changed += OnPrototypeChanged;
		Pressed += () =>
		{
			if (_itemId != null && _quantity > 0 && !_reserved && _stockLocation is { } location)
				_sellRequested?.Invoke(this, location);
		};
	}
	private void OnPrototypeChanged()
	{
		_researchValue = int.MinValue;
		RefreshDisplay();
	}

	public override void _ExitTree() => PrototypeCatalog.Changed -= OnPrototypeChanged;

	public void SetItem(string? itemId, int quantity = 1, bool reserved = false, int packingLevel = 0)
	{
		if (_itemId != itemId || _reserved != reserved || _packingLevel != packingLevel)
		{
			(_itemId, _quantity, _reserved, _packingLevel) = (itemId, quantity, reserved, packingLevel);
			RefreshDisplay();
			return;
		}
		RefreshTooltip();
		if (_quantity == quantity) return;
		_quantity = quantity;
		RefreshQuantity();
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
			_researchValue = int.MinValue;
			RefreshTooltip();
		}
	}

	private void RegisterTooltip(string title, string body) => InfoManager.Instance.Register(this, title,
		_slotDetails.Length == 0 ? body : body.Length == 0 ? _slotDetails : $"{_slotDetails}\n{body}");

	private void RefreshDisplay()
	{
		_ghostIndex = 0;
		_ghostElapsed = 0;
		string? itemId = _itemId;
		bool ghost = _reserved;
		if (itemId != null)
		{
			_researchValue = int.MinValue;
			RefreshTooltip();
		}
		else if (_acceptedItemIds is { Count: > 0 } accepted)
		{
			itemId = accepted[0];
			ghost = true;
			var text = new StringBuilder();
			for (int i = 0; i < accepted.Count; i++)
			{
				if (i > 0) text.Append('\n');
				text.Append(ItemManager.Instance.GetInfo(accepted[i]).Name);
			}
			RegisterTooltip("准入物品", text.ToString());
		}
		else RegisterTooltip(_slotDetails.Length == 0 ? "" : "缓存槽", "");
		_icon ??= GetNode<TextureRect>("Icon");
		_icon.Texture = itemId == null ? null : FactoryBoard.GetItemTexture(itemId);
		_icon.SelfModulate = ghost ? new Color(1f, 1f, 1f, 0.36f) : Colors.White;
		RefreshQuantity();
		UpdateGhostProcessing();
	}

	private void RefreshQuantity()
	{
		_badge ??= GetNode<Label>("Quantity");
		_badge.Visible = _itemId != null && (_quantity != 1 || _packingLevel > 0) && !_reserved;
		if (_badge.Visible) _badge.Text = _packingLevel > 0 ? $"P{_packingLevel} ×{_quantity}" : _quantity.ToString();
	}

	private void UpdateGhostProcessing() =>
		SetProcess(IsVisibleInTree() && _itemId == null && _acceptedItemIds is { Count: > 1 });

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
		int current = ResearchManager.Instance.GetResearchValue(_itemId);
		var item = ItemManager.Instance.Create(_itemId, _packingLevel);
		if (current == _researchValue && _prototypeRevision == PrototypeCatalog.Revision) return;
		_researchValue = current;
		_prototypeRevision = PrototypeCatalog.Revision;
		RegisterTooltip(item.Name, $"价值 ¥{item.Value} · 加工难度 {item.ProcessingDifficulty} · 打包等级 {_packingLevel}\n当前科研价值 {current}：每件预计产出 {current} 研究数据");
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;
		if (ToggleMode && ButtonPressed)
		{
			DrawRect(rect, style.SignalCyanBacking);
			DrawRect(rect.Grow(-1), style.SignalCyan, false, 2);
			return;
		}
		DrawRect(rect, style.SurfaceRecessed);
		DrawRect(rect.Grow(-0.5f), IsHovered() || HasFocus() ? style.SignalCyan : style.BorderStruct, false);
	}
}
