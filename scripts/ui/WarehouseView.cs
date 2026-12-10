#nullable enable
using System;
using Godot;

internal sealed partial class WarehouseView : VBoxContainer
{
	private readonly ItemInfo[] _stock = new ItemInfo[PlacedBuilding.WarehouseTypeLimit];
	private readonly ItemInfo[] _inputs;
	private readonly ItemInfo[] _outputs;
	private readonly string?[] _outputAdmissions;
	private readonly ItemInfo[] _ports;
	private readonly Label[] _inputLabels;
	private readonly Label _inputHeading = Caption("");
	private readonly Label _outputHeading = Caption("");
	private readonly Action<ItemInfo, StockLocation> _sellRequested;

	public WarehouseView(PlacedBuilding warehouse, Func<int, ItemInfo> createSelector, Action<ItemInfo, StockLocation> sellRequested)
	{
		_sellRequested = sellRequested;
		var inventory = new GridContainer { Name = "WarehouseInventory", Columns = 5, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		AddChild(inventory);
		for (int i = 0; i < _stock.Length; i++)
		{
			var slot = _stock[i] = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(44, 44);
			inventory.AddChild(slot);
		}

		AddChild(_inputHeading);
		_inputs = AddBuffers(warehouse.InputSlotCount);
		AddChild(_outputHeading);
		_outputs = AddBuffers(warehouse.OutputSlotCount, i => WorkshopHud.PortSide(warehouse.OutputPorts[i].Facing));
		_outputAdmissions = new string?[_outputs.Length];
		for (int i = 0; i < _inputs.Length; i++)
			_inputs[i].BindStock(new(warehouse, warehouse, StockArea.Input, i), sellRequested);
		for (int i = 0; i < _outputs.Length; i++)
			_outputs[i].BindStock(new(warehouse, warehouse, StockArea.Output, i), sellRequested);

		_ports = new ItemInfo[warehouse.OutputPorts.Count];
		_inputLabels = new Label[_ports.Length];
		AddChild(Caption("输出筛选 · 点击选择物品"));
		var diagram = new GridContainer { Name = "WarehousePorts", Columns = 3, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		diagram.AddThemeConstantOverride("h_separation", 6);
		diagram.AddThemeConstantOverride("v_separation", 6);
		AddChild(diagram);
		for (int y = -1; y <= 1; y++)
		for (int x = -1; x <= 1; x++)
		{
			if (x == 0 && y == 0)
			{
				var sprite = new MachineThumbControl { Name = "WarehouseSprite", CustomMinimumSize = new Vector2(56, 56) };
				sprite.Configure(BuildingKind.Warehouse, warehouse.Rotation, mirrored: warehouse.Mirrored);
				diagram.AddChild(sprite);
			}
			else if (x != 0 && y != 0)
				diagram.AddChild(new Control { MouseFilter = MouseFilterEnum.Ignore });
			else
			{
				var facing = new Vector2I(x, y);
				for (int i = 0; i < warehouse.OutputPorts.Count; i++)
				{
					if (warehouse.OutputPorts[i].Facing != facing) continue;
					var selector = _ports[i] = createSelector(i);
					diagram.AddChild(selector);
					var label = _inputLabels[i] = StyleManager.Instance.ApplyLabelStyle(new Label
					{
						Text = "输入", Visible = false, HorizontalAlignment = HorizontalAlignment.Center,
						VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
					}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalAmber);
					selector.AddChild(label);
					label.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
					break;
				}
			}
		}
	}

	private static Label Caption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

	private ItemInfo[] AddBuffers(int count, Func<int, string>? direction = null)
	{
		var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		AddChild(row);
		var slots = new ItemInfo[count];
		for (int i = 0; i < slots.Length; i++)
		{
			var column = new VBoxContainer();
			column.AddThemeConstantOverride("separation", 2);
			row.AddChild(column);
			var slot = slots[i] = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(44, 44);
			column.AddChild(slot);
			if (direction != null)
			{
				var caption = Caption(direction(i));
				caption.HorizontalAlignment = HorizontalAlignment.Center;
				column.AddChild(caption);
			}
		}
		return slots;
	}

	public void Refresh(PlacedBuilding warehouse, int inputMask)
	{
		int used = 0;
		var ids = ItemManager.Instance.ItemIds;
		for (int i = 0; i < ids.Count; i++)
			if (warehouse.Inventory.TryGetValue(ids[i], out int count))
			{
				var slot = _stock[used++];
				slot.SetItem(ids[i], count);
				slot.BindStock(new(warehouse, warehouse, StockArea.Inventory, i), _sellRequested);
			}
		for (; used < _stock.Length; used++) _stock[used].SetItem(null);

		_inputHeading.Text = $"输入缓存 ({warehouse.InputCount}/{warehouse.InputCapacity})";
		for (int i = 0; i < _inputs.Length; i++)
		{
			var stack = warehouse.GetInputSlot(i);
			_inputs[i].SetItem(stack.Count > 0 ? stack.Item?.Id : null, stack.Count);
		}
		_outputHeading.Text = $"输出缓存 ({warehouse.OutputCount}/{warehouse.OutputCapacity})";
		for (int i = 0; i < _outputs.Length; i++)
		{
			var stack = warehouse.GetOutputSlot(i);
			_outputs[i].SetItem(stack.Count > 0 ? stack.Item?.Id : null, stack.Count);
			string? filter = warehouse.GetOutputFilter(i);
			if (_outputAdmissions[i] == filter) continue;
			_outputAdmissions[i] = filter;
			_outputs[i].SetAcceptedItems(filter == null ? null : new[] { filter });
		}

		for (int i = 0; i < _ports.Length; i++)
		{
			var slot = _ports[i];
			bool incoming = (inputMask & (1 << i)) != 0;
			if (!incoming) slot.SetItem(warehouse.GetOutputFilter(i));
			if (slot.Disabled == incoming) continue;
			slot.Disabled = _inputLabels[i].Visible = incoming;
			slot.FocusMode = incoming ? FocusModeEnum.None : FocusModeEnum.All;
			slot.MouseDefaultCursorShape = incoming ? CursorShape.Forbidden : CursorShape.PointingHand;
			if (incoming)
			{
				slot.SetItem(null);
				slot.GetNode<SearchDropdown>("SearchDropdown").Close(restoreFocus: false);
				InfoManager.Instance.Register(slot, "输入端口", "不可配置输出物品");
			}
			else if (warehouse.GetOutputFilter(i) == null) InfoManager.Instance.Register(slot, "");
		}
	}
}
