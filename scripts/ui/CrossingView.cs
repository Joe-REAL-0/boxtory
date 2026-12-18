#nullable enable
using System;
using Godot;

internal sealed partial class CrossingView : VBoxContainer
{
	private static PackedScene? _prefab;
	private PlacedBuilding _building = null!;
	private ItemInfo.StockInteraction? _interact;
	private PortDiagram _diagram = null!;
	private readonly (Vector2I Facing, ItemInfo Slot, StockLocation Location)[] _arms = new (Vector2I, ItemInfo, StockLocation)[4];
	private (int Variant, int Rotation, bool Mirrored)? _layout;

	internal static CrossingView Create(PlacedBuilding building, ItemInfo.StockInteraction? interact, Action switchRoute)
	{
		var view = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/crossing_view.tscn")).Instantiate<CrossingView>();
		view._building = building;
		view._interact = interact;
		view._diagram = view.GetNode<PortDiagram>("Ports");
		int arm = 0;
		view._diagram.Bind(building, (facing, _) =>
		{
			var slot = ItemInfo.Create();
			view._arms[arm++] = (facing, slot, default);
			return slot;
		});
		var button = view._diagram.GetNode<Button>("CrossingSprite/SwitchRoute");
		button.Pressed += switchRoute;
		view.Refresh();
		return view;
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		_layout = null;
		Refresh();
	}

	internal void Refresh()
	{
		var layout = (_building.Definition.Variant, _building.Rotation, _building.Mirrored);
		if (_layout != layout)
		{
			_diagram.UpdateSprite(_building);
			for (int arm = 0; arm < _arms.Length; arm++)
			{
				var (facing, slot, _) = _arms[arm];
				for (int lane = 0; lane < _building.InputPorts.Count; lane++)
				{
					bool input = _building.InputPorts[lane].Facing == facing;
					if (!input && _building.OutputPorts[lane].Facing != facing) continue;
					var location = new StockLocation(_building, _building, input ? StockArea.Input : StockArea.Output, lane);
					_arms[arm].Location = location;
					slot.BindStock(location, _interact);
					slot.SetSlotDetails($"{(char)('A' + lane)} · {L10n.Format(input ? "ui.input" : "ui.output_84895d", WorkshopHud.PortSide(facing))}");
					break;
				}
			}
			_layout = layout;
		}
		foreach (var (_, slot, location) in _arms)
		{
			var stock = location.Area == StockArea.Input ? _building.GetInputSlot(location.Index) : _building.GetOutputSlot(location.Index);
			slot.SetItem(stock.Item?.Id, stock.Count, packingLevel: stock.Item?.PackingLevel ?? 0);
		}
	}
}
