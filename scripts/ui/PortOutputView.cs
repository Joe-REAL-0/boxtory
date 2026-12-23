#nullable enable
using System;
using Godot;

internal sealed partial class PortOutputView : VBoxContainer
{
	private PlacedBuilding _building = null!;
	private FilterSlot[] _ports = null!;
	private ItemInfo? _source;
	private static PackedScene? _prefab;

	internal static PortOutputView Create(PlacedBuilding building, Action<SearchDropdown> trackPicker, ItemInfo.StockInteraction? interact, Action changed)
	{
		var view = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/port_output_view.tscn")).Instantiate<PortOutputView>();
		view.Bind(building, trackPicker, interact, changed);
		return view;
	}

	private void Bind(PlacedBuilding building, Action<SearchDropdown> trackPicker, ItemInfo.StockInteraction? interact, Action changed)
	{
		_building = building;
		_ports = new FilterSlot[building.OutputPorts.Count];
		_source = building.Definition.SourceItemId == null ? null : GetNode<ItemInfo>("Ports/Sprite/Source");
		if (_source != null)
		{
			_source.AlwaysShowQuantity = true;
			_source.Visible = true;
			RefreshSource();
		}
		GetNode<PortDiagram>("Ports").Bind(building, (facing, port) =>
		{
			if (port < 0) throw new InvalidOperationException($"Missing output port: {facing}");
			var slot = _ports[port] = FilterSlot.Create("Output" + port);
			slot.Item.BindStock(new(building, building, StockArea.Output, port), interact);
			slot.BindOutputSwitch(building, port, changed);
			return slot;
		});
	}

	private void RefreshSource() =>
		_source!.SetItem(_building.Definition.SourceItemId, _building.RemainingStock);

	public void Refresh()
	{
		if (_source != null) RefreshSource();
		for (int i = 0; i < _ports.Length; i++)
		{
			var output = _building.GetOutputSlot(i);
			_ports[i].Item.SetItem(output.Item?.Id, output.Count, packingLevel: output.Item?.PackingLevel ?? 0);
			_ports[i].RefreshOutput(_building, i);
		}
	}
}
