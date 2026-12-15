#nullable enable
using System.Collections.Generic;
using Godot;

/// <summary>Reusable stock cells for storage, trade, sources and transport.</summary>
internal sealed partial class InspectorStockView : VBoxContainer
{
	private readonly GridContainer _grid = new() { Columns = 2 };
	private readonly List<(VBoxContainer Cell, ItemInfo Slot, Label Caption)> _cells = new();
	private readonly Label _empty = MakeCaption("");
	private readonly string[]? _crossingCaptions;
	private readonly PlacedBuilding _building;
	private readonly System.Action<ItemInfo, StockLocation> _sellRequested;
	private int _used;

	public InspectorStockView(PlacedBuilding building, System.Action<ItemInfo, StockLocation> sellRequested)
	{
		_building = building;
		_sellRequested = sellRequested;
		_grid.AddThemeConstantOverride("h_separation", 8);
		_grid.AddThemeConstantOverride("v_separation", 6);
		if (building.Kind == BuildingKind.Crossing)
		{
			_grid.Columns = 3;
			_crossingCaptions = new string[building.InputPorts.Count * 2];
			for (int lane = 0; lane < building.InputPorts.Count; lane++)
			{
				char name = (char)('A' + lane);
				_crossingCaptions[2 * lane] = $"{WorkshopHud.PortSide(building.InputPorts[lane].Facing)}侧输入";
				_crossingCaptions[2 * lane + 1] = $"{WorkshopHud.PortSide(building.OutputPorts[lane].Facing)}侧输出";
				var style = StyleManager.Instance;
				Color accent = lane == 0 ? style.SignalCyan : style.SignalAmber;
				var badge = style.ApplyLabelStyle(new Label { Text = name.ToString(), CustomMinimumSize = new Vector2(28, 0),
					HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
					style.MonoBoldFont, style.SizeLabelControl, accent);
				badge.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 3, 0));
				_grid.AddChild(badge);
				CreateCell();
				CreateCell();
			}
		}
		else if (building.Kind is BuildingKind.Market or BuildingKind.Buyer)
			_grid.Columns = 1;
		AddChild(_grid);
		AddChild(_empty);
		Refresh(building);
	}

	private static Label MakeCaption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

	private void ShowItem(string? id, int count, string caption, StockArea area, int index = 0, int packingLevel = 0)
	{
		if (_used == _cells.Count) CreateCell();
		var entry = _cells[_used++];
		entry.Cell.Visible = true;
		entry.Slot.SetItem(id, count, packingLevel: packingLevel);
		entry.Slot.BindStock(new(_building, _building, area, index), _sellRequested);
		entry.Caption.Text = caption;
	}

	private void CreateCell()
	{
		var cell = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		cell.AddThemeConstantOverride("separation", 4);
		var slot = ItemInfo.Create();
		slot.CustomMinimumSize = new Vector2(44, 44);
		if (_building.Definition.SourceItemId != null)
			slot.ShowCapacity(_cells.Count == 0 ? _building.InputCapacity : _building.OutputCapacity);
		var label = MakeCaption("");
		_grid.AddChild(cell);
		cell.AddChild(label);
		cell.AddChild(slot);
		_cells.Add((cell, slot, label));
	}

	public void Refresh(PlacedBuilding building)
	{
		int previouslyUsed = _used;
		_used = 0;
		string empty = "缓存空闲";
		if (building.Definition.SourceItemId != null)
		{
			var input = building.GetInputSlot(0);
			var output = building.GetOutputSlot(0);
			ShowItem(input.Item?.Id, input.Count, "输入缓存", StockArea.Input, packingLevel: input.Item?.PackingLevel ?? 0);
			ShowItem(output.Item?.Id, output.Count, "输出缓存", StockArea.Output, packingLevel: output.Item?.PackingLevel ?? 0);
		}
		else if (building.Kind == BuildingKind.Market)
		{
			empty = "等待货物输入";
			if (building.InputBuffer.Count != 0)
				ShowItem(building.InputBuffer[0].Id, building.InputBuffer.Count, "结算中", StockArea.Input, packingLevel: building.InputBuffer[0].PackingLevel);
		}
		else if (building.Kind == BuildingKind.Buyer)
		{
			empty = "未选择采购品";
			var output = building.OutputBuffer;
			if (output.Count != 0) ShowItem(output[0].Id, output.Count, "出口待发", StockArea.Output, packingLevel: output[0].PackingLevel);
			else if (building.GetInputSlotFilter(0) is { } id)
				ShowItem(id, 0, $"单价 ¥{(Credits)ItemManager.Instance.GetInfo(id).Value}", StockArea.Output);
		}
		else if (building.Kind == BuildingKind.Belt)
		{
			int inputIndex = 0;
			var inputs = building.BeltInputSlots;
			// The three directions share capacity for one waiting item. Keep its actual slot for sales.
			while (inputIndex < inputs.Count - 1 && inputs[inputIndex] == null) inputIndex++;
			var input = inputs[inputIndex];
			ShowItem(input?.Id, input == null ? 0 : 1, "输入", StockArea.Input, inputIndex, input?.PackingLevel ?? 0);
			var output = building.GetOutputSlot(0);
			ShowItem(output.Item?.Id, output.Count, "输出", StockArea.Output, packingLevel: output.Item?.PackingLevel ?? 0);
		}
		else if (_crossingCaptions != null)
		{
			for (int lane = 0; lane < building.CrossingInputSlots.Count; lane++)
			{
				ShowItem(building.CrossingInputSlots[lane]?.Id, 1, _crossingCaptions[2 * lane], StockArea.Input, lane, building.CrossingInputSlots[lane]?.PackingLevel ?? 0);
				ShowItem(building.CrossingOutputSlots[lane]?.Id, 1, _crossingCaptions[2 * lane + 1], StockArea.Output, lane, building.CrossingOutputSlots[lane]?.PackingLevel ?? 0);
			}
		}

		for (int i = _used; i < previouslyUsed; i++) _cells[i].Cell.Visible = false;
		_grid.Visible = _used != 0;
		_empty.Visible = _used == 0;
		if (_used == 0) _empty.Text = empty;
	}
}
