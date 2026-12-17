#nullable enable
using System;
using Godot;

internal sealed partial class WarehouseView : VBoxContainer
{
	private static PackedScene? _prefab;
	private static WarehouseView InstantiateWarehouseView() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/warehouse_view.tscn")).Instantiate<WarehouseView>();
	private ItemInfo[] _stock = null!;
	private FilterSlot[] _ports = null!;
	private Label[] _inputLabels = null!;

	internal static WarehouseView Create(PlacedBuilding warehouse, Action<SearchDropdown> trackPicker,
		ItemInfo.StockInteraction? interact, Action changed)
	{
		var view = InstantiateWarehouseView();
		view.Bind(warehouse, trackPicker, interact, changed);
		return view;
	}

	private void Bind(PlacedBuilding warehouse, Action<SearchDropdown> trackPicker,
		ItemInfo.StockInteraction? interact, Action changed)
	{
		_stock = new ItemInfo[warehouse.Definition.InputBufferSlots.Count];
		_ports = new FilterSlot[warehouse.Definition.OutputPorts.Count];
		_inputLabels = new Label[_ports.Length];
		var inventory = GetNode<GridContainer>("WarehouseInventory");
		for (int i = 0; i < _stock.Length; i++)
		{
			var slot = _stock[i] = InstantiateItemInfo();
			slot.ShowCapacity(warehouse.Definition.InputStackLimit);
			slot.BindStock(new(warehouse, warehouse, StockArea.Input, i), interact);
			inventory.AddChild(slot);
		}

		GetNode<PortDiagram>("Ports").Bind(warehouse, (facing, i) =>
		{
			if (i < 0) throw new InvalidOperationException($"Missing warehouse port: {facing}");
			var slot = _ports[i] = FilterSlot.Create("WarehouseOutput" + i);
			slot.BindOutput(warehouse, i, trackPicker, changed);
			_inputLabels[i] = slot.Item.GetNode<Label>("Incoming");
			return slot;
		});
	}

	private static PackedScene? _stockPrefab;
	private static ItemInfo InstantiateItemInfo() =>
		(_stockPrefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/warehouse_stock_slot.tscn")).Instantiate<ItemInfo>();

	public void Refresh(PlacedBuilding warehouse, int inputMask)
	{
		for (int i = 0; i < _stock.Length; i++)
		{
			var stack = warehouse.InputSlots[i];
			_stock[i].SetItem(stack.Count > 0 ? stack.Item!.Id : null, stack.Count, packingLevel: stack.Item?.PackingLevel ?? 0);
		}

		for (int i = 0; i < _ports.Length; i++)
		{
			bool incoming = (inputMask & (1 << i)) != 0;
			_ports[i].RefreshOutput(warehouse, i, incoming);
			_inputLabels[i].Visible = incoming;
		}
	}
}
