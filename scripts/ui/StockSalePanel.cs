#nullable enable
using System;
using Godot;

internal sealed partial class StockSalePanel : PopupPanel
{
	private ItemInfo? _anchor;
	private Func<int>? _available;
	private Func<int, bool>? _sell;
	private int _unitValue;
	private Label _title = null!, _quantity = null!, _total = null!;
	private HSlider _slider = null!;

	public StockSalePanel() { }

	public override void _Ready()
	{
		var sm = StyleManager.Instance;
		var theme = new Theme();
		theme.SetStylebox("panel", "PopupPanel", sm.MakeFlatBox(sm.SurfacePanelSolid, sm.BorderStruct, 1, 10, 8));
		Theme = theme;

		var column = new VBoxContainer { Name = "Content", CustomMinimumSize = new Vector2(200, 0) };
		column.AddThemeConstantOverride("separation", 4);
		AddChild(column);
		_title = sm.ApplyLabelStyle(new Label(), sm.UiBoldFont, sm.SizeLabelControl, sm.InkPrimary);
		column.AddChild(_title);
		_slider = new HSlider { Name = "Quantity", MinValue = 1, Step = 1, CustomMinimumSize = new Vector2(0, 20) };
		column.AddChild(_slider);
		var summary = new HBoxContainer();
		column.AddChild(summary);
		_quantity = sm.ApplyLabelStyle(new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }, sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary);
		_total = sm.ApplyLabelStyle(new Label(), sm.MonoBoldFont, sm.SizeLabelControl, sm.SignalCyan);
		summary.AddChild(_quantity);
		summary.AddChild(_total);
		var confirm = new BlueprintActionButton("确认出售", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 30)) { Name = "Confirm" };
		column.AddChild(confirm);

		_slider.ValueChanged += _ => UpdateSummary();
		confirm.Pressed += Confirm;
		// PopupPanel handles outside clicks and ui_cancel (Escape).
		PopupHide += ClearSelection;
		SetProcess(false);
	}

	internal void Open(ItemInfo anchor, string itemId, Func<int> available, Func<int, bool> sell)
	{
		if (Visible) Hide();
		if (!IsUsable(anchor)) return;
		int count = available();
		if (count <= 0) return;

		_anchor = anchor;
		_available = available;
		_sell = sell;
		var item = ItemManager.Instance.GetInfo(itemId);
		_unitValue = item.Value;
		_title.Text = $"出售 {item.Name} · ¥{_unitValue}/件";
		_slider.SetValueNoSignal(1);
		SetAvailability(count);
		ResetSize();
		Popup(new Rect2I(PositionBelow(anchor), Size));
		_slider.GrabFocus();
		SetProcess(true);
	}

	public override void _Process(double delta)
	{
		if (!RefreshAvailability()) return;
		var position = PositionBelow(_anchor!);
		if (Position != position) Position = position;
	}

	private static bool IsUsable(ItemInfo? anchor) => anchor != null && GodotObject.IsInstanceValid(anchor)
		&& !anchor.IsQueuedForDeletion() && anchor.IsInsideTree() && anchor.IsVisibleInTree();

	private Vector2I PositionBelow(ItemInfo anchor)
	{
		// GetScreenTransform uses the embedder's logical coordinates for embedded popups,
		// or the parent window's stretched desktop coordinates for native popups.
		var below = anchor.GetScreenTransform() * new Vector2(0, anchor.Size.Y + 4);
		Rect2I bounds = IsEmbedded() ? (Rect2I)anchor.GetViewportRect() : DisplayServer.ScreenGetUsableRect(anchor.GetWindow().CurrentScreen);
		return ((Vector2I)below.Ceil()).Clamp(bounds.Position, (bounds.End - Size).Max(bounds.Position));
	}

	private bool RefreshAvailability()
	{
		int count = IsUsable(_anchor) ? _available!() : 0;
		if (count <= 0)
		{
			Hide();
			return false;
		}
		if (count != _slider.MaxValue) SetAvailability(count);
		return true;
	}

	private void SetAvailability(int count)
	{
		if (_slider.Value > count) _slider.SetValueNoSignal(count);
		_slider.MaxValue = count;
		_slider.Editable = count > 1;
		UpdateSummary();
	}

	private void UpdateSummary()
	{
		int quantity = (int)_slider.Value;
		_quantity.Text = $"数量 {quantity} / {(int)_slider.MaxValue}";
		_total.Text = $"¥{(long)quantity * _unitValue}";
	}

	private void Confirm()
	{
		int requested = (int)_slider.Value;
		// If stock just fell below the selected amount, show the new quote rather
		// than silently selling a different quantity from the one confirmed.
		if (!RefreshAvailability() || requested != (int)_slider.Value) return;
		if (_sell!(requested)) Hide();
		else RefreshAvailability();
	}

	private void ClearSelection()
	{
		SetProcess(false);
		_anchor = null;
		_available = null;
		_sell = null;
	}
}
