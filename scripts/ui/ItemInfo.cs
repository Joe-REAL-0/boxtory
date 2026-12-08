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
	private bool _ghost;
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
		MouseEntered += RefreshTooltip;
	}

	public void SetItem(string? itemId, int quantity = 1, bool ghost = false)
	{
		int researchValue = itemId == null ? -1 : ResearchManager.Instance.GetResearchValue(itemId);
		if (_itemId == itemId && _quantity == quantity && _ghost == ghost && _researchValue == researchValue) return;
		_icon ??= GetNode<TextureRect>("Icon");
		_badge ??= GetNode<Label>("Quantity");
		if (_itemId != itemId || _ghost != ghost)
		{
			_icon.Texture = itemId == null ? null : FactoryBoard.GetItemTexture(itemId);
			_icon.SelfModulate = ghost ? new Color(1f, 1f, 1f, 0.36f) : Colors.White;
		}
		if (_itemId != itemId || _ghost != ghost || _researchValue != researchValue)
			UpdateTooltip(itemId, ghost, researchValue);
		_badge.Visible = itemId != null && quantity != 1 && !ghost;
		if (_badge.Visible) _badge.Text = quantity.ToString();
		(_itemId, _quantity, _ghost, _researchValue) = (itemId, quantity, ghost, researchValue);
	}

	private void RefreshTooltip()
	{
		if (_itemId == null) return;
		int current = ResearchManager.Instance.GetResearchValue(_itemId);
		if (current == _researchValue) return;
		_researchValue = current;
		UpdateTooltip(_itemId, _ghost, current);
	}

	private void UpdateTooltip(string? itemId, bool ghost, int researchValue)
	{
		string description = "";
		if (itemId != null)
		{
			var item = ItemManager.Instance.GetInfo(itemId);
			description = $"{item.Name}{(ghost ? " · 预览" : "")}\n价值 ¥{item.Value} · 科研价值 {researchValue} · 加工难度 {item.ProcessingDifficulty}";
		}
		InfoManager.Instance.Register(this, description);
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		DrawRect(rect, StyleManager.Instance.SurfaceRecessed);
		DrawRect(rect.Grow(-0.5f), IsHovered() || HasFocus() ? StyleManager.Instance.SignalCyan : StyleManager.Instance.BorderStruct, false);
	}
}
