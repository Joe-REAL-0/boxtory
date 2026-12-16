#nullable enable
using System;
using Godot;

internal sealed partial class SplitterView : VBoxContainer
{
	private readonly PlacedBuilding _building;
	private readonly Action _changed;
	private readonly FilterSlot _input = FilterSlot.Create("SplitterInput");
	private readonly FilterSlot[] _outputs;
	private readonly BlueprintActionButton[] _priorities;
	private readonly TactileTabButton _automatic = new() { Name = "SplitterPriorityAuto", LabelText = "自动", ToggleMode = true };

	internal SplitterView(PlacedBuilding building, Action<SearchDropdown> trackPicker,
		ItemInfo.StockInteraction? interact, Action changed)
	{
		_building = building;
		_changed = changed;
		_outputs = new FilterSlot[building.OutputPorts.Count];
		_priorities = new BlueprintActionButton[_outputs.Length];
		AddThemeConstantOverride("separation", 8);
		var style = StyleManager.Instance;
		_input.Item.SetSlotDetails("输入端口 · 不可配置");
		_input.Item.BindStock(Location(-1), interact);
		var header = new HBoxContainer();
		header.AddChild(style.ApplyLabelStyle(new Label { Text = "出货端口", SizeFlagsHorizontal = SizeFlags.ExpandFill },
			style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		_automatic.Pressed += () => SelectPriority(null);
		_automatic.TooltipText = "自动选择发货出口";
		header.AddChild(_automatic);
		AddChild(header);
		AddChild(new PortDiagram(building, (facing, port) =>
		{
			var side = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ShrinkCenter, SizeFlagsVertical = SizeFlags.ShrinkCenter };
			side.AddThemeConstantOverride("separation", 3);
			if (port < 0)
			{
				side.AddChild(style.ApplyLabelStyle(new Label { Text = "输入", HorizontalAlignment = HorizontalAlignment.Center,
					CustomMinimumSize = new Vector2(0, 24) }, style.UiFont, style.SizeBodyMeta, style.InkSecondary));
				side.AddChild(_input);
				return side;
			}
			const int priorityHeight = 20;
			var slot = _outputs[port] = FilterSlot.Create("SplitterOutput" + port);
			var priority = _priorities[port] = new BlueprintActionButton("设为优先", minSize: new Vector2(0, priorityHeight))
			{
				Name = $"SplitterPriority{port}", SquareStyle = true, ToggleMode = true
			};
			priority.Pressed += () => SelectPriority(_building.PriorityOutputPort == port ? null : port);
			side.AddChild(priority);
			slot.Item.BindStock(Location(port), interact);
			var filterButton = new BlueprintActionButton("筛选", minSize: new Vector2(42, priorityHeight))
			{
				Name = $"SplitterFilter{port}", SquareStyle = true, TooltipText = "设置此出口允许通过的物品"
			};
			slot.BindOutput(building, port, trackPicker, changed, filterButton);
			side.AddChild(slot);
			side.AddChild(filterButton);
			return side;
		}));
		RefreshCaptions();
		Refresh();
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion()) return;
		RefreshCaptions();
	}

	private void RefreshCaptions()
	{
		for (int port = 0; port < _outputs.Length; port++)
		{
			string side = WorkshopHud.PortSide(_building.OutputPorts[port].Facing);
			_priorities[port].TooltipText = L10n.Format("优先从{0}侧发货", side);
			_outputs[port].Item.SetSlotDetails(L10n.Format("{0}侧出口", side));
		}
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
