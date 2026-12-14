#nullable enable
using System;
using Godot;

internal sealed partial class SplitterView : VBoxContainer
{
	private readonly PlacedBuilding _building;
	private readonly FactoryWorld? _world;
	private readonly Action _changed;
	private readonly Action<ItemInfo, StockLocation, string> _sell;
	private readonly FilterSlot _input = FilterSlot.Create("SplitterInput");
	private readonly FilterSlot[] _outputs;
	private readonly BlueprintActionButton[] _priorities;
	private readonly TactileTabButton _automatic = new() { Name = "SplitterPriorityAuto", LabelText = "自动", ToggleMode = true };
	private readonly PopupMenu _menu = new() { Name = "PortMenu" };
	private ItemInfo _menuSlot = null!;
	private string? _menuItem;
	private int _menuPort;
	internal bool MenuVisible => _menu.Visible;
	internal void CloseMenu() => _menu.Hide();

	internal SplitterView(PlacedBuilding building, Action<SearchDropdown> trackPicker,
		Action<ItemInfo, StockLocation, string> sell, FactoryWorld? world, Action changed)
	{
		_building = building;
		_world = world;
		_sell = sell;
		_changed = changed;
		_outputs = new FilterSlot[building.OutputPorts.Count];
		_priorities = new BlueprintActionButton[_outputs.Length];
		AddThemeConstantOverride("separation", 8);
		var style = StyleManager.Instance;
		var menuTheme = new Theme();
		menuTheme.SetStylebox("panel", "PopupMenu", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 8, 6));
		menuTheme.SetStylebox("hover", "PopupMenu", style.MakeFlatBox(style.SurfaceActive, style.SignalCyan, 1, 4, 2));
		menuTheme.SetFont("font", "PopupMenu", style.UiFont);
		menuTheme.SetFontSize("font_size", "PopupMenu", style.SizeLabelControl);
		menuTheme.SetColor("font_color", "PopupMenu", style.InkPrimary);
		menuTheme.SetColor("font_disabled_color", "PopupMenu", style.InkMuted);
		_menu.Theme = menuTheme;
		_input.Item.SetSlotDetails("输入端口 · 不可配置");
		_input.Item.BindStock(Location(-1), (slot, location) => sell(slot, location, slot.ItemId!));
		BindMenu(_input.Item, -1);
		AddChild(_menu);
		_menu.IdPressed += ChooseAction;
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
				Name = $"SplitterPriority{port}", SquareStyle = true, ToggleMode = true,
				TooltipText = $"优先从{WorkshopHud.PortSide(facing)}侧发货"
			};
			priority.Pressed += () => SelectPriority(port);
			side.AddChild(new Control { CustomMinimumSize = new Vector2(0, priorityHeight), MouseFilter = MouseFilterEnum.Ignore });
			slot.Item.AddChild(priority);
			priority.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
			priority.OffsetTop = -priorityHeight - side.GetThemeConstant("separation");
			priority.OffsetBottom = priority.OffsetTop + priorityHeight;
			slot.Item.SetSlotDetails(WorkshopHud.PortSide(facing) + "侧出口 · 左键筛选，右键管理");
			slot.BindOutput(building, port, trackPicker, changed);
			BindMenu(slot.Item, port);
			side.AddChild(slot);
			return side;
		}));
		Refresh();
	}

	private StockLocation Location(int port) => new(_building, _building, port < 0 ? StockArea.Input : StockArea.Output, Math.Max(0, port));

	private void BindMenu(ItemInfo slot, int port) => slot.GuiInput += e =>
	{
		if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) return;
		slot.AcceptEvent();
		_menuSlot = slot;
		_menuPort = port;
		_menuItem = (port < 0 ? _building.GetInputSlot(0) : _building.GetOutputSlot(port)).Item?.Id;
		_menu.Clear();
		_menu.AddItem(port < 0 ? "出售输入缓存物品" : "出售输出缓存物品", 0);
		_menu.SetItemDisabled(0, _menuItem == null || (_world?.AvailableForSale(Location(port), _menuItem) ?? 0) == 0);
		if (port >= 0) _menu.AddItem(_building.PriorityOutputPort == port ? "取消优先出口" : "设为优先出口", 1);
		_menu.ResetSize();
		_menu.Popup(new Rect2I((Vector2I)(slot.GetScreenTransform() * slot.GetLocalMousePosition()), _menu.Size));
	};

	private void ChooseAction(long id)
	{
		if (id == 0 && _menuItem != null) _sell(_menuSlot, Location(_menuPort), _menuItem);
		else if (id == 1 && _menuPort >= 0)
			SelectPriority(_building.PriorityOutputPort == _menuPort ? null : _menuPort);
	}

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
