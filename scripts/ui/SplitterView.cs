#nullable enable
using System;
using Godot;

internal sealed partial class SplitterView : VBoxContainer
{
	private static PackedScene? _prefab;
	private static SplitterView InstantiateSplitterView() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/splitter_view.tscn")).Instantiate<SplitterView>();
	private static PackedScene? _inputSide, _outputSide;
	private PlacedBuilding _building = null!;
	private Action _changed = null!;
	private FilterSlot _input = null!;
	private FilterSlot[] _outputs = null!;
	private BlueprintActionButton[] _priorities = null!;
	private TactileTabButton _automatic = null!;

	internal static SplitterView Create(PlacedBuilding building, Action<SearchDropdown> trackPicker,
		ItemInfo.StockInteraction? interact, Action changed)
	{
		var view = InstantiateSplitterView();
		view.Bind(building, trackPicker, interact, changed);
		return view;
	}

	private void Bind(PlacedBuilding building, Action<SearchDropdown> trackPicker,
		ItemInfo.StockInteraction? interact, Action changed)
	{
		_building = building;
		_changed = changed;
		_outputs = new FilterSlot[building.OutputPorts.Count];
		_priorities = new BlueprintActionButton[_outputs.Length];
		_automatic = GetNode<TactileTabButton>("Header/SplitterPriorityAuto");
		_automatic.Pressed += () => SelectPriority(null);
		GetNode<PortDiagram>("Ports").Bind(building, (facing, port) =>
		{
			if (port < 0)
			{
				var input = (_inputSide ??= GD.Load<PackedScene>("res://scene/prefab/machine/splitter_input_side.tscn")).Instantiate<VBoxContainer>();
				_input = input.GetNode<FilterSlot>("Slot");
				_input.BindName("SplitterInput");
				_input.Item.SetSlotDetails("ui.input_port_not_configurable");
				_input.Item.BindStock(Location(-1), interact);
				return input;
			}
			var side = (_outputSide ??= GD.Load<PackedScene>("res://scene/prefab/machine/splitter_output_side.tscn")).Instantiate<VBoxContainer>();
			var slot = _outputs[port] = side.GetNode<FilterSlot>("Slot");
			slot.BindName("SplitterOutput" + port);
			var priority = _priorities[port] = side.GetNode<BlueprintActionButton>("Priority");
			priority.Name = $"SplitterPriority{port}";
			priority.TooltipText = L10n.Format("ui.prefer_outlet", WorkshopHud.PortSide(facing));
			priority.Pressed += () => SelectPriority(_building.PriorityOutputPort == port ? null : port);
			slot.Item.SetSlotDetails(L10n.Format("ui.outlet", WorkshopHud.PortSide(facing)));
			slot.Item.BindStock(Location(port), interact);
			var filterButton = side.GetNode<BlueprintActionButton>("Filter");
			filterButton.Name = $"SplitterFilter{port}";
			slot.BindOutput(building, port, trackPicker, changed, filterButton);
			return side;
		});
		Refresh();
	}

	private StockLocation Location(int port) => new(_building, _building, port < 0 ? StockArea.Input : StockArea.Output, Math.Max(0, port));

	private void SelectPriority(int? port)
	{
		bool changed = _building.PriorityOutputPort != port;
		_building.PriorityOutputPort = port;
		RefreshPriority();
		if (changed) _changed();
	}

	internal void Refresh()
	{
		var item = _building.InputBuffer.Count == 0 ? null : _building.InputBuffer[0];
		_input.Item.SetItem(item?.Id, packingLevel: item?.PackingLevel ?? 0);
		for (int port = 0; port < _outputs.Length; port++)
		{
			var stock = _building.GetOutputSlot(port).Item;
			_outputs[port].Item.SetItem(stock?.Id, packingLevel: stock?.PackingLevel ?? 0);
		}
		RefreshPriority();
	}

	private void RefreshPriority()
	{
		_automatic.SetPressedNoSignal(_automatic.Active = _building.PriorityOutputPort == null);
		for (int port = 0; port < _outputs.Length; port++)
		{
			bool active = _building.PriorityOutputPort == port;
			_outputs[port].PriorityOutline.Visible = active;
			var priority = _priorities[port];
			priority.Accent = active ? BlueprintActionButton.AccentKind.Amber : BlueprintActionButton.AccentKind.Neutral;
			priority.SetPressedNoSignal(active);
		}
	}
}
