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
			for (int lane = 0; lane < building.InputPorts.Count; lane++)
			{
				char name = (char)('A' + lane);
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
			ShowItem(input.Item?.Id, input.Count, L10n.Text("ui.input_buffer"), StockArea.Input, packingLevel: input.Item?.PackingLevel ?? 0);
			ShowItem(output.Item?.Id, output.Count, L10n.Text("ui.output_buffer"), StockArea.Output, packingLevel: output.Item?.PackingLevel ?? 0);
		}
		else if (building.Kind == BuildingKind.Market)
		{
			var stock = building.GetInputSlot(0);
			ShowItem(stock.Item?.Id, stock.Count, L10n.Text(stock.Count > 0 ? "ui.settling" : "ui.awaiting_cargo"), StockArea.Input, packingLevel: stock.Item?.PackingLevel ?? 0);
		}
		else if (building.Kind == BuildingKind.Buyer)
		{
			var output = building.OutputBuffer;
			if (output.Count != 0) ShowItem(output[0].Id, output.Count, L10n.Text("ui.ready_to_ship"), StockArea.Output, packingLevel: output[0].PackingLevel);
			else if (building.GetInputSlotFilter(0) is { } id)
				ShowItem(id, 0, L10n.Format("ui.unit_price", (Credits)ItemManager.Instance.GetInfo(id).Value), StockArea.Output);
			else ShowItem(null, 0, L10n.Text("ui.no_purchase_selected"), StockArea.Output);
		}
		else if (building.Kind == BuildingKind.Belt)
		{
			int inputIndex = 0;
			var inputs = building.BeltInputSlots;
			// The three directions share capacity; bind the occupied input or use the first when empty.
			for (int i = 0; i < inputs.Count; i++)
				if (inputs[i] != null) { inputIndex = i; break; }
			var input = inputs[inputIndex];
			ShowItem(input?.Id, input == null ? 0 : 1, L10n.Text("ui.input_e88504"), StockArea.Input, inputIndex, input?.PackingLevel ?? 0);
			var output = building.GetOutputSlot(0);
			ShowItem(output.Item?.Id, output.Count, L10n.Text("ui.output_ded698"), StockArea.Output, packingLevel: output.Item?.PackingLevel ?? 0);
		}
		else if (building.Kind == BuildingKind.Crossing)
		{
			for (int lane = 0; lane < building.CrossingInputSlots.Count; lane++)
			{
				string input = L10n.Format("ui.input", WorkshopHud.PortSide(building.InputPorts[lane].Facing));
				string output = L10n.Format("ui.output_84895d", WorkshopHud.PortSide(building.OutputPorts[lane].Facing));
				ShowItem(building.CrossingInputSlots[lane]?.Id, 1, input, StockArea.Input, lane, building.CrossingInputSlots[lane]?.PackingLevel ?? 0);
				ShowItem(building.CrossingOutputSlots[lane]?.Id, 1, output, StockArea.Output, lane, building.CrossingOutputSlots[lane]?.PackingLevel ?? 0);
			}
		}


		for (int i = _used; i < previouslyUsed; i++) _cells[i].Cell.Visible = false;
		_grid.Visible = _used != 0;
		_empty.Visible = _used == 0;
	}
}
