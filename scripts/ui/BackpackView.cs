#nullable enable
using System.Collections.Generic;
using Godot;

internal sealed partial class BackpackView(FactoryWorld world) : Control
{
	private readonly ChamferPanelContainer _panel = new() { Name = "BackpackPanel", Visible = false, AllCorners = true };
	private readonly GridContainer _grid = new() { Columns = 4 };
	private readonly List<ItemInfo> _cells = new();
	private readonly ItemInfo _held = ItemInfo.Create();
	private readonly Label _quote = new() { Name = "HandQuote", MouseFilter = MouseFilterEnum.Ignore };
	private readonly Label _capacity = new() { HorizontalAlignment = HorizontalAlignment.Right, SizeFlagsHorizontal = SizeFlags.ExpandFill };
	private PlayerInventory Inventory => world.Inventory;
	internal bool IsOpen => _panel.Visible;
	internal bool BlocksWorld(Vector2 position) => _panel.IsVisibleInTree() && _panel.GetGlobalRect().HasPoint(position);

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var style = StyleManager.Instance;
		_panel.AccentSpine = style.SignalCyan;
		_panel.Position = new Vector2(16, 80);
		AddChild(_panel);
		var inset = new MarginContainer();
		foreach (var side in new[] { "left", "top", "right", "bottom" }) inset.AddThemeConstantOverride("margin_" + side, 10);
		_panel.AddChild(inset);
		var column = new VBoxContainer();
		column.AddThemeConstantOverride("separation", 8);
		inset.AddChild(column);
		var header = new HBoxContainer();
		header.AddChild(style.ApplyLabelStyle(new Label { Text = "背包" }, style.UiBoldFont, style.SizeTitlePanel, style.InkPrimary));
		header.AddChild(style.ApplyLabelStyle(_capacity, style.UiFont, style.SizeBodyMeta, style.InkSecondary));
		column.AddChild(header);
		column.AddChild(_grid);
		var sale = new HBoxContainer();
		sale.AddThemeConstantOverride("separation", 8);
		column.AddChild(sale);
		var sell = ItemInfo.Create();
		sell.Name = "SaleSlot";
		sell.SetEmptyMark("¥");
		sale.AddChild(sell);
		sale.AddChild(style.ApplyLabelStyle(new Label { Text = "出售槽" }, style.UiBoldFont, style.SizeLabelControl, style.SignalAmber));
		InfoManager.Instance.Register(sell, "出售手持物品", "按当前售价结算整叠散件；打包货须先解包，折叠引擎不可出售。");
		sell.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) return;
			sell.AcceptEvent();
			Inventory.Sell(world);
		};

		_held.Name = "HandItem";
		_held.MouseFilter = MouseFilterEnum.Ignore;
		_held.ShowSlotBackground = false;
		AddChild(_held);
		style.ApplyLabelStyle(_quote, style.UiBoldFont, style.SizeLabelControl, style.SignalAmber);
		_quote.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 5, 2));
		AddChild(_quote);
		VisibilityChanged += UpdateCursorVisibility;
		Refresh();
	}

	public override void _EnterTree()
	{
		Inventory.Changed += Refresh;
		PrototypeCatalog.Changed += Refresh;
		if (IsNodeReady()) Refresh();
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady()) Refresh();
	}

	public override void _ExitTree()
	{
		Inventory.Changed -= Refresh;
		PrototypeCatalog.Changed -= Refresh;
		InfoManager.Instance.HandCursorVisible = false;
	}

	internal void Toggle()
	{
		_panel.Visible = !_panel.Visible;
		if (_panel.Visible)
		{
			RefreshBag();
			SoundTriggers.Pulse(SoundCue.PanelOpen);
		}
	}

	private void Refresh()
	{
		if (Inventory.SlotCount == 0) _panel.Hide();
		else if (IsOpen) RefreshBag();
		var hand = Inventory.Hand;
		_held.Visible = _quote.Visible = hand.Item != null;
		UpdateCursorVisibility();
		SetProcess(hand.Item != null);
		if (hand.Item == null) return;
		_held.SetItem(hand.Item.Id, hand.Count, packingLevel: hand.Item.PackingLevel);
		_quote.Text = Inventory.SaleValue is Credits value ? $"+¥{value}" : hand.Item.PackingLevel > 0 ? "须先解包" : "不可出售";
		_quote.ResetSize();
		PositionHand();
	}

	private void RefreshBag()
	{
		int count = Inventory.SlotCount, limit = Inventory.StackCapacity;
		_capacity.Text = L10n.Format("{0} 格 · 每格 {1}", count, limit);
		for (int i = 0; i < count; i++)
		{
			if (i == _cells.Count) AddSlot(i);
			var slot = Inventory.Slot(i);
			_cells[i].ShowCapacity(limit);
			_cells[i].SetItem(slot.Item?.Id, slot.Count, packingLevel: slot.Item?.PackingLevel ?? 0);
		}
	}

	private void AddSlot(int index)
	{
		var cell = ItemInfo.Create();
		cell.Name = $"BagSlot{index}";
		cell.SetSlotDetails("右键拿 1 件 · Shift + 右键最多拿 10 件 · 左键放入，放不下时出售手持散件");
		cell.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click) return;
			cell.AcceptEvent();
			if (click.ButtonIndex == MouseButton.Right) Inventory.TakeFromBag(index, bulk: click.ShiftPressed);
			else Inventory.StoreOrSell(world, index);
		};
		_cells.Add(cell);
		_grid.AddChild(cell);
	}

	private void UpdateCursorVisibility() => InfoManager.Instance.HandCursorVisible = IsVisibleInTree() && _held.Visible;

	public override void _Process(double delta) => PositionHand();

	private void PositionHand()
	{
		var pointer = GetLocalMousePosition();
		float x = pointer.X + 12;
		if (x + Mathf.Max(_held.Size.X, _quote.Size.X) > Size.X) x = pointer.X - 12 - Mathf.Max(_held.Size.X, _quote.Size.X);
		float y = Mathf.Clamp(pointer.Y + 8, _quote.Size.Y + 4, Size.Y - _held.Size.Y);
		_held.Position = new Vector2(x, y).Clamp(Vector2.Zero, (Size - _held.Size).Max(Vector2.Zero)).Round();
		_quote.Position = new Vector2(x, Mathf.Min(pointer.Y - _quote.Size.Y - 6, _held.Position.Y - _quote.Size.Y)).Clamp(Vector2.Zero, (Size - _quote.Size).Max(Vector2.Zero)).Round();
	}
}
