#nullable enable
using System;
using Godot;

internal sealed partial class SplitterView : VBoxContainer
{
	private readonly PlacedBuilding _building;
	private readonly FactoryWorld? _world;
	private readonly Action _changed;
	private readonly Action<ItemInfo, StockLocation, string> _sell;
	private readonly FilterSlot _input = FilterSlot.Create("SplitterInput");
	private readonly FilterSlot[] _outputs;
	private readonly PopupMenu _menu = new() { Name = "PortMenu" };
	private ItemInfo _menuSlot = null!;
	private string? _menuItem;
	private int _menuPort;
	internal bool MenuVisible => _menu.Visible;
	internal void CloseMenu() => _menu.Hide();

	internal SplitterView(PlacedBuilding building, Action<SearchDropdown> trackPicker,
		Action<ItemInfo, StockLocation, string> sell, FactoryWorld? world, Action changed)
	{
		_building = building;
		_world = world;
		_sell = sell;
		_changed = changed;
		_outputs = new FilterSlot[building.OutputPorts.Count];
		_input.Item.SetSlotDetails("输入端口 · 不可配置");
		_input.Item.BindStock(Location(-1), (slot, location) => sell(slot, location, slot.ItemId!));
		BindMenu(_input.Item, -1);
		AddChild(_menu);
		_menu.IdPressed += ChooseAction;
		AddChild(new PortDiagram(building, facing =>
		{
			if (building.InputPorts[0].Facing == facing) return _input;
			for (int i = 0; i < building.OutputPorts.Count; i++)
			{
				if (building.OutputPorts[i].Facing != facing) continue;
				var slot = _outputs[i] = FilterSlot.Create("SplitterOutput" + i);
				slot.Item.SetSlotDetails(WorkshopHud.PortSide(facing) + "侧出口 · 左键筛选，右键管理");
				slot.BindOutput(building, i, trackPicker, changed);
				BindMenu(slot.Item, i);
				return slot;
			}
			throw new InvalidOperationException($"Missing splitter port: {facing}");
		}));
		Refresh();
	}

	private StockLocation Location(int port) => new(_building, _building, port < 0 ? StockArea.Input : StockArea.Output, 0);

	private void BindMenu(ItemInfo slot, int port) => slot.GuiInput += e =>
	{
		if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) return;
		slot.AcceptEvent();
		_menuSlot = slot;
		_menuPort = port;
		// The three filters route one shared output buffer; filter previews are never saleable stock.
		var buffer = port < 0 ? _building.InputBuffer : _building.OutputBuffer;
		_menuItem = buffer.Count == 0 ? null : buffer[0].Id;
		_menu.Clear();
		_menu.AddItem(port < 0 ? "出售输入缓存物品" : "出售输出缓存物品", 0);
		_menu.SetItemDisabled(0, _menuItem == null || (_world?.AvailableForSale(Location(port), _menuItem) ?? 0) == 0);
		if (port >= 0) _menu.AddItem(_building.PriorityOutputPort == port ? "取消优先出口" : "设为优先出口", 1);
		_menu.ResetSize();
		_menu.Popup(new Rect2I((Vector2I)(slot.GetScreenTransform() * slot.GetLocalMousePosition()), _menu.Size));
	};

	private void ChooseAction(long id)
	{
		if (id == 0 && _menuItem != null) _sell(_menuSlot, Location(_menuPort), _menuItem);
		else if (id == 1 && _menuPort >= 0)
		{
			_building.PriorityOutputPort = _building.PriorityOutputPort == _menuPort ? null : _menuPort;
			RefreshPriority();
			_changed();
		}
	}

	internal void Refresh()
	{
		_input.Item.SetItem(_building.InputBuffer.Count == 0 ? null : _building.InputBuffer[0].Id);
		RefreshPriority();
	}

	private void RefreshPriority()
	{
		for (int port = 0; port < _outputs.Length; port++)
			_outputs[port].PriorityOutline.Visible = _building.PriorityOutputPort == port;
	}
}
