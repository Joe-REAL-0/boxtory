#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
	private int _coreIndex = -1;
	private int _selectedPort = -1;
	private readonly int[] _portModes;
	private readonly Label _coreHeading;

	internal BoxPortInspector(PlacedBuilding building, ItemInfo.StockInteraction? interact, InspectorSubPanel sidePanel)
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
		Production = new ProductionStockView(building, interact, graphSelection: true) { Visible = false };
		AddChild(Production);
		Refresh();
		if (building.BlueprintLocked) _hint.Text = "蓝图包含未解锁科技，端口暂不可用";
		else if (building.PendingPurchase) _hint.Text = "待购建筑，购买完成后可查看有效端口";
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion()) return;
		Array.Fill(_portModes, -1);
		RefreshPorts(false);
		if (_selectedPort < 0) return;
		int core = Production.Visible ? _coreIndex : -1;
		string? link = _graph.SelectedLinkName;
		DisplayPort(_selectedPort, false);
		if (core >= 0) SelectCore(_compiled.Cores[core].Id, core);
		else if (link != null) _graph.RestoreLink(link);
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

	internal void Refresh() => RefreshPorts(true);

	private void RefreshPorts(bool updateSelection)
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
				$"{PortName(i)} · {(mode == 0 ? L10n.Text("未连接") : input && output ? L10n.Text("入口 / 出口") : input ? L10n.Text("入口") : L10n.Text("出口"))}";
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
		else if (changed && _selectedPort >= 0 && updateSelection) SelectPort(_selectedPort);
	}

	private void SelectPort(int port) => DisplayPort(port, true);

	private void DisplayPort(int port, bool activatePage)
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
			if (activatePage)
			{
				_sidePanel.ShowPage(_graphScroll, true);
				_graphScroll.ScrollHorizontal = 0;
			}
		}
		else _sidePanel.ShowPage(_graphScroll, false);
		_hint.Text = ids.Count == 0 ? L10n.Format("{0}：物品直通或暂存，不直接连接加工核心", PortName(port)) :
			L10n.Format("{0} · {1} · 直接连接 {2} 个核心", PortName(port), (input && output ? L10n.Text("双向端口") : input ? L10n.Text("入口") : L10n.Text("出口")), ids.Count) +
			(networkCount > ids.Count ? L10n.Format(" · 整条产线共 {0} 个核心", networkCount) : "");
		Production.Hide();
		_linkDetails.Hide();
		_coreHeading.Hide();
	}

	private void SelectCore(string id, int index)
	{
		_coreIndex = index;
		_graph.SelectCore(id);
		_linkDetails.Hide();
		Production.SelectCore(id);
		Production.Show();
		_coreHeading.Text = L10n.Format("核心 {0} · 生产状态", index + 1);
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
	private readonly List<BoxRouteEdge> _edges = new();
	private readonly List<List<BoxGraphNode>> _levels = new();
	private BoxRouteEdge? _selectedLink;
	internal string? SelectedLinkName => _selectedLink?.Name.ToString();
	internal void RestoreLink(string name)
	{
		if (GetNodeOrNull<BoxRouteEdge>(name) is { } edge) edge.SelectLink?.Invoke();
	}
	private readonly Dictionary<string, BoxGraphNode> _cores = new(StringComparer.Ordinal);
	private readonly Dictionary<string, BoxGraphNode> _references = new(StringComparer.Ordinal);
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
	internal BoxRouteGraph(Action<string, int> selectCore, Action<int> selectPort, Action<string, string> selectLink)
	{
		Name = "BoxRouteGraph";
		_selectCore = selectCore;
		_selectPort = selectPort;
		_selectLink = selectLink;
		CustomMinimumSize = new Vector2(248, 144);
	}

	internal int ShowRoutes(PlacedBuilding building, CompiledBoxData data, HashSet<string> directIds, int selectedPort, Func<int, string> portName)
	{
		foreach (Node child in GetChildren()) { RemoveChild(child); child.QueueFree(); }
		_levels.Clear();
		_edges.Clear();
		_cores.Clear(); _references.Clear();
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
			var button = AddNode($"GraphCore{i}", "核心", (i + 1).ToString(), ranks[core.Id], StyleManager.Instance.InkSecondary);
			button.Pressed += () => _selectCore(core.Id, index);
			foreach (string stage in core.StageIds)
				stageLabels.Add(stage, $"{building.DeviceLocation(stage)} · {building.Box!.Devices[stage].Definition.Name}");
			InfoManager.Instance.RegisterRich(button, L10n.Format("核心 {0}", i + 1), CoreHoverText(building, building.ProcessingCores[i], stageLabels));
			_cores.Add(core.Id, button);
		}
		var outputNodes = AddPorts(outputs, false);
		AddEdges(data.TransportGraph.EntryRoutes, inputNodes, true);
		AddEdges(data.TransportGraph.ExitRoutes, outputNodes, false);
		foreach (var group in data.CoreLinks.Where(link => ids.Contains(link.FromCoreId) && ids.Contains(link.ToCoreId))
			.GroupBy(link => (link.FromCoreId, link.ToCoreId)))
		{
			int from = coreIndices[group.Key.FromCoreId] + 1, to = coreIndices[group.Key.ToCoreId] + 1;
			string title = L10n.Format("核心 {0} → 核心 {1} · 供料", from, to);
			string items = string.Join("\n", group.Select(link => L10n.Text(ItemManager.Instance.GetInfo(link.ResourceId).Name)));
			var target = _cores[group.Key.ToCoreId];
			if (feedback.Contains((group.Key.FromCoreId, group.Key.ToCoreId)))
			{
				string id = group.Key.ToCoreId;
				if (!_references.TryGetValue(id, out target))
				{
					target = AddNode($"GraphCoreRef{to - 1}", "回到核心", to.ToString(), terminalLevel, StyleManager.Instance.InkSecondary);
					target.Pressed += () => _selectCore(id, to - 1);
					InfoManager.Instance.RegisterRich(target, L10n.Format("核心 {0} · 循环供料", to), CoreHoverText(building, building.ProcessingCores[to - 1], stageLabels));
					_references.Add(id, target);
				}
			}
			var edge = new BoxRouteEdge(_cores[group.Key.FromCoreId], target, StyleManager.Instance.SignalCoral)
			{ Name = $"RouteCore{from}Core{to}", MouseDefaultCursorShape = CursorShape.PointingHand };
			edge.SelectLink = () =>
			{
				SelectCore(null);
				_selectedLink = edge;
				edge.Active = true;
				_selectLink(title, items);
			};
			edge.GuiInput += input =>
			{
				if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
				edge.AcceptEvent();
				edge.SelectLink();
			};
			AddEdge(edge, title, items);
		}
		_nodeSide = MinimumNodeSide;
		foreach (var level in _levels)
			foreach (var node in level)
				_nodeSide = Math.Max(_nodeSide, Math.Max(node.Inputs.Count, node.Outputs.Count) * 12 + 12);
		var style = StyleManager.Instance;
		foreach (var level in _levels)
			foreach (var node in level)
				_nodeSide = Math.Max(_nodeSide, Math.Max(style.UiFont.GetStringSize(L10n.Text(node.Category), fontSize: style.SizeBodyMeta).X,
					style.UiBoldFont.GetStringSize(node.Caption, fontSize: style.SizeLabelControl).X) + 10);
		FitGraph();
		return ids.Count;

		Dictionary<int, Control> AddPorts(List<int> ports, bool input)
		{
			var result = new Dictionary<int, Control>();
			for (int i = 0; i < ports.Count; i++)
			{
				int port = ports[i];
				var button = AddNode($"Graph{(input ? "Input" : "Output")}{port}", input ? "入口" : "出口", portName(port),
					input ? 0 : terminalLevel, input ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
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
				string title = input ? L10n.Format("{0}入口 → 核心 {1}", portName(group.Key.PortIndex), number) :
					L10n.Format("核心 {0} → {1}出口", number, portName(group.Key.PortIndex));
				string body = L10n.Format("盒内运输：{0}（不含加工和排队）\n", GameManager.FormatDuration(min, max)) +
					string.Join("\n", group.Select(r => $"{L10n.Text(ItemManager.Instance.GetInfo(r.ResourceId).Name)} · {stageLabels[r.StageId]} · " +
						$"{(input ? L10n.Text("进料口") : L10n.Text("出料口"))} {r.SlotIndex + 1} · {GameManager.FormatDuration(r.DelayTicks)}").Distinct());
				var edge = new BoxRouteEdge(input ? port : core, input ? core : port,
					input ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan)
				{ Name = $"Route{(input ? "Input" : "Output")}{group.Key.PortIndex}Core{number}" };
				AddEdge(edge, title, body);
			}
		}
	}

	private static string CoreHoverText(PlacedBuilding building, ProcessingCore core, Dictionary<string, string> stageLabels)
	{
		var text = new StringBuilder(L10n.Text("输入："));
		AppendItems(core.EntryRoutes, input: true);
		if (core.HasInternalSupply) text.Append(L10n.Text("（盒内供料）"));
		text.Append(L10n.Text("\n生产："));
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
			if (text.Length == start) text.Append(L10n.Text("无"));
		}

		void AppendAmounts(IReadOnlyList<ResourceAmount> amounts)
		{
			for (int i = 0; i < amounts.Count; i++)
			{
				if (i > 0) text.Append(" + ");
				var amount = amounts[i];
				if (string.IsNullOrEmpty(amount.ResourceId)) text.Append(RecipeInfo.WildcardName(amount));
				else AppendIcon(amount.ResourceId);
				if (amount.Amount != 1) text.Append(" ×").Append(amount.Amount);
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

	private BoxGraphNode AddNode(string name, string category, string caption, int level, Color signal)
	{
		while (_levels.Count <= level) _levels.Add(new());
		var button = new BoxGraphNode
		{
			Name = name, Category = category, Caption = caption, AccessibilityName = $"{L10n.Text(category)} {caption}",
			Signal = signal
		};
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

internal sealed partial class BoxGraphNode : BaseButton
{
	private bool _active;
	internal List<BoxRouteEdge> Inputs { get; } = new();
	internal List<BoxRouteEdge> Outputs { get; } = new();
	internal int Column { get; set; }
	internal int Row { get; set; }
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
		DrawString(style.UiFont, new Vector2(0, baseline - 7), L10n.Text(Category), HorizontalAlignment.Center, Size.X, style.SizeBodyMeta, style.InkSecondary);
		DrawString(style.UiBoldFont, new Vector2(0, baseline + 9), Caption, HorizontalAlignment.Center, Size.X, fontSize, style.InkPrimary);
	}
}

internal sealed partial class BoxRouteEdge : Control
{
	private const float HitSlop = 4;
	private const float CrossingGap = 5;
	private readonly Color _color;
	private readonly Vector2[] _points = new Vector2[6];
	private int _pointCount;
	private bool _hovered;
	private bool _active;
	internal Action? SelectLink { get; set; }
	private readonly List<(int Segment, float Y)> _crossings = new();
	internal Control From { get; }
	internal Control To { get; set; }
	internal System.ReadOnlySpan<Vector2> Points => new(_points, 0, _pointCount);
	internal float FromDock { get; set; }
	internal float ToDock { get; set; }
	internal bool Active { set { _active = value; QueueRedraw(); } }
	internal BoxRouteEdge(Control from, Control to, Color color)
	{
		From = from;
		To = to;
		_color = color;
		MouseFilter = MouseFilterEnum.Pass;
		MouseEntered += () => { _hovered = true; QueueRedraw(); };
		MouseExited += () => { _hovered = false; QueueRedraw(); };
	}
	internal void Relayout(Vector2 size, float fromLaneX, float toLaneX, float? bypassY)
	{
		Size = size;
		_crossings.Clear();
		_pointCount = 0;
		AddPoint(new(From.Position.X + From.Size.X, FromDock));
		AddPoint(new(fromLaneX, FromDock));
		if (bypassY is float y)
		{
			AddPoint(new(fromLaneX, y));
			AddPoint(new(toLaneX, y));
			AddPoint(new(toLaneX, ToDock));
		}
		else AddPoint(new(fromLaneX, ToDock));
		AddPoint(new(To.Position.X, ToDock));
		QueueRedraw();
	}
	private void AddPoint(Vector2 point)
	{
		if (_pointCount > 0 && _points[_pointCount - 1] == point) return;
		if (_pointCount >= 2)
		{
			var a = _points[_pointCount - 2];
			var b = _points[_pointCount - 1];
			if ((a.Y == b.Y && b.Y == point.Y) || (a.X == b.X && b.X == point.X))
			{
				if (a == point) _pointCount--;
				else _points[_pointCount - 1] = point;
				return;
			}
		}
		_points[_pointCount++] = point;
	}
	internal void SeparateCrossings(List<BoxRouteEdge> edges)
	{
		_crossings.Clear();
		for (int segment = 1; segment < _pointCount; segment++)
		{
			var start = _points[segment - 1]; var end = _points[segment];
			if (start.X != end.X) continue;
			float low = Mathf.Min(start.Y, end.Y), high = Mathf.Max(start.Y, end.Y);
			foreach (var other in edges)
			{
				if (other == this) continue;
				for (int i = 1; i < other._pointCount; i++)
				{
					var a = other._points[i - 1]; var b = other._points[i];
					if (a.Y != b.Y || a.Y <= low || a.Y >= high || start.X <= a.X || start.X >= b.X) continue;
					_crossings.Add((segment, a.Y));
				}
			}
		}
		_crossings.Sort();
		QueueRedraw();
	}
	public override bool _HasPoint(Vector2 point)
	{
		for (int i = 1; i < _pointCount; i++)
		{
			var a = _points[i - 1]; var b = _points[i];
			if (!new Rect2(a.Min(b), (a - b).Abs()).Grow(HitSlop).HasPoint(point)) continue;
			bool inGap = false;
			foreach (var (segment, y) in _crossings)
			{
				if (segment < i) continue;
				if (segment > i || y >= point.Y + CrossingGap) break;
				if (y > point.Y - CrossingGap) { inGap = true; break; }
			}
			if (!inGap) return true;
		}
		return false;
	}
	public override void _Draw()
	{
		if (_pointCount == 0) return;
		float width = _hovered || _active ? 4 : 2;
		var color = _hovered || _active ? _color.Lightened(0.35f) : _color;
		int crossingIndex = 0;
		for (int i = 1; i < _pointCount; i++)
		{
			var a = _points[i - 1]; var b = _points[i];
			if (crossingIndex == _crossings.Count || _crossings[crossingIndex].Segment != i)
			{
				DrawLine(a, b, color, width);
				continue;
			}
			// Break the vertical stroke so crossing routes do not appear joined.
			float x = a.X, cursor = Mathf.Min(a.Y, b.Y), endY = Mathf.Max(a.Y, b.Y);
			do
			{
				float y = _crossings[crossingIndex++].Y;
				if (y - CrossingGap > cursor) DrawLine(new(x, cursor), new(x, y - CrossingGap), color, width);
				cursor = Mathf.Max(cursor, y + CrossingGap);
			}
			while (crossingIndex < _crossings.Count && _crossings[crossingIndex].Segment == i);
			if (cursor < endY) DrawLine(new(x, cursor), new(x, endY), color, width);
		}
		var end = _points[_pointCount - 1];
		var start = _points[0];
		DrawRect(new Rect2(start - new Vector2(1, 2), new Vector2(4, 4)), color);
		DrawLine(end + new Vector2(-5, -4), end, color, width);
		DrawLine(end + new Vector2(-5, 4), end, color, width);
	}
}
