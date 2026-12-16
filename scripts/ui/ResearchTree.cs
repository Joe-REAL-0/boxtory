#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using static ResearchMapLayout;

public sealed partial class ResearchTree : Control
{
	private const float PanSpeed = 440f;
	private const float PanThreshold = 6f; // Viewport pixels, independent of map zoom.
	private const float ZoomStep = 1.2f;
	private const float MinZoom = 0.45f;
	private const float MaxZoom = 2.5f;
	private const float Gutter = 16;
	private const float DetailWidth = 300;
	private const float LaneLabelWidth = 82;
	private const float FramePadding = 10;
	private const float LockSize = 24;
	private const string WelcomeTechnology = "K00";
	private static readonly (ResearchCategory Category, string Name)[] Lanes =
	[
		(ResearchCategory.Main, "主线"), (ResearchCategory.Industry, "工业"),
		(ResearchCategory.Resource, "资源"), (ResearchCategory.Logistics, "物流"), (ResearchCategory.Trade, "贸易")
	];
	private static readonly Dictionary<ResearchCategory, int> LaneByCategory = Lanes
		.Select((lane, index) => (lane.Category, Index: index)).ToDictionary(lane => lane.Category, lane => lane.Index);
	private enum NodeState { Locked, Unavailable, Ready, Queued, Running, Unlocked }
	private sealed record Card(ResearchNode Node, ChamferPanelContainer Panel, Control Content, Button Button, Control Lock, Label? Summary, Label? Status, Label? Data, StatusDotControl? Lamp)
	{
		internal NodeState State = NodeState.Locked;
	}
	private sealed record Route(Card Source, Card Target, Vector2[] Points, bool Main);
	private readonly Dictionary<string, Card> _cards = new(StringComparer.Ordinal);
	private readonly List<Route> _routes = new();
	private readonly List<string> _shownQueue = new();
	private bool _fromWorkshop;
	private ResearchNode? _selected;
	private IReadOnlyList<ResearchNode> _nodes = Array.Empty<ResearchNode>();
	private ResearchNode? _focus;
	private int _shownStoredData;
	private int _shownCapacity;
	private int _shownData = -1;
	private int _shownUnlocks = -1;
	private bool _cameraMoved;
	private Vector2? _lastPointer;
	private bool _dragging, _doubleClick;
	private Credits _shownFunds;
	private int _shownZoom = -1;
	private ChamferPanelContainer _mapFrame = null!;
	private Label _mapSummary = null!;
	private Label _zoomReadout = null!;
	private Control _mapViewport = null!;
	private readonly Label[] _laneLabels = new Label[Lanes.Length];
	private float[] _laneBounds = null!;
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
	private Label _dataBalance = null!;
	private ColorRect _progress = null!;
	private GridContainer _buildings = null!;
	private Label _buildingNames = null!;
	private GridContainer _items = null!;
	private VBoxContainer _recipes = null!;
	private Label _features = null!;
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
		Select(_focus != null && research.IsRevealed(_focus) ? _focus : null);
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
		var title = Caption("科技树", 20, style.InkPrimary, bold: true);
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
			Name = "MapViewport", ClipContents = true, MouseFilter = MouseFilterEnum.Stop,
			MouseDefaultCursorShape = CursorShape.Move, SizeFlagsHorizontal = SizeFlags.ExpandFill
		};
		chart.AddChild(_mapViewport);
		_mapViewport.Draw += DrawMapBackground;
		_mapViewport.GuiInput += e => HandleMapPointer(e, _mapViewport, null);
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
		var layout = new ResearchMapLayout(_nodes, LaneByCategory);
		_laneBounds = layout.LaneBounds;
		_map.Size = layout.Size;
		foreach (var node in _nodes) AddNodeCard(node, layout.Positions[node.Id]);
		foreach (var (source, target, points, main) in layout.Routes)
			_routes.Add(new Route(_cards[source], _cards[target], points, main));
	}

	private void AddNodeCard(ResearchNode node, Vector2 position)
	{
		var style = StyleManager.Instance;
		var panel = new ChamferPanelContainer
		{
			Cut = 7, Position = position, Size = CardSize, BlackOutline = true, MouseFilter = MouseFilterEnum.Ignore
		};
		_map.AddChild(panel);
		var lockIcon = LockIcon((int)LockSize);
		lockIcon.Name = $"Lock{node.Id}";
		lockIcon.Size = Vector2.One * LockSize;
		lockIcon.Position = position + (CardSize - lockIcon.Size) * 0.5f;
		_map.AddChild(lockIcon);

		var text = Column(1);
		text.Alignment = BoxContainer.AlignmentMode.Center;
		text.Hide();
		AddInset(panel, text, 4, 10);
		var title = Caption(node.Name, 16, style.InkPrimary, bold: true);
		title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		text.AddChild(title);
		Label? summary = null;
		Label? status = null;
		Label? data = null;
		StatusDotControl? lamp = null;
		if (node.Id != WelcomeTechnology)
		{
			string rewards = RewardSummary(node);
			if (rewards.Length > 0)
			{
				summary = Caption(rewards, 13, style.InkSecondary);
				summary.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
				text.AddChild(summary);
			}
			var indicator = Row(4);
			text.AddChild(indicator);
			lamp = new StatusDotControl { CustomMinimumSize = new Vector2(12, 16) };
			indicator.AddChild(lamp);
			status = Caption("", 12, style.InkSecondary);
			status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			status.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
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
			Name = node.Id, Size = CardSize, Flat = true, Visible = false, Disabled = true, FocusMode = FocusModeEnum.None,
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
		button.GuiInput += e => HandleMapPointer(e, button, node);
		_cards.Add(node.Id, new(node, panel, text, button, lockIcon, summary, status, data, lamp));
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
		_dataBalance = Wrapped("", 13, style.InkSecondary);
		dataBlock.AddChild(_dataBalance);

		_prerequisites = Wrapped("", 14, style.InkSecondary);
		Section(sheet, "前置科技").AddChild(_prerequisites);
		_features = Wrapped("", 14, style.InkSecondary);
		_features.Name = "UnlockedFeatures";
		Section(sheet, "解锁功能").AddChild(_features);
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

	private void Select(ResearchNode? node, bool refreshLanguage = false)
	{
		if (node != null && !ResearchManager.Instance.IsRevealed(node)) return;
		if (node == _selected && !refreshLanguage) { RefreshMap(); return; }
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
			if (!refreshLanguage)
			{
				_detailScroll.ScrollHorizontal = 0;
				_detailScroll.ScrollVertical = 0;
			}
			ClearChildren(_buildings);
			var buildings = new List<string>(node.Buildings.Count);
			_features.Text = string.Join("\n", node.Features.Select(FeatureText));
			((Control)_features.GetParent()).Visible = node.Features.Count != 0;
			Credits placementEstimate = 0;
			bool hasSupply = false;
			foreach (var kind in node.Buildings)
			{
				var icon = new MachineThumbControl
				{
					Name = kind.ToString(), CustomMinimumSize = new Vector2(64, 64), MouseFilter = MouseFilterEnum.Stop
				};
				icon.Configure(kind, 0);
				var definition = MachineManager.Instance.Create(kind);
				buildings.Add(L10n.Text(definition.Name));
				placementEstimate += definition.PlacementPrice;
				hasSupply |= definition.InitialItems.Count > 0;
				string hint = definition.HoverDescription;
				if (definition.IsBox)
				{
					int size = BoxGeometry.InteriorSize(definition.BoxLevel);
					hint += "\n" + L10n.Format("Lv.{0} 蓝图 · {1}×{1}", definition.BoxLevel, size);
					if (definition.BoxLevel > 1) hint += "\n" + L10n.Text("可嵌套低级工厂盒");
				}
				else if (kind == BuildingKind.Market) hint += "\n" + L10n.Text("散件结算");
				else if (kind == BuildingKind.Buyer) hint += "\n" + L10n.Text("按件采购已开放原料");
				InfoManager.Instance.Register(icon, definition.Name, hint);
				_buildings.AddChild(icon);
			}
			_buildingNames.Text = string.Join(L10n.Text("、"), buildings);
			((Control)_buildings.GetParent()).Visible = buildings.Count != 0;
			_placementEstimate.Text = placementEstimate == 0 ? "" : L10n.Format(hasSupply
				? "各部署一座新设备（含初始供料）：{0} 信用点" : "各部署一座新设备：{0} 信用点", placementEstimate);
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

	private static string FeatureText(ResearchFeature feature) => feature switch
	{
		ResearchFeature.PlotPurchases => L10n.Format("地块购买额度 +{0} 次（可累积，地价另付）", ResearchManager.PlotPurchasesPerGrant),
		ResearchFeature.Backpack => L10n.Format("启用背包：{0} 格，每格 {1} 件", ResearchManager.InitialBackpackSlots, ResearchManager.InitialBackpackStack),
		ResearchFeature.BackpackSlots => L10n.Format("背包格数：{0} → {1} 格", ResearchManager.InitialBackpackSlots, ResearchManager.ExpandedBackpackSlots),
		ResearchFeature.BackpackStack => L10n.Format("背包堆叠：每格 {0} → {1} 件", ResearchManager.InitialBackpackStack, ResearchManager.ExpandedBackpackStack),
		ResearchFeature.DataStorage => L10n.Format("科研数据容量：{0} → {1}", ResearchManager.BaseStoredDataCapacity, ResearchManager.ExpandedStoredDataCapacity),
		_ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Unknown research feature.")
	};

	private static string RewardSummary(ResearchNode node)
	{
		int count = node.Features.Count + node.Buildings.Count + node.Items.Count + node.Recipes.Count;
		if (count == 0) return "";
		string first = node.Features.Count > 0 ? FeatureText(node.Features[0])
			: node.Buildings.Count > 0 ? L10n.Text(MachineManager.Instance.GetInfo(node.Buildings[0]).Name)
			: node.Items.Count > 0 ? ItemName(node.Items[0]) : RecipeName(node.Recipes[0]);
		return count == 1 ? first : L10n.Format("{0} · 等 {1} 项", first, count);
	}

	private static string ItemName(string id) => L10n.Text(ItemManager.Instance.GetInfo(id).Name);

	private static string RecipeName(string id)
	{
		if (id == RecipeManager.PackId) return L10n.Text("货物打包");
		if (id == RecipeManager.UnpackId) return L10n.Text("货物解包");
		if (id == "upload") return L10n.Text("货物上传到背包");
		int separator = id.IndexOf(':');
		if (separator >= 0 && id[..separator] is "source" or "purchase" or "sale")
		{
			string item = ItemName(id[(separator + 1)..]);
			return id[..separator] switch
			{
				"source" => L10n.Format("箱装供货 · {0}", item),
				"purchase" => L10n.Format("按件供货资格 · {0}", item),
				"sale" => L10n.Format("出售 · {0}", item),
				_ => id
			};
		}
		var recipe = RecipeManager.Instance.GetInfo(id);
		string product = RecipeInfo.ProductName(recipe);
		return recipe.ResearchOutputMultiplier > 0 ? product : L10n.Format("制造 · {0}", product);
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
		_shownCapacity = research.StoredDataCapacity;
		_shownUnlocks = research.UnlockCount;
		var world = GameManager.Instance.ActiveWorld;
		_shownFunds = world?.Money ?? 0;
		bool hasStation = research.HasResearchStation;
		_shownQueue.Clear();
		_shownQueue.AddRange(research.Queue);
		LayoutPanes();
		_mapSummary.Text = research.PhaseOneComplete ? "第一阶段完成 · 可继续经营" : L10n.Format("已解锁 {0} / {1}", _shownUnlocks, _nodes.Count);
		foreach (var card in _cards.Values)
		{
			var node = card.Node;
			int position = _shownQueue.IndexOf(node.Id) + 1;
			bool revealed = research.IsRevealed(node);
			string? unavailable = null;
			if (research.IsUnlocked(node)) card.State = NodeState.Unlocked;
			else if (!revealed) card.State = NodeState.Locked;
			else if (position > 0) card.State = position == 1 ? NodeState.Running : NodeState.Queued;
			else
			{
				unavailable = node.RequiredFunds > 0
					? node.RequiredFunds < ResearchManager.MinimumTechPrice ? "暂不可购买"
						: world == null || research.GetPurchaseShortfall(node) > 0 ? "信用点不足" : null
					: hasStation ? null : "尚未建造研究站";
				card.State = unavailable == null ? NodeState.Ready : NodeState.Unavailable;
			}
			if (card.Button.Visible != revealed)
			{
				card.Panel.BlackOutline = !revealed;
				card.Content.Visible = revealed;
				card.Lock.Visible = !revealed;
				card.Button.Visible = revealed;
				card.Button.Disabled = !revealed;
				card.Button.MouseFilter = revealed ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
				InfoManager.Instance.Register(card.Button, revealed ? node.Name : "",
					node.RequiredData > 0 ? "单击查看 · 双击入队" : "单击查看");
			}
			Color color = StateColor(card.State);
			card.Panel.Modulate = card.State == NodeState.Unavailable ? new Color(0.65f, 0.65f, 0.65f) : Colors.White;
			card.Panel.AccentSpine = card.State is NodeState.Unlocked or NodeState.Running ? color : null;
			card.Panel.QueueRedraw();
			if (!revealed || card.Status == null || card.Lamp == null) continue;
			card.Lamp.StatusColor = LampColor(card.State);
			card.Status.Text = unavailable ?? (card.State == NodeState.Running && research.IsDataStorageFull ? "满库暂停" :
				card.State == NodeState.Ready && node.RequiredFunds > 0 ? "可购买" : StateText(card.State, position));
			card.Status.AddThemeColorOverride("font_color", color);
			if (card.Data != null) card.Data.Text = DataText(card);
		}
		_map.QueueRedraw();

		if (_selected is not ResearchNode selected) return;
		var current = _cards[selected.Id];
		if (!current.Button.Visible) { Select(null); return; }
		if (selected.Id == WelcomeTechnology) return;
		_detailStatus.Text = current.Status!.Text;
		_detailStatus.AddThemeColorOverride("font_color", StateColor(current.State));
		UpdateDataReadout(current);
		var requirements = new List<string>(selected.Prerequisites.Count);
		foreach (string id in selected.Prerequisites)
		{
			var prerequisite = _cards[id];
			string title = prerequisite.Button.Visible ? prerequisite.Node.Name : "未揭示科技";
			requirements.Add(L10n.Format(prerequisite.State == NodeState.Unlocked ? "{0} · 已解锁" : "{0} · 未解锁", L10n.Text(title)));
		}
		if (selected.RequiredData > 0) requirements.Add(L10n.Text(hasStation ? "研究站 · 已建造" : "研究站 · 未建造"));
		_prerequisites.Text = requirements.Count == 0 ? "无" : string.Join("\n", requirements);
		bool paid = selected.RequiredFunds > 0;
		_costIcon.Texture = paid ? _fundsIcon : _dataIcon;
		_costLabel.Text = paid ? "信用点" : selected.IsStartingTechnology ? "初始科技" : "研究数据";
		bool buying = paid && (current.State is NodeState.Ready or NodeState.Unavailable);
		((Control)_progress.GetParent()).Visible = selected.RequiredData > 0;
		Credits shortfall = buying ? research.GetPurchaseShortfall(selected) : 0;
		string shortfallText = shortfall > 0 ? "\n" + L10n.Format("距离可购买还差 {0} 信用点", shortfall) : "";
		_buildBudget.Visible = buying;
		_buildBudget.Text = buying ? L10n.Format("当前余额：{0}\n购买后余额：{1}\n最低周转金：{2}",
			_shownFunds, _shownFunds - selected.RequiredFunds, (Credits)ResearchManager.RequiredWorkingFunds) + shortfallText : "";
		_dataBalance.Visible = selected.RequiredData > 0 || selected.Id == ResearchManager.ResearchStationTechnology;
		if (_dataBalance.Visible)
			_dataBalance.Text = L10n.Format(research.IsDataStorageFull ? "未分配数据：{0} / {1} · 满库暂停" : "未分配数据：{0} / {1}", _shownStoredData, _shownCapacity);
		_enqueue.LabelText = current.State != NodeState.Ready ? _detailStatus.Text : paid ? "购买科技" : "加入研究队列";
		_enqueue.SetDisabledState(current.State != NodeState.Ready);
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
		NodeState.Queued => L10n.Format("队列第 {0} 项", position),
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
		? $"{(Credits)card.Node.RequiredFunds}" : card.State == NodeState.Running
			? $"{_shownData}/{card.Node.RequiredData}" : $"{card.Node.RequiredData}";

	private void OnPauseChanged(bool paused) => LayoutPanes();

	private void LayoutPanes()
	{
		_mapFrame.OffsetTop = _detail.OffsetTop = _sessionUi.ResearchContentTop;
	}

	public override void _Process(double delta)
	{
		var research = ResearchManager.Instance;
		bool changed = _shownUnlocks != research.UnlockCount || _shownQueue.Count != research.Queue.Count ||
			_shownFunds != (GameManager.Instance.ActiveWorld?.Money ?? 0) || _shownStoredData != research.StoredData || _shownCapacity != research.StoredDataCapacity;
		for (int i = 0; !changed && i < _shownQueue.Count; i++) changed = _shownQueue[i] != research.Queue[i];
		if (changed) RefreshMap();
		else if (_shownData != research.CurrentData && _shownQueue.Count > 0)
		{
			_shownData = research.CurrentData;
			var running = _cards[_shownQueue[0]];
			if (running.Data != null) running.Data.Text = DataText(running);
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

	// Godot delivers the gesture to the control that received the press, even if the pointer leaves it.
	private void HandleMapPointer(InputEvent e, Control target, ResearchNode? node)
	{
		if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
		{
			var pointer = target.GetGlobalTransform() * click.Position;
			if (click.Pressed)
			{
				_lastPointer = pointer;
				_dragging = false;
				_doubleClick = click.DoubleClick;
			}
			else if (_lastPointer.HasValue)
			{
				PanToPointer(pointer);
				_lastPointer = null;
				if (!_dragging && node != null && _mapViewport.GetGlobalRect().HasPoint(pointer) &&
					target.GetGlobalRect().HasPoint(pointer) && ResearchManager.Instance.IsRevealed(node))
				{
					if (_doubleClick && node.RequiredData > 0) ResearchManager.Instance.TryEnqueue(node.Id);
					Select(node);
				}
			}
			target.AcceptEvent();
		}
		else if (e is InputEventMouseMotion motion && _lastPointer.HasValue)
		{
			if ((motion.ButtonMask & MouseButtonMask.Left) == 0) { _lastPointer = null; return; }
			PanToPointer(target.GetGlobalTransform() * motion.Position);
			target.AcceptEvent();
		}
	}

	private void PanToPointer(Vector2 pointer)
	{
		var movement = pointer - _lastPointer!.Value;
		if (!_dragging && movement.LengthSquared() < PanThreshold * PanThreshold) return;
		_dragging = _cameraMoved = true;
		_lastPointer = pointer;
		_center -= movement / _zoom;
		ApplyCamera();
	}

	public override void _Notification(int what)
	{
		if (what == NotificationWMWindowFocusOut) _lastPointer = null;
		if (what == NotificationTranslationChanged && IsNodeReady()) Callable.From(RefreshLanguage).CallDeferred();
	}

	private void RefreshLanguage()
	{
		if (!IsInsideTree()) return;
		foreach (var card in _cards.Values)
			if (card.Summary != null) card.Summary.Text = RewardSummary(card.Node);
		Select(_selected, refreshLanguage: true);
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
			float trackCenter = (_laneBounds[i] + _laneBounds[i + 1]) / 2;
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

	private void DrawMapBackground()
	{
		var style = StyleManager.Instance;
		var well = new Rect2(Vector2.Zero, _mapViewport.Size);
		style.DrawRecessedWell(_mapViewport, well);
		var size = _mapViewport.Size;
		style.DrawCornerBrackets(_mapViewport, well.Grow(-5), style.BevelLight, 12, 1);
		var divider = new Color(style.InkSecondary, 0.35f);
		for (int lane = 1; lane < Lanes.Length; lane++)
		{
			float y = _map.Position.Y + _laneBounds[lane] * _zoom;
			if (y > 0 && y < size.Y) _mapViewport.DrawLine(new(0, y), new(size.X, y), divider, 1);
		}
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
				if (route.Main)
				{
					_map.DrawLine(route.Points[0], route.Points[^1], color, width);
					continue;
				}
				_map.DrawPolyline(route.Points, color, width);
				var end = route.Points[^1];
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
