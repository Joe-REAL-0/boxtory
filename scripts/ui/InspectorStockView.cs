#nullable enable
using System.Collections.Generic;
using Godot;

/// <summary>Reusable stock cells for storage, trade, sources and transport.</summary>
internal sealed partial class InspectorStockView : VBoxContainer
{
	private static PackedScene? _prefab;
	private static InspectorStockView InstantiateInspectorStockView() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/inspector/inspector_stock_view.tscn")).Instantiate<InspectorStockView>();
	private GridContainer _grid = null!;
	private readonly List<(VBoxContainer Cell, ItemInfo Slot, Label Caption)> _cells = new();
	private Label _empty = null!;
	private string[]? _crossingCaptions;
	private PlacedBuilding _building = null!;
	private ItemInfo.StockInteraction? _interact;
	private int _used;

	internal static InspectorStockView Create(PlacedBuilding building, ItemInfo.StockInteraction? interact)
	{
		var view = InstantiateInspectorStockView();
		view.Bind(building, interact);
		return view;
	}

	private void Bind(PlacedBuilding building, ItemInfo.StockInteraction? interact)
	{
		_building = building;
		_interact = interact;
		_grid = GetNode<GridContainer>("Grid");
		_empty = GetNode<Label>("Empty");
		if (building.Kind == BuildingKind.Crossing)
		{
			_grid.Columns = 3;
			_crossingCaptions = new string[building.InputPorts.Count * 2];
			for (int lane = 0; lane < building.InputPorts.Count; lane++)
			{
				char name = (char)('A' + lane);
				_crossingCaptions[2 * lane] = $"{WorkshopHud.PortSide(building.InputPorts[lane].Facing)}侧输入";
				_crossingCaptions[2 * lane + 1] = $"{WorkshopHud.PortSide(building.OutputPorts[lane].Facing)}侧输出";
				var badge = InstantiateLabel();
				badge.Text = name.ToString();
				if (lane != 0) badge.AddThemeColorOverride("font_color", StyleManager.Instance.SignalAmber);
				_grid.AddChild(badge);
				CreateCell();
				CreateCell();
			}
		}
		else if (building.Kind is BuildingKind.Market or BuildingKind.Buyer)
			_grid.Columns = 1;
		Refresh(building);
	}

	private static PackedScene? _badgePrefab;
	private static Label InstantiateLabel() =>
		(_badgePrefab ??= GD.Load<PackedScene>("res://scene/prefab/inspector/stock_lane_badge.tscn")).Instantiate<Label>();
	private static PackedScene? _cellPrefab;
	private static VBoxContainer InstantiateVBoxContainer() =>
		(_cellPrefab ??= GD.Load<PackedScene>("res://scene/prefab/inspector/stock_cell.tscn")).Instantiate<VBoxContainer>();

	private void ShowItem(string? id, int count, string caption, StockArea area, int index = 0, int packingLevel = 0)
	{
		if (_used == _cells.Count) CreateCell();
		var entry = _cells[_used++];
		entry.Cell.Visible = true;
		entry.Slot.SetItem(id, count, packingLevel: packingLevel);
		entry.Slot.BindStock(new(_building, _building, area, index), _interact);
		entry.Caption.Text = caption;
	}

	private void CreateCell()
	{
		var cell = InstantiateVBoxContainer();
		var slot = cell.GetNode<ItemInfo>("Slot");
		if (_building.Definition.SourceItemId != null)
			slot.ShowCapacity(_cells.Count == 0 ? _building.InputCapacity : _building.OutputCapacity);
		var label = cell.GetNode<Label>("Caption");
		_grid.AddChild(cell);
		_cells.Add((cell, slot, label));
	}

	public void Refresh(PlacedBuilding building)
	{
		int previouslyUsed = _used;
		_used = 0;
		if (building.Definition.SourceItemId != null)
		{
			var input = building.GetInputSlot(0);
			var output = building.GetOutputSlot(0);
			ShowItem(input.Item?.Id, input.Count, "输入缓存", StockArea.Input, packingLevel: input.Item?.PackingLevel ?? 0);
			ShowItem(output.Item?.Id, output.Count, "输出缓存", StockArea.Output, packingLevel: output.Item?.PackingLevel ?? 0);
		}
		else if (building.Kind == BuildingKind.Market)
		{
			var stock = building.GetInputSlot(0);
			ShowItem(stock.Item?.Id, stock.Count, stock.Count > 0 ? "结算中" : "等待货物输入", StockArea.Input, packingLevel: stock.Item?.PackingLevel ?? 0);
		}
		else if (building.Kind == BuildingKind.Buyer)
		{
			var output = building.OutputBuffer;
			if (output.Count != 0) ShowItem(output[0].Id, output.Count, "出口待发", StockArea.Output, packingLevel: output[0].PackingLevel);
			else if (building.GetInputSlotFilter(0) is { } id)
				ShowItem(id, 0, $"单价 ¥{(Credits)ItemManager.Instance.GetInfo(id).Value}", StockArea.Output);
			else ShowItem(null, 0, "未选择采购品", StockArea.Output);
		}
		else if (building.Kind == BuildingKind.Belt)
		{
			int inputIndex = 0;
			var inputs = building.BeltInputSlots;
			// The three directions share capacity; bind the occupied input or use the first when empty.
			for (int i = 0; i < inputs.Count; i++)
				if (inputs[i] != null) { inputIndex = i; break; }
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
	}
}
