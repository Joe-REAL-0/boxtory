#nullable enable
using System;
using Godot;

internal sealed partial class WarehouseView : VBoxContainer
{
	private readonly ItemInfo[] _stock = new ItemInfo[PlacedBuilding.WarehouseInputSlots];
	private readonly ItemInfo[] _ports = new ItemInfo[PlacedBuilding.WarehouseOutputSlots];
	private readonly Label[] _inputLabels = new Label[PlacedBuilding.WarehouseOutputSlots];

	public WarehouseView(PlacedBuilding warehouse, Func<int, ItemInfo> createSelector, Action<ItemInfo, StockLocation> sellRequested)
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
		AddChild(PortDiagram.Create(warehouse, "WarehousePorts", (_, i) =>
		{
			var selector = _ports[i] = createSelector(i);
			var label = _inputLabels[i] = StyleManager.Instance.ApplyLabelStyle(new Label
			{
				Text = "输入", Visible = false, HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
			}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.SignalAmber);
			selector.AddChild(label);
			label.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
			return selector;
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
