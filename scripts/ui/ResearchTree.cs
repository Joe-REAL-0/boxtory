#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed partial class ResearchTree : Control
{
	private const float PanSpeed = 440f;
	private const float ZoomStep = 1.2f;
	private const float MinZoom = 0.45f;
	private const float MaxZoom = 2.5f;
	private const float Gutter = 16;
	private const float DetailWidth = 300;
	private const float ColumnStep = 228;
	private const float TrackStep = 92;
	private const float LaneLabelWidth = 56;
	private const float FramePadding = 10;
	private const float LockSize = 24;
	private const string WelcomeTechnology = "K00";
	private const string ResearchSample = "gravity_wave_transceiver";
	private static readonly Vector2 CardSize = new(192, 72);
	private static readonly (ResearchCategory Category, string Name)[] Lanes =
	[
		(ResearchCategory.Main, "主线"), (ResearchCategory.Industry, "工业"),
		(ResearchCategory.Resource, "资源"), (ResearchCategory.Logistics, "物流"), (ResearchCategory.Trade, "贸易")
	];
	private static readonly Dictionary<ResearchCategory, int> LaneByCategory = Lanes
		.Select((lane, index) => (lane.Category, Index: index)).ToDictionary(lane => lane.Category, lane => lane.Index);
	private enum NodeState { Locked, Ready, Queued, Running, Unlocked }
	private sealed record Card(ResearchNode Node, ChamferPanelContainer Panel, Button Button, Control Lock, Label? Status, Label? Data, StatusDotControl? Lamp)
	{
		internal NodeState State = NodeState.Locked;
	}
	private sealed record Route(Card Source, Card Target, Vector2[] Points, bool Main);
	private readonly record struct Cell(int Column, int Track);
	private readonly record struct RouteTrack(int Gap, int Slot, float Start, float End);
	private readonly Dictionary<string, Card> _cards = new(StringComparer.Ordinal);
	private readonly List<Route> _routes = new();
	private readonly List<string> _shownQueue = new();
	private bool _fromWorkshop;
	private ResearchNode? _selected;
	private IReadOnlyList<ResearchNode> _nodes = Array.Empty<ResearchNode>();
	private ResearchNode? _focus;
	private int _shownStoredData;
	private int _shownData = -1;
	private int _shownUnlocks = -1;
	private bool _cameraMoved;
	private int _shownFunds;
	private int _shownZoom = -1;
	private ChamferPanelContainer _mapFrame = null!;
	private Label _mapSummary = null!;
	private Label _zoomReadout = null!;
	private Control _mapViewport = null!;
	private readonly Label[] _laneLabels = new Label[Lanes.Length];
	private readonly int[] _laneStarts = new int[Lanes.Length + 1];
	private GlobalSessionUI _sessionUi = null!;
	private Control _map = null!;
	private Vector2 _center;
	private float _zoom = 1;

	private ChamferPanelContainer _detail = null!;
	private VBoxContainer _detailEmpty = null!;
	private ScrollContainer _detailScroll = null!;
	private BlueprintActionButton _close = null!;
	private Label _detailTitle = null!;
	private Label _description = null!;
	private Label _detailStatus = null!;
	private Label _prerequisites = null!;
	private Control _costWell = null!;
	private Label _requiredData = null!;
	private Label _costLabel = null!;
	private TextureRect _costIcon = null!;
	private Label _buildBudget = null!;
	private Label _placementEstimate = null!;
	private Label _sample = null!;
	private ColorRect _progress = null!;
	private GridContainer _buildings = null!;
	private Label _buildingNames = null!;
	private GridContainer _items = null!;
	private VBoxContainer _recipes = null!;
	private Label _capabilities = null!;
	private BlueprintActionButton _enqueue = null!;
	private Texture2D _dataIcon = null!;
	private Texture2D _fundsIcon = null!;
	private Texture2D _lockIcon = null!;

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
		_fundsIcon = GD.Load<Texture2D>("res://assets/funds.svg");
		_lockIcon = GD.Load<Texture2D>("res://assets/research_lock.svg");
		BuildMapFrame();
		BuildMap();
		BuildDetail();
		SetDetailOpen(false);
		LayoutPanes();
		_mapViewport.Resized += FrameCamera;
		var research = ResearchManager.Instance;
		ResearchNode? lastMain = null;
		foreach (var node in _nodes)
		{
			if (node.Category != ResearchCategory.Main) continue;
			if (lastMain == null || node.Column > lastMain.Column) lastMain = node;
			if (!research.IsUnlocked(node) && (_focus == null || node.Column < _focus.Column)) _focus = node;
		}
		_focus ??= lastMain;
		FrameCamera();
		GameManager.Instance.PauseChanged += OnPauseChanged;
		Select(_focus != null && research.HasPrerequisites(_focus) ? _focus : null);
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

		var chart = Row(0);
		chart.SizeFlagsVertical = SizeFlags.ExpandFill;
		body.AddChild(chart);
		var gutter = new Control
		{
			Name = "LaneLabels", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
			CustomMinimumSize = new Vector2(LaneLabelWidth, 0)
		};
		chart.AddChild(gutter);
		for (int i = 0; i < Lanes.Length; i++)
		{
			var (category, name) = Lanes[i];
			var label = Caption(name, 14, i == 0 ? style.SignalCyan : style.InkSecondary, bold: true);
			label.Name = category.ToString();
			label.Size = new Vector2(LaneLabelWidth - 8, 24);
			label.HorizontalAlignment = HorizontalAlignment.Right;
			label.VerticalAlignment = VerticalAlignment.Center;
			gutter.AddChild(label);
			_laneLabels[i] = label;
		}

		_mapViewport = new Control
		{
			Name = "MapViewport", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
			SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		chart.AddChild(_mapViewport);
		_mapViewport.Draw += DrawGrid;
		_map = new Control { Name = "ResearchMap", MouseFilter = MouseFilterEnum.Ignore };
		_mapViewport.AddChild(_map);
		_map.Draw += DrawRoutes;

		var strip = Row(8);
		body.AddChild(strip);
		foreach (var state in new[] { NodeState.Unlocked, NodeState.Ready, NodeState.Queued, NodeState.Running, NodeState.Locked })
		{
			var key = Row(2);
			key.AddChild(state == NodeState.Locked ? LockIcon(14) : new StatusDotControl { StatusColor = LampColor(state) });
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
		var byId = _nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var depths = new Dictionary<string, int>(_nodes.Count, StringComparer.Ordinal);
		int columnCount = 0;
		foreach (var node in _nodes) columnCount = Math.Max(columnCount, Depth(node) + 1);

		var counts = new int[Lanes.Length, columnCount];
		var machines = MachineManager.Instance;
		var industrialRecipes = new HashSet<string>(StringComparer.Ordinal);
		foreach (var kind in new[] { BuildingKind.Processor, BuildingKind.Assembler })
			foreach (var recipe in machines.GetInfo(kind).Recipes) industrialRecipes.Add(recipe.Id);
		var lanes = new Dictionary<string, int>(_nodes.Count, StringComparer.Ordinal);
		foreach (var node in _nodes)
		{
			var category = node.Category != ResearchCategory.Main && node.Recipes.Any(industrialRecipes.Contains)
				? ResearchCategory.Industry : node.Category;
			int lane = LaneByCategory[category];
			lanes.Add(node.Id, lane);
			counts[lane, depths[node.Id]]++;
		}
		for (int lane = 0; lane < Lanes.Length; lane++)
		{
			int height = 1;
			for (int column = 0; column < columnCount; column++) height = Math.Max(height, counts[lane, column]);
			_laneStarts[lane + 1] = _laneStarts[lane] + height;
		}

		Array.Clear(counts);
		var cells = new Dictionary<string, Cell>(_nodes.Count, StringComparer.Ordinal);
		// Independent nodes share a dependency column, including within a category.
		foreach (var node in _nodes.OrderBy(node => depths[node.Id]).ThenBy(node => node.Column))
		{
			int lane = lanes[node.Id];
			int column = depths[node.Id];
			int track = _laneStarts[lane] + counts[lane, column]++;
			cells.Add(node.Id, new(column, track));
			AddNodeCard(node, new Vector2(column * ColumnStep, track * TrackStep));
		}
		_map.Size = new Vector2((columnCount - 1) * ColumnStep + CardSize.X, (_laneStarts[^1] - 1) * TrackStep + CardSize.Y);
		BuildRoutes(cells, columnCount);

		int Depth(ResearchNode node)
		{
			if (depths.TryGetValue(node.Id, out int depth)) return depth;
			foreach (string prerequisite in node.Prerequisites)
				depth = Math.Max(depth, Depth(byId[prerequisite]) + 1);
			depths.Add(node.Id, depth);
			return depth;
		}
	}

	private void AddNodeCard(ResearchNode node, Vector2 position)
	{
		var style = StyleManager.Instance;
		var panel = new ChamferPanelContainer
		{
			Cut = 7, Position = position, Size = CardSize, Visible = false, MouseFilter = MouseFilterEnum.Ignore
		};
		_map.AddChild(panel);
		var lockIcon = LockIcon((int)LockSize);
		lockIcon.Name = $"Lock{node.Id}";
		lockIcon.Size = Vector2.One * LockSize;
		lockIcon.Position = position + (CardSize - lockIcon.Size) * 0.5f;
		_map.AddChild(lockIcon);

		var text = Column(1);
		text.Alignment = BoxContainer.AlignmentMode.Center;
		AddInset(panel, text, 4, 10);
		var title = Caption(node.Name, 16, style.InkPrimary, bold: true);
		title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		text.AddChild(title);
		Label? status = null;
		Label? data = null;
		StatusDotControl? lamp = null;
		if (node.Id != WelcomeTechnology)
		{
			string rewards = RewardSummary(node);
			if (rewards.Length > 0)
			{
				var summary = Caption(rewards, 13, style.InkSecondary);
				summary.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
				text.AddChild(summary);
			}
			var indicator = Row(4);
			text.AddChild(indicator);
			lamp = new StatusDotControl { CustomMinimumSize = new Vector2(12, 16) };
			indicator.AddChild(lamp);
			status = Caption("", 12, style.InkSecondary);
			status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			indicator.AddChild(status);
			if (!node.IsStartingTechnology)
			{
				indicator.AddChild(DataIcon(12, node.RequiredFunds > 0));
				data = Caption("", 12, style.InkSecondary, mono: true);
				indicator.AddChild(data);
			}
		}

		var button = new Button
		{
			Name = node.Id, Size = CardSize, Flat = true, Disabled = true, FocusMode = FocusModeEnum.None,
			MouseFilter = MouseFilterEnum.Ignore, MouseDefaultCursorShape = CursorShape.PointingHand
		};
		var noStyle = new StyleBoxEmpty();
		button.AddThemeStyleboxOverride("hover", noStyle);
		button.AddThemeStyleboxOverride("pressed", noStyle);
		panel.AddChild(button);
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
			if (!ResearchManager.Instance.HasPrerequisites(node)) return;
			if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
			if (click.DoubleClick && node.RequiredData > 0) ResearchManager.Instance.TryEnqueue(node.Id);
			Select(node);
		};
		_cards.Add(node.Id, new(node, panel, button, lockIcon, status, data, lamp));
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
			HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, SizeFlagsVertical = SizeFlags.ExpandFill
		};
		body.AddChild(_detailScroll);
		var sheet = Column(8);
		sheet.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_detailScroll.AddChild(sheet);
		_detailTitle = Wrapped("", 22, style.InkPrimary, bold: true);
		sheet.AddChild(_detailTitle);
		_description = Wrapped("", 14, style.InkSecondary);
		_description.Name = "Description";
		sheet.AddChild(_description);
		_detailStatus = Caption("", 14, style.InkSecondary, bold: true);
		sheet.AddChild(_detailStatus);

		_costWell = new RecessedSlotContainer();
		sheet.AddChild(_costWell);
		var dataBlock = Column(6);
		AddInset(_costWell, dataBlock, 9, 10);
		var dataRow = Row(6);
		dataBlock.AddChild(dataRow);
		_costIcon = DataIcon(16);
		dataRow.AddChild(_costIcon);
		_costLabel = Caption("研究数据", 13, style.InkSecondary);
		_costLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		dataRow.AddChild(_costLabel);
		_requiredData = Caption("", 16, style.InkPrimary, mono: true);
		_requiredData.Name = "RequiredData";
		dataRow.AddChild(_requiredData);
		var track = new ColorRect { Color = style.BorderStruct, CustomMinimumSize = new Vector2(0, 4), MouseFilter = MouseFilterEnum.Ignore };
		dataBlock.AddChild(track);
		_progress = new ColorRect { Color = style.SignalAmber, MouseFilter = MouseFilterEnum.Ignore };
		track.AddChild(_progress);
		_progress.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_buildBudget = Wrapped("", 13, style.InkSecondary);
		dataBlock.AddChild(_buildBudget);
		_placementEstimate = Wrapped("", 13, style.InkSecondary);
		dataBlock.AddChild(_placementEstimate);
		_sample = Wrapped("", 13, style.InkSecondary);
		dataBlock.AddChild(_sample);

		_prerequisites = Wrapped("", 14, style.InkSecondary);
		Section(sheet, "前置科技").AddChild(_prerequisites);
		var unlocks = Section(sheet, "解锁建筑");
		_buildingNames = Wrapped("", 14, style.InkSecondary);
		unlocks.AddChild(_buildingNames);
		_buildings = new GridContainer { Name = "BuildingIcons", Columns = 3, MouseFilter = MouseFilterEnum.Ignore };
		_buildings.AddThemeConstantOverride("h_separation", 8);
		_buildings.AddThemeConstantOverride("v_separation", 8);
		unlocks.AddChild(_buildings);
		_items = new GridContainer { Name = "UnlockedItems", Columns = 4, MouseFilter = MouseFilterEnum.Ignore };
		_items.AddThemeConstantOverride("h_separation", 8);
		_items.AddThemeConstantOverride("v_separation", 8);
		Section(sheet, "解锁物品").AddChild(_items);
		_recipes = Column(4);
		_recipes.Name = "UnlockedRecipes";
		Section(sheet, "解锁配方").AddChild(_recipes);
		_capabilities = Wrapped("", 14, style.InkSecondary);
		Section(sheet, "解锁功能").AddChild(_capabilities);

		_enqueue = new BlueprintActionButton("加入研究队列", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 38)) { Name = "Enqueue" };
		_enqueue.Pressed += Enqueue;
		body.AddChild(_enqueue);
	}

	private void SetDetailOpen(bool open)
	{
		_detailEmpty.Visible = !open;
		_close.Visible = _detailScroll.Visible = open;
		_enqueue.Visible = _selected is { IsStartingTechnology: false };
	}

	private void Select(ResearchNode? node)
	{
		if (node != null && !ResearchManager.Instance.HasPrerequisites(node)) return;
		if (node == _selected) { RefreshMap(); return; }
		if (_selected != null) _cards[_selected.Id].Button.QueueRedraw();
		_selected = node;
		SetDetailOpen(node != null);
		if (node != null)
		{
			_cards[node.Id].Button.QueueRedraw();
			bool welcome = node.Id == WelcomeTechnology;
			_detailTitle.Text = node.Name;
			_description.Text = node.Description;
			_detailStatus.Visible = _costWell.Visible = !welcome;
			((Control)_prerequisites.GetParent()).Visible = !welcome;
			_detailScroll.ScrollHorizontal = 0;
			_detailScroll.ScrollVertical = 0;
			ClearChildren(_buildings);
			var buildings = new List<string>(node.Buildings.Count);
			var capabilities = new List<string>();
			int placementEstimate = 0;
			bool hasSupply = false;
			foreach (var kind in node.Buildings)
			{
				var icon = new MachineThumbControl
				{
					Name = kind.ToString(), CustomMinimumSize = new Vector2(64, 64), MouseFilter = MouseFilterEnum.Stop
				};
				icon.Configure(kind, 0);
				var definition = MachineManager.Instance.Create(kind);
				buildings.Add(definition.Name);
				placementEstimate += definition.PlacementPrice;
				hasSupply |= definition.InitialItems.Count > 0;
				if (definition.IsBox)
				{
					int size = BoxGeometry.InteriorSize(definition.BoxLevel);
					capabilities.Add($"Lv.{definition.BoxLevel} 蓝图 · {size}×{size}");
					if (definition.BoxLevel > 1) capabilities.Add("可嵌套低级工厂盒");
				}
				else if (kind == BuildingKind.Market) capabilities.Add("散件结算");
				else if (kind == BuildingKind.Buyer) capabilities.Add("按件采购已开放原料");
				InfoManager.Instance.Register(icon, definition.Name, definition.HoverDescription);
				_buildings.AddChild(icon);
			}
			_buildingNames.Text = string.Join("、", buildings);
			((Control)_buildings.GetParent()).Visible = buildings.Count != 0;
			_placementEstimate.Text = placementEstimate == 0 ? "" :
				$"各部署一座新设备{(hasSupply ? "（含初始供料）" : "")}：{placementEstimate} 信用点";
			_placementEstimate.Visible = placementEstimate > 0;
			ClearChildren(_items);
			foreach (string id in node.Items)
			{
				var item = ItemInfo.Create();
				item.Disabled = true;
				item.MouseFilter = MouseFilterEnum.Pass;
				item.SetItem(id);
				_items.AddChild(item);
			}
			((Control)_items.GetParent()).Visible = node.Items.Count != 0;
			ClearChildren(_recipes);
			foreach (string id in node.Recipes)
			{
				var recipe = RecipeInfo.Create(RecipeManager.Instance.GetInfo(id));
				recipe.MouseFilter = MouseFilterEnum.Pass;
				InfoManager.Instance.Register(recipe, RecipeName(id));
				_recipes.AddChild(recipe);
			}
			((Control)_recipes.GetParent()).Visible = node.Recipes.Count != 0;
			_capabilities.Text = string.Join("\n", capabilities);
			((Control)_capabilities.GetParent()).Visible = capabilities.Count != 0;
		}
		RefreshMap();
	}

	private static void ClearChildren(Control container)
	{
		for (int i = container.GetChildCount() - 1; i >= 0; i--)
		{
			var child = container.GetChild(i);
			container.RemoveChild(child);
			child.QueueFree();
		}
	}

	private static string RewardSummary(ResearchNode node)
	{
		int count = node.Buildings.Count + node.Items.Count + node.Recipes.Count;
		if (count == 0) return "";
		string first = node.Buildings.Count > 0 ? MachineManager.Instance.GetInfo(node.Buildings[0]).Name
			: node.Items.Count > 0 ? ItemName(node.Items[0]) : RecipeName(node.Recipes[0]);
		return count == 1 ? first : $"{first} · 等 {count} 项";
	}

	private static string ItemName(string id) => ItemManager.Instance.GetInfo(id).Name;

	private static string RecipeName(string id)
	{
		if (id == RecipeManager.PackId) return "货物打包";
		if (id == RecipeManager.UnpackId) return "货物解包";
		int separator = id.IndexOf(':');
		if (separator >= 0)
		{
			string item = ItemName(id[(separator + 1)..]);
			return id[..separator] switch
			{
				"source" => $"箱装供货 · {item}",
				"purchase" => $"按件供货资格 · {item}",
				"sale" => $"出售 · {item}",
				"study" => $"样品检测 · {item}",
				_ => id
			};
		}
		var recipe = RecipeManager.Instance.GetInfo(id);
		return recipe.DefinedOutputs.Count > 0 && recipe.DefinedOutputs[0].ResourceId is { Length: > 0 } output
			&& ItemManager.Instance.TryGetInfo(output, out var product) && product != null ? $"制造 · {product.Name}" : id;
	}

	private void Enqueue()
	{
		if (_selected is not { } node) return;
		var research = ResearchManager.Instance;
		if (node.RequiredFunds > 0 ? research.TryPurchase(node.Id) : research.TryEnqueue(node.Id)) RefreshMap();
	}

	private void RefreshMap()
	{
		var research = ResearchManager.Instance;
		_shownData = research.CurrentData;
		_shownStoredData = research.StoredData;
		_shownUnlocks = research.UnlockCount;
		_shownFunds = GameManager.Instance.ActiveWorld?.Money ?? 0;
		_shownQueue.Clear();
		_shownQueue.AddRange(research.Queue);
		LayoutPanes();
		_mapSummary.Text = research.PhaseOneComplete ? "第一阶段完成 · 可继续经营" : $"已解锁 {_shownUnlocks} / {_nodes.Count}";
		foreach (var card in _cards.Values)
		{
			var node = card.Node;
			int position = _shownQueue.IndexOf(node.Id) + 1;
			bool revealed = research.HasPrerequisites(node);
			card.State = research.IsUnlocked(node) ? NodeState.Unlocked : !revealed ? NodeState.Locked
				: position == 1 ? NodeState.Running : position > 1 ? NodeState.Queued : NodeState.Ready;
			if (card.Panel.Visible != revealed)
			{
				card.Panel.Visible = revealed;
				card.Lock.Visible = !revealed;
				card.Button.Disabled = !revealed;
				card.Button.MouseFilter = revealed ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
				InfoManager.Instance.Register(card.Button, revealed ? node.Name : "",
					node.RequiredData > 0 ? "单击查看 · 双击入队" : "单击查看");
			}
			if (!revealed || card.Status == null || card.Lamp == null) continue;
			Color color = StateColor(card.State);
			card.Panel.AccentSpine = card.State is NodeState.Unlocked or NodeState.Running ? color : null;
			card.Panel.QueueRedraw();
			card.Lamp.StatusColor = LampColor(card.State);
			card.Status.Text = card.State == NodeState.Ready && node.RequiredFunds > 0 ? "可购买" : StateText(card.State, position);
			card.Status.AddThemeColorOverride("font_color", color);
			if (card.Data != null) card.Data.Text = DataText(card);
		}
		_map.QueueRedraw();

		if (_selected is not ResearchNode selected) return;
		var current = _cards[selected.Id];
		if (!current.Panel.Visible) { Select(null); return; }
		if (selected.Id == WelcomeTechnology) return;
		bool hasStation = research.HasResearchStation;
		_detailStatus.Text = current.Status!.Text;
		_detailStatus.AddThemeColorOverride("font_color", StateColor(current.State));
		UpdateDataReadout(current);
		var requirements = new List<string>(selected.Prerequisites.Count);
		foreach (string id in selected.Prerequisites)
		{
			var prerequisite = _cards[id];
			string title = prerequisite.Panel.Visible ? prerequisite.Node.Name : "未揭示科技";
			requirements.Add($"{title} · {(prerequisite.State == NodeState.Unlocked ? "已解锁" : "未解锁")}");
		}
		if (selected.RequiredData > 0) requirements.Add(hasStation ? "研究站 · 已建造" : "研究站 · 未建造");
		_prerequisites.Text = requirements.Count == 0 ? "无" : string.Join("\n", requirements);
		bool paid = selected.RequiredFunds > 0;
		_costIcon.Texture = paid ? _fundsIcon : _dataIcon;
		_costLabel.Text = paid ? "信用点" : selected.IsStartingTechnology ? "初始科技" : "研究数据";
		bool buying = paid && current.State == NodeState.Ready;
		((Control)_progress.GetParent()).Visible = selected.RequiredData > 0;
		long shortfall = buying ? research.GetPurchaseShortfall(selected) : 0;
		string shortfallText = shortfall > 0 ? $"\n距离可购买还差 {shortfall} 信用点" : "";
		_buildBudget.Visible = buying;
		_buildBudget.Text = buying
			? $"当前余额：{_shownFunds}\n购买后余额：{(long)_shownFunds - selected.RequiredFunds}\n最低周转金：{ResearchManager.RequiredWorkingFunds}{shortfallText}"
			: "";
		_sample.Visible = selected.RequiredData > 0 || selected.Id == ResearchManager.ResearchStationTechnology;
		UpdateSampleReadout(research);
		bool affordable = shortfall == 0 && GameManager.Instance.ActiveWorld != null;
		bool dataOnly = paid && _cards.TryGetValue(ResearchManager.ResearchStationTechnology, out var station)
			&& station.State == NodeState.Unlocked;
		_enqueue.LabelText = current.State != NodeState.Ready ? _detailStatus.Text : paid
			? dataOnly ? "已转入数据科研" : affordable ? "购买科技" : "信用点不足"
			: hasStation ? "加入研究队列" : "尚未建造研究站";
		_enqueue.SetDisabledState(current.State != NodeState.Ready || (paid ? dataOnly || !affordable : !hasStation));
	}

	private void UpdateSampleReadout(ResearchManager research)
	{
		if (_sample.Visible)
			_sample.Text = $"样品：{ItemName(ResearchSample)}（未打包）\n下一件样品：{research.GetResearchValue(ResearchSample)} 数据\n可用余量：{_shownStoredData} 数据";
	}

	private void UpdateDataReadout(Card card)
	{
		_requiredData.Text = card.Node.IsStartingTechnology ? "初始" : DataText(card);
		_progress.SetAnchor(Side.Right, card.State switch
		{
			NodeState.Unlocked => 1,
			NodeState.Running when card.Node.RequiredData > 0 => Mathf.Clamp((float)_shownData / card.Node.RequiredData, 0, 1),
			_ => 0
		}, keepOffset: true);
		_progress.Color = StateColor(card.State);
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

	private string DataText(Card card) => card.Node.RequiredFunds > 0
		? $"{card.Node.RequiredFunds}" : card.State == NodeState.Running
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
		bool changed = _shownUnlocks != research.UnlockCount || _shownQueue.Count != research.Queue.Count ||
			_shownFunds != (GameManager.Instance.ActiveWorld?.Money ?? 0) || _shownStoredData != research.StoredData;
		for (int i = 0; !changed && i < _shownQueue.Count; i++) changed = _shownQueue[i] != research.Queue[i];
		if (changed) RefreshMap();
		else if (_shownData != research.CurrentData && _shownQueue.Count > 0)
		{
			_shownData = research.CurrentData;
			var running = _cards[_shownQueue[0]];
			if (running.Data != null) running.Data.Text = DataText(running);
			if (_selected is { Id: not WelcomeTechnology })
			{
				if (running.Node == _selected) UpdateDataReadout(running);
				UpdateSampleReadout(research);
			}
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
			float openingWidth = Mathf.Min(_map.Size.X, ColumnStep + CardSize.X);
			var available = _mapViewport.Size - Vector2.One * (2 * FramePadding);
			_zoom = Mathf.Clamp(Mathf.Min(available.X / openingWidth, available.Y / _map.Size.Y), MinZoom, 1);
			float focusX = _focus == null ? 0 : _cards[_focus.Id].Panel.Position.X + CardSize.X / 2;
			_center = new Vector2(focusX, _map.Size.Y / 2);
		}
		ApplyCamera();
	}

	private void ApplyCamera()
	{
		var half = CameraOrigin() / _zoom;
		float padding = FramePadding / _zoom;
		_center = new Vector2(ClampAxis(_center.X, half.X, _map.Size.X, padding),
			ClampAxis(_center.Y, half.Y, _map.Size.Y, padding));
		_map.Scale = Vector2.One * _zoom;
		_map.Position = CameraOrigin() - _center * _zoom;
		for (int i = 0; i < _laneLabels.Length; i++)
		{
			var label = _laneLabels[i];
			float trackCenter = (_laneStarts[i] + _laneStarts[i + 1] - 1) * TrackStep / 2 + CardSize.Y / 2;
			float rowCenter = _map.Position.Y + trackCenter * _zoom;
			label.Position = new Vector2(0, rowCenter - label.Size.Y / 2);
		}
		int percent = Mathf.RoundToInt(_zoom * 100);
		if (_shownZoom != percent)
		{
			_shownZoom = percent;
			_zoomReadout.Text = $"{percent}%";
		}
		_mapViewport.QueueRedraw();
	}

	private static float ClampAxis(float center, float half, float extent, float padding) =>
		half * 2 >= extent + padding * 2 ? extent / 2 : Mathf.Clamp(center, half - padding, extent - half + padding);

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
		// Band boundaries are distinct from the ordinary background grid.
		var divider = new Color(style.InkSecondary, 0.35f);
		for (int lane = 1; lane < Lanes.Length; lane++)
		{
			float y = _map.Position.Y + (_laneStarts[lane] * TrackStep - (TrackStep - CardSize.Y) / 2) * _zoom;
			if (y > 0 && y < size.Y) _mapViewport.DrawLine(new(0, y), new(size.X, y), divider, 1);
		}
	}

	private void BuildRoutes(Dictionary<string, Cell> cells, int columnCount)
	{
		int trackCount = _laneStarts[^1];
		var occupied = new bool[trackCount, columnCount];
		var ancestors = new Dictionary<string, HashSet<string>>(_cards.Count, StringComparer.Ordinal);
		var verticalTracks = new List<RouteTrack>();
		var horizontalTracks = new List<RouteTrack>();
		foreach (var cell in cells.Values) occupied[cell.Track, cell.Column] = true;

		Card? previousMilestone = null;
		foreach (var target in _cards.Values.OrderBy(card => cells[card.Node.Id].Column))
		{
			// The milestone row is a continuous visual path, independent of branch reduction.
			bool milestone = target.Node.Category == ResearchCategory.Main;
			var previous = milestone ? previousMilestone : null;
			if (previous != null)
				_routes.Add(new Route(previous, target, [RightEdge(previous), LeftEdge(target)], Main: true));
			if (milestone) previousMilestone = target;
			var prerequisites = target.Node.Prerequisites;
			var inherited = new HashSet<string>(StringComparer.Ordinal);
			foreach (string id in prerequisites) inherited.UnionWith(ancestors[id]);
			foreach (string id in prerequisites)
			{
				if (id == previous?.Node.Id || inherited.Contains(id)) continue;
				var source = _cards[id];
				_routes.Add(new Route(source, target, RoutePoints(source, target), Main: false));
			}
			inherited.UnionWith(prerequisites);
			ancestors.Add(target.Node.Id, inherited);
		}

		Vector2[] RoutePoints(Card source, Card target)
		{
			var (left, sourceRow) = cells[source.Node.Id];
			var (right, targetRow) = cells[target.Node.Id];
			var start = RightEdge(source);
			var end = LeftEdge(target);
			if (sourceRow == targetRow && Clear(sourceRow, left + 1, right)) return [start, end];

			float GapX(int gap) => gap * ColumnStep + (CardSize.X + ColumnStep) / 2;
			// A single column gutter is enough if both horizontal leads are clear.
			if (sourceRow != targetRow)
			{
				for (int gap = right - 1; gap >= left; gap--)
				{
					if (!Clear(sourceRow, left + 1, gap + 1) || !Clear(targetRow, gap + 1, right)) continue;
					float x = GapX(gap) + TrackOffset(verticalTracks, gap, start.Y, end.Y);
					return [start, new(x, start.Y), new(x, end.Y), end];
				}
			}

			// Bypass intervening cards in a row gutter between the two column gutters.
			int rowGap = targetRow > sourceRow || targetRow == trackCount - 1 ? targetRow - 1 : targetRow;
			float y = rowGap * TrackStep + (CardSize.Y + TrackStep) / 2
				+ TrackOffset(horizontalTracks, rowGap, start.X, end.X, spacing: 2.5f);
			float exit = GapX(left) + TrackOffset(verticalTracks, left, start.Y, y);
			float entry = GapX(right - 1) + TrackOffset(verticalTracks, right - 1, y, end.Y);
			return [start, new(exit, start.Y), new(exit, y), new(entry, y), new(entry, end.Y), end];
		}

		bool Clear(int row, int first, int pastLast)
		{
			for (int column = first; column < pastLast; column++)
				if (occupied[row, column]) return false;
			return true;
		}
	}

	private static Vector2 RightEdge(Card card) => card.Panel.Position + new Vector2(CardSize.X, CardSize.Y / 2);
	private static Vector2 LeftEdge(Card card) => card.Panel.Position + new Vector2(0, CardSize.Y / 2);

	private static float TrackOffset(List<RouteTrack> tracks, int gap, float a, float b, float spacing = 4)
	{
		float start = Math.Min(a, b), end = Math.Max(a, b);
		int bestSlot = 0, fewestOverlaps = int.MaxValue;
		for (int i = 0; i < 7; i++)
		{
			int slot = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
			int overlaps = 0;
			foreach (var track in tracks)
				if (track.Gap == gap && track.Slot == slot && track.Start < end && start < track.End) overlaps++;
			if (overlaps >= fewestOverlaps) continue;
			bestSlot = slot;
			fewestOverlaps = overlaps;
			if (overlaps == 0) break;
		}
		tracks.Add(new(gap, bestSlot, start, end));
		return bestSlot * spacing;
	}

	private void DrawRoutes()
	{
		var style = StyleManager.Instance;
		DrawPass(false);
		DrawPass(true);

		void DrawPass(bool highlighted)
		{
			foreach (var route in _routes)
			{
				if ((route.Target.Node == _selected) != highlighted) continue;
				bool satisfied = route.Source.State == NodeState.Unlocked;
				Color color = highlighted ? (satisfied ? style.SignalCyan : style.SignalAmber)
					: new Color(style.InkSecondary, satisfied ? 0.65f : 0.35f);
				float width = route.Main ? 4 : 1.5f;
				if (highlighted) width += 1.5f;
				float lockInset = (CardSize.X - LockSize) / 2;
				if (route.Main)
				{
					var start = route.Points[0] - Vector2.Right * (route.Source.Panel.Visible ? 0 : lockInset);
					var finish = route.Points[^1] + Vector2.Right * (route.Target.Panel.Visible ? 0 : lockInset);
					_map.DrawLine(start, finish, color, width);
					continue;
				}
				_map.DrawPolyline(route.Points, color, width);
				var begin = route.Points[0];
				var end = route.Points[^1];
				if (!route.Source.Panel.Visible)
					_map.DrawLine(begin, begin - Vector2.Right * lockInset, color, width);
				if (!route.Target.Panel.Visible)
				{
					var lockEdge = end + Vector2.Right * lockInset;
					_map.DrawLine(end, lockEdge, color, width);
					end = lockEdge;
				}
				var tail = end - Vector2.Right * 6;
				var fin = Vector2.Down * 3;
				_map.DrawLine(tail - fin, end, color, width * 0.65f);
				_map.DrawLine(tail + fin, end, color, width * 0.65f);
			}
		}
	}

	private TextureRect LockIcon(int size) => new()
	{
		Texture = _lockIcon, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
		StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
		CustomMinimumSize = new Vector2(size, size), MouseFilter = MouseFilterEnum.Ignore
	};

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

	private TextureRect DataIcon(int size, bool funds = false) => new()
	{
		Texture = funds ? _fundsIcon : _dataIcon, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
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
