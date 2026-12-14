#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

// The graph uses compiled boundary routes and core links, never proximity or current cargo.
internal sealed partial class BoxPortInspector : VBoxContainer
{
	private const int SpriteSide = 80;
	private const int PortSide = 28;
	private const int PortGap = 6;
	private readonly PlacedBuilding _building;
	private readonly CompiledBoxData _compiled;
	private readonly BlueprintActionButton[] _ports;
	private readonly Label _hint;
	private readonly BoxRouteGraph _graph;
	private readonly Label _linkDetails;
	private readonly ScrollContainer _graphScroll;
	private readonly InspectorSubPanel _sidePanel;
	private float _pageWidth;
	internal ProductionStockView Production { get; }
	private int _selectedPort = -1;
	private readonly int[] _portModes;
	private readonly Label _coreHeading;

	internal BoxPortInspector(PlacedBuilding building, Action<ItemInfo, StockLocation> sellRequested, InspectorSubPanel sidePanel)
	{
		Name = "BoxPortInspector";
		_building = building;
		_sidePanel = sidePanel;
		_compiled = building.CompiledBox!;
		AddThemeConstantOverride("separation", 8);
		var style = StyleManager.Instance;
		AddChild(style.ApplyLabelStyle(new Label { Text = "蓝图端口" }, style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		var selector = new Control { Name = "BoxPortSelector",
			CustomMinimumSize = new Vector2(280, SpriteSide + 2 * (PortGap + PortSide + 4)), MouseFilter = MouseFilterEnum.Ignore };
		var frame = new ChamferPanelContainer { Cut = 6, AllCorners = true, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(frame);
		frame.AddChild(selector);
		var sprite = new MachineThumbControl { Name = "BoxSprite", Size = Vector2.One * SpriteSide };
		sprite.Configure(building.Kind, building.Rotation, building.Definition.Variant, building.Mirrored);
		selector.AddChild(sprite);
		_ports = new BlueprintActionButton[building.InputPorts.Count];
		_portModes = new int[_ports.Length];
		Array.Fill(_portModes, -1);
		for (int i = 0; i < _ports.Length; i++)
		{
			int port = i;
			var button = _ports[i] = new BlueprintActionButton { Name = $"BoxPort{i}", SquareStyle = true, Size = Vector2.One * PortSide };
			var arrows = new Node2D { Name = "Arrows", Position = Vector2.One * (PortSide * 0.5f) };
			arrows.Draw += () => DrawPortArrows(arrows, (Vector2)_building.InputPorts[port].Facing, _portModes[port]);
			button.AddChild(arrows);
			button.Pressed += () => SelectPort(port);
			selector.AddChild(button);
		}
		selector.Resized += () => LayoutSelector(selector, sprite);
		selector.Ready += () => LayoutSelector(selector, sprite);
		_hint = Caption("选择有效出入口，查看连接的加工核心");
		AddChild(_hint);
		_graphScroll = new ScrollContainer { Name = "BoxGraphScroll",
			VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
			MouseForcePassScrollEvents = false };
		_sidePanel.AddPage(_graphScroll, "端口连接图");
		_graph = new BoxRouteGraph(SelectCore, SelectPort, SelectLink) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_graphScroll.AddChild(_graph);
		_linkDetails = Caption("");
		_linkDetails.Name = "SelectedCoreLinkDetails";
		_linkDetails.Hide();
		AddChild(_linkDetails);
		_coreHeading = style.ApplyLabelStyle(Caption(""), style.UiBoldFont, style.SizeLabelControl, style.InkPrimary);
		_coreHeading.Name = "SelectedCoreHeading";
		_coreHeading.Hide();
		AddChild(_coreHeading);
		Production = new ProductionStockView(building, sellRequested, graphSelection: true) { Visible = false };
		AddChild(Production);
		Refresh();
		if (building.BlueprintLocked) _hint.Text = "蓝图包含未解锁科技，端口暂不可用";
		else if (building.PendingPurchase) _hint.Text = "待购建筑，购买完成后可查看有效端口";
	}

	private static Label Caption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill,
		MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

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
			float offset = ((slot + 0.5f) / level - 0.5f) * SpriteSide;
			var alongSide = port.Facing.X == 0 ? Vector2.Right : Vector2.Down;
			var position = center + facing * (SpriteSide * 0.5f + PortGap + PortSide * 0.5f) + alongSide * offset;
			_ports[i].Position = position - Vector2.One * (PortSide * 0.5f);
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
			_ports[i].AccessibilityName = _ports[i].TooltipText =
				$"{PortName(i)} · {(mode == 0 ? "未连接" : input && output ? "入口 / 出口" : input ? "入口" : "出口")}";
		}
		if (_selectedPort >= 0 && _ports[_selectedPort].Disabled)
		{
			_ports[_selectedPort].Accent = BlueprintActionButton.AccentKind.Neutral;
			_selectedPort = -1;
			_sidePanel.ShowPage(_graphScroll, false);
			_linkDetails.Hide();
			Production.Hide();
			_coreHeading.Hide();
			_hint.Text = "选择有效出入口，查看连接的加工核心";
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
		_hint.Text = ids.Count == 0 ? $"{PortName(port)}：无连接的加工核心（物流直通或缓存端口）" :
			$"{PortName(port)} · {(input && output ? "双向端口" : input ? "输入物品送往" : "输出物品来自")} · 直接连接 {ids.Count} 个核心" +
			(networkCount > ids.Count ? $" · 供料网络共 {networkCount} 个核心" : "");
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
		_coreHeading.Text = $"核心 {index + 1} · 生产状态";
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

internal sealed partial class BoxRouteGraph : Control
{
	private readonly Action<string, int> _selectCore;
	private readonly Action<int> _selectPort;
	private readonly Action<string, string> _selectLink;
	private readonly List<BoxRouteEdge>[] _lanes = { new(), new() };
	private readonly List<BoxRouteEdge> _edges = new();
	private readonly Dictionary<(Control Node, bool Right), List<(BoxRouteEdge Edge, bool From)>> _docks = new();
	private BoxRouteEdge? _selectedLink;
	private readonly Dictionary<string, BoxGraphNode> _cores = new(StringComparer.Ordinal);
	private readonly List<(Control Node, int Column, int Row, int Count)> _nodes = new();
	private const int GraphPadding = 8;
	private const int MinimumNodeSide = 52;
	private float _nodeSide = MinimumNodeSide;
	private readonly float[] _gutters = { 38, 38 };
	private float _naturalHeight;
	private float _heightBudget = float.PositiveInfinity;
	private bool _singleRow;
	internal float HeightBudget
	{
		get => _heightBudget;
		set
		{
			float height = Mathf.Max(1, Mathf.Floor(value));
			if (_heightBudget == height) return;
			_heightBudget = height;
			FitGraph();
		}
	}
	internal BoxRouteGraph(Action<string, int> selectCore, Action<int> selectPort, Action<string, string> selectLink)
	{
		Name = "BoxRouteGraph";
		_selectCore = selectCore;
		_selectPort = selectPort;
		_selectLink = selectLink;
		CustomMinimumSize = new Vector2(248, 144);
		Resized += LayoutNodes;
	}

	internal int ShowRoutes(PlacedBuilding building, CompiledBoxData data, HashSet<string> directIds, int selectedPort, Func<int, string> portName)
	{
		foreach (Node child in GetChildren()) { RemoveChild(child); child.QueueFree(); }
		foreach (var lanes in _lanes) lanes.Clear();
		_edges.Clear();
		_docks.Clear(); _cores.Clear(); _nodes.Clear();
		_selectedLink = null;
		// Find both suppliers and consumers of the selected cores, without changing the
		// direction of the links drawn between them or inferring any boundary routes.
		var ids = new HashSet<string>(directIds, StringComparer.Ordinal);
		var pending = new Queue<string>(directIds);
		var incoming = data.CoreLinks.ToLookup(link => link.ToCoreId, StringComparer.Ordinal);
		var outgoing = data.CoreLinks.ToLookup(link => link.FromCoreId, StringComparer.Ordinal);
		while (pending.TryDequeue(out var id))
		{
			foreach (var link in incoming[id])
				if (ids.Add(link.FromCoreId)) pending.Enqueue(link.FromCoreId);
			foreach (var link in outgoing[id])
				if (ids.Add(link.ToCoreId)) pending.Enqueue(link.ToCoreId);
		}
		var coreIndices = new Dictionary<string, int>(data.Cores.Count, StringComparer.Ordinal);
		for (int i = 0; i < data.Cores.Count; i++) coreIndices.Add(data.Cores[i].Id, i);
		var inputs = data.TransportGraph.EntryRoutes.Where(r => ids.Contains(r.CoreId) && building.IsInputPortActive(r.PortIndex)).Select(r => r.PortIndex).Distinct().ToList();
		var outputs = data.TransportGraph.ExitRoutes.Where(r => ids.Contains(r.CoreId) && building.IsOutputPortActive(r.PortIndex)).Select(r => r.PortIndex).Distinct().ToList();
		if (building.IsInputPortActive(selectedPort) && !inputs.Contains(selectedPort)) inputs.Add(selectedPort);
		if (building.IsOutputPortActive(selectedPort) && !outputs.Contains(selectedPort)) outputs.Add(selectedPort);
		// Order boundary nodes by their connected cores to avoid unnecessary crossings.
		inputs.Sort((a, b) => ComparePorts(a, b, true));
		outputs.Sort((a, b) => ComparePorts(a, b, false));
		int ComparePorts(int a, int b, bool input)
		{
			int order = CoreOrder(a, input).CompareTo(CoreOrder(b, input));
			return order == 0 ? a.CompareTo(b) : order;
		}
		double CoreOrder(int port, bool input)
		{
			var routes = data.TransportGraph.RoutesForPort(port, input).Where(r => ids.Contains(r.CoreId));
			return routes.Select(r => coreIndices[r.CoreId]).DefaultIfEmpty(int.MaxValue).Average();
		}
		var inputNodes = AddPorts(inputs, true);
		int row = 0;
		for (int i = 0; i < data.Cores.Count; i++)
		{
			var core = data.Cores[i];
			if (!ids.Contains(core.Id)) continue;
			int index = i;
			var button = AddNode($"GraphCore{i}", "核心", (i + 1).ToString(), 1, row++, ids.Count);
			button.Pressed += () => _selectCore(core.Id, index);
			InfoManager.Instance.Register(button, $"核心 {i + 1}", string.Join("\n", core.StageIds));
			_cores.Add(core.Id, button);
		}
		var outputNodes = AddPorts(outputs, false);
		AddEdges(data.TransportGraph.EntryRoutes, inputNodes, true);
		AddEdges(data.TransportGraph.ExitRoutes, outputNodes, false);
		foreach (var group in data.CoreLinks.Where(link => ids.Contains(link.FromCoreId) && ids.Contains(link.ToCoreId))
			.GroupBy(link => (link.FromCoreId, link.ToCoreId)))
		{
			int from = coreIndices[group.Key.FromCoreId] + 1, to = coreIndices[group.Key.ToCoreId] + 1;
			string title = $"核心 {from} → 核心 {to} · 供料";
			string items = string.Join("\n", group.Select(link => ItemManager.Instance.GetInfo(link.ResourceId).Name));
			var edge = new BoxRouteEdge(_cores[group.Key.FromCoreId], _cores[group.Key.ToCoreId],
				StyleManager.Instance.SignalCoral, gutter: 1, endsOnRight: true)
			{ Name = $"RouteCore{from}Core{to}", MouseDefaultCursorShape = CursorShape.PointingHand };
			edge.GuiInput += input =>
			{
				if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
				edge.AcceptEvent();
				SelectCore(null);
				_selectedLink = edge;
				edge.Active = true;
				_selectLink(title, items);
			};
			AddEdge(edge, title, items);
		}
		int maxDegree = _docks.Values.Select(docks => docks.Count).DefaultIfEmpty(0).Max();
		_nodeSide = Math.Max(MinimumNodeSide, maxDegree * 16 + 16);
		for (int i = 0; i < _lanes.Length; i++) _gutters[i] = Math.Max(38, (_lanes[i].Count + 1) * 12);
		_naturalHeight = Math.Max(ids.Count, Math.Max(inputs.Count, outputs.Count)) * (_nodeSide + 16) + 20;
		FitGraph();
		return ids.Count;

		Dictionary<int, Control> AddPorts(List<int> ports, bool input)
		{
			var result = new Dictionary<int, Control>();
			for (int i = 0; i < ports.Count; i++)
			{
				int port = ports[i];
				var button = AddNode($"Graph{(input ? "Input" : "Output")}{port}", input ? "入口" : "出口", portName(port), input ? 0 : 2, i, ports.Count);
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
				int number = coreIndices[group.Key.CoreId] + 1;
				int min = group.Min(r => r.DelayTicks), max = group.Max(r => r.DelayTicks);
				string delay = min == max ? $"{min} 刻" : $"{min}–{max} 刻";
				string title = input ? $"入口 {portName(group.Key.PortIndex)} → 核心 {number} · 输入延迟" :
					$"核心 {number} → 出口 {portName(group.Key.PortIndex)} · 输出延迟";
				string body = $"运输时间：{delay}（每秒 {BuildingManager.TicksPerSecond} 刻）\n" +
					string.Join("\n", group.Select(r => $"{ItemManager.Instance.GetInfo(r.ResourceId).Name}：{r.DelayTicks} 刻 · {r.StageId} 槽 {r.SlotIndex + 1}").Distinct()) +
					"\n仅计盒内运输，不含加工、排队和盒外运输。";
				var edge = new BoxRouteEdge(input ? port : core, input ? core : port,
					input ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan, gutter: input ? 0 : 1)
				{ Name = $"Route{(input ? "Input" : "Output")}{group.Key.PortIndex}Core{number}" };
				AddEdge(edge, title, body);
			}
		}
	}

	private void AddEdge(BoxRouteEdge edge, string title, string body)
	{
		AddChild(edge);
		MoveChild(edge, 0);
		InfoManager.Instance.Register(edge, title, body);
		_edges.Add(edge);
		_lanes[edge.Gutter].Add(edge);
		AddDock(edge.From, right: true, from: true);
		AddDock(edge.To, right: edge.EndsOnRight, from: false);

		void AddDock(Control node, bool right, bool from)
		{
			if (!_docks.TryGetValue((node, right), out var docks)) _docks.Add((node, right), docks = new());
			docks.Add((edge, from));
		}
	}

	private BoxGraphNode AddNode(string name, string category, string caption, int column, int row, int count)
	{
		var style = StyleManager.Instance;
		var button = new BoxGraphNode
		{
			Name = name, Category = category, Caption = caption,
			Signal = column == 0 ? style.SignalAmber : column == 2 ? style.SignalCyan : style.InkSecondary
		};
		AddChild(button);
		_nodes.Add((button, column, row, count));
		return button;
	}

	private void FitGraph()
	{
		_singleRow = _naturalHeight > _heightBudget;
		if (_singleRow)
		{
			float width = GraphPadding;
			foreach (var (node, _, _, _) in _nodes) width += RowNodeWidth(node) + GraphPadding;
			CustomMinimumSize = new Vector2(width, Mathf.Min(_heightBudget,
				MinimumNodeSide + 2 * GraphPadding + (_edges.Count + 1) * 12));
		}
		else
		{
			CustomMinimumSize = new Vector2(_nodeSide * 3 + _gutters[0] + _gutters[1] + GraphPadding * 2,
				Mathf.Min(_heightBudget, Mathf.Max(144, _naturalHeight)));
		}
		LayoutNodes();
	}

	private float RowNodeWidth(Control node)
	{
		int count = 0;
		if (_docks.TryGetValue((node, false), out var left)) count += left.Count;
		if (_docks.TryGetValue((node, true), out var right)) count += right.Count;
		return Math.Max(MinimumNodeSide, count * 16);
	}

	// Put overflow on the horizontal scroll axis. Every edge keeps its own dock on
	// the bottom of each node, even when many tracks must share the available height.
	private void LayoutSingleRow()
	{
		float height = CustomMinimumSize.Y;
		float top = Mathf.Min(GraphPadding, height / 12);
		float nodeHeight = Mathf.Min(MinimumNodeSide, height * 0.6f);
		float x = GraphPadding + (Mathf.Max(Size.X, CustomMinimumSize.X) - CustomMinimumSize.X) / 2;
		foreach (var (node, _, _, _) in _nodes)
		{
			float width = RowNodeWidth(node);
			node.Size = new Vector2(width, nodeHeight);
			node.Position = new Vector2(x, top);
			_docks.TryGetValue((node, false), out var left);
			_docks.TryGetValue((node, true), out var right);
			int count = (left?.Count ?? 0) + (right?.Count ?? 0);
			float dock = x + (width - (count - 1) * 16) / 2;
			PlaceDocks(left, ref dock);
			PlaceDocks(right, ref dock);
			x += width + GraphPadding;
		}
		var size = Size.Max(CustomMinimumSize);
		float bottom = top + nodeHeight;
		float trackStart = bottom + Mathf.Min(12, (height - top - bottom) / 2);
		for (int i = 0; i < _edges.Count; i++)
		{
			var edge = _edges[i];
			float track = trackStart + (height - top - trackStart) * (i + 1) / (_edges.Count + 1);
			edge.Relayout(size, new(bottom, edge.FromDock), new(bottom, edge.ToDock), track, transpose: true);
		}
		foreach (var edge in _edges) edge.SeparateCrossings(_edges);

		static void PlaceDocks(List<(BoxRouteEdge Edge, bool From)>? docks, ref float position)
		{
			if (docks == null) return;
			foreach (var (edge, from) in docks)
			{
				if (from) edge.FromDock = position;
				else edge.ToDock = position;
				position += 16;
			}
		}
	}

	private void LayoutNodes()
	{
		if (_singleRow) { LayoutSingleRow(); QueueRedraw(); return; }
		foreach (var (node, column, row, count) in _nodes)
		{
			node.Size = Vector2.One * _nodeSide;
			node.Position = new Vector2(ColumnX(column), Mathf.Round(10 + (row + 0.5f) * (CustomMinimumSize.Y - 20) / count - _nodeSide / 2));
		}
		// Offset opposite sides of each gutter by half a dock interval. Together with
		// distinct docks on each node this keeps horizontal segments from sharing a lane.
		foreach (var ((node, right), docks) in _docks)
		{
			docks.Sort((a, b) => OtherY(a).CompareTo(OtherY(b)));
			float center = node.Position.Y + node.Size.Y / 2;
			float phase = CustomMinimumSize.Y / 2 % 16 + (right ? 0 : 8);
			float first = Mathf.Round((center - (docks.Count - 1) * 8 - phase) / 16) * 16 + phase;
			for (int i = 0; i < docks.Count; i++)
			{
				var (edge, from) = docks[i];
				if (from) edge.FromDock = first + i * 16;
				else edge.ToDock = first + i * 16;
			}
		}
		var size = Size.Max(CustomMinimumSize);
		for (int gutter = 0; gutter < _lanes.Length; gutter++)
		{
			var lanes = _lanes[gutter];
			lanes.Sort((a, b) => a.FromDock.CompareTo(b.FromDock));
			for (int i = 0; i < lanes.Count; i++)
			{
				var edge = lanes[i];
				bool straight = !edge.EndsOnRight && _docks[(edge.To, false)].Count == 1 &&
					edge.FromDock >= edge.To.Position.Y + 8 && edge.FromDock <= edge.To.Position.Y + _nodeSide - 8;
				float laneX = Mathf.Round(ColumnX(gutter) + _nodeSide + (i + 1) * _gutters[gutter] / (lanes.Count + 1));
				var start = new Vector2(edge.From.Position.X + edge.From.Size.X, edge.FromDock);
				var end = new Vector2(edge.To.Position.X + (edge.EndsOnRight ? edge.To.Size.X : 0), straight ? edge.FromDock : edge.ToDock);
				edge.Relayout(size, start, end, laneX, transpose: false);
			}
			foreach (var edge in lanes) edge.SeparateCrossings(lanes);
		}
		QueueRedraw();

		static float OtherY((BoxRouteEdge Edge, bool From) dock) => (dock.From ? dock.Edge.To : dock.Edge.From).Position.Y;
	}

	private float ColumnX(int column) => Mathf.Round((Mathf.Max(Size.X, CustomMinimumSize.X) - CustomMinimumSize.X) * 0.5f)
		+ GraphPadding + column * _nodeSide + (column > 0 ? _gutters[0] : 0) + (column > 1 ? _gutters[1] : 0);

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		style.DrawRecessedWell(this, new Rect2(Vector2.Zero, Size));
		var grid = new Color(style.BoardGridLine, 0.4f);
		for (int x = 16; x < Size.X - 2; x += 16) DrawLine(new(x, 3), new(x, Size.Y - 2), grid);
		for (int y = 16; y < Size.Y - 2; y += 16) DrawLine(new(2, y), new(Size.X - 2, y), grid);
	}

	internal void SelectCore(string? id)
	{
		if (_selectedLink is { } edge) edge.Active = false;
		_selectedLink = null;
		foreach (var (key, button) in _cores) button.Active = key == id;
	}

}

internal sealed partial class BoxGraphNode : BaseButton
{
	private bool _active;
	internal string Category { get; init; } = "";
	internal string Caption { get; init; } = "";
	internal Color Signal { get; init; }
	internal bool Active { get => _active; set { if (_active == value) return; _active = value; QueueRedraw(); } }

	public override void _Ready()
	{
		MouseDefaultCursorShape = CursorShape.PointingHand;
		FocusMode = FocusModeEnum.All;
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		FocusEntered += QueueRedraw;
		FocusExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, Size);
		bool highlighted = Active || HasFocus() || IsHovered();
		style.DrawKeycap(this, rect.Grow(-1), Active ? style.SurfaceActive : IsHovered() ? style.SurfaceHover : style.SurfaceKeycap,
			highlighted ? style.SignalCyan : style.BorderStruct, style.BevelLight, style.BevelDark, topRightCut: 0f, pressed: IsPressed());
		DrawRect(new Rect2(7, Size.Y - 8, Size.X - 14, 2), Signal);
		int fontSize = style.SizeLabelControl;
		float baseline = Mathf.Round((Size.Y + style.UiBoldFont.GetAscent(fontSize) - style.UiBoldFont.GetDescent(fontSize)) * 0.5f);
		DrawString(style.UiFont, new Vector2(0, baseline - 7), Category, HorizontalAlignment.Center, Size.X, style.SizeBodyMeta, style.InkSecondary);
		DrawString(style.UiBoldFont, new Vector2(0, baseline + 9), Caption, HorizontalAlignment.Center, Size.X, fontSize, style.InkPrimary);
	}
}

internal sealed partial class BoxRouteEdge : Control
{
	private readonly Control _from, _to;
	private readonly Color _color;
	private readonly Vector2[] _points = new Vector2[4];
	private int _pointCount;
	private bool _hovered;
	private bool _active;
	private readonly List<float> _crossings = new();
	internal Control From => _from;
	internal Control To => _to;
	internal int Gutter { get; }
	internal bool EndsOnRight { get; }
	internal float FromDock { get; set; }
	internal float ToDock { get; set; }
	private bool _transposed;
	internal bool Active { set { _active = value; QueueRedraw(); } }
	internal BoxRouteEdge(Control from, Control to, Color color, int gutter, bool endsOnRight = false)
	{
		_from = from; _to = to; _color = color;
		Gutter = gutter;
		EndsOnRight = endsOnRight;
		MouseFilter = MouseFilterEnum.Pass;
		MouseEntered += () => { _hovered = true; QueueRedraw(); };
		MouseExited += () => { _hovered = false; QueueRedraw(); };
	}
	internal void Relayout(Vector2 size, Vector2 start, Vector2 end, float laneX, bool transpose)
	{
		Size = size;
		_transposed = transpose;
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
		if (_transposed) point = new Vector2(point.Y, point.X);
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
		if (_transposed) DrawSetTransformMatrix(new Transform2D(Vector2.Down, Vector2.Right, Vector2.Zero));
		float width = _hovered || _active ? 4 : 2;
		var color = _hovered || _active ? _color.Lightened(0.35f) : _color;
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
		var start = _points[0];
		DrawRect(new Rect2(start - new Vector2(1, 2), new Vector2(4, 4)), color);
		float arrowX = (_transposed || EndsOnRight) ? 5 : -5;
		DrawLine(end + new Vector2(arrowX, -4), end, color, width);
		DrawLine(end + new Vector2(arrowX, 4), end, color, width);
	}
}
