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
	private FactoryWorld? _world;
	private ResearchNode? _selected;
	private Control _mapViewport = null!;
	private Control _map = null!;
	private Vector2 _center;
	private float _zoom = 1;
	private Label _balance = null!;
	private ChamferPanelContainer _detail = null!;
	private Label _detailTitle = null!;
	private Label _prerequisites = null!;
	private Label _cost = null!;
	private GridContainer _buildings = null!;
	private BlueprintActionButton _unlock = null!;

	internal void UseWorld(FactoryWorld world) => _world = world;

	public override void _Ready()
	{
		var style = StyleManager.Instance;
		var backdrop = new ColorRect { Color = style.BgCanvas, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(backdrop);
		backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

		_mapViewport = new Control { Name = "MapViewport", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(_mapViewport);
		_mapViewport.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_mapViewport.OffsetTop = 66;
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

		BuildHeader();
		BuildDetail();
		var controls = Caption("WASD 移动视角    ·    滚轮缩放    ·    点击节点查看详情", 13, style.InkSecondary);
		AddChild(controls);
		controls.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
		controls.Position += new Vector2(20, -8);
		RefreshMap();
	}

	private void BuildHeader()
	{
		var style = StyleManager.Instance;
		var panel = new ChamferPanelContainer { AccentSpine = style.SignalCyan };
		AddChild(panel);
		panel.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
		panel.OffsetLeft = 16;
		panel.OffsetTop = 12;
		panel.OffsetRight = -16;
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 18);
		AddInset(panel, row, 8);
		var title = Caption("科技树", 23, style.InkPrimary, bold: true);
		title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		row.AddChild(title);
		_balance = Caption("", 16, style.SignalCyan, bold: true);
		row.AddChild(_balance);
		if (_world == null) return;
		var back = new BlueprintActionButton("返回车间", minSize: new Vector2(134, 34), shortcutTag: "ESC") { Name = "BackToWorkshop" };
		back.Pressed += RequestReturn;
		row.AddChild(back);
	}

	private void BuildMap()
	{
		var style = StyleManager.Instance;
		var tiers = new Dictionary<string, int>(StringComparer.Ordinal);
		var columns = new List<List<ResearchNode>>();
		int rowCount = 0;
		foreach (var node in ResearchManager.Nodes)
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
		button.Pressed += () => Select(node);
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
		_detail.OffsetTop = 78;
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
		_cost = Caption("", 14, style.InkSecondary);
		body.AddChild(_cost);
		body.AddChild(Caption("解锁建筑", 14, style.InkPrimary, bold: true));
		_buildings = new GridContainer { Name = "BuildingIcons", Columns = 3 };
		_buildings.AddThemeConstantOverride("h_separation", 8);
		_buildings.AddThemeConstantOverride("v_separation", 8);
		body.AddChild(_buildings);
		_unlock = new BlueprintActionButton("", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 36)) { Name = "Unlock" };
		_unlock.Pressed += Unlock;
		body.AddChild(_unlock);
	}

	private void Select(ResearchNode? node)
	{
		_selected = node;
		_detail.Visible = node != null;
		if (node != null)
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
				var definition = BuildingCatalog.Get(kind);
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

	private void Unlock()
	{
		if (_selected is ResearchNode node && _world != null && ResearchManager.Instance.TryUnlock(node.Id, _world))
			RefreshMap();
	}

	private void RefreshMap()
	{
		var research = ResearchManager.Instance;
		var style = StyleManager.Instance;
		int points = _world?.ResearchPoints ?? 0;
		_balance.Text = $"可用科技点 {points}";
		foreach (var node in ResearchManager.Nodes)
		{
			var (panel, status) = _cards[node.Id];
			bool unlocked = research.IsUnlocked(node);
			bool ready = research.HasPrerequisites(node);
			panel.AccentSpine = node == _selected || unlocked ? style.SignalCyan : ready ? style.SignalAmber : null;
			panel.QueueRedraw();
			status.Text = unlocked ? "已解锁" : ready ? $"{node.Cost} 科技点" : "前置未解锁";
			status.AddThemeColorOverride("font_color", unlocked ? style.SignalCyan : ready ? style.SignalAmber : style.InkSecondary);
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
		_cost.Text = $"研究花费 · {selected.Cost} 科技点";
		bool done = research.IsUnlocked(selected);
		bool available = research.HasPrerequisites(selected);
		_unlock.LabelText = done ? "已解锁" : !available ? "前置未解锁" : points < selected.Cost ? "科技点不足" : "研究";
		_unlock.SetDisabledState(_world == null || done || !available || points < selected.Cost);
	}

	public override void _Process(double delta)
	{
		var direction = new Vector2(
			(Input.IsPhysicalKeyPressed(Key.D) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.A) ? 1 : 0),
			(Input.IsPhysicalKeyPressed(Key.S) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.W) ? 1 : 0));
		if (direction == Vector2.Zero) return;
		_center += direction.Normalized() * (PanSpeed * (float)delta / _zoom);
		ApplyCamera();
	}

	public override void _Input(InputEvent e)
	{
		if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.Y } && _world != null)
		{
			GetViewport().SetInputAsHandled();
			RequestReturn();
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

	private void RequestReturn() => Callable.From(() =>
	{
		if (IsInsideTree() && SceneManager.Instance.PopScene(this) is Workshop workshop)
			workshop.ResumeFromResearch();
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
		foreach (var node in ResearchManager.Nodes)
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
