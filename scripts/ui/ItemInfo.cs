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
	private IReadOnlyList<string>? _acceptedItemIds;
	private int _ghostIndex;
	private double _ghostElapsed;
	private int _researchValue = int.MinValue;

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
	}

	public void SetItem(string? itemId, int quantity = 1)
	{
		if (_itemId != itemId)
		{
			(_itemId, _quantity) = (itemId, quantity);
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

	private void RefreshDisplay()
	{
		_ghostIndex = 0;
		_ghostElapsed = 0;
		string? itemId = _itemId;
		bool ghost = false;
		if (itemId != null)
		{
			_researchValue = int.MinValue;
			RefreshTooltip();
		}
		else if (_acceptedItemIds is { Count: > 0 } accepted)
		{
			itemId = accepted[0];
			ghost = true;
			var text = new StringBuilder("准入物品");
			for (int i = 0; i < accepted.Count; i++)
				text.Append('\n').Append(ItemManager.Instance.GetInfo(accepted[i]).Name);
			InfoManager.Instance.Register(this, text.ToString());
		}
		else InfoManager.Instance.Register(this, "");
		_icon ??= GetNode<TextureRect>("Icon");
		_icon.Texture = itemId == null ? null : FactoryBoard.GetItemTexture(itemId);
		_icon.SelfModulate = ghost ? new Color(1f, 1f, 1f, 0.36f) : Colors.White;
		RefreshQuantity();
		UpdateGhostProcessing();
	}

	private void RefreshQuantity()
	{
		_badge ??= GetNode<Label>("Quantity");
		_badge.Visible = _itemId != null && _quantity != 1;
		if (_badge.Visible) _badge.Text = _quantity.ToString();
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
		if (current == _researchValue) return;
		_researchValue = current;
		var item = ItemManager.Instance.GetInfo(_itemId);
		InfoManager.Instance.Register(this, $"{item.Name}\n价值 ¥{item.Value} · 科研价值 {current} · 加工难度 {item.ProcessingDifficulty}");
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		DrawRect(rect, StyleManager.Instance.SurfaceRecessed);
		DrawRect(rect.Grow(-0.5f), IsHovered() || HasFocus() ? StyleManager.Instance.SignalCyan : StyleManager.Instance.BorderStruct, false);
	}
}
