#nullable enable
using System;
using System.Collections.Generic;
using Godot;

// The graph uses compiled boundary routes and core links, never proximity or current cargo.
internal sealed partial class BoxPortInspector : VBoxContainer
{
	private static readonly PackedScene Prefab = GD.Load<PackedScene>("res://scene/prefab/box/box_port_inspector.tscn");
	private static readonly PackedScene PortButton = GD.Load<PackedScene>("res://scene/prefab/box/box_port_button.tscn");
	private static readonly PackedScene GraphPage = GD.Load<PackedScene>("res://scene/prefab/box/box_route_graph_page.tscn");
	[Export] public string GraphPageTitle { get; set; } = "";
	[Export] public float PortGap { get; set; } = 6f;
	private PlacedBuilding _building = null!;
	private CompiledBoxData _compiled = null!;
	private BlueprintActionButton[] _ports = [];
	private Label _hint = null!;
	private string _defaultHint = "";
	private BoxRouteGraph _graph = null!;
	private Label _linkDetails = null!;
	private ScrollContainer _graphScroll = null!;
	private InspectorSubPanel _sidePanel = null!;
	private float _pageWidth;
	internal ProductionStockView Production { get; private set; } = null!;
	private int _selectedPort = -1;
	private int[] _portModes = [];
	private Label _coreHeading = null!;

	internal static BoxPortInspector Create(PlacedBuilding building, ItemInfo.StockInteraction? interact, InspectorSubPanel sidePanel)
	{
		var view = Prefab.Instantiate<BoxPortInspector>();
		view.Bind(building, interact, sidePanel);
		return view;
	}

	private void Bind(PlacedBuilding building, ItemInfo.StockInteraction? interact, InspectorSubPanel sidePanel)
	{
		_building = building;
		_sidePanel = sidePanel;
		_compiled = building.CompiledBox!;
		var selector = GetNode<Control>("Frame/BoxPortSelector");
		var sprite = selector.GetNode<MachineThumbControl>("BoxSprite");
		sprite.Configure(building.Kind, building.Rotation, building.Definition.Variant, building.Mirrored);
		_ports = new BlueprintActionButton[building.InputPorts.Count];
		_portModes = new int[_ports.Length];
		Array.Fill(_portModes, -1);
		for (int i = 0; i < _ports.Length; i++)
		{
			int port = i;
			var button = _ports[i] = PortButton.Instantiate<BlueprintActionButton>();
			button.Name = $"BoxPort{i}";
			var arrows = button.GetNode<Node2D>("Arrows");
			arrows.Draw += () => DrawPortArrows(arrows, (Vector2)_building.InputPorts[port].Facing, _portModes[port]);
			button.Pressed += () => SelectPort(port);
			selector.AddChild(button);
		}
		selector.Resized += () => LayoutSelector(selector, sprite);
		selector.Ready += () => LayoutSelector(selector, sprite);
		_hint = GetNode<Label>("Hint");
		_defaultHint = _hint.Text;
		_graphScroll = GraphPage.Instantiate<ScrollContainer>();
		StyleManager.Instance.StyleScrollContainer(_graphScroll);
		_graph = _graphScroll.GetNode<BoxRouteGraph>("BoxRouteGraph");
		_graph.Bind(SelectCore, SelectPort, SelectLink);
		_sidePanel.AddPage(_graphScroll, GraphPageTitle);
		_linkDetails = GetNode<Label>("SelectedCoreLinkDetails");
		_coreHeading = GetNode<Label>("SelectedCoreHeading");
		Production = GetNode<ProductionStockView>("ProductionStock");
		Production.Bind(building, interact, graphSelection: true);
		Refresh();
		if (building.BlueprintLocked) _hint.Text = GetNode<Label>("Locked").Text;
		else if (building.PendingPurchase) _hint.Text = GetNode<Label>("Pending").Text;
	}

	private string PortName(int index)
	{
		var port = _building.InputPorts[index];
		int slot = port.Facing.X == 0 ? port.Cell.X - _building.Cell.X : port.Cell.Y - _building.Cell.Y;
		return WorkshopHud.PortSide(port.Facing) + (_building.Definition.BoxLevel > 1 ? (slot + 1).ToString() : "");
	}

	private void LayoutSelector(Control selector, Control sprite)
	{
		var center = selector.Size * 0.5f;
		sprite.Position = center - sprite.Size * 0.5f;
		int level = _building.Definition.BoxLevel;
		for (int i = 0; i < _ports.Length; i++)
		{
			var port = _building.InputPorts[i];
			var facing = (Vector2)port.Facing;
			int slot = port.Facing.X == 0 ? port.Cell.X - _building.Cell.X : port.Cell.Y - _building.Cell.Y;
			float spriteSide = port.Facing.X == 0 ? sprite.Size.X : sprite.Size.Y;
			float offset = ((slot + 0.5f) / level - 0.5f) * spriteSide;
			var alongSide = port.Facing.X == 0 ? Vector2.Right : Vector2.Down;
			var portSize = _ports[i].Size;
			_ports[i].Position = center + facing * ((sprite.Size + portSize) * 0.5f + Vector2.One * PortGap) + alongSide * offset - portSize * 0.5f;
		}
	}

	private static void DrawPortArrows(CanvasItem canvas, Vector2 outside, int mode)
	{
		if (mode <= 0) return;
		var offset = mode == 3 ? outside.Orthogonal() * 5 : Vector2.Zero;
		var style = StyleManager.Instance;
		if ((mode & 1) != 0) DrawArrow(-offset, -outside, style.SignalAmber);
		if ((mode & 2) != 0) DrawArrow(offset, outside, style.SignalCyan);

		void DrawArrow(Vector2 origin, Vector2 direction, Color color)
		{
			var tip = origin + direction * 6;
			var shoulder = tip - direction * 4;
			var wing = direction.Orthogonal() * 3;
			canvas.DrawLine(origin - direction * 6, tip, color, 2);
			canvas.DrawLine(shoulder + wing, tip, color, 2);
			canvas.DrawLine(shoulder - wing, tip, color, 2);
		}
	}

	internal void FitGraphPage(float width, float height)
	{
		float bar = _graphScroll.GetHScrollBar().GetCombinedMinimumSize().Y;
		_pageWidth = width;
		_graph.HeightBudget = Mathf.Max(1, height - bar);
		FitGraphScroll();
	}

	private void FitGraphScroll()
	{
		var size = _graph.CustomMinimumSize;
		float bar = size.X > _pageWidth ? _graphScroll.GetHScrollBar().GetCombinedMinimumSize().Y : 0;
		_graphScroll.CustomMinimumSize = new(Mathf.Min(_pageWidth, size.X), size.Y + bar);
	}

	internal void Refresh()
	{
		bool changed = false;
		for (int i = 0; i < _ports.Length; i++)
		{
			bool input = _building.IsInputPortActive(i), output = _building.IsOutputPortActive(i);
			int mode = (input ? 1 : 0) | (output ? 2 : 0);
			if (_portModes[i] == mode) continue;
			_portModes[i] = mode;
			changed = true;
			_ports[i].SetDisabledState(mode == 0);
			_ports[i].GetNode<Node2D>("Arrows").QueueRedraw();
			_ports[i].AccessibilityName = _ports[i].TooltipText = L10n.Format("{0} · {1}", PortName(i),
				L10n.Text(mode == 0 ? "ui.disconnected" : input && output ? "ui.in_out_c52fa5" : input ? "ui.inlet" : "ui.outlet_dd877e"));
		}
		if (_selectedPort >= 0 && _ports[_selectedPort].Disabled)
		{
			_ports[_selectedPort].Accent = BlueprintActionButton.AccentKind.Neutral;
			_selectedPort = -1;
			_sidePanel.ShowPage(_graphScroll, false);
			_linkDetails.Hide();
			Production.Hide();
			_coreHeading.Hide();
			_hint.Text = _defaultHint;
		}
		else if (changed && _selectedPort >= 0) SelectPort(_selectedPort);
	}

	private void SelectPort(int port)
	{
		if (_ports[port].Disabled) return;
		if (_selectedPort >= 0) _ports[_selectedPort].Accent = BlueprintActionButton.AccentKind.Neutral;
		_selectedPort = port;
		_ports[port].Accent = BlueprintActionButton.AccentKind.Primary;
		bool input = _building.IsInputPortActive(port), output = _building.IsOutputPortActive(port);
		var ids = new HashSet<string>(StringComparer.Ordinal);
		if (input) foreach (var route in _compiled.TransportGraph.RoutesForPort(port, true)) ids.Add(route.CoreId);
		if (output) foreach (var route in _compiled.TransportGraph.RoutesForPort(port, false)) ids.Add(route.CoreId);
		int networkCount = 0;
		if (ids.Count > 0)
		{
			networkCount = _graph.ShowRoutes(_building, _compiled, ids, port, PortName);
			FitGraphScroll();
			_sidePanel.ShowPage(_graphScroll, true);
			_graphScroll.ScrollHorizontal = 0;
		}
		else _sidePanel.ShowPage(_graphScroll, false);
		_hint.Text = ids.Count == 0 ? L10n.Format("ui.cargo_passes_through_or_is_stored_no_direct_core_connection", PortName(port)) :
			L10n.Format("ui.direct_cores", PortName(port), L10n.Text(input && output ? "ui.two_way_port" : input ? "ui.inlet" : "ui.outlet_dd877e"), ids.Count) +
			(networkCount > ids.Count ? L10n.Format("ui.total_line_cores", networkCount) : "");
		Production.Hide();
		_linkDetails.Hide();
		_coreHeading.Hide();
	}

	private void SelectCore(string id, int index)
	{
		_graph.SelectCore(id);
		_linkDetails.Hide();
		Production.SelectCore(id);
		Production.Show();
		_coreHeading.Text = L10n.Format("ui.core_production", index + 1);
		_coreHeading.Show();
	}

	private void SelectLink(string title, string items)
	{
		Production.Hide();
		_coreHeading.Hide();
		_linkDetails.Text = $"{title}\n{items}";
		_linkDetails.Show();
	}
}
