#nullable enable
using System;
using Godot;

internal sealed partial class WarehouseView : VBoxContainer
{
	private readonly ItemInfo[] _stock;
	private readonly FilterSlot[] _ports;
	private readonly Label[] _inputLabels;

	public WarehouseView(PlacedBuilding warehouse, Action<SearchDropdown> trackPicker,
		Action<ItemInfo, StockLocation> sellRequested, Action changed)
	{
		_stock = new ItemInfo[warehouse.Definition.InputBufferSlots.Count];
		_ports = new FilterSlot[warehouse.Definition.OutputPorts.Count];
		_inputLabels = new Label[_ports.Length];
		AddThemeConstantOverride("separation", 8);
		AddChild(Heading("库存"));
		var inventory = new GridContainer { Name = "WarehouseInventory", Columns = 5, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		inventory.AddThemeConstantOverride("h_separation", 4);
		inventory.AddThemeConstantOverride("v_separation", 4);
		AddChild(inventory);
		for (int i = 0; i < _stock.Length; i++)
		{
			var slot = _stock[i] = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(44, 44);
			slot.ShowCapacity(warehouse.Definition.InputStackLimit);
			slot.BindStock(new(warehouse, warehouse, StockArea.Input, i), sellRequested);
			inventory.AddChild(slot);
		}

		AddChild(new ColorRect { Color = StyleManager.Instance.BorderStruct, CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore });
		AddChild(Heading("出货端口"));
		AddChild(new PortDiagram(warehouse, (facing, i) =>
		{
			if (i < 0) throw new InvalidOperationException($"Missing warehouse port: {facing}");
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
		}));
	}

	private static Label Heading(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiBoldFont, StyleManager.Instance.SizeLabelControl, StyleManager.Instance.InkPrimary);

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
