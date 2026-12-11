#nullable enable
using System;
using Godot;

internal sealed partial class WarehouseView : VBoxContainer
{
	private readonly ItemInfo[] _stock = new ItemInfo[PlacedBuilding.WarehouseInputSlots];
	private readonly FilterSlot[] _ports = new FilterSlot[PlacedBuilding.WarehouseOutputSlots];
	private readonly Label[] _inputLabels = new Label[PlacedBuilding.WarehouseOutputSlots];

	public WarehouseView(PlacedBuilding warehouse, Action<SearchDropdown> trackPicker,
		Action<ItemInfo, StockLocation> sellRequested, Action changed)
	{
		var inventory = new GridContainer { Name = "WarehouseInventory", Columns = 5, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		AddChild(inventory);
		for (int i = 0; i < _stock.Length; i++)
		{
			var slot = _stock[i] = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(44, 44);
			slot.BindStock(new(warehouse, warehouse, StockArea.Input, i), sellRequested);
			inventory.AddChild(slot);
		}

		AddChild(Caption("输出筛选 · 点击选择物品"));
		AddChild(new PortDiagram(warehouse, facing =>
		{
			for (int i = 0; i < warehouse.OutputPorts.Count; i++)
			{
				if (warehouse.OutputPorts[i].Facing != facing) continue;
				var slot = _ports[i] = FilterSlot.Create("WarehouseOutput" + i);
				slot.BindOutput(warehouse, i, trackPicker, changed);
				var label = _inputLabels[i] = StyleManager.Instance.ApplyLabelStyle(new Label
				{
					Text = "输入", Visible = false, HorizontalAlignment = HorizontalAlignment.Center,
					VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
				}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalAmber);
				slot.Item.AddChild(label);
				label.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
				return slot;
			}
			throw new InvalidOperationException($"Missing warehouse port: {facing}");
		}));
	}

	private static Label Caption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

	public void Refresh(PlacedBuilding warehouse, int inputMask)
	{
		for (int i = 0; i < _stock.Length; i++)
		{
			var stack = warehouse.InputSlots[i];
			_stock[i].SetItem(stack.Count > 0 ? stack.Item!.Id : null, stack.Count);
		}

		for (int i = 0; i < _ports.Length; i++)
		{
			bool incoming = (inputMask & (1 << i)) != 0;
			_ports[i].RefreshOutput(warehouse, i, incoming);
			_inputLabels[i].Visible = incoming;
		}
	}
}
