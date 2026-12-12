#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

// The graph uses compiled boundary routes, never proximity or the current cargo contents.
internal sealed partial class BoxPortInspector : VBoxContainer
{
	private readonly PlacedBuilding _building;
	private readonly CompiledBoxData _compiled;
	private readonly TactileTabButton[] _ports;
	private readonly Label _hint;
	private readonly BoxRouteGraph _graph;
	private readonly ScrollContainer _graphScroll;
	internal ProductionStockView Production { get; }
	private int _selectedPort = -1;
	private readonly int[] _portModes;
	private readonly Label _coreHeading;

	internal BoxPortInspector(PlacedBuilding building, Action<ItemInfo, StockLocation> sellRequested)
	{
		Name = "BoxPortInspector";
		_building = building;
		_compiled = building.CompiledBox!;
		AddThemeConstantOverride("separation", 8);
		var selector = new Control { Name = "BoxPortSelector", CustomMinimumSize = new Vector2(280, 156) };
		AddChild(selector);
		var sprite = new MachineThumbControl { Name = "BoxSprite", Size = new Vector2(80, 80) };
		sprite.Configure(building.Kind, building.Rotation, building.Definition.Variant, building.Mirrored);
		selector.AddChild(sprite);
		_ports = new TactileTabButton[building.InputPorts.Count];
		_portModes = new int[_ports.Length];
		Array.Fill(_portModes, -1);
		for (int i = 0; i < _ports.Length; i++)
		{
			int port = i;
			var button = _ports[i] = new TactileTabButton { Name = $"BoxPort{i}", LabelText = PortName(i) };
			button.Pressed += () => SelectPort(port);
			selector.AddChild(button);
		}
		selector.Resized += () => LayoutSelector(selector, sprite);
		selector.Ready += () => LayoutSelector(selector, sprite);
		_hint = Caption("选择有效出入口，查看连接的加工核心");
		AddChild(_hint);
		_graphScroll = new ScrollContainer { Name = "BoxGraphScroll", Visible = false,
			CustomMinimumSize = new Vector2(332, 180), HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
			MouseForcePassScrollEvents = false };
		AddChild(_graphScroll);
		_graph = new BoxRouteGraph(SelectCore, SelectPort) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_graphScroll.AddChild(_graph);
		_coreHeading = Caption("");
		_coreHeading.Name = "SelectedCoreHeading";
		_coreHeading.Hide();
		AddChild(_coreHeading);
		Production = new ProductionStockView(building, sellRequested, graphSelection: true) { Visible = false };
		AddChild(Production);
		Refresh();
		if (building.BlueprintLocked) _hint.Text = "蓝图包含未解锁科技，端口暂不可用";
		else if (building.PendingPurchase) _hint.Text = "待购建筑，购买完成后可查看有效端口";
	}

	private static Label Caption(string text) => new() { Text = text,
		AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(280, 0),
		SizeFlagsHorizontal = SizeFlags.ExpandFill };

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
			int slot = port.Facing.X == 0 ? port.Cell.X - _building.Cell.X : port.Cell.Y - _building.Cell.Y;
			float offset = (slot - (level - 1) * 0.5f) * 62;
			var position = port.Facing.X == 0 ? new Vector2(offset, port.Facing.Y * 61) : new Vector2(port.Facing.X * 100, offset * 0.65f);
			_ports[i].Size = new Vector2(58, 30);
			_ports[i].Position = center + position - _ports[i].Size * 0.5f;
		}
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
			_ports[i].Disabled = mode == 0;
			_ports[i].MouseDefaultCursorShape = mode == 0 ? CursorShape.Arrow : CursorShape.PointingHand;
			_ports[i].TooltipText = $"{PortName(i)} · {(input && output ? "入口 / 出口" : input ? "入口" : output ? "出口" : "无效端口")}";
			_ports[i].QueueRedraw();
		}
		if (_selectedPort >= 0 && _ports[_selectedPort].Disabled)
		{
			_ports[_selectedPort].Active = false;
			_selectedPort = -1;
			_graphScroll.Hide();
			Production.Hide();
			_coreHeading.Hide();
			_hint.Text = "选择有效出入口，查看连接的加工核心";
		}
		else if (changed && _selectedPort >= 0) SelectPort(_selectedPort);
	}

	private void SelectPort(int port)
	{
		if (_ports[port].Disabled) return;
		if (_selectedPort >= 0) _ports[_selectedPort].Active = false;
		_selectedPort = port;
		_ports[port].Active = true;
		bool input = _building.IsInputPortActive(port), output = _building.IsOutputPortActive(port);
		var ids = new HashSet<string>(StringComparer.Ordinal);
		if (input) foreach (var route in _compiled.TransportGraph.RoutesForPort(port, true)) ids.Add(route.CoreId);
		if (output) foreach (var route in _compiled.TransportGraph.RoutesForPort(port, false)) ids.Add(route.CoreId);
		_graph.ShowRoutes(_building, _compiled, ids, port, PortName);
		_graphScroll.Show();
		_graphScroll.ScrollVertical = 0;
		_hint.Text = ids.Count == 0 ? $"{PortName(port)}：无连接的加工核心（物流直通或缓存端口）" :
			$"{PortName(port)} · {(input && output ? "双向端口" : input ? "输入物品送往" : "输出物品来自")} · {ids.Count} 个核心";
		Production.Hide();
		_coreHeading.Hide();
	}

	private void SelectCore(string id, int index)
	{
		_graph.SelectCore(id);
		Production.SelectCore(id);
		Production.Show();
		_coreHeading.Text = $"核心 {index + 1} · 生产状态";
		_coreHeading.Show();
	}
}

internal sealed partial class BoxRouteGraph : Control
{
	private readonly Action<string, int> _selectCore;
	private readonly Action<int> _selectPort;
	private readonly List<BoxRouteEdge> _edges = new();
	private readonly Dictionary<string, BoxGraphNode> _cores = new(StringComparer.Ordinal);
	private readonly List<(Control Node, int Column, int Row, int Count)> _nodes = new();
	private float _nodeSide = 64;
	private float _gutter = 70;
	internal BoxRouteGraph(Action<string, int> selectCore, Action<int> selectPort)
	{
		Name = "BoxRouteGraph";
		_selectCore = selectCore;
		_selectPort = selectPort;
		CustomMinimumSize = new Vector2(310, 144);
		Resized += LayoutNodes;
	}

	internal void ShowRoutes(PlacedBuilding building, CompiledBoxData data, HashSet<string> ids, int selectedPort, Func<int, string> portName)
	{
		foreach (Node child in GetChildren()) { RemoveChild(child); child.QueueFree(); }
		_edges.Clear(); _cores.Clear(); _nodes.Clear();
		var inputs = data.TransportGraph.EntryRoutes.Where(r => ids.Contains(r.CoreId) && building.IsInputPortActive(r.PortIndex)).Select(r => r.PortIndex).Distinct().Order().ToList();
		var outputs = data.TransportGraph.ExitRoutes.Where(r => ids.Contains(r.CoreId) && building.IsOutputPortActive(r.PortIndex)).Select(r => r.PortIndex).Distinct().Order().ToList();
		if (building.IsInputPortActive(selectedPort) && !inputs.Contains(selectedPort)) inputs.Add(selectedPort);
		if (building.IsOutputPortActive(selectedPort) && !outputs.Contains(selectedPort)) outputs.Add(selectedPort);
		// Order boundary nodes by their connected cores to avoid unnecessary crossings.
		inputs.Sort((a, b) => CoreOrder(a, true).CompareTo(CoreOrder(b, true)));
		outputs.Sort((a, b) => CoreOrder(a, false).CompareTo(CoreOrder(b, false)));
		double CoreOrder(int port, bool input)
		{
			var routes = data.TransportGraph.RoutesForPort(port, input).Where(r => ids.Contains(r.CoreId));
			return routes.Select(r => data.Cores.FindIndex(c => c.Id == r.CoreId)).DefaultIfEmpty(int.MaxValue).Average();
		}
		var inputNodes = AddPorts(inputs, true);
		var outputNodes = AddPorts(outputs, false);
		int row = 0;
		for (int i = 0; i < data.Cores.Count; i++)
		{
			var core = data.Cores[i];
			if (!ids.Contains(core.Id)) continue;
			int index = i;
			var button = AddNode($"GraphCore{i}", $"核心\n{i + 1}", 1, row++, ids.Count);
			button.Pressed += () => _selectCore(core.Id, index);
			InfoManager.Instance.Register(button, $"核心 {i + 1}", string.Join("\n", core.StageIds));
			_cores.Add(core.Id, button);
		}
		AddEdges(data.TransportGraph.EntryRoutes, inputNodes, true);
		AddEdges(data.TransportGraph.ExitRoutes, outputNodes, false);
		int maxDegree = 1, maxLanes = 1;
		foreach (var (node, column, _, _) in _nodes)
		{
			maxDegree = Math.Max(maxDegree, Math.Max(_edges.Count(e => e.From == node), _edges.Count(e => e.To == node)));
			if (column < 2) maxLanes = Math.Max(maxLanes, _edges.Count(e => _nodes.Any(n => n.Node == e.From && n.Column == column)));
		}
		_nodeSide = Math.Max(64, Math.Max(maxDegree, maxLanes) * 16 + 16);
		_gutter = Math.Max(70, (maxLanes + 1) * 12);
		CustomMinimumSize = new Vector2(_nodeSide * 3 + _gutter * 2,
			Math.Max(144, Math.Max(ids.Count, Math.Max(inputs.Count, outputs.Count)) * (_nodeSide + 16) + 20));
		LayoutNodes();

		Dictionary<int, Control> AddPorts(List<int> ports, bool input)
		{
			var result = new Dictionary<int, Control>();
			for (int i = 0; i < ports.Count; i++)
			{
				int port = ports[i];
				var button = AddNode($"Graph{(input ? "Input" : "Output")}{port}", $"{(input ? "入口" : "出口")}\n{portName(port)}", input ? 0 : 2, i, ports.Count);
				button.Active = port == selectedPort;
				button.Pressed += () => _selectPort(port);
				result.Add(port, button);
			}
			return result;
		}
		void AddEdges(IReadOnlyList<CoreBoundaryRoute> routes, Dictionary<int, Control> ports, bool input)
		{
			foreach (var group in routes.Where(r => ids.Contains(r.CoreId) && ports.ContainsKey(r.PortIndex)).GroupBy(r => (r.PortIndex, r.CoreId)))
			{
				var port = ports[group.Key.PortIndex];
				var core = _cores[group.Key.CoreId];
				int number = data.Cores.FindIndex(c => c.Id == group.Key.CoreId) + 1;
				int min = group.Min(r => r.DelayTicks), max = group.Max(r => r.DelayTicks);
				string delay = min == max ? $"{min} 刻" : $"{min}–{max} 刻";
				string title = input ? $"入口 {portName(group.Key.PortIndex)} → 核心 {number} · 输入延迟" :
					$"核心 {number} → 出口 {portName(group.Key.PortIndex)} · 输出延迟";
				string body = $"运输时间：{delay}（每秒 {BuildingManager.TicksPerSecond} 刻）\n" +
					string.Join("\n", group.Select(r => $"{ItemManager.Instance.GetInfo(r.ResourceId).Name}：{r.DelayTicks} 刻 · {r.StageId} 槽 {r.SlotIndex + 1}").Distinct()) +
					"\n仅计盒内运输，不含加工、排队和盒外运输。";
				var edge = new BoxRouteEdge(input ? port : core, input ? core : port,
					input ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan)
				{ Name = $"Route{(input ? "Input" : "Output")}{group.Key.PortIndex}Core{number}" };
				AddChild(edge);
				MoveChild(edge, 0);
				InfoManager.Instance.Register(edge, title, body);
				_edges.Add(edge);
			}
		}
	}

	private BoxGraphNode AddNode(string name, string text, int column, int row, int count)
	{
		var button = new BoxGraphNode { Name = name, Text = text };
		AddChild(button);
		_nodes.Add((button, column, row, count));
		return button;
	}

	private void LayoutNodes()
	{
		foreach (var (node, column, row, count) in _nodes)
		{
			node.Size = Vector2.One * _nodeSide;
			node.Position = new Vector2(column * (_nodeSide + _gutter), 10 + (row + 0.5f) * (CustomMinimumSize.Y - 20) / count - _nodeSide / 2);
		}
		for (int column = 0; column < 2; column++)
		{
			var lanes = _edges.Where(e => _nodes.Any(n => n.Node == e.From && n.Column == column))
				.OrderBy(e => e.From.Position.Y).ThenBy(e => e.To.Position.Y).ToArray();
			var occupied = new List<float>();
			for (int i = 0; i < lanes.Length; i++)
			{
				var edge = lanes[i];
				float fromY = Dock(edge.From, lanes.Where(e => e.From == edge.From).OrderBy(e => e.To.Position.Y).ToArray(), edge, occupied);
				float toY = fromY;
				if (fromY < edge.To.Position.Y + 8 || fromY > edge.To.Position.Y + _nodeSide - 8)
					toY = Dock(edge.To, lanes.Where(e => e.To == edge.To).OrderBy(e => e.From.Position.Y).ToArray(), edge, occupied);
				float laneX = column * (_nodeSide + _gutter) + _nodeSide + (i + 1) * _gutter / (lanes.Length + 1);
				edge.Relayout(Size.Max(CustomMinimumSize), fromY, toY, laneX);
			}
		}
		foreach (var edge in _edges) edge.SeparateCrossings(_edges);
		static float Dock(Control node, BoxRouteEdge[] siblings, BoxRouteEdge edge, List<float> occupied)
		{
			float center = node.Position.Y + node.Size.Y / 2 + (Array.IndexOf(siblings, edge) - (siblings.Length - 1) * 0.5f) * 16;
			for (int step = 0; ; step++)
			{
				float y = center + (step % 2 == 0 ? step / 2 : -(step + 1) / 2) * 8;
				if (y < node.Position.Y + 8 || y > node.Position.Y + node.Size.Y - 8) continue;
				if (occupied.Any(other => Mathf.Abs(other - y) < 7)) continue;
				occupied.Add(y);
				return y;
			}
		}
	}

	internal void SelectCore(string id)
	{
		foreach (var (key, button) in _cores) button.Active = key == id;
	}

}

internal sealed partial class BoxGraphNode : Button
{
	private bool _active;
	internal bool Active { get => _active; set { _active = value; UpdateStyle(); } }
	public override void _Ready()
	{
		CustomMinimumSize = new Vector2(64, 64);
		MouseDefaultCursorShape = CursorShape.PointingHand;
		AddThemeFontOverride("font", StyleManager.Instance.UiBoldFont);
		AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeLabelControl);
		UpdateStyle();
	}
	private void UpdateStyle()
	{
		var style = StyleManager.Instance;
		AddThemeStyleboxOverride("normal", style.MakeFlatBox(_active ? style.SurfaceActive : style.SurfaceKeycap,
			_active ? style.SignalCyan : style.BorderStruct, 2, 2, 2));
		AddThemeStyleboxOverride("hover", style.MakeFlatBox(style.SurfaceHover, style.SignalCyan, 2, 2, 2));
		AddThemeStyleboxOverride("pressed", style.MakeFlatBox(style.SurfaceActive, style.SignalCyan, 2, 2, 2));
	}
}

internal sealed partial class BoxRouteEdge : Control
{
	private readonly Control _from, _to;
	private readonly Color _color;
	private readonly Vector2[] _points = new Vector2[4];
	private int _pointCount;
	private bool _hovered;
	private readonly List<float> _crossings = new();
	internal Control From => _from;
	internal Control To => _to;
	internal BoxRouteEdge(Control from, Control to, Color color)
	{
		_from = from; _to = to; _color = color;
		MouseFilter = MouseFilterEnum.Pass;
		MouseEntered += () => { _hovered = true; QueueRedraw(); };
		MouseExited += () => { _hovered = false; QueueRedraw(); };
	}
	internal void Relayout(Vector2 size, float fromY, float toY, float laneX)
	{
		Size = size;
		var start = new Vector2(_from.Position.X + _from.Size.X, fromY);
		var end = new Vector2(_to.Position.X, toY);
		_points[0] = start;
		if (Mathf.IsEqualApprox(start.Y, end.Y)) { _points[1] = end; _pointCount = 2; }
		else
		{
			// Distinct docks and gutter lanes never share a horizontal or vertical segment.
			_points[1] = new(laneX, start.Y); _points[2] = new(laneX, end.Y); _points[3] = end;
			_pointCount = 4;
		}
		QueueRedraw();
	}
	internal void SeparateCrossings(List<BoxRouteEdge> edges)
	{
		_crossings.Clear();
		if (_pointCount == 4)
		{
			float x = _points[1].X, low = Mathf.Min(_points[1].Y, _points[2].Y), high = Mathf.Max(_points[1].Y, _points[2].Y);
			foreach (var other in edges)
			{
				if (other == this) continue;
				for (int i = 1; i < other._pointCount; i++)
				{
					var a = other._points[i - 1]; var b = other._points[i];
					if (a.Y != b.Y || a.Y <= low || a.Y >= high || x <= Mathf.Min(a.X, b.X) || x >= Mathf.Max(a.X, b.X)) continue;
					_crossings.Add(a.Y);
				}
			}
			_crossings.Sort();
		}
		QueueRedraw();
	}
	public override bool _HasPoint(Vector2 point)
	{
		foreach (float y in _crossings)
			if (Mathf.Abs(point.X - _points[1].X) <= 4 && Mathf.Abs(point.Y - y) < 5) return false;
		for (int i = 1; i < _pointCount; i++)
		{
			var a = _points[i - 1]; var b = _points[i];
			if (new Rect2(a.Min(b) - Vector2.One * 4, (a - b).Abs() + Vector2.One * 8).HasPoint(point)) return true;
		}
		return false;
	}
	public override void _Draw()
	{
		if (_pointCount == 0) return;
		float width = _hovered ? 4 : 2;
		var color = _hovered ? _color.Lightened(0.35f) : _color;
		for (int i = 1; i < _pointCount; i++)
		{
			if (i != 2 || _pointCount != 4 || _crossings.Count == 0) { DrawLine(_points[i - 1], _points[i], color, width); continue; }
			// A small bridge gap distinguishes unavoidable crossings without adding bends or joining edges.
			float x = _points[1].X, cursor = Mathf.Min(_points[1].Y, _points[2].Y), endY = Mathf.Max(_points[1].Y, _points[2].Y);
			foreach (float crossing in _crossings)
			{
				if (crossing - 5 > cursor) DrawLine(new(x, cursor), new(x, crossing - 5), color, width);
				cursor = Mathf.Max(cursor, crossing + 5);
			}
			if (cursor < endY) DrawLine(new(x, cursor), new(x, endY), color, width);
		}
		var end = _points[_pointCount - 1];
		DrawLine(end - new Vector2(5, 4), end, color, width);
		DrawLine(end - new Vector2(5, -4), end, color, width);
	}
}
