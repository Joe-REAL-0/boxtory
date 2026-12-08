#nullable enable
using Godot;

public partial class ItemInfo : BaseButton
{
	private static PackedScene? _prefab;
	private static StyleBoxFlat? _badgeStyle;
	private TextureRect? _icon;
	private Label? _badge;
	private string? _itemId;
	private int _quantity = 1;

	public static ItemInfo Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/item_info.tscn")).Instantiate<ItemInfo>();

	public override void _Ready()
	{
		_badge ??= GetNode<Label>("Quantity");
		_badge.AddThemeFontOverride("font", StyleManager.Instance.MonoBoldFont);
		_badge.AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeMicroTag);
		_badge.AddThemeColorOverride("font_color", StyleManager.Instance.InkPrimary);
		_badge.AddThemeStyleboxOverride("normal", _badgeStyle ??= StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceKeycap, StyleManager.Instance.BorderStruct, 1, 3, 0));
	}

	public void SetItem(string? itemId, int quantity = 1)
	{
		if (_itemId == itemId && _quantity == quantity) return;
		_icon ??= GetNode<TextureRect>("Icon");
		_badge ??= GetNode<Label>("Quantity");
		if (_itemId != itemId)
		{
			_icon.Texture = itemId == null ? null : FactoryBoard.GetItemTexture(itemId);
			string description = "";
			if (itemId != null)
			{
				var item = ItemManager.Instance.GetInfo(itemId);
				description = $"{item.Name}\n价值 ¥{item.Value} · 加工难度 {item.ProcessingDifficulty}";
			}
			InfoManager.Instance.Register(this, description);
		}
		_badge.Visible = itemId != null && quantity != 1;
		if (_badge.Visible) _badge.Text = quantity.ToString();
		(_itemId, _quantity) = (itemId, quantity);
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		DrawRect(rect, StyleManager.Instance.SurfaceRecessed);
		DrawRect(rect.Grow(-0.5f), IsHovered() || HasFocus() ? StyleManager.Instance.SignalCyan : StyleManager.Instance.BorderStruct, false);
	}
}
