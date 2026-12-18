#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;

internal sealed partial class BoxRouteGraph : Control
{
	private static readonly PackedScene CoreNode = GD.Load<PackedScene>("res://scene/prefab/box/box_graph_node.tscn");
	private static readonly PackedScene ReferenceNode = GD.Load<PackedScene>("res://scene/prefab/box/box_graph_reference.tscn");
	private static readonly PackedScene InputNode = GD.Load<PackedScene>("res://scene/prefab/box/box_graph_input.tscn");
	private static readonly PackedScene OutputNode = GD.Load<PackedScene>("res://scene/prefab/box/box_graph_output.tscn");
	private static readonly PackedScene CoreRoute = GD.Load<PackedScene>("res://scene/prefab/box/box_route_edge.tscn");
	private static readonly PackedScene InputRoute = GD.Load<PackedScene>("res://scene/prefab/box/box_route_input.tscn");
	private static readonly PackedScene OutputRoute = GD.Load<PackedScene>("res://scene/prefab/box/box_route_output.tscn");
	private Action<string, int> _selectCore = null!;
	private Action<int> _selectPort = null!;
	private Action<string, string> _selectLink = null!;
	private readonly List<BoxRouteEdge> _edges = new();
	private readonly List<List<BoxGraphNode>> _levels = new();
	private BoxRouteEdge? _selectedLink;
	private readonly Dictionary<string, BoxGraphNode> _cores = new(StringComparer.Ordinal);
	private readonly Dictionary<string, BoxGraphNode> _references = new(StringComparer.Ordinal);
	private readonly List<(BoxGraphNode Node, int Port)> _portNodes = new();
	private Func<int, string> _portName = null!;
	private const int GraphPadding = 8;
	private const int MinimumNodeSide = 52;
	private float _nodeSide = MinimumNodeSide;
	private float _heightBudget = float.PositiveInfinity;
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
	internal void Bind(Action<string, int> selectCore, Action<int> selectPort, Action<string, string> selectLink)
	{
		_selectCore = selectCore;
		_selectPort = selectPort;
		_selectLink = selectLink;
	}

	internal int ShowRoutes(PlacedBuilding building, CompiledBoxData data, HashSet<string> directIds, int selectedPort, Func<int, string> portName)
	{
		foreach (Node child in GetChildren()) { RemoveChild(child); child.QueueFree(); }
		_levels.Clear();
		_edges.Clear();
		_cores.Clear(); _references.Clear();
		_portNodes.Clear();
		_portName = portName;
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
		// Remove DFS back edges only from the ordering, never from the displayed supply graph.
		var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
		var visiting = new HashSet<string>(StringComparer.Ordinal);
		var feedback = new HashSet<(string From, string To)>();
		var order = new List<string>(ids.Count);
		foreach (var core in data.Cores)
			if (ids.Contains(core.Id) && !ranks.ContainsKey(core.Id)) Visit(core.Id);
		int lastCoreLevel = 1;
		for (int i = order.Count - 1; i >= 0; i--)
		{
			string from = order[i];
			foreach (var link in outgoing[from])
				if (!feedback.Contains((from, link.ToCoreId)))
					ranks[link.ToCoreId] = Math.Max(ranks[link.ToCoreId], ranks[from] + 1);
			lastCoreLevel = Math.Max(lastCoreLevel, ranks[from]);
		}
		int terminalLevel = lastCoreLevel + 1;
		void Visit(string id)
		{
			ranks.Add(id, 1);
			visiting.Add(id);
			foreach (var link in outgoing[id])
			{
				if (visiting.Contains(link.ToCoreId)) feedback.Add((id, link.ToCoreId));
				else if (!ranks.ContainsKey(link.ToCoreId)) Visit(link.ToCoreId);
			}
			visiting.Remove(id);
			order.Add(id);
		}

		var inputNodes = AddPorts(inputs, true);
		var stageLabels = new Dictionary<string, string>(StringComparer.Ordinal);
		for (int i = 0; i < data.Cores.Count; i++)
		{
			var core = data.Cores[i];
			if (!ids.Contains(core.Id)) continue;
			int index = i;
			var button = AddNode(CoreNode, $"GraphCore{i}", (i + 1).ToString(), ranks[core.Id]);
			button.Pressed += () => _selectCore(core.Id, index);
			foreach (string stage in core.StageIds)
				stageLabels.Add(stage, $"{building.DeviceLocation(stage)} · {L10n.Text(building.Box!.Devices[stage].Definition.Name)}");
			InfoManager.Instance.RegisterRich(button, L10n.Format("ui.core_571eec", i + 1), CoreHoverText(building, building.ProcessingCores[i], stageLabels));
			_cores.Add(core.Id, button);
		}
		var outputNodes = AddPorts(outputs, false);
		AddEdges(data.TransportGraph.EntryRoutes, inputNodes, true);
		AddEdges(data.TransportGraph.ExitRoutes, outputNodes, false);
		foreach (var group in data.CoreLinks.Where(link => ids.Contains(link.FromCoreId) && ids.Contains(link.ToCoreId))
			.GroupBy(link => (link.FromCoreId, link.ToCoreId)))
		{
			int from = coreIndices[group.Key.FromCoreId] + 1, to = coreIndices[group.Key.ToCoreId] + 1;
			string title = L10n.Format("ui.core_core_supply", from, to);
			string items = string.Join("\n", group.Select(link => L10n.Text(ItemManager.Instance.GetInfo(link.ResourceId).Name)));
			var target = _cores[group.Key.ToCoreId];
			if (feedback.Contains((group.Key.FromCoreId, group.Key.ToCoreId)))
			{
				string id = group.Key.ToCoreId;
				if (!_references.TryGetValue(id, out target))
				{
					target = AddNode(ReferenceNode, $"GraphCoreRef{to - 1}", to.ToString(), terminalLevel);
					target.Pressed += () => _selectCore(id, to - 1);
					InfoManager.Instance.RegisterRich(target, L10n.Format("ui.core_supply_loop", to), CoreHoverText(building, building.ProcessingCores[to - 1], stageLabels));
					_references.Add(id, target);
				}
			}
			var edge = CoreRoute.Instantiate<BoxRouteEdge>();
			edge.Name = $"RouteCore{from}Core{to}";
			edge.Bind(_cores[group.Key.FromCoreId], target);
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
		_nodeSide = MinimumNodeSide;
		foreach (var level in _levels)
			foreach (var node in level)
				_nodeSide = Math.Max(_nodeSide, Math.Max(node.Inputs.Count, node.Outputs.Count) * 12 + 12);
		FitGraph();
		return ids.Count;

		Dictionary<int, Control> AddPorts(List<int> ports, bool input)
		{
			var result = new Dictionary<int, Control>();
			for (int i = 0; i < ports.Count; i++)
			{
				int port = ports[i];
				var button = AddNode(input ? InputNode : OutputNode, $"Graph{(input ? "Input" : "Output")}{port}",
					portName(port), input ? 0 : terminalLevel);
				_portNodes.Add((button, port));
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
				string title = input ? L10n.Format("ui.inlet_core", portName(group.Key.PortIndex), number) :
					L10n.Format("ui.core_outlet", number, portName(group.Key.PortIndex));
				string body = L10n.Format("ui.internal_transit_excludes_processing_and_queues", GameManager.FormatDuration(min, max)) +
					string.Join("\n", group.Select(r => L10n.Format("{0} · {1} · {2} {3} · {4}",
						L10n.Text(ItemManager.Instance.GetInfo(r.ResourceId).Name), stageLabels[r.StageId],
						L10n.Text(input ? "ui.feed_port" : "ui.discharge_port"), r.SlotIndex + 1, GameManager.FormatDuration(r.DelayTicks))).Distinct());
				var edge = (input ? InputRoute : OutputRoute).Instantiate<BoxRouteEdge>();
				edge.Name = $"Route{(input ? "Input" : "Output")}{group.Key.PortIndex}Core{number}";
				edge.Bind(input ? port : core, input ? core : port);
				AddEdge(edge, title, body);
			}
		}
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		foreach (var (node, port) in _portNodes) node.Caption = _portName(port);
	}

	private static string CoreHoverText(PlacedBuilding building, ProcessingCore core, Dictionary<string, string> stageLabels)
	{
		var text = new StringBuilder(L10n.Text("ui.input_4e4cde"));
		AppendItems(core.EntryRoutes, input: true);
		if (core.HasInternalSupply) text.Append(L10n.Text("ui.internal_supply_1c7a69"));
		text.Append('\n').Append(L10n.Text("ui.production_839e8b"));
		AppendItems(core.ExitRoutes, input: false);
		foreach (var (id, stage) in core.Stages)
		{
			text.Append('\n').Append(stageLabels[id].Replace("[", "[lb]"));
			if (stage.Definition.RequiresRecipeSelection)
			{
				var recipe = stage.Recipes[0].Recipe;
				text.Append("  ");
				AppendAmounts(recipe.Inputs);
				text.Append(" → ");
				AppendAmounts(recipe.Outputs);
			}
			else if (stage.Definition.Kind is BuildingKind.Market or BuildingKind.ResearchLab)
			{
				text.Append(" → ");
				AppendIcon(stage.Definition.Kind == BuildingKind.Market ? RecipeManager.FundsId : RecipeManager.ResearchDataId);
			}
		}
		return text.ToString();

		void AppendItems(IReadOnlyList<CoreBoundaryRoute> routes, bool input)
		{
			int start = text.Length;
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var route in routes)
			{
				if (!(input ? building.IsInputPortActive(route.PortIndex) : building.IsOutputPortActive(route.PortIndex)) || !seen.Add(route.ResourceId)) continue;
				if (text.Length > start) text.Append(' ');
				AppendIcon(route.ResourceId);
			}
			if (text.Length == start) text.Append(L10n.Text("ui.none"));
		}

		void AppendAmounts(IReadOnlyList<ResourceAmount> amounts)
		{
			for (int i = 0; i < amounts.Count; i++)
			{
				if (i > 0) text.Append(" + ");
				var amount = amounts[i];
				if (string.IsNullOrEmpty(amount.ResourceId)) text.Append(RecipeInfo.WildcardName(amount));
				else AppendIcon(amount.ResourceId);
				if (amount.Amount != 1)
				{
					text.Append(" ×");
					if (amount.ResourceId == RecipeManager.ResearchDataId) text.Append(((Credits)amount.Amount).ToString());
					else text.Append(amount.Amount);
				}
			}
		}

		void AppendIcon(string id)
		{
			string path = id switch
			{
				RecipeManager.FundsId => "res://assets/funds.svg",
				RecipeManager.ResearchDataId => "res://assets/research_data.svg",
				_ => ItemManager.Instance.GetIcon(id).ResourcePath
			};
			text.Append("[img=24x24]").Append(path).Append("[/img]");
		}
	}

	private void AddEdge(BoxRouteEdge edge, string title, string body)
	{
		AddChild(edge);
		MoveChild(edge, 0);
		InfoManager.Instance.Register(edge, title, body);
		_edges.Add(edge);
		((BoxGraphNode)edge.From).Outputs.Add(edge);
		((BoxGraphNode)edge.To).Inputs.Add(edge);
	}

	private BoxGraphNode AddNode(PackedScene template, string name, string caption, int level)
	{
		while (_levels.Count <= level) _levels.Add(new());
		var button = template.Instantiate<BoxGraphNode>();
		button.Name = name;
		button.Caption = caption;
		AddChild(button);
		_levels[level].Add(button);
		return button;
	}

	private void FitGraph()
	{
		if (_levels.Count == 0) return;
		// Overflow a level into more columns, never onto another vertical scroll axis.
		// Leave headroom for long routes to cross intervening columns above the nodes.
		float budget = _heightBudget;
		float reserve = Mathf.Min(_edges.Count * 9, budget * 0.25f);
		int capacity = float.IsPositiveInfinity(budget) ? int.MaxValue :
			Math.Max(1, Mathf.FloorToInt((budget - reserve - 2 * GraphPadding + 12) / (_nodeSide + 12)));
		int columns = 0, rows = 1;
		foreach (var level in _levels)
		{
			for (int i = 0; i < level.Count; i++)
			{
				level[i].Column = columns + i / capacity;
				level[i].Row = i % capacity;
			}
			if (level.Count != 0) columns += 1 + (level.Count - 1) / capacity;
			rows = Math.Max(rows, Math.Min(level.Count, capacity));
		}
		var laneCounts = new int[columns];
		int bypasses = 0;
		foreach (var edge in _edges)
		{
			int after = ((BoxGraphNode)edge.From).Column, before = ((BoxGraphNode)edge.To).Column - 1;
			laneCounts[after]++;
			if (before != after) { laneCounts[before]++; bypasses++; }
		}
		var x = new float[columns];
		x[0] = GraphPadding;
		for (int i = 1; i < columns; i++)
			x[i] = x[i - 1] + _nodeSide + Math.Max(36, (laneCounts[i - 1] + 1) * 10);
		float band = Mathf.Min(bypasses * 9, reserve);
		float pad = Mathf.Min(GraphPadding, budget * 0.05f);
		float nodeHeight = Mathf.Min(_nodeSide, (budget - band - 2 * pad - (rows - 1) * 12) / rows);
		float contentHeight = rows * nodeHeight + (rows - 1) * 12;
		var size = new Vector2(x[^1] + _nodeSide + GraphPadding, contentHeight + band + 2 * pad);
		foreach (var level in _levels)
			for (int i = 0; i < level.Count; i++)
			{
				var node = level[i];
				int inColumn = Math.Min(capacity, level.Count - (i - node.Row));
				node.Size = new(_nodeSide, nodeHeight);
				node.Position = new(x[node.Column], pad + band + (rows - inColumn) * (nodeHeight + 12) / 2 + node.Row * (nodeHeight + 12));
			}
		foreach (var level in _levels)
			foreach (var node in level)
			{
				node.Inputs.Sort((a, b) => a.From.Position.Y.CompareTo(b.From.Position.Y));
				node.Outputs.Sort((a, b) => a.To.Position.Y.CompareTo(b.To.Position.Y));
				for (int i = 0; i < node.Inputs.Count; i++)
					node.Inputs[i].ToDock = node.Position.Y + nodeHeight * (i + 1) / (node.Inputs.Count + 1);
				for (int i = 0; i < node.Outputs.Count; i++)
					node.Outputs[i].FromDock = node.Position.Y + nodeHeight * (i + 1) / (node.Outputs.Count + 1);
			}
		Array.Clear(laneCounts);
		int track = 0;
		foreach (var edge in _edges)
		{
			int after = ((BoxGraphNode)edge.From).Column, before = ((BoxGraphNode)edge.To).Column - 1;
			float first = NextLane(after);
			edge.Relayout(size, first, after == before ? first : NextLane(before),
				after == before ? null : pad + band * track++ / bypasses);
		}
		foreach (var edge in _edges) edge.SeparateCrossings(_edges);
		CustomMinimumSize = size;
		QueueRedraw();

		float NextLane(int column) => x[column] + _nodeSide + 10 * ++laneCounts[column];
	}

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
		foreach (var (key, button) in _references) button.Active = key == id;
	}

}
