#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal sealed partial class FilterSlot : HBoxContainer
{
	private static PackedScene? _prefab;
	internal ItemInfo Item { get; private set; } = null!;
	private VerticalSwitch _toggle = null!;
	private Vector2I? _outputFacing;
	private SearchDropdown _picker = null!;
	internal Panel PriorityOutline { get; private set; } = null!;

	internal static FilterSlot Create(string name)
	{
		var slot = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/filter_slot.tscn")).Instantiate<FilterSlot>();
		slot.BindName(name);
		return slot;
	}

	internal void BindName(string name)
	{
		Item ??= GetNode<ItemInfo>("Item");
		PriorityOutline = Item.GetNode<Panel>("PriorityOutline");
		Item.Name = name;
		_toggle = GetNode<VerticalSwitch>("RightGutter/Enabled");
	}

	internal void BindOutput(PlacedBuilding building, int port, Action<SearchDropdown> trackPicker, Action changed, BaseButton? filterButton = null)
	{
		bool multi = building.Kind == BuildingKind.Splitter;
		_picker = (filterButton ?? Item).GetNode<SearchDropdown>("SearchDropdown");
		_picker.BindItemGrid(id =>
		{
			if (!multi) building.SetOutputFilter(port, id);
			else if (id == null) building.SetOutputAllowlist(port, null);
			else
			{
				var items = new List<string>(building.GetOutputAllowlist(port) ?? Array.Empty<string>());
				if (!items.Remove(id)) items.Add(id);
				building.SetOutputAllowlist(port, items);
			}
			RefreshOutput(building, port);
			changed();
		}, L10n.Text(multi ? "ui.any_item_clear_filter" : "ui.clear_this_output_filter"),
			id => multi ? building.GetOutputAllowlist(port)?.Contains(id) == true : building.GetOutputFilter(port) == id,
			closeOnSelect: !multi);
		trackPicker(_picker);
		_outputFacing = building.OutputPorts[port].Facing;
		RefreshSwitchHint();
		BindSwitch(building, port, changed);
		RefreshOutput(building, port);
	}

	internal void BindOutputSwitch(PlacedBuilding building, int port, Action changed)
	{
		Item.SetSlotDetails(L10n.Format("ui.outlet", WorkshopHud.PortSide(building.OutputPorts[port].Facing)));
		_outputFacing = building.OutputPorts[port].Facing;
		RefreshSwitchHint();
		BindSwitch(building, port, changed);
		RefreshOutput(building, port);
	}

	private void BindSwitch(PlacedBuilding building, int port, Action changed)
	{
		_toggle.Toggled += enabled =>
		{
			if (building.IsOutputEnabled(port) == enabled || enabled && !building.IsOutputConnected(port)) return;
			building.SetOutputEnabled(port, enabled);
			SoundTriggers.Pulse(SoundCue.Configure);
			changed();
		};
	}

	private void RefreshSwitchHint()
	{
		if (_outputFacing is { } facing) _toggle.TooltipText = L10n.Format("ui.output_switch", WorkshopHud.PortSide(facing));
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) RefreshSwitchHint();
	}

	internal void RefreshOutput(PlacedBuilding building, int port, bool incoming = false)
	{
		_toggle.Visible = !incoming;
		_toggle.Disabled = !building.IsOutputConnected(port);
		_toggle.SetPressedNoSignal(building.IsOutputEnabled(port));
		if (building.Kind == BuildingKind.Splitter) Item.SetAcceptedItems(building.GetOutputAllowlist(port));
		else if (building.Kind == BuildingKind.Warehouse) Item.SetItem(incoming ? null : building.GetOutputFilter(port));
		Item.SetEmptyMark(!incoming && building.Kind is BuildingKind.Warehouse or BuildingKind.Splitter ? "+" : "");
		if (Item.Disabled == incoming) return;
		Item.Disabled = incoming;
		Item.FocusMode = incoming ? FocusModeEnum.None : FocusModeEnum.All;
		Item.MouseDefaultCursorShape = incoming ? CursorShape.Forbidden : CursorShape.PointingHand;
		if (incoming)
		{
			_picker.Close(restoreFocus: false);
			InfoManager.Instance.Register(Item, "ui.input_port", "ui.output_items_cannot_be_configured_here");
		}
		else if (Item.ItemId == null) InfoManager.Instance.Register(Item, "");
	}
}
