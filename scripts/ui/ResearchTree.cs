#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using static ResearchMapLayout;

public sealed partial class ResearchTree : Control
{
	private const float PanThreshold = 6f; // Viewport pixels, independent of map zoom.
	private const float MinZoom = 0.25f;
	private const float DefaultZoom = 0.65f;
	private const float MaxZoom = 1.8f;
	private const string WelcomeTechnology = "K00";
	private const float FramePadding = 10;
	private const float LeftGutter = 88f; // Screen pixels reserved left of the map for lane labels and breathing room.
	private const float BottomGutter = 58f; // Screen pixels reserved above the legend strip for the map.
	private const float RightGutter = 16f; // Screen pixels between the map and the floating detail panel's right edge.
	private const float DetailGap = 8f;
	private const float DetailWidth = 264f;
	private const float DividerThickness = 2f; // Render pixels, independent of map zoom.
	private static readonly ResearchCategory[] Lanes = [ResearchCategory.Main, ResearchCategory.Industry, ResearchCategory.Resource, ResearchCategory.Logistics, ResearchCategory.Trade];
	private static readonly Color DefaultRouteColor = new("394149");
	private static readonly Color ReadyColor = new("A6DBFF");
	private static readonly Color RunningColor = new("B4AADE");
	private static PackedScene? _cardScene, _lockScene, _buildingScene;
	private enum NodeState { Locked, Unavailable, Ready, Queued, Running, Unlocked }
	private sealed record Card(ResearchNode Node, ChamferPanelContainer Panel, Control Content, Button Button, Control Lock, Label Status, Label Data, StatusDotControl Lamp, ProgressBar Progress)
	{
		internal NodeState State = NodeState.Locked;
	}
	private sealed record Route(Card Source, Card Target, Vector2[] Points, bool Main);
	private readonly List<Route> _routes = new();
	private static readonly IReadOnlyDictionary<ResearchCategory, int> LaneByCategory = Lanes.Select((category, index) => (category, index)).ToDictionary(x => x.category, x => x.index);
	private readonly Dictionary<string, Card> _cards = new(StringComparer.Ordinal);
	private readonly List<string> _shownQueue = new();
	private readonly StyleBoxFlat _progressTrack = new() { BgColor = StyleManager.Instance.BorderStruct };
	private readonly StyleBoxFlat _progressFill = new() { BgColor = StateColor(NodeState.Running) };
	internal GlobalSessionUI? SessionUI { private get; set; }
	private ResearchNode? _selected;
	private IReadOnlyList<ResearchNode> _nodes = Array.Empty<ResearchNode>();
	private ResearchNode? _focus;
	private int _shownProgress = -1;
	private int _shownUnlocks = -1;
	private long _shownPrototypeRevision;
	private bool _cameraMoved;
	private Vector2? _lastPointer;
	private bool _dragging, _doubleClick;
	private string? _queueWaitReason;
	private bool _refreshOnShow;
	private FactoryWorld? _world;
	private int _shownZoom = -1;
	private Label _zoomReadout = null!;
	private Control _mapViewport = null!;
	private Control _mapClip = null!;
	private Control _legendFrame = null!;
	private readonly Label[] _laneLabels = new Label[Lanes.Length];
	private readonly Control[] _laneDividers = new Control[Lanes.Length - 1];
	private Vector2 _cardSize;
	private int _cardTitleSize;
	private float[] _laneBounds = null!;
	private GlobalSessionUI _sessionUi = null!;
	private Control _map = null!;
	private readonly WorkspaceCamera _camera = new(MinZoom, MaxZoom);

	private ChamferPanelContainer _detail = null!;
	private Control _detailSheet = null!;
	private ScrollContainer _detailScroll = null!;
	private Label _detailTitle = null!;
	private Label _description = null!;
	private Label _detailStatus = null!;
	private Label _prerequisites = null!;
	private Control _costWell = null!;
	private Label _requiredData = null!;
	private Label _dataCostLabel = null!, _fundsCostLabel = null!;
	private Control _prerequisiteSection = null!, _featureSection = null!, _buildingSection = null!, _itemSection = null!, _recipeSection = null!;
	private TextureRect _costIcon = null!;
	private GridContainer _buildings = null!;
	private Label _buildingNames = null!;
	private GridContainer _items = null!;
	private VBoxContainer _recipes = null!;
	private Label _features = null!;
	private BlueprintActionButton _enqueue = null!;
	private BlueprintActionButton _withdraw = null!;
	private Label _nodeProgress = null!;
	private string _progressFormat = "";
	private Texture2D _dataIcon = null!;
	private Texture2D _fundsIcon = null!;
	private string _enqueueCaption = "";

	internal Rect2? TutorialObstruction => WorkshopHud.TutorialRect(_detail);

	internal bool TryCloseDetail()
	{
		if (_selected == null) return false;
		Select(null);
		return true;
	}

	public override void _Ready()
	{
		_nodes = ResearchManager.Nodes;
		_sessionUi = SessionUI ?? SceneManager.Instance.GetSessionUI(this);
		if (SessionUI == null)
		{
			_sessionUi.WorkspaceRequested += SwitchStandaloneWorkspace;
			_sessionUi.SetActiveWorkspace(WorkspaceKind.Research);
		}
		BindChart();
		BindDetails();
		PopulateMap();
		LayoutPanes();
		_mapViewport.Resized += FrameCamera;
		_mapViewport.Resized += LayoutPanes;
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
		_world = GameManager.Instance.ActiveWorld;
		if (_world != null) _world.PurchaseCompleted += OnPurchaseCompleted;
		GameManager.Instance.PauseChanged += OnPauseChanged;
		RefreshMap();
	}

	public override void _ExitTree()
	{
		if (SessionUI == null && _sessionUi != null) _sessionUi.WorkspaceRequested -= SwitchStandaloneWorkspace;
		if (_world != null) _world.PurchaseCompleted -= OnPurchaseCompleted;
		GameManager.Instance.PauseChanged -= OnPauseChanged;
	}

	private void OnPurchaseCompleted(PlacedBuilding building)
	{
		if (building.Kind == BuildingKind.ResearchLab || building.Box != null) _refreshOnShow = true;
	}

	private void SwitchStandaloneWorkspace(WorkspaceKind kind)
	{
		if (kind == WorkspaceKind.Research) return;
		var tree = GetTree();
		void OpenBlueprints()
		{
			tree.SceneChanged -= OpenBlueprints;
			if (tree.CurrentScene is Workshop workshop) workshop.ShowWorkspace(WorkspaceKind.Blueprints);
		}
		if (kind == WorkspaceKind.Blueprints) tree.SceneChanged += OpenBlueprints;
		var result = tree.ChangeSceneToFile("res://scene/workbench.tscn");
		if (result != Error.Ok)
		{
			tree.SceneChanged -= OpenBlueprints;
			GD.PushError($"Cannot open workshop: {result}");
		}
	}

	private void BindChart()
	{
		_zoomReadout = GetNode<Label>("%ZoomReadout");
		_mapViewport = GetNode<Control>("%MapViewport");
		_mapClip = GetNode<Control>("%MapClip");
		_legendFrame = GetNode<Control>("%LegendFrame");
		_map = GetNode<Control>("%ResearchMap");
		for (int i = 0; i < Lanes.Length; i++)
		{
			_laneLabels[i] = GetNode<Label>($"%{Lanes[i]}");
			if (i != 0) _laneDividers[i - 1] = GetNode<Control>($"%{Lanes[i]}Divider");
		}
		_mapViewport.GuiInput += e => HandleMapPointer(e, _mapViewport, null);
		_map.Draw += DrawRoutes;
	}

	private void PopulateMap()
	{
		var first = GetNode<ChamferPanelContainer>("%FirstCard");
		_cardSize = first.Size.Max(first.GetCombinedMinimumSize());
		_cardTitleSize = first.GetNode<Label>("%Title").GetThemeFontSize("font_size");
		var layout = new ResearchMapLayout(_nodes, LaneByCategory, _cardSize);
		_laneBounds = layout.LaneBounds;
		_map.Size = layout.Size;
		for (int i = 0; i < _nodes.Count; i++)
		{
			var node = _nodes[i];
			var panel = i == 0 ? first : (_cardScene ??= GD.Load<PackedScene>("res://scene/prefab/research/research_card.tscn")).Instantiate<ChamferPanelContainer>();
			if (i != 0) _map.AddChild(panel);
			panel.Size = _cardSize;
			panel.Position = layout.Positions[node.Id];
			BindCard(panel, node);
		}
		foreach (var (source, target, points, main) in layout.Routes)
			_routes.Add(new Route(_cards[source], _cards[target], points, main));
	}

	private void BindCard(ChamferPanelContainer panel, ResearchNode node)
	{
		var lockIcon = (_lockScene ??= GD.Load<PackedScene>("res://scene/prefab/research/research_lock.tscn")).Instantiate<Control>();
		lockIcon.Name = $"Lock{node.Id}";
		lockIcon.Position = panel.Position + (panel.Size - lockIcon.Size) / 2;
		_map.AddChild(lockIcon);

		bool welcome = node.Id == WelcomeTechnology;
		var content = panel.GetNode<Control>("%Content");
		var (machine, texture) = ResearchIcon.Resolve(node, _dataIcon);
		var itemIcon = panel.GetNode<TextureRect>("%ItemIcon");
		if (machine is BuildingKind kind)
		{
			var machineIcon = panel.GetNode<MachineThumbControl>("%MachineIcon");
			machineIcon.Configure(kind, 0);
			machineIcon.Show();
			itemIcon.Hide();
		}
		else itemIcon.Texture = texture;
		var title = panel.GetNode<Label>("%Title");
		title.Text = node.Name;
		// Keep the original title row height so shrinking text doesn't move the reward or progress.
		title.CustomMinimumSize = new Vector2(title.CustomMinimumSize.X, title.GetCombinedMinimumSize().Y);
		title.Resized += () => FitCardTitle(title);
		var summary = panel.GetNode<Label>("%Summary");
		summary.Text = welcome ? "" : RewardSummary(node);
		summary.Visible = summary.Text.Length != 0;
		panel.GetNode<Control>("%Indicator").Visible = !welcome;
		var data = panel.GetNode<Label>("%Data");
		var icon = panel.GetNode<TextureRect>("%CostIcon");
		icon.Texture = node.RequiredFunds > 0 ? _fundsIcon : _dataIcon;
		icon.Visible = data.Visible = !node.IsStartingTechnology;
		var button = panel.GetNode<Button>("%Select");
		button.Name = node.Id;
		var card = new Card(node, panel, content, button, lockIcon, panel.GetNode<Label>("%Status"), data, panel.GetNode<StatusDotControl>("%Lamp"), panel.GetNode<ProgressBar>("%Progress"));
		card.Progress.AddThemeStyleboxOverride("background", _progressTrack);
		card.Progress.AddThemeStyleboxOverride("fill", _progressFill);
		panel.BlackOutline = true;
		button.Hide();
		button.Disabled = true;
		button.MouseFilter = MouseFilterEnum.Ignore;
		content.Hide();
		button.GuiInput += e => HandleMapPointer(e, button, node);
		_cards.Add(node.Id, card);
	}

	private void FitCardTitle(Label title)
	{
		float width = title.Size.X;
		if (width <= 0) return; // A newly revealed card gets its width from the container.
		string text = L10n.Text(title.Text);
		var font = title.GetThemeFont("font");
		int size = _cardTitleSize;
		while (size > 1 && font.GetStringSize(text, fontSize: size).X > width) size--;
		if (title.GetThemeFontSize("font_size") != size) title.AddThemeFontSizeOverride("font_size", size);
	}

	private void BindDetails()
	{
		_detail = GetNode<ChamferPanelContainer>("%ResearchDetail");
		GetNode<BlueprintActionButton>("%CloseDetail").Pressed += () => TryCloseDetail();
		_detailScroll = GetNode<ScrollContainer>("%DetailScroll");
		StyleManager.Instance.StyleScrollContainer(_detailScroll);
		_detailSheet = _detailScroll.GetNode<Control>("Sheet");
		_mapViewport.Resized += FitDetail;
		_detailTitle = GetNode<Label>("%DetailTitle");
		_description = GetNode<Label>("%Description");
		_detailStatus = GetNode<Label>("%DetailStatus");
		_costWell = GetNode<Control>("%CostWell");
		_costIcon = GetNode<TextureRect>("%CostIcon");
		_dataIcon = _costIcon.Texture;
		_fundsIcon = GD.Load<Texture2D>("res://assets/funds.svg");
		_dataCostLabel = GetNode<Label>("%DataCostLabel");
		_fundsCostLabel = GetNode<Label>("%FundsCostLabel");
		_requiredData = GetNode<Label>("%RequiredData");
		_prerequisites = GetNode<Label>("%Prerequisites");
		_features = GetNode<Label>("%UnlockedFeatures");
		_buildingNames = GetNode<Label>("%BuildingNames");
		_buildings = GetNode<GridContainer>("%BuildingIcons");
		_items = GetNode<GridContainer>("%UnlockedItems");
		_recipes = GetNode<VBoxContainer>("%UnlockedRecipes");
		_prerequisiteSection = GetNode<Control>("%PrerequisiteSection");
		_featureSection = GetNode<Control>("%FeatureSection");
		_buildingSection = GetNode<Control>("%BuildingSection");
		_itemSection = GetNode<Control>("%ItemSection");
		_recipeSection = GetNode<Control>("%RecipeSection");
		_enqueue = GetNode<BlueprintActionButton>("%Enqueue");
		_enqueueCaption = _enqueue.Text;
		_enqueue.Pressed += Enqueue;
		_withdraw = GetNode<BlueprintActionButton>("%Withdraw");
		_withdraw.Pressed += Withdraw;
		_nodeProgress = GetNode<Label>("%NodeProgress");
		_progressFormat = _nodeProgress.Text;
	}

	private void SetDetailOpen(bool open)
	{
		_detail.Visible = open;
		_withdraw.Hide();
	}

	private void Select(ResearchNode? node, bool refreshLanguage = false)
	{
		if (node != null && !ResearchManager.Instance.IsRevealed(node)) return;
		if (node == _selected && !refreshLanguage) { RefreshMap(); return; }
		_selected = node;
		SetDetailOpen(node != null);
		if (node != null)
		{
			bool welcome = node.Id == WelcomeTechnology;
			_detailTitle.Text = L10n.Text(node.Name);
			_description.Text = L10n.Text(node.Description);
			_detailStatus.Visible = !welcome;
			_costWell.Visible = !node.IsStartingTechnology;
			_nodeProgress.Visible = _costWell.Visible;
			if (_costWell.Visible)
			{
				bool paid = node.RequiredFunds > 0;
				_costIcon.Texture = paid ? _fundsIcon : _dataIcon;
				_fundsCostLabel.Visible = paid;
				_dataCostLabel.Visible = !paid;
				_requiredData.Text = ((Credits)node.RequiredProgress).ToString();
			}
			_prerequisiteSection.Visible = !welcome;
			_detailScroll.ScrollHorizontal = 0;
			_detailScroll.ScrollVertical = 0;
			ClearChildren(_buildings);
			var buildings = new List<string>(node.Buildings.Count);
			_features.Text = string.Join("\n", node.Features.Select(FeatureText));
			_featureSection.Visible = node.Features.Count != 0;
			foreach (var kind in node.Buildings)
			{
				var icon = (_buildingScene ??= GD.Load<PackedScene>("res://scene/prefab/research/research_building.tscn")).Instantiate<MachineThumbControl>();
				icon.Name = kind.ToString();
				icon.Configure(kind, 0);
				var definition = MachineManager.Instance.Create(kind);
				buildings.Add(L10n.Text(definition.Name));
				string hint = definition.HoverDescription;
				if (definition.IsBox)
				{
					int size = BoxGeometry.InteriorSize(definition.BoxLevel);
					hint += "\n" + L10n.Format("ui.lv_blueprint_d86f82", definition.BoxLevel, size);
					hint += "\n" + L10n.Format("ui.maximum_nesting_depth", BoxGeometry.MaxNestingDepth(definition.BoxLevel));
				}
				else if (kind == BuildingKind.Market) hint += "\n" + L10n.Text("ui.sells_loose_items");
				else if (kind == BuildingKind.Buyer) hint += "\n" + L10n.Text("ui.buys_unlocked_materials_individually");
				InfoManager.Instance.Register(icon, definition.Name, hint);
				_buildings.AddChild(icon);
			}
			_buildingNames.Text = string.Join(L10n.Text("game.text_611e05"), buildings);
			_buildingSection.Visible = buildings.Count != 0;
			ClearChildren(_items);
			foreach (string id in node.Items)
			{
				var item = ItemInfo.Create();
				item.Disabled = true;
				item.MouseFilter = MouseFilterEnum.Pass;
				item.SetItem(id);
				_items.AddChild(item);
			}
			_itemSection.Visible = node.Items.Count != 0;
			ClearChildren(_recipes);
			foreach (string id in node.Recipes)
			{
				var recipe = RecipeInfo.Create(RecipeManager.Instance.GetInfo(id));
				recipe.MouseFilter = MouseFilterEnum.Pass;
				InfoManager.Instance.Register(recipe, RecipeName(id));
				_recipes.AddChild(recipe);
			}
			_recipeSection.Visible = node.Recipes.Count != 0;
		}
		RefreshMap();
		if (node != null && !refreshLanguage)
		{
			var card = _cards[node.Id].Panel.GetGlobalRect();
			var inspector = _detail.GetGlobalRect().Grow(FramePadding);
			if (card.Intersects(inspector))
			{
				_cameraMoved = true;
				_camera.MoveTo(_camera.Center + Vector2.Right * ((card.End.X - inspector.Position.X) / _camera.Zoom));
			}
			ApplyCamera();
		}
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
		ResearchFeature.CentralPlotExpansion => L10n.Format("ui.central_plot_expansion", 3, 5),
		ResearchFeature.CoreSeven => L10n.Format("ui.central_plot_expansion", 5, 7),
		ResearchFeature.CoreNine => L10n.Format("ui.central_plot_expansion", 7, 9),
		ResearchFeature.PlotPurchases => L10n.Format("ui.buy_more_plots_allowances_stack_land_costs_extra", ResearchManager.FirstPlotGrant),
		ResearchFeature.ExtraPlotPurchases => L10n.Format("ui.buy_more_plots_allowances_stack_land_costs_extra", ResearchManager.ExtraPlotGrant),
		ResearchFeature.AllPlots => L10n.Text("ui.all_plot_purchases"),
		ResearchFeature.Backpack => L10n.Format("ui.unlock_backpack_slots_items_per_slot", ResearchManager.InitialBackpackSlots, ResearchManager.InitialBackpackStack),
		ResearchFeature.BackpackSlots => L10n.Format("ui.backpack_slots", ResearchManager.InitialBackpackSlots, ResearchManager.ExpandedBackpackSlots),
		ResearchFeature.BackpackStack => L10n.Format("ui.items_per_slot", ResearchManager.InitialBackpackStack, ResearchManager.ExpandedBackpackStack),
		ResearchFeature.DataStorage => StorageUpgradeText(ResearchManager.BaseStoredDataCapacity, ResearchManager.Tier1StoredDataCapacity),
		ResearchFeature.DataStorageII => StorageUpgradeText(ResearchManager.Tier1StoredDataCapacity, ResearchManager.Tier2StoredDataCapacity),
		ResearchFeature.DataStorageIII => StorageUpgradeText(ResearchManager.Tier2StoredDataCapacity, ResearchManager.Tier3StoredDataCapacity),
		_ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Unknown research feature.")
	};

	private static string StorageUpgradeText(int from, int to) => L10n.Format("ui.data_capacity", (Credits)from, (Credits)to);

	private static string RewardSummary(ResearchNode node)
	{
		int count = node.Features.Count + node.Buildings.Count + node.Items.Count + node.Recipes.Count;
		if (count == 0) return "";
		string first = node.Features.Count > 0 ? FeatureText(node.Features[0])
			: node.Buildings.Count > 0 ? L10n.Text(MachineManager.Instance.GetInfo(node.Buildings[0]).Name)
			: node.Items.Count > 0 ? L10n.Text(ItemName(node.Items[0])) : RecipeName(node.Recipes[0]);
		return count == 1 ? first : L10n.Format("ui.total", first, count);
	}

	private static string ItemName(string id) => ItemManager.Instance.GetInfo(id).Name;

	private static string RecipeName(string id)
	{
		if (id == RecipeManager.PackId) return L10n.Text("ui.pack_goods");
		if (id == RecipeManager.UnpackId) return L10n.Text("ui.unpack_goods");
		if (id == "upload") return L10n.Text("ui.upload_goods_to_backpack");
		int separator = id.IndexOf(':');
		if (separator >= 0 && id[..separator] is "source" or "purchase" or "sale")
		{
			string item = L10n.Text(ItemName(id[(separator + 1)..]));
			return id[..separator] switch
			{
				"source" => L10n.Format("ui.boxed_supply", item),
				"purchase" => L10n.Format("ui.buy_individually", item),
				"sale" => L10n.Format("ui.sell", item),
				_ => id
			};
		}
		var recipe = RecipeManager.Instance.GetInfo(id);
		return recipe.ResearchOutputMultiplier > 0 ? RecipeInfo.ProductName(recipe) : L10n.Format("ui.make", RecipeInfo.ProductName(recipe));
	}

	private void Enqueue()
	{
		if (_selected is not { } node) return;
		var research = ResearchManager.Instance;
		if (research.TryEnqueue(node.Id)) RefreshMap();
	}

	private void Withdraw()
	{
		if (_selected is { } node && ResearchManager.Instance.TryWithdraw(node.Id))
			RefreshMap();
	}

	private void RefreshMap()
	{
		var research = ResearchManager.Instance;
		_shownProgress = research.CurrentProgress;
		_shownUnlocks = research.UnlockCount;
		_shownPrototypeRevision = PrototypeCatalog.Revision;
		var world = GameManager.Instance.ActiveWorld;
		_queueWaitReason = research.QueueWaitReason;
		bool hasStation = research.HasResearchStation;
		_refreshOnShow = false;
		_shownQueue.Clear();
		_shownQueue.AddRange(research.Queue);
		LayoutPanes();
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
				unavailable = world == null ? "ui.no_factory_loaded" : node.RequiredData > 0 && !hasStation ? "ui.research_station_needed" : null;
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
					L10n.Text(node.RequiredFunds > 0 ? "ui.open_the_details_to_add_this_project_to_the_queue" : "ui.click_for_details_double_click_to_queue"));
			}
			Color color = StateColor(card.State);
			// Unavailable degrades text only; the card keeps its normal surface and icon colors.
			if (!revealed) continue;
			if (node.Id == WelcomeTechnology)
			{
				card.Panel.GetNode<Control>("%Indicator").Visible = card.State != NodeState.Unlocked;
				if (card.State == NodeState.Unlocked) continue;
			}
			card.Lamp.StatusColor = LampColor(card.State);
			card.Status.Text = unavailable ?? (card.State == NodeState.Running ? _queueWaitReason : null) ?? StateText(card.State, position);
			card.Status.AddThemeColorOverride("font_color", color);
			UpdateCardProgress(card, research.GetProgress(node));
		}
		Color? selectedColor = _selected == null ? null : LampColor(_cards[_selected.Id].State);
		foreach (var card in _cards.Values)
		{
			bool isSelected = card.Node == _selected;
			bool prerequisite = _selected?.Prerequisites.Contains(card.Node.Id) ?? false;
			card.Panel.HighlightBorder = isSelected ? selectedColor : null;
			card.Panel.BorderColor = isSelected ? null : prerequisite ? selectedColor : null;
			card.Panel.QueueRedraw();
		}
		_map.QueueRedraw();

		if (_selected is not ResearchNode selected) return;
		var current = _cards[selected.Id];
		if (!current.Button.Visible) { Select(null); return; }
		_enqueue.Visible = !selected.IsStartingTechnology || current.State != NodeState.Unlocked && ResearchManager.IsResearchable(selected);
		if (selected.Id == WelcomeTechnology)
		{
			_detailStatus.Visible = current.State != NodeState.Unlocked;
			if (current.State == NodeState.Unlocked) { _withdraw.Hide(); return; }
		}
		_detailStatus.Text = current.Status.Text;
		_detailStatus.AddThemeColorOverride("font_color", StateColor(current.State));
		if (_nodeProgress.Visible) ShowProgress(selected, research.GetProgress(selected));
		var requirements = new List<string>(selected.Prerequisites.Count);
		foreach (string id in selected.Prerequisites)
		{
			var prerequisite = _cards[id];
			string title = prerequisite.Button.Visible ? L10n.Text(prerequisite.Node.Name) : L10n.Text("ui.unknown_tech");
			requirements.Add(L10n.Format("{0} · {1}", title, L10n.Text(prerequisite.State == NodeState.Unlocked ? "ui.unlocked_59c3ed" : "ui.locked_b25a50")));
		}
		if (selected.RequiredData > 0) requirements.Add(L10n.Text(hasStation ? "ui.research_station_built" : "ui.research_station_not_built"));
		_prerequisites.Text = requirements.Count == 0 ? L10n.Text("ui.none") : string.Join("\n", requirements);
		_enqueue.Text = current.State != NodeState.Ready ? _detailStatus.Text : _enqueueCaption;
		_enqueue.SetDisabledState(current.State != NodeState.Ready);
		_withdraw.Visible = current.State is NodeState.Queued or NodeState.Running;
	}

	private static string StateText(NodeState state, int position) => state switch
	{
		NodeState.Unlocked => "ui.unlocked_59c3ed",
		NodeState.Running => "ui.researching",
		NodeState.Queued => L10n.Format("ui.queue", position),
		NodeState.Ready => "ui.ready",
		_ => "ui.locked_7bf7f8"
	};

	private static Color StateColor(NodeState state)
	{
		var style = StyleManager.Instance;
		return state switch
		{
			NodeState.Unlocked => style.SignalCyan,
			NodeState.Running => RunningColor,
			NodeState.Queued => style.ToggleBlue,
			NodeState.Ready => ReadyColor,
			NodeState.Unavailable => style.InkMuted,
			_ => style.InkSecondary
		};
	}

	private static Color LampColor(NodeState state) => state switch
	{
		NodeState.Locked => StyleManager.Instance.InkMuted,
		_ => StateColor(state)
	};

	private static void UpdateCardProgress(Card card, int progress)
	{
		int required = card.Node.RequiredProgress;
		if (card.Data.Visible) card.Data.Text = $"{(Credits)progress}/{(Credits)required}";
		bool visible = card.State is NodeState.Running or NodeState.Queued || (progress > 0 && progress < required);
		if (visible) card.Progress.Ratio = required > 0 ? (double)progress / required : 0;
		card.Progress.Visible = visible;
	}

	private void ShowProgress(ResearchNode node, int progress) => _nodeProgress.Text =
		L10n.Format(_progressFormat, (Credits)progress, (Credits)node.RequiredProgress);

	private void OnPauseChanged(bool paused) => LayoutPanes();

	private void LayoutPanes()
	{
		_mapViewport.OffsetTop = _sessionUi.ResearchContentTop;
		_mapClip.OffsetLeft = LeftGutter;
		_mapClip.OffsetRight = -RightReserve;
		_mapClip.OffsetBottom = -BottomReserve;
		FitDetail();
		ApplyCamera();
	}

	// Space reserved at the bottom for the legend strip: its height plus a small gap.
	private float BottomReserve
	{
		get
		{
			float legendTop = _legendFrame.Position.Y;
			return legendTop > 0 ? _mapViewport.Size.Y - legendTop + FramePadding : BottomGutter;
		}
	}

	private void FitDetail()
	{
		_detail.OffsetRight = -RightGutter;
		_detail.OffsetLeft = -RightGutter - DetailWidth;
		_detailScroll.CustomMinimumSize = Vector2.Zero;
		// Start below the global research queue when it is showing, and fill down to the legend strip.
		float top = 0f;
		if (_sessionUi.ResearchQueue.IsVisibleInTree())
		{
			float queueBottom = _sessionUi.ResearchQueue.GetGlobalRect().End.Y - _mapViewport.GetGlobalRect().Position.Y + FramePadding;
			if (queueBottom > 0) top = queueBottom;
		}
		float bottom = Mathf.Max(top, _legendFrame.Position.Y > 0 ? _legendFrame.Position.Y - FramePadding : _mapViewport.Size.Y - BottomGutter);
		_detail.OffsetTop = top;
		_detail.OffsetBottom = bottom;
	}

	public override void _Process(double delta)
	{
		var research = ResearchManager.Instance;
		bool changed = _refreshOnShow || _shownPrototypeRevision != PrototypeCatalog.Revision ||
			_shownUnlocks != research.UnlockCount || _shownQueue.Count != research.Queue.Count || _queueWaitReason != research.QueueWaitReason;
		for (int i = 0; !changed && i < _shownQueue.Count; i++) changed = _shownQueue[i] != research.Queue[i];
		if (changed) RefreshMap();
		else if (_shownProgress != research.CurrentProgress && _shownQueue.Count > 0)
		{
			_shownProgress = research.CurrentProgress;
			var running = _cards[_shownQueue[0]];
			UpdateCardProgress(running, _shownProgress);
			if (_selected?.Id == running.Node.Id) ShowProgress(running.Node, _shownProgress);
		}
		if (MapInputBlocked) { _lastPointer = null; return; }
		if (_camera.Pan(delta, !_lastPointer.HasValue, CameraBounds()))
		{
			_cameraMoved = true;
			ApplyCamera();
		}
	}

	// Godot delivers the gesture to the control that received the press, even if the pointer leaves it.
	private void HandleMapPointer(InputEvent e, Control target, ResearchNode? node)
	{
		if (MapInputBlocked) { _lastPointer = null; return; }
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
					if (_doubleClick && node.RequiredFunds == 0) ResearchManager.Instance.TryEnqueue(node.Id);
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
		_camera.MoveTo(_camera.Center - movement / _camera.Zoom);
		ApplyCamera();
	}

	public override void _Notification(int what)
	{
		if (what == NotificationWMWindowFocusOut) _lastPointer = null;
		else if (what == NotificationVisibilityChanged)
		{
			_lastPointer = null;
			_refreshOnShow = true;
			if (IsNodeReady() && IsVisibleInTree())
			{
				_camera.Reset(_camera.Center, DefaultZoom);
				ApplyCamera();
			}
		}
		else if (what == NotificationTranslationChanged && IsNodeReady())
		{
			foreach (var card in _cards.Values)
			{
				FitCardTitle(card.Panel.GetNode<Label>("%Title"));
				var summary = card.Panel.GetNode<Label>("%Summary");
				summary.Text = card.Node.Id == WelcomeTechnology ? "" : RewardSummary(card.Node);
			}
			Select(_selected, refreshLanguage: true);
		}
	}

	private bool MapInputBlocked => !IsVisibleInTree() || _sessionUi.Menu.Visible;

	public override void _Input(InputEvent e)
	{
		if (MapInputBlocked || !WorkspaceCamera.TryGetZoomPointer(e, out var pointer)) return;
		var viewport = _mapClip.GetGlobalRect();
		if (!viewport.HasPoint(pointer) || (_detail.Visible && _detail.GetGlobalRect().HasPoint(pointer)) ||
			_sessionUi.BlocksWorld(pointer)) return;
		// The screen-space gutter changes size in map units when zooming. Clamp after the new zoom is known.
		if (_camera.ZoomAt(e, pointer - viewport.GetCenter(), new Rect2(Vector2.One * -1e5f, Vector2.One * 2e5f)))
		{
			_cameraMoved = true;
			ApplyCamera();
		}
		GetViewport().SetInputAsHandled();
	}

	public override void _UnhandledKeyInput(InputEvent e)
	{
		if (SessionUI != null || MapInputBlocked || e is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
		GetViewport().SetInputAsHandled();
		if (!TryCloseDetail()) SwitchStandaloneWorkspace(WorkspaceKind.Factory);
	}

	private Vector2 CameraOrigin() => _mapClip.Size * 0.5f;

	private void FrameCamera()
	{
		if (!_cameraMoved && _mapViewport.Size.X > 48 && _mapViewport.Size.Y > 32)
		{
			float focusX = _focus == null ? 0 : _cards[_focus.Id].Panel.Position.X + _cardSize.X / 2;
			_camera.Reset(new Vector2(focusX, _map.Size.Y / 2), DefaultZoom);
		}
		ApplyCamera();
	}

	private void ApplyCamera()
	{
		var bounds = CameraBounds();
		var center = _camera.Center.Clamp(bounds.Position, bounds.End);
		if (center != _camera.Center) _camera.MoveTo(center);
		float zoom = _camera.Zoom;
		_map.Scale = Vector2.One * zoom;
		_map.Position = CameraOrigin() - center * zoom;
		var viewportToPixels = GetViewport().GetFinalTransform() * _mapViewport.GetGlobalTransformWithCanvas();
		float pixelsPerUnit = viewportToPixels.Y.Y;
		for (int i = 0; i < _laneLabels.Length; i++)
		{
			var label = _laneLabels[i];
			float trackCenter = (_laneBounds[i] + _laneBounds[i + 1]) / 2;
			float rowCenter = _map.Position.Y + trackCenter * zoom;
			label.Position = new Vector2(label.Position.X, rowCenter - label.Size.Y / 2);
			if (i != 0)
			{
				var divider = _laneDividers[i - 1];
				float centerY = _map.Position.Y + _laneBounds[i] * zoom;
				float topPixel = Mathf.Round(viewportToPixels.Origin.Y + centerY * pixelsPerUnit - DividerThickness / 2);
				float top = (topPixel - viewportToPixels.Origin.Y) / pixelsPerUnit;
				divider.OffsetTop = top;
				divider.OffsetBottom = top + DividerThickness / pixelsPerUnit;
			}
		}
		int percent = Mathf.RoundToInt(zoom * 100);
		if (_shownZoom != percent)
		{
			_shownZoom = percent;
			_zoomReadout.Text = $"{percent}%";
		}
	}
	private float RightReserve => _detail.Visible ? RightGutter + DetailWidth + DetailGap : 0f;

	private Rect2 CameraBounds()
	{
		var origin = CameraOrigin();
		var zoom = _camera.Zoom;
		var (minX, maxX) = AxisRange(_map.Size.X, origin.X, zoom);
		var (minY, maxY) = AxisRange(_map.Size.Y, origin.Y, zoom);
		return new Rect2(minX, minY, maxX - minX, maxY - minY);
	}

	// Keep the whole map inside the clip rect; when it fits, center it and stop panning.
	private static (float Min, float Max) AxisRange(float mapSize, float origin, float zoom)
	{
		float inset = (origin - FramePadding) / zoom;
		float min = Mathf.Min(inset, mapSize * 0.5f);
		return (min, mapSize - min);
	}
	private void DrawRoutes()
	{
		DrawPass(false);
		DrawPass(true);
		void DrawPass(bool highlightedPass)
		{
			foreach (var route in _routes)
			{
				bool highlighted = route.Target.Node == _selected;
				if (highlighted != highlightedPass) continue;
				Color color = highlighted ? LampColor(route.Target.State) : DefaultRouteColor;
				float width = route.Main ? 6 : 1.5f;
				_map.DrawPolyline(route.Points, color, width);
			}
		}
	}

}
