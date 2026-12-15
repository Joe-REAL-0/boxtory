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
	private Label _unitPrice = null!;
	private HSlider _slider = null!;

	public StockSalePanel() { }

	public override void _Ready()
	{
		var sm = StyleManager.Instance;
		var theme = new Theme();
		theme.SetStylebox("panel", "PopupPanel", new StyleBoxEmpty());
		Theme = theme;

		var frame = new ChamferPanelContainer { Cut = 8, AllCorners = true, AccentSpine = sm.SignalAmber, Name = "SaleFrame" };
		AddChild(frame);
		var inset = new MarginContainer();
		inset.AddThemeConstantOverride("margin_left", 12);
		inset.AddThemeConstantOverride("margin_right", 12);
		inset.AddThemeConstantOverride("margin_top", 10);
		inset.AddThemeConstantOverride("margin_bottom", 11);
		frame.AddChild(inset);
		var column = new VBoxContainer { Name = "Content", CustomMinimumSize = new Vector2(224, 0) };
		column.AddThemeConstantOverride("separation", 8);
		inset.AddChild(column);
		_title = sm.ApplyLabelStyle(new Label { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis },
			sm.UiBoldFont, sm.SizeTitlePanel, sm.InkPrimary);
		column.AddChild(_title);
		var quote = new HBoxContainer();
		column.AddChild(quote);
		quote.AddChild(sm.ApplyLabelStyle(new Label { Text = "单件售价", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill },
			sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary));
		_unitPrice = sm.ApplyLabelStyle(new Label(), sm.MonoBoldFont, sm.SizeBodyMeta, sm.SignalAmber);
		quote.AddChild(_unitPrice);
		_slider = new HSlider { Name = "Quantity", MinValue = 1, Step = 1, CustomMinimumSize = new Vector2(0, 22) };
		StyleSlider(_slider, sm);
		column.AddChild(_slider);
		var summary = new HBoxContainer();
		column.AddChild(summary);
		_quantity = sm.ApplyLabelStyle(new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }, sm.MonoFont, sm.SizeBodyMeta, sm.InkSecondary);
		_total = sm.ApplyLabelStyle(new Label { HorizontalAlignment = HorizontalAlignment.Right }, sm.MonoBoldFont, sm.SizeLabelControl, sm.SignalAmber);
		_total.AddThemeStyleboxOverride("normal", sm.MakeFlatBox(sm.SurfaceRecessed, sm.BorderStruct, 1, 7, 3));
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

	private static void StyleSlider(HSlider slider, StyleManager style)
	{
		var track = style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 0, 0);
		track.ContentMarginTop = track.ContentMarginBottom = 2;
		slider.AddThemeStyleboxOverride("slider", track);
		slider.AddThemeStyleboxOverride("grabber_area", style.MakeFlatBox(style.SignalCyanBacking, style.BorderStruct, 1, 0, 0));
		slider.AddThemeStyleboxOverride("grabber_area_highlight", style.MakeFlatBox(style.SignalCyanBacking, style.SignalCyan, 1, 0, 0));
		slider.AddThemeIconOverride("grabber", SliderThumb(style.ToggleBlue, style.OutlineHard));
		slider.AddThemeIconOverride("grabber_highlight", SliderThumb(style.SignalCyan, style.OutlineHard));
		slider.AddThemeIconOverride("grabber_disabled", SliderThumb(style.InkMuted, style.OutlineHard));
	}

	private static Texture2D SliderThumb(Color color, Color outline)
	{
		using var image = Image.CreateEmpty(12, 12, false, Image.Format.Rgba8);
		image.Fill(outline);
		image.FillRect(new Rect2I(2, 2, 8, 8), color);
		return ImageTexture.CreateFromImage(image);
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
		_title.Text = $"出售 {item.Name}";
		_unitPrice.Text = $"¥{(Credits)_unitValue}/件";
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
		_total.Text = $"¥{(Credits)_unitValue * quantity}";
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
