#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed partial class ResearchTree : Control
{
	private const float PanSpeed = 440f;
	private const float ZoomStep = 1.2f;
	private const float MinZoom = 0.45f;
	private const float MaxZoom = 2.5f;
	private const float Gutter = 16;
	private const float DetailWidth = 300;
	private const float ColumnStep = 256;
	private const float RowStep = 96;
	private const float TierHeaderHeight = 36;
	private static readonly Vector2 CardSize = new(188, 80);
	private enum NodeState { Locked, Ready, Queued, Running, Unlocked }
	private sealed record Card(ResearchNode Node, ChamferPanelContainer Panel, Button Button, Label Status, Label Data, StatusDotControl Lamp)
	{
		internal NodeState State;
	}
	private sealed record Route(Card Source, Card Target, Vector2[] Points);
	private readonly Dictionary<string, Card> _cards = new(StringComparer.Ordinal);
	private readonly List<Route> _routes = new();
	private readonly List<string> _shownQueue = new();
	private bool _fromWorkshop;
	private ResearchNode? _selected;
	private IReadOnlyList<ResearchNode> _nodes = Array.Empty<ResearchNode>();
	private int _shownData = -1;
	private int _shownUnlocks = -1;
	private bool _cameraMoved;
	private int _shownZoom = -1;
	private ChamferPanelContainer _mapFrame = null!;
	private Label _mapSummary = null!;
	private Label _zoomReadout = null!;
	private Control _mapViewport = null!;
	private GlobalSessionUI _sessionUi = null!;
	private Control _map = null!;
	private Vector2 _center;
	private float _zoom = 1;

	private ChamferPanelContainer _detail = null!;
	private VBoxContainer _detailEmpty = null!;
	private ScrollContainer _detailScroll = null!;
	private BlueprintActionButton _close = null!;
	private Label _detailTitle = null!;
	private Label _detailStatus = null!;
	private Label _prerequisites = null!;
	private Label _requiredData = null!;
	private ColorRect _progress = null!;
	private GridContainer _buildings = null!;
	private Label _noBuildings = null!;
	private Label _itemNames = null!;
	private Label _recipeNames = null!;
	private BlueprintActionButton _enqueue = null!;
	private Texture2D _dataIcon = null!;

	internal void OpenFromWorkshop() => _fromWorkshop = true;

	public override void _Ready()
	{
		_nodes = ResearchManager.Nodes;
		_sessionUi = SceneManager.Instance.GetSessionUI(this);
		_sessionUi.WorkspaceRequested += HandleWorkspaceRequested;
		_sessionUi.SetActiveWorkspace(WorkspaceKind.Research);
		var style = StyleManager.Instance;
		var backdrop = new ColorRect { Color = style.BgCanvas, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(backdrop);
		backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

		_dataIcon = GD.Load<Texture2D>("res://assets/research_data.svg");
		BuildMapFrame();
		BuildMap();
		BuildDetail();
		SetDetailOpen(false);
		LayoutPanes();
		_mapViewport.Resized += FrameCamera;
		FrameCamera();
		GameManager.Instance.PauseChanged += OnPauseChanged;
		RefreshMap();
	}

	public override void _ExitTree()
	{
		if (_sessionUi != null) _sessionUi.WorkspaceRequested -= HandleWorkspaceRequested;
		GameManager.Instance.PauseChanged -= OnPauseChanged;
	}

	private void HandleWorkspaceRequested(WorkspaceKind kind)
	{
		if (kind == WorkspaceKind.Research) return;
		ReturnToWorkshop(kind == WorkspaceKind.Blueprints);
	}
	private void BuildMapFrame()
	{
		var style = StyleManager.Instance;
		_mapFrame = new ChamferPanelContainer { Name = "ResearchChart", MouseFilter = MouseFilterEnum.Ignore };
		AddChild(_mapFrame);
		_mapFrame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_mapFrame.OffsetLeft = Gutter;
		_mapFrame.OffsetRight = -DetailWidth - Gutter * 2;
		_mapFrame.OffsetBottom = -Gutter;
		var body = Column(8);
		AddInset(_mapFrame, body, 12);
		var heading = Row(12);
		body.AddChild(heading);
		var title = Caption("研究拓扑", 20, style.InkPrimary, bold: true);
		title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		heading.AddChild(title);
		_mapSummary = Caption("", 13, style.InkSecondary);
		heading.AddChild(_mapSummary);

		_mapViewport = new Control
		{
			Name = "MapViewport", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
			SizeFlagsVertical = SizeFlags.ExpandFill
		};
		body.AddChild(_mapViewport);
		_mapViewport.Draw += DrawGrid;
		_map = new Control { Name = "ResearchMap", MouseFilter = MouseFilterEnum.Ignore };
		_mapViewport.AddChild(_map);
		_map.Draw += DrawRoutes;

		var strip = Row(8);
		body.AddChild(strip);
		foreach (var state in new[] { NodeState.Unlocked, NodeState.Ready, NodeState.Queued, NodeState.Running, NodeState.Locked })
		{
			var key = Row(2);
			key.AddChild(new StatusDotControl { StatusColor = LampColor(state) });
			key.AddChild(Caption(state == NodeState.Queued ? "已入队" : StateText(state, 0), 12, style.InkSecondary));
			strip.AddChild(key);
		}
		strip.AddChild(new Control { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill });
		_zoomReadout = Caption("", 13, style.InkPrimary, mono: true);
		_zoomReadout.HorizontalAlignment = HorizontalAlignment.Right;
		_zoomReadout.CustomMinimumSize = new Vector2(48, 0);
		strip.AddChild(_zoomReadout);
	}

	private void BuildMap()
	{
		var style = StyleManager.Instance;
		var tiers = new Dictionary<string, int>(StringComparer.Ordinal);
		var columns = new List<List<ResearchNode>>();
		int rowCount = 0;
		foreach (var node in _nodes)
		{
			int tier = 0;
			foreach (string prerequisite in node.Prerequisites)
				tier = Math.Max(tier, tiers[prerequisite] + 1);
			tiers.Add(node.Id, tier);
			if (tier == columns.Count) columns.Add(new List<ResearchNode>());
			columns[tier].Add(node);
			rowCount = Math.Max(rowCount, columns[tier].Count);
		}

		_map.Size = new Vector2(Mathf.Max(0, columns.Count - 1) * ColumnStep + CardSize.X,
			TierHeaderHeight + Mathf.Max(0, rowCount - 1) * RowStep + CardSize.Y);
		for (int tier = 0; tier < columns.Count; tier++)
		{
			var column = columns[tier];
			var heading = Row(8);
			_map.AddChild(heading);
			heading.Position = new Vector2(tier * ColumnStep, 0);
			heading.Size = new Vector2(CardSize.X, 26);
			heading.AddChild(Caption($"{tier:00}", 14, style.InkPrimary, mono: true));
			heading.AddChild(Caption(tier == 0 ? "初始科技" : $"第 {tier} 阶科技", 14, style.InkSecondary, bold: true));
			var rule = new ColorRect { Color = style.BorderStruct, MouseFilter = MouseFilterEnum.Ignore };
			_map.AddChild(rule);
			rule.Position = heading.Position + new Vector2(0, 26);
			rule.Size = new Vector2(CardSize.X, 1);
			float top = TierHeaderHeight + (rowCount - column.Count) * RowStep * 0.5f;
			for (int row = 0; row < column.Count; row++)
				AddNodeCard(column[row], new Vector2(tier * ColumnStep, top + row * RowStep));
		}
		BuildRoutes();
	}

	private void AddNodeCard(ResearchNode node, Vector2 position)
	{
		var style = StyleManager.Instance;
		var panel = new ChamferPanelContainer { Cut = 7, Position = position, Size = CardSize, MouseFilter = MouseFilterEnum.Ignore };
		_map.AddChild(panel);
		var row = Row(8);
		AddInset(panel, row, 6);
		if (node.Buildings.Count > 0)
		{
			var icon = new MachineThumbControl { CustomMinimumSize = new Vector2(44, 44), SizeFlagsVertical = SizeFlags.ShrinkCenter };
			icon.Configure(node.Buildings[0], 0);
			row.AddChild(icon);
		}
		else
		{
			var well = new RecessedSlotContainer { CustomMinimumSize = new Vector2(44, 44), SizeFlagsVertical = SizeFlags.ShrinkCenter };
			row.AddChild(well);
			AddInset(well, DataIcon(18), 4, 4);
		}

		var text = Column(1);
		text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		text.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		row.AddChild(text);
		var title = Caption(node.Name, 16, style.InkPrimary, bold: true);
		title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		text.AddChild(title);
		var indicator = Row(2);
		text.AddChild(indicator);
		var lamp = new StatusDotControl();
		indicator.AddChild(lamp);
		var status = Caption("", 12, style.InkSecondary);
		indicator.AddChild(status);
		var dataLine = Row(5);
		text.AddChild(dataLine);
		dataLine.AddChild(DataIcon(12));
		var data = Caption("", 12, style.InkSecondary, mono: true);
		data.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		data.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		dataLine.AddChild(data);

		var button = new Button { Name = node.Id, Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
		var noStyle = new StyleBoxEmpty();
		button.AddThemeStyleboxOverride("hover", noStyle);
		button.AddThemeStyleboxOverride("pressed", noStyle);
		panel.AddChild(button);
		InfoManager.Instance.Register(button, node.Name, "单击查看 · 双击入队");
		button.Draw += () =>
		{
			bool selected = node == _selected;
			if (selected || button.IsHovered())
				style.DrawCornerBrackets(button, new Rect2(Vector2.Zero, button.Size).Grow(2),
					selected ? style.SignalCyan : style.BevelLight, 11, 2);
		};
		button.MouseEntered += button.QueueRedraw;
		button.MouseExited += button.QueueRedraw;
		button.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
			if (click.DoubleClick) ResearchManager.Instance.TryEnqueue(node.Id);
			Select(node);
		};
		_cards.Add(node.Id, new(node, panel, button, status, data, lamp));
	}

	private void BuildDetail()
	{
		var style = StyleManager.Instance;
		_detail = new ChamferPanelContainer { Name = "ResearchDetail", AccentSpine = style.SignalCyan };
		AddChild(_detail);
		_detail.SetAnchor(Side.Left, 1);
		_detail.SetAnchor(Side.Right, 1);
		_detail.SetAnchor(Side.Bottom, 1);
		_detail.OffsetLeft = -DetailWidth - Gutter;
		_detail.OffsetRight = -Gutter;
		_detail.OffsetBottom = -Gutter;
		var body = Column(10);
		AddInset(_detail, body, 12);
		var heading = Row(8);
		body.AddChild(heading);
		var headingLabel = Caption("项目档案", 18, style.InkPrimary, bold: true);
		headingLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		heading.AddChild(headingLabel);
		_close = new BlueprintActionButton("×", minSize: new Vector2(34, 28)) { Name = "CloseDetail" };
		_close.Pressed += () => Select(null);
		heading.AddChild(_close);
		InfoManager.Instance.Register(_close, "清除选中项目");
		AddRule(body);

		_detailEmpty = Column(8);
		_detailEmpty.SizeFlagsVertical = SizeFlags.ExpandFill;
		_detailEmpty.Alignment = BoxContainer.AlignmentMode.Center;
		body.AddChild(_detailEmpty);
		var idleIcon = DataIcon(32);
		idleIcon.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
		_detailEmpty.AddChild(idleIcon);
		var idle = Caption("未选中项目", 15, style.InkSecondary);
		idle.HorizontalAlignment = HorizontalAlignment.Center;
		_detailEmpty.AddChild(idle);

		_detailScroll = new ScrollContainer
		{
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill
		};
		body.AddChild(_detailScroll);
		var sheet = Column(10);
		sheet.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_detailScroll.AddChild(sheet);
		_detailTitle = Wrapped("", 22, style.InkPrimary, bold: true);
		sheet.AddChild(_detailTitle);
		_detailStatus = Caption("", 14, style.InkSecondary, bold: true);
		sheet.AddChild(_detailStatus);

		var well = new RecessedSlotContainer();
		sheet.AddChild(well);
		var dataBlock = Column(6);
		AddInset(well, dataBlock, 9, 10);
		var dataRow = Row(6);
		dataBlock.AddChild(dataRow);
		dataRow.AddChild(DataIcon(16));
		var dataLabel = Caption("研究数据", 13, style.InkSecondary);
		dataLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		dataRow.AddChild(dataLabel);
		_requiredData = Caption("", 16, style.InkPrimary, mono: true);
		_requiredData.Name = "RequiredData";
		dataRow.AddChild(_requiredData);
		var track = new ColorRect { Color = style.BorderStruct, CustomMinimumSize = new Vector2(0, 4), MouseFilter = MouseFilterEnum.Ignore };
		dataBlock.AddChild(track);
		_progress = new ColorRect { Color = style.SignalAmber, MouseFilter = MouseFilterEnum.Ignore };
		track.AddChild(_progress);
		_progress.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

		_prerequisites = Wrapped("", 14, style.InkSecondary);
		Section(sheet, "前置科技").AddChild(_prerequisites);
		var unlocks = Section(sheet, "解锁建筑");
		_noBuildings = Caption("无", 14, style.InkSecondary);
		unlocks.AddChild(_noBuildings);
		_buildings = new GridContainer { Name = "BuildingIcons", Columns = 3, MouseFilter = MouseFilterEnum.Ignore };
		_buildings.AddThemeConstantOverride("h_separation", 8);
		_buildings.AddThemeConstantOverride("v_separation", 8);
		unlocks.AddChild(_buildings);
		_itemNames = Wrapped("", 14, style.InkSecondary);
		Section(sheet, "解锁物品").AddChild(_itemNames);
		_recipeNames = Wrapped("", 14, style.InkSecondary);
		Section(sheet, "解锁配方").AddChild(_recipeNames);

		_enqueue = new BlueprintActionButton("加入研究队列", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 38)) { Name = "Enqueue" };
		_enqueue.Pressed += Enqueue;
		body.AddChild(_enqueue);
	}

	private void SetDetailOpen(bool open)
	{
		_detailEmpty.Visible = !open;
		_close.Visible = _detailScroll.Visible = _enqueue.Visible = open;
	}

	private void Select(ResearchNode? node)
	{
		if (node == _selected) { RefreshMap(); return; }
		if (_selected != null) _cards[_selected.Id].Button.QueueRedraw();
		_selected = node;
		SetDetailOpen(node != null);
		if (node != null)
		{
			_cards[node.Id].Button.QueueRedraw();
			_detailTitle.Text = node.Name;
			_detailScroll.ScrollVertical = 0;
			foreach (var child in _buildings.GetChildren())
			{
				_buildings.RemoveChild(child);
				child.QueueFree();
			}
			foreach (var kind in node.Buildings)
			{
				var icon = new MachineThumbControl
				{
					Name = kind.ToString(), CustomMinimumSize = new Vector2(64, 64), MouseFilter = MouseFilterEnum.Stop
				};
				icon.Configure(kind, 0);
				var definition = MachineManager.Instance.Create(kind);
				InfoManager.Instance.Register(icon, definition.Name, definition.HoverDescription);
				_buildings.AddChild(icon);
			}
			_noBuildings.Visible = node.Buildings.Count == 0;
			_buildings.Visible = !_noBuildings.Visible;
			var names = new List<string>(node.Items.Count);
			foreach (string id in node.Items)
				names.Add(ItemManager.Instance.TryGetInfo(id, out var item) && item != null ? item.Name : id);
			_itemNames.Text = string.Join("、", names);
			((Control)_itemNames.GetParent()).Visible = node.Items.Count != 0;
			_recipeNames.Text = string.Join("、", node.Recipes);
			((Control)_recipeNames.GetParent()).Visible = node.Recipes.Count != 0;
		}
		RefreshMap();
	}

	private void Enqueue()
	{
		if (_selected is ResearchNode node && ResearchManager.Instance.TryEnqueue(node.Id)) RefreshMap();
	}

	private void RefreshMap()
	{
		var research = ResearchManager.Instance;
		_shownData = research.CurrentData;
		_shownUnlocks = research.UnlockCount;
		_shownQueue.Clear();
		_shownQueue.AddRange(research.Queue);
		LayoutPanes();
		_mapSummary.Text = $"已解锁 {_shownUnlocks} / {_nodes.Count}";
		foreach (var card in _cards.Values)
		{
			var node = card.Node;
			int position = _shownQueue.IndexOf(node.Id) + 1;
			card.State = research.IsUnlocked(node) ? NodeState.Unlocked
				: position == 1 ? NodeState.Running
				: position > 1 ? NodeState.Queued
				: PrerequisitesMet(node) ? NodeState.Ready : NodeState.Locked;
			Color color = StateColor(card.State);
			card.Panel.AccentSpine = card.State is NodeState.Unlocked or NodeState.Running ? color : null;
			card.Panel.QueueRedraw();
			card.Lamp.StatusColor = LampColor(card.State);
			card.Status.Text = StateText(card.State, position);
			card.Status.AddThemeColorOverride("font_color", color);
			card.Data.Text = DataText(card);
		}
		_map.QueueRedraw();

		if (_selected is not ResearchNode selected) return;
		var current = _cards[selected.Id];
		int queuePosition = _shownQueue.IndexOf(selected.Id) + 1;
		_detailStatus.Text = StateText(current.State, queuePosition);
		_detailStatus.AddThemeColorOverride("font_color", StateColor(current.State));
		UpdateDataReadout(current);
		var requirements = new List<string>(selected.Prerequisites.Count);
		foreach (string id in selected.Prerequisites)
		{
			var prerequisite = _cards[id];
			requirements.Add($"{prerequisite.Node.Name} · {StateText(prerequisite.State, _shownQueue.IndexOf(id) + 1)}");
		}
		_prerequisites.Text = requirements.Count == 0 ? "无" : string.Join("\n", requirements);
		_enqueue.LabelText = current.State == NodeState.Ready ? "加入研究队列" : _detailStatus.Text;
		_enqueue.SetDisabledState(current.State != NodeState.Ready);
	}

	private void UpdateDataReadout(Card card)
	{
		_requiredData.Text = card.Data.Text;
		_progress.SetAnchor(Side.Right, card.State switch
		{
			NodeState.Unlocked => 1,
			NodeState.Running when card.Node.RequiredData > 0 => Mathf.Clamp((float)_shownData / card.Node.RequiredData, 0, 1),
			_ => 0
		}, keepOffset: true);
		_progress.Color = StateColor(card.State);
	}

	private bool PrerequisitesMet(ResearchNode node)
	{
		foreach (string id in node.Prerequisites)
			if (!ResearchManager.Instance.IsUnlocked(_cards[id].Node)) return false;
		return true;
	}

	private static string StateText(NodeState state, int position) => state switch
	{
		NodeState.Unlocked => "已解锁",
		NodeState.Running => "研究中",
		NodeState.Queued => $"队列第 {position} 项",
		NodeState.Ready => "可入队",
		_ => "前置未解锁"
	};

	private static Color StateColor(NodeState state)
	{
		var style = StyleManager.Instance;
		return state switch
		{
			NodeState.Unlocked => style.SignalCyan,
			NodeState.Running => style.SignalAmber,
			NodeState.Ready => style.InkPrimary,
			_ => style.InkSecondary
		};
	}

	private static Color LampColor(NodeState state) => state switch
	{
		NodeState.Queued => StyleManager.Instance.BevelLight,
		NodeState.Locked => StyleManager.Instance.InkMuted,
		_ => StateColor(state)
	};

	private string DataText(Card card) => card.State == NodeState.Running
		? $"{_shownData}/{card.Node.RequiredData}" : $"{card.Node.RequiredData}";

	private void OnPauseChanged(bool paused) => LayoutPanes();

	private void LayoutPanes()
	{
		float top = Mathf.Max(54, _sessionUi.WorkspaceTabs.GetGlobalRect().End.Y) + 8;
		if (_shownQueue.Count > 0)
			top = Mathf.Max(top, _sessionUi.ResearchQueue.GetGlobalRect().Position.Y + GlobalResearchQueue.TileHeight + 8);
		// The shared pause label is centered over the chart below the workspace tabs.
		if (GameManager.Instance.IsPaused) top = Mathf.Max(top, 136);
		_mapFrame.OffsetTop = _detail.OffsetTop = top;
	}

	public override void _Process(double delta)
	{
		var research = ResearchManager.Instance;
		bool changed = _shownUnlocks != research.UnlockCount || _shownQueue.Count != research.Queue.Count;
		for (int i = 0; !changed && i < _shownQueue.Count; i++) changed = _shownQueue[i] != research.Queue[i];
		if (changed) RefreshMap();
		else if (_shownData != research.CurrentData && _shownQueue.Count > 0)
		{
			_shownData = research.CurrentData;
			var running = _cards[_shownQueue[0]];
			running.Data.Text = DataText(running);
			if (running.Node == _selected) UpdateDataReadout(running);
		}
		var direction = new Vector2(
			(Input.IsPhysicalKeyPressed(Key.D) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.A) ? 1 : 0),
			(Input.IsPhysicalKeyPressed(Key.S) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.W) ? 1 : 0));
		if (direction == Vector2.Zero) return;
		_cameraMoved = true;
		_center += direction.Normalized() * (PanSpeed * (float)delta / _zoom);
		ApplyCamera();
	}

	public override void _Input(InputEvent e)
	{
		if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.Y } && _fromWorkshop)
		{
			GetViewport().SetInputAsHandled();
			RequestReturn();
		}
		else if (!_fromWorkshop && _selected != null && e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
		{
			Select(null);
			GetViewport().SetInputAsHandled();
		}
		else if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel &&
			_mapViewport.GetGlobalRect().HasPoint(wheel.Position))
		{
			var pointer = wheel.Position - _mapViewport.GetGlobalRect().Position;
			float steps = (wheel.Factor > 0 ? wheel.Factor : 1) * (wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
			float zoom = Mathf.Clamp(_zoom * Mathf.Pow(ZoomStep, steps), MinZoom, MaxZoom);
			_cameraMoved = true;
			_center += (pointer - CameraOrigin()) * (1 / _zoom - 1 / zoom);
			_zoom = zoom;
			ApplyCamera();
			GetViewport().SetInputAsHandled();
		}
	}

	private void RequestReturn() => ReturnToWorkshop(blueprints: null);

	private void ReturnToWorkshop(bool? blueprints) => Callable.From(() =>
	{
		if (!IsInsideTree() || SceneManager.Instance.PopScene(this) is not Workshop workshop) return;
		workshop.ResumeFromResearch();
		if (blueprints.HasValue) workshop.ShowWorkspace(blueprints.Value);
	}).CallDeferred();

	private Vector2 CameraOrigin() => _mapViewport.Size * 0.5f;

	private void FrameCamera()
	{
		if (!_cameraMoved && _mapViewport.Size.X > 48 && _mapViewport.Size.Y > 32)
		{
			_center = _map.Size * 0.5f;
			_zoom = Mathf.Clamp(Mathf.Min((_mapViewport.Size.X - 38) / _map.Size.X,
				(_mapViewport.Size.Y - 28) / _map.Size.Y), MinZoom, 1);
		}
		ApplyCamera();
	}

	private void ApplyCamera()
	{
		_center = _center.Clamp(Vector2.Zero, _map.Size);
		_map.Scale = Vector2.One * _zoom;
		_map.Position = CameraOrigin() - _center * _zoom;
		int percent = Mathf.RoundToInt(_zoom * 100);
		if (_shownZoom != percent)
		{
			_shownZoom = percent;
			_zoomReadout.Text = $"{percent}%";
		}
		_mapViewport.QueueRedraw();
	}

	private void DrawGrid()
	{
		var style = StyleManager.Instance;
		var color = new Color(style.BoardGridLine, 0.55f);
		float step = 24 * _zoom;
		var well = new Rect2(Vector2.Zero, _mapViewport.Size);
		style.DrawRecessedWell(_mapViewport, well);
		var size = _mapViewport.Size;
		for (float x = Mathf.PosMod(_map.Position.X, step); x < size.X; x += step)
			_mapViewport.DrawLine(new Vector2(x, 0), new Vector2(x, size.Y), color, 1);
		for (float y = Mathf.PosMod(_map.Position.Y, step); y < size.Y; y += step)
			_mapViewport.DrawLine(new Vector2(0, y), new Vector2(size.X, y), color, 1);
		style.DrawCornerBrackets(_mapViewport, well.Grow(-5), style.BevelLight, 12, 1);
	}

	private void BuildRoutes()
	{
		foreach (var target in _cards.Values)
		{
			var prerequisites = target.Node.Prerequisites;
			for (int i = 0; i < prerequisites.Count; i++)
			{
				var source = _cards[prerequisites[i]];
				var from = source.Panel.Position + new Vector2(CardSize.X, CardSize.Y * 0.5f);
				float portOffset = CardSize.Y * ((i + 1f) / (prerequisites.Count + 1));
				var to = target.Panel.Position + new Vector2(-4, portOffset);
				float lane = (from.X + to.X) * 0.5f + (i - (prerequisites.Count - 1) * 0.5f) * 8;
				Vector2[] points;
				if (to.X - from.X < ColumnStep)
				{
					lane = Mathf.Clamp(lane, from.X + 12, to.X - 12);
					points = from.Y == to.Y ? new[] { from, to }
						: new[] { from, new Vector2(lane, from.Y), new Vector2(lane, to.Y), to };
				}
				else
				{
					// A dependency that spans tiers travels above the cards, not through them.
					float above = TierHeaderHeight - 4;
					points = new[] { from, new Vector2(from.X + 16, from.Y), new Vector2(from.X + 16, above),
						new Vector2(to.X - 16, above), new Vector2(to.X - 16, to.Y), to };
				}
				_routes.Add(new Route(source, target, points));
			}
		}
	}

	private void DrawRoutes()
	{
		var style = StyleManager.Instance;
		// Render satisfied traces after locked ones so a crossing never hides an active leg.
		DrawPass(false);
		DrawPass(true);

		void DrawPass(bool satisfied)
		{
			foreach (var route in _routes)
			{
				if ((route.Source.State == NodeState.Unlocked) != satisfied) continue;
				bool selected = route.Target.Node == _selected || route.Source.Node == _selected;
				Color color = satisfied ? new Color(style.SignalCyan, selected ? 1 : 0.55f)
					: selected ? style.InkSecondary : style.BevelLight;
				_map.DrawPolyline(route.Points, color, selected ? 2 : 1);
				var begin = route.Points[0];
				var end = route.Points[^1];
				_map.DrawRect(new Rect2(begin + new Vector2(1, -2), new Vector2(4, 4)), color);
				_map.DrawLine(end + new Vector2(-5, -4), end, color, 1);
				_map.DrawLine(end + new Vector2(-5, 4), end, color, 1);
			}
		}
	}

	private static void AddInset(Control panel, Control content, int vertical, int horizontal = 12)
	{
		var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
		margin.AddThemeConstantOverride("margin_left", horizontal);
		margin.AddThemeConstantOverride("margin_right", horizontal);
		margin.AddThemeConstantOverride("margin_top", vertical);
		margin.AddThemeConstantOverride("margin_bottom", vertical);
		panel.AddChild(margin);
		margin.AddChild(content);
	}

	private static HBoxContainer Row(int separation)
	{
		var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
		row.AddThemeConstantOverride("separation", separation);
		return row;
	}

	private static VBoxContainer Column(int separation)
	{
		var column = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
		column.AddThemeConstantOverride("separation", separation);
		return column;
	}

	private static VBoxContainer Section(VBoxContainer parent, string title)
	{
		var style = StyleManager.Instance;
		var section = Column(6);
		parent.AddChild(section);
		AddRule(section);
		section.AddChild(Caption(title, 14, style.InkPrimary, bold: true));
		return section;
	}

	private static void AddRule(Control parent)
	{
		parent.AddChild(new ColorRect
		{
			Color = StyleManager.Instance.BorderStruct, CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore
		});
	}

	private TextureRect DataIcon(int size) => new()
	{
		Texture = _dataIcon, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
		StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, TextureFilter = TextureFilterEnum.Nearest,
		CustomMinimumSize = new Vector2(size, size), MouseFilter = MouseFilterEnum.Ignore
	};

	private static Label Wrapped(string text, int size, Color color, bool bold = false)
	{
		var label = Caption(text, size, color, bold);
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		return label;
	}
	private static Label Caption(string text, int size, Color color, bool bold = false, bool mono = false)
	{
		var style = StyleManager.Instance;
		return style.ApplyLabelStyle(new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore },
			mono ? style.MonoFont : bold ? style.UiBoldFont : style.UiFont, size, color);
	}
}
