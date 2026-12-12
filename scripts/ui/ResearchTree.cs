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
	private const float DetailWidth = 280;
	private const float ColumnStep = 264;
	private const float RowStep = 94;
	private static readonly Vector2 CardSize = new(200, 76);
	private readonly Dictionary<string, (ChamferPanelContainer Panel, Label Status)> _cards = new(StringComparer.Ordinal);
	private bool _fromWorkshop;
	private ResearchNode? _selected;
	private IReadOnlyList<ResearchNode> _nodes = Array.Empty<ResearchNode>();
	private int _shownQueueSize;
	private Control _mapViewport = null!;
	private GlobalSessionUI _sessionUi = null!;
	private Control _map = null!;
	private Vector2 _center;
	private float _zoom = 1;

	private ChamferPanelContainer _detail = null!;
	private Label _detailTitle = null!;
	private Label _prerequisites = null!;
	private Label _requiredData = null!;
	private GridContainer _buildings = null!;
	private BlueprintActionButton _enqueue = null!;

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

		_mapViewport = new Control { Name = "MapViewport", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(_mapViewport);
		_mapViewport.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_mapViewport.OffsetTop = QueueStripOffset();
		_mapViewport.OffsetBottom = -38;
		_mapViewport.Draw += DrawGrid;
		_map = new Control { Name = "ResearchMap", MouseFilter = MouseFilterEnum.Ignore };
		_mapViewport.AddChild(_map);
		_map.Draw += DrawConnections;
		BuildMap();
		_center = _map.Size * 0.5f;
		_zoom = Mathf.Clamp((_mapViewport.Size.X - DetailWidth - 36) / _map.Size.X, MinZoom, 1);
		_mapViewport.Resized += ApplyCamera;
		ApplyCamera();

		BuildDetail();
		var controls = Caption("WASD 移动视角    ·    滚轮缩放    ·    单击查看详情    ·    双击加入队列", 13, style.InkSecondary);
		AddChild(controls);
		controls.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
		controls.Position = new Vector2(20, Size.Y - controls.Size.Y - 8);
		RefreshMap();
	}

	public override void _ExitTree()
	{
		if (_sessionUi != null) _sessionUi.WorkspaceRequested -= HandleWorkspaceRequested;
	}

	private void HandleWorkspaceRequested(WorkspaceKind kind)
	{
		if (kind == WorkspaceKind.Research) return;
		ReturnToWorkshop(kind == WorkspaceKind.Blueprints);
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

		_map.Size = new Vector2((columns.Count - 1) * ColumnStep + CardSize.X, rowCount * RowStep + 28);
		for (int tier = 0; tier < columns.Count; tier++)
		{
			var column = columns[tier];
			var heading = Caption(tier == 0 ? "初始科技" : $"第 {tier} 阶科技", 14, style.InkSecondary, bold: true);
			_map.AddChild(heading);
			heading.Position = new Vector2(tier * ColumnStep, 0);
			float top = 28 + (rowCount - column.Count) * RowStep * 0.5f;
			for (int row = 0; row < column.Count; row++)
				AddNodeCard(column[row], new Vector2(tier * ColumnStep, top + row * RowStep));
		}
	}

	private void AddNodeCard(ResearchNode node, Vector2 position)
	{
		var style = StyleManager.Instance;
		var card = new ChamferPanelContainer { Cut = 6, Position = position, Size = CardSize };
		_map.AddChild(card);
		var body = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
		AddInset(card, body, 10);
		body.AddChild(Caption(node.Name, 18, style.InkPrimary, bold: true));
		var status = Caption("", 13, style.InkSecondary);
		body.AddChild(status);
		var button = new Button { Name = node.Id, Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
		card.AddChild(button);
		button.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
			if (click.DoubleClick) ResearchManager.Instance.TryEnqueue(node.Id);
			Select(node);
		};
		_cards.Add(node.Id, (card, status));
	}

	private void BuildDetail()
	{
		var style = StyleManager.Instance;
		_detail = new ChamferPanelContainer { Name = "ResearchDetail", AccentSpine = style.SignalCyan, Visible = false };
		AddChild(_detail);
		_detail.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
		_detail.OffsetLeft = -DetailWidth - 16;
		_detail.OffsetRight = -16;
		_detail.OffsetTop = 54;
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 12);
		AddInset(_detail, body, 14);
		var row = new HBoxContainer();
		body.AddChild(row);
		_detailTitle = Caption("", 20, style.InkPrimary, bold: true);
		_detailTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		row.AddChild(_detailTitle);
		var close = new BlueprintActionButton("×", minSize: new Vector2(34, 30)) { Name = "CloseDetail" };
		close.Pressed += () => Select(null);
		row.AddChild(close);
		_prerequisites = Caption("", 14, style.InkSecondary);
		_prerequisites.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		body.AddChild(_prerequisites);
		_requiredData = Caption("", 14, style.InkSecondary);
		_requiredData.Name = "RequiredData";
		body.AddChild(_requiredData);
		body.AddChild(Caption("解锁建筑", 14, style.InkPrimary, bold: true));
		_buildings = new GridContainer { Name = "BuildingIcons", Columns = 3 };
		_buildings.AddThemeConstantOverride("h_separation", 8);
		_buildings.AddThemeConstantOverride("v_separation", 8);
		body.AddChild(_buildings);
		_enqueue = new BlueprintActionButton("加入研究队列", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 36)) { Name = "Enqueue" };
		_enqueue.Pressed += Enqueue;
		body.AddChild(_enqueue);
	}

	private void Select(ResearchNode? node)
	{
		bool changed = node != _selected;
		_selected = node;
		_detail.Visible = node != null;
		if (changed && node != null)
		{
			_detailTitle.Text = node.Name;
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
			_detail.ResetSize();
			// Filled on the next layout pass so the right edge stays anchored to the viewport.
			_detail.OffsetLeft = -DetailWidth - 16;
			_detail.OffsetRight = -16;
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
		var style = StyleManager.Instance;
		_shownQueueSize = research.Queue.Count;
		_mapViewport.OffsetTop = QueueStripOffset();
		foreach (var node in _nodes)
		{
			var (panel, status) = _cards[node.Id];
			bool unlocked = research.IsUnlocked(node);
			bool ready = research.HasPrerequisites(node);
			int position = QueuePosition(node.Id);
			panel.AccentSpine = node.Id == _selected?.Id || unlocked || position > 0 ? style.SignalCyan : ready ? style.SignalAmber : null;
			panel.QueueRedraw();
			status.Text = unlocked ? "已解锁" : position == 1 ? $"研究中 · {research.CurrentData}/{node.RequiredData}" :
				position > 1 ? $"队列第 {position} 项" : ready ? $"可加入 · {node.RequiredData} 数据" : "前置未解锁";
			status.AddThemeColorOverride("font_color", unlocked || position > 0 ? style.SignalCyan : ready ? style.SignalAmber : style.InkSecondary);
		}
		_map.QueueRedraw();

		if (_selected is not ResearchNode selected) return;
		var requirements = new List<string>(selected.Prerequisites.Count);
		foreach (string id in selected.Prerequisites)
		{
			var prerequisite = ResearchManager.GetNode(id);
			requirements.Add($"{prerequisite.Name}（{(research.IsUnlocked(prerequisite) ? "已解锁" : "未解锁")}）");
		}
		_prerequisites.Text = requirements.Count == 0 ? "前置科技 · 无" : $"前置科技\n{string.Join("\n", requirements)}";
		_requiredData.Text = $"所需研究数据 · {selected.RequiredData}" +
			(selected.Items.Count == 0 && selected.Recipes.Count == 0 ? "" : $"\n解锁物品 · {string.Join("、", selected.Items)}\n解锁配方 · {string.Join("、", selected.Recipes)}");
		bool done = research.IsUnlocked(selected);
		bool available = research.HasPrerequisites(selected);
		int queued = QueuePosition(selected.Id);
		_enqueue.LabelText = done ? "已解锁" : queued == 1 ? "研究中" : queued > 1 ? $"队列第 {queued} 项" : !available ? "前置未解锁" : "加入研究队列";
		_enqueue.SetDisabledState(done || queued > 0 || !available);

		int QueuePosition(string id)
		{
			for (int i = 0; i < research.Queue.Count; i++) if (research.Queue[i] == id) return i + 1;
			return 0;
		}
	}

	private float QueueStripOffset() => ResearchManager.Instance.Queue.Count > 0
		? _sessionUi.ResearchQueue.OffsetTop + GlobalResearchQueue.TileHeight + 5f
		: 54f;

	public override void _Process(double delta)
	{
		if (_shownQueueSize != ResearchManager.Instance.Queue.Count) RefreshMap();
		var direction = new Vector2(
			(Input.IsPhysicalKeyPressed(Key.D) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.A) ? 1 : 0),
			(Input.IsPhysicalKeyPressed(Key.S) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.W) ? 1 : 0));
		if (direction == Vector2.Zero) return;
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
			_mapViewport.GetGlobalRect().HasPoint(wheel.Position) && (!_detail.Visible || !_detail.GetGlobalRect().HasPoint(wheel.Position)))
		{
			var pointer = wheel.Position - _mapViewport.GetGlobalRect().Position;
			float steps = (wheel.Factor > 0 ? wheel.Factor : 1) * (wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
			float zoom = Mathf.Clamp(_zoom * Mathf.Pow(ZoomStep, steps), MinZoom, MaxZoom);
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

	private Vector2 CameraOrigin() => (_mapViewport.Size - new Vector2(DetailWidth + 16, 0)) * 0.5f;

	private void ApplyCamera()
	{
		_center = _center.Clamp(Vector2.Zero, _map.Size);
		_map.Scale = Vector2.One * _zoom;
		_map.Position = CameraOrigin() - _center * _zoom;
		_mapViewport.QueueRedraw();
	}

	private void DrawGrid()
	{
		var color = new Color(StyleManager.Instance.BoardGridLine, 0.6f);
		float step = 36 * _zoom;
		var size = _mapViewport.Size;
		for (float x = Mathf.PosMod(_map.Position.X, step); x < size.X; x += step)
			_mapViewport.DrawLine(new Vector2(x, 0), new Vector2(x, size.Y), color, 1);
		for (float y = Mathf.PosMod(_map.Position.Y, step); y < size.Y; y += step)
			_mapViewport.DrawLine(new Vector2(0, y), new Vector2(size.X, y), color, 1);
	}

	private void DrawConnections()
	{
		var style = StyleManager.Instance;
		var research = ResearchManager.Instance;
		foreach (var node in _nodes)
		{
			var target = _cards[node.Id].Panel.GetRect();
			var end = new Vector2(target.Position.X - 4, target.GetCenter().Y);
			foreach (string prerequisite in node.Prerequisites)
			{
				var source = _cards[prerequisite].Panel.GetRect();
				var start = new Vector2(source.End.X, source.GetCenter().Y);
				const float lead = 10;
				Color color = research.IsUnlocked(ResearchManager.GetNode(prerequisite)) ? style.SignalCyan : style.BorderStruct;
				// Keep the middle diagonal so unrelated links at the same height don't merge.
				var exit = start + new Vector2(lead, 0);
				var entry = end - new Vector2(lead, 0);
				_map.DrawLine(start, exit, color, 1);
				_map.DrawLine(exit, entry, color, 1, antialiased: true);
				_map.DrawLine(entry, end, color, 1);
				_map.DrawLine(end - new Vector2(5, 4), end, color, 1);
				_map.DrawLine(end - new Vector2(5, -4), end, color, 1);
			}
		}
	}

	private static void AddInset(Control panel, Control content, int vertical)
	{
		var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
		margin.AddThemeConstantOverride("margin_left", 14);
		margin.AddThemeConstantOverride("margin_right", 12);
		margin.AddThemeConstantOverride("margin_top", vertical);
		margin.AddThemeConstantOverride("margin_bottom", vertical);
		panel.AddChild(margin);
		margin.AddChild(content);
	}

	private static Label Caption(string text, int size, Color color, bool bold = false)
	{
		var style = StyleManager.Instance;
		return style.ApplyLabelStyle(new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore },
			bold ? style.UiBoldFont : style.UiFont, size, color);
	}
}
