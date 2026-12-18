#nullable enable
using System.Collections.Generic;
using Godot;

internal sealed partial class BackpackView : Control
{
	private FactoryWorld world = null!;
	private ChamferPanelContainer _panel = null!;
	private GridContainer _grid = null!;
	private readonly List<ItemInfo> _cells = new();
	private ItemInfo _held = null!;
	private Control _sale = null!;
	private Label _quote = null!, _capacity = null!;

	internal void Bind(FactoryWorld value)
	{
		if (world == value) return;
		if (world != null && IsInsideTree()) world.Inventory.Changed -= Refresh;
		world = value;
		if (IsInsideTree()) Inventory.Changed += Refresh;
		if (IsNodeReady()) Refresh();
	}
	private PlayerInventory Inventory => world.Inventory;
	internal bool IsOpen => _panel.Visible;
	internal bool BlocksWorld(Vector2 position) => _panel.IsVisibleInTree() && _panel.GetGlobalRect().HasPoint(position);

	public override void _Ready()
	{
		_panel = GetNode<ChamferPanelContainer>("BackpackPanel");
		_grid = GetNode<GridContainer>("BackpackPanel/Inset/Column/Grid");
		_capacity = GetNode<Label>("BackpackPanel/Inset/Column/Header/Capacity");
		_held = GetNode<ItemInfo>("HandItem");
		_quote = GetNode<Label>("HandQuote");
		_sale = GetNode<Control>("BackpackPanel/Inset/Column/Sale");
		InfoManager.Instance.Register(_sale, "ui.sell_held_items", "ui.quick_sell_stack_details");
		_sale.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }) return;
			_sale.AcceptEvent();
			if (Inventory.Hand.Item != null) Inventory.Sell(world);
		};

		VisibilityChanged += UpdateCursorVisibility;
		SetProcess(false);
		Refresh();
	}

	public override void _EnterTree()
	{
		if (world != null) Inventory.Changed += Refresh;
		PrototypeCatalog.Changed += Refresh;
		if (IsNodeReady()) Refresh();
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady()) Refresh();
	}

	public override void _ExitTree()
	{
		if (world != null) Inventory.Changed -= Refresh;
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
		if (world == null || _panel == null) return;
		if (Inventory.SlotCount == 0) _panel.Hide();
		else if (IsOpen) RefreshBag();
		var hand = Inventory.Hand;
		_held.Visible = _quote.Visible = hand.Item != null;
		UpdateCursorVisibility();
		SetProcess(hand.Item != null);
		if (hand.Item == null) return;
		_held.SetItem(hand.Item.Id, hand.Count, packingLevel: hand.Item.PackingLevel);
		_quote.Text = L10n.Format("ui.quick_sell_quote", Inventory.SaleValue);
		_quote.ResetSize();
		PositionHand();
	}

	private void RefreshBag()
	{
		int count = Inventory.SlotCount, limit = Inventory.StackCapacity;
		_capacity.Text = L10n.Format("ui.slots_per_slot", count, limit);
		for (int i = 0; i < count; i++)
		{
			if (i == _cells.Count) AddSlot(i);
			var slot = Inventory.Slot(i);
			_cells[i].Show();
			_cells[i].ShowCapacity(limit);
			_cells[i].SetItem(slot.Item?.Id, slot.Count, packingLevel: slot.Item?.PackingLevel ?? 0);
		}
		for (int i = count; i < _cells.Count; i++) _cells[i].Hide();
	}

	internal Rect2? TutorialBagTarget(TutorialGoal goal)
	{
		if (!IsOpen) return null; // E opens the backpack; there is no on-screen toggle.
		var held = Inventory.Hand.Item;
		if (held != null && goal == TutorialGoal.SellHeld) return WorkshopHud.TutorialRect(_sale);
		for (int i = 0; i < Inventory.SlotCount; i++)
			if (held == null ? Inventory.Slot(i).Count > 0 : Inventory.SpaceInSlot(i, held) > 0)
				return WorkshopHud.TutorialRect(_cells[i]);
		return null;
	}

	private void AddSlot(int index)
	{
		var cell = ItemInfo.Create();
		cell.Name = $"BagSlot{index}";
		cell.SetSlotDetails("ui.inventory_click_controls");
		cell.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click) return;
			cell.AcceptEvent();
			if (click.ButtonIndex == MouseButton.Right)
			{
				if (Inventory.Hand.Item != null) Inventory.Sell(world);
			}
			else if (Inventory.Hand.Item == null) Inventory.TakeFromBag(index, bulk: click.ShiftPressed);
			else Inventory.StoreInBag(world, index);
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
