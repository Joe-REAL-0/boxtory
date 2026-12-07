#nullable enable
using System;
using Godot;

internal sealed partial class WarehouseView : VBoxContainer
{
	private readonly ItemInfo[] _stock = new ItemInfo[PlacedBuilding.WarehouseTypeLimit];
	private readonly ItemInfo[] _ports = new ItemInfo[4];
	private readonly Label[] _inputLabels = new Label[4];

	public WarehouseView(PlacedBuilding warehouse, Func<int, ItemInfo> createSelector)
	{
		var inventory = new GridContainer { Name = "WarehouseInventory", Columns = 5, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		AddChild(inventory);
		for (int i = 0; i < _stock.Length; i++)
		{
			var slot = _stock[i] = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(44, 44);
			inventory.AddChild(slot);
		}

		AddChild(StyleManager.Instance.ApplyLabelStyle(new Label { Text = "端口配置 · 点击选择输出物品" }, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary));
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

	public void Refresh(PlacedBuilding warehouse, int inputMask)
	{
		int used = 0;
		var ids = ItemManager.Instance.ItemIds;
		for (int i = 0; i < ids.Count; i++)
			if (warehouse.Inventory.TryGetValue(ids[i], out int count)) _stock[used++].SetItem(ids[i], count);
		for (; used < _stock.Length; used++) _stock[used].SetItem(null);

		for (int i = 0; i < _ports.Length; i++)
		{
			var slot = _ports[i];
			bool incoming = (inputMask & (1 << i)) != 0;
			if (slot.Disabled == incoming) continue;
			slot.Disabled = _inputLabels[i].Visible = incoming;
			slot.FocusMode = incoming ? FocusModeEnum.None : FocusModeEnum.All;
			slot.MouseDefaultCursorShape = incoming ? CursorShape.Forbidden : CursorShape.PointingHand;
			slot.SetItem(incoming ? null : warehouse.GetOutputFilter(i));
			if (incoming)
			{
				slot.GetNode<ChooseItem>("ChooseItem").Close(restoreFocus: false);
				InfoManager.Instance.Register(slot, "输入端口 · 不可配置输出物品");
			}
			else if (warehouse.GetOutputFilter(i) == null) InfoManager.Instance.Register(slot, "");
		}
	}
}
