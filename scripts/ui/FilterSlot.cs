#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal sealed partial class FilterSlot : HBoxContainer
{
	private static PackedScene? _prefab;
	private static StyleBoxFlat? _priorityStyle;
	internal ItemInfo Item { get; private set; } = null!;
	private VerticalSwitch _toggle = null!;
	private Vector2I? _outputFacing;
	private SearchDropdown _picker = null!;
	internal Panel PriorityOutline { get; private set; } = null!;

	internal static FilterSlot Create(string name)
	{
		var slot = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/filter_slot.tscn")).Instantiate<FilterSlot>();
		slot.Item = slot.GetNode<ItemInfo>("Item");
		slot.PriorityOutline = slot.Item.GetNode<Panel>("PriorityOutline");
		var style = StyleManager.Instance;
		if (_priorityStyle == null)
		{
			_priorityStyle = style.MakeFlatBox(Colors.Transparent, style.SignalAmber, 2, 0, 0);
			_priorityStyle.DrawCenter = false;
		}
		slot.PriorityOutline.AddThemeStyleboxOverride("panel", _priorityStyle);
		slot._picker = slot.Item.GetNode<SearchDropdown>("SearchDropdown");
		slot.Item.Name = name;
		slot.Item.CustomMinimumSize = new Vector2(42, 42);
		slot._toggle = slot.GetNode<VerticalSwitch>("RightGutter/Enabled");
		return slot;
	}

	internal void BindOutput(PlacedBuilding building, int port, Action<SearchDropdown> trackPicker, Action changed, BaseButton? filterButton = null)
	{
		bool multi = building.Kind == BuildingKind.Splitter;
		if (filterButton != null) _picker.Reparent(filterButton, keepGlobalTransform: false);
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
		}, multi ? "不限物品（清除筛选）" : "清除该方向的输出物品",
			id => multi ? building.GetOutputAllowlist(port)?.Contains(id) == true : building.GetOutputFilter(port) == id,
			closeOnSelect: !multi);
		trackPicker(_picker);
		if (!multi) Item.SetEmptyMark("+");
		_outputFacing = building.OutputPorts[port].Facing;
		RefreshSwitchHint();
		_toggle.Toggled += enabled =>
		{
			if (building.IsOutputEnabled(port) == enabled) return;
			building.SetOutputEnabled(port, enabled);
			SoundTriggers.Pulse(SoundCue.Configure);
			changed();
		};
		RefreshOutput(building, port);
	}

	private void RefreshSwitchHint()
	{
		if (_outputFacing is { } facing) _toggle.TooltipText = L10n.Format("{0}侧出口开关", WorkshopHud.PortSide(facing));
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) RefreshSwitchHint();
	}

	internal void RefreshOutput(PlacedBuilding building, int port, bool incoming = false)
	{
		_toggle.Visible = !incoming;
		_toggle.SetPressedNoSignal(building.IsOutputEnabled(port));
		if (building.Kind == BuildingKind.Splitter) Item.SetAcceptedItems(building.GetOutputAllowlist(port));
		else Item.SetItem(incoming ? null : building.GetOutputFilter(port));
		if (Item.Disabled == incoming) return;
		Item.Disabled = incoming;
		Item.FocusMode = incoming ? FocusModeEnum.None : FocusModeEnum.All;
		Item.SetEmptyMark(incoming ? "" : "+");
		Item.MouseDefaultCursorShape = incoming ? CursorShape.Forbidden : CursorShape.PointingHand;
		if (incoming)
		{
			_picker.Close(restoreFocus: false);
			InfoManager.Instance.Register(Item, "输入端口", "不可配置输出物品");
		}
		else if (Item.ItemId == null) InfoManager.Instance.Register(Item, "");
	}
}
