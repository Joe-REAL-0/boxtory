#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public partial class FactoryBoard : Control
{
	public const int CellSize = 32;
	private int BoardWidth => _world?.Width ?? FactoryWorld.DefaultWidth;
	private int BoardHeight => _world?.Height ?? FactoryWorld.DefaultHeight;
	private TileMapLayer? _floor;
	private Node2D? _land;
	private (FactoryWorld? World, int Owned, int CoreSize, bool Offered) _landState;
	private string _plotPrice = "";
	private static Texture2D? _plotLock;
	private static readonly Color LockedPlotColor = new("9FB0C0");
	private const float PlotFlashSeconds = 0.32f, PlotRevealSeconds = 0.55f;
	private struct PlotFeedback { internal float Remaining; internal string? PaidPrice; }
	private PlotFeedback[]? _plotFeedback;
	private bool _animatingPlots;
	private byte[]? _corridorFlowState;
	private int _blueprintBoxLevel;
	internal BlueprintPreview? Preview { get; set; }
	public int BlueprintBoxLevel
	{
		get => _blueprintBoxLevel;
		set { if (_blueprintBoxLevel != value) { _blueprintBoxLevel = value; _overlay?.QueueRedraw(); } }
	}
	private static readonly Vector2I Outside = new(-1, -1);
	// Atlas bits in building-local space: forward, right side, rear, left side.
	private static readonly Vector2I[] BeltSides = { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up };
	private static readonly Dictionary<(BuildingKind Kind, int Variant), BuildingDefinition> DrawDefinitions = new();
	private static long _drawDefinitionsRevision = -1;
	private FactoryWorld? _world;
	private Vector2I _hover = Outside;
	private Vector2 _refundPointer;
	private Node2D? _belts;
	private Node2D? _machinery;
	private Node2D? _powerControls;
	private Node2D? _overlay;
	private Node2D? _placementGhost;
	private Node2D? _ports;
	private Node2D? _items;
	private double _itemTickFraction;
	private long _itemTick = -1;

	// The simulation advances once per Godot physics tick. The engine owns the
	// remainder of that tick; adding a render-frame delta would count it twice.
	internal void UpdateItemAnimation(double? physicsFraction)
	{
		if (_world == null) return;
		long tick = _world.CurrentTick;
		if (tick == _itemTick && !physicsFraction.HasValue) return;
		// Physics may keep ticking while gameplay is paused. Never rewind an
		// unchanged world tick when gameplay resumes at a different engine phase.
		_itemTickFraction = Math.Max(tick == _itemTick ? _itemTickFraction : 0, physicsFraction ?? 0);
		_itemTick = tick;
		if (IsVisibleInTree()) _items?.QueueRedraw();
	}

	private BuildingKind? _selected;
	internal string? PlacementBlueprintId { get; set; }
	internal BoxBlueprint? PlacementBlueprint => BlueprintManager.Instance?.Get(PlacementBlueprintId);
	private int _rotation;
	private int _variant;
	private bool _mirrored;
	private bool _deleteMode;
	private bool _powerMode;
	internal bool PowerMode
	{
		get => _powerMode;
		set
		{
			if (_powerMode == value) return;
			_powerMode = value;
			_overlay?.QueueRedraw();
			RefreshProductionLights();
		}
	}
	public bool PlacementMirrored
	{
		get => _mirrored;
		set { if (_mirrored != value) { _mirrored = value; Refresh(); } }
	}
	public int PlacementVariant
	{
		get => _variant;
		set { if (_variant != value) { _variant = value; Refresh(); } }
	}
	public bool DeleteMode
	{
		get => _deleteMode;
		set { if (_deleteMode != value) { _deleteMode = value; Refresh(); } }
	}
	private PlacedBuilding? _inspected;
	public PlacedBuilding? Inspected
	{
		get => _inspected;
		set { if (_inspected != value) { _inspected = value; Refresh(); } }
	}

	private sealed partial class PurchaseGhost : Node2D
	{
		internal ConstructionMaterials? Materials;
	}
	private readonly Dictionary<PlacedBuilding, PurchaseGhost> _ghosts = new();
	private readonly List<PlacedBuilding> _removedGhosts = new();
	private IReadOnlyList<PlacedBuilding> _groupSelection = Array.Empty<PlacedBuilding>();
	private Rect2I? _selectionBox;
	private IReadOnlyList<BlueprintBuildingData>? _placementGroup;
	internal IReadOnlyList<PlacedBuilding> GroupSelection { get => _groupSelection; set { _groupSelection = value; _overlay?.QueueRedraw(); } }
	internal Rect2I? SelectionBox { get => _selectionBox; set { _selectionBox = value; Refresh(); } }
	internal IReadOnlyList<BlueprintBuildingData>? PlacementGroup { get => _placementGroup; set { _placementGroup = value; Refresh(); } }
	internal BuildingDefinition? PlacementDefinition => _selected is BuildingKind kind ? DrawDefinition(kind, _variant) : null;

	internal (Credits Cost, InstallationParts Materials) PlacementQuote()
	{
		Credits cost = 0;
		InstallationParts materials = default;
		if (_placementGroup != null)
		{
			for (int i = 0; i < _placementGroup.Count; i++)
			{
				var member = _placementGroup[i];
				Add(DrawDefinition(member.Kind, member.Variant), _hover + new Vector2I(member.X, member.Y),
					BlueprintManager.Instance.Get(member.BlueprintId) ?? member.StampBlueprint);
			}
		}
		else if (PlacementDefinition is { } definition) Add(definition, _hover, PlacementBlueprint);
		return (cost, materials);

		void Add(BuildingDefinition definition, Vector2I cell, BoxBlueprint? blueprint)
		{
			if (World.MatchingBuilding(definition, cell) != null) return;
			cost += World.PlacementCost(definition, World.ReplaceableBelt(definition, cell)) + (blueprint?.Compiled.InstallationCost ?? 0);
			materials += FactoryWorld.PlacementParts(definition, blueprint);
		}
	}

	public static Texture2D GetItemTexture(string itemId) => ItemManager.Instance.GetIcon(itemId);


	public FactoryWorld World
	{
		get => _world!;
		set
		{
			bool sizeChanged = _world == null || _world.Width != value.Width || _world.Height != value.Height;
			if (_world != value)
			{
				if (IsInsideTree() && _world != null) DisconnectWorld(_world);
				ClearIncomeLabels();
				ClearPurchaseGhosts();
				ClearIntroAnimations();
				_plotFeedback = null;
				_animatingPlots = false;
				_world = value;
				_itemTick = -1;
				_itemTickFraction = 0;
				if (IsInsideTree()) ConnectWorld(_world);
			}
			if (IsNodeReady() && sizeChanged) RebuildFloor();
			Refresh();
		}
	}
	public BuildingKind? Selected
	{
		get => _selected;
		set { if (_selected != value) { _selected = value; Refresh(); } }
	}
	public int RotationSteps
	{
		get => _rotation;
		set { if (_rotation != (value & 3)) { _rotation = value & 3; Refresh(); } }
	}
	public Vector2I HoverCell
	{
		get => _hover;
		set
		{
			var cell = (uint)value.X < BoardWidth && (uint)value.Y < BoardHeight ? value : Outside;
			if (_hover == cell) return;
			_hover = cell;
			Refresh();
		}
	}

	public override void _EnterTree()
	{
		PrototypeCatalog.Changed += InvalidateDrawDefinitions;
		GameManager.Instance.SettingsChanged += RefreshProductionLights;
		if (_world != null) ConnectWorld(_world);
	}
	public override void _ExitTree()
	{
		PrototypeCatalog.Changed -= InvalidateDrawDefinitions;
		GameManager.Instance.SettingsChanged -= RefreshProductionLights;
		if (_world != null) DisconnectWorld(_world);
		ClearPurchaseGhosts();
		ClearIntroAnimations();
		ClearIncomeLabels();
	}

	private void ConnectWorld(FactoryWorld world)
	{
		world.FundsGained += OnFundsGained;
		world.PurchaseCompleted += OnBuildingPlaced;
		world.BuildingPowerChanged += OnBuildingPowerChanged;
		world.BuildingPlaced += OnBuildingPlaced;
	}

	private void DisconnectWorld(FactoryWorld world)
	{
		world.FundsGained -= OnFundsGained;
		world.PurchaseCompleted -= OnBuildingPlaced;
		world.BuildingPowerChanged -= OnBuildingPowerChanged;
		world.BuildingPlaced -= OnBuildingPlaced;
	}

	private void OnBuildingPowerChanged(PlacedBuilding building) => Refresh();

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged) return;
		_land?.QueueRedraw();
		_ports?.QueueRedraw();
		_overlay?.QueueRedraw();
	}

	public override void _Process(double delta)
	{
		UpdateIntroAnimations(delta);
		if (_animatingPlots)
		{
			_animatingPlots = false;
			foreach (ref var effect in _plotFeedback.AsSpan())
			{
				if (effect.Remaining <= 0) continue;
				effect.Remaining = Mathf.Max(0f, effect.Remaining - (float)delta);
				_animatingPlots |= effect.Remaining > 0;
			}
			_land!.QueueRedraw();
		}
		if (IsVisibleInTree() && (_selected != null || PlacementGroup is { Count: > 0 }))
		{
			_overlay?.QueueRedraw();
			_placementGhost?.QueueRedraw();
		}
		if (!DeleteMode || _hover == Outside || !IsVisibleInTree()) return;
		var pointer = GetLocalMousePosition();
		if (pointer == _refundPointer) return;
		_refundPointer = pointer;
		_overlay?.QueueRedraw();
	}

	private void ClearIncomeLabels()
	{
		if (_overlay == null) return;
		foreach (Node child in _overlay.GetChildren()) child.QueueFree();
	}

	private static readonly PackedScene IncomeLabelScene = GD.Load<PackedScene>("res://scene/prefab/hud/income_label.tscn");

	private void OnFundsGained(PlacedBuilding building, Credits amount)
	{
		if (_overlay == null || !IsVisibleInTree()) return;
		var label = IncomeLabelScene.Instantiate<Label>();
		label.Text = $"+¥{amount}";
		var textSize = label.GetCombinedMinimumSize();
		label.Position = new Vector2((building.Cell.X + building.Size.X * 0.5f) * CellSize - textSize.X * 0.5f,
			building.Cell.Y * CellSize - textSize.Y);
		_overlay.AddChild(label);
		var tween = label.CreateTween().SetParallel();
		tween.TweenProperty(label, "position", label.Position + new Vector2(0, -35), 1.0);
		tween.TweenProperty(label, "modulate:a", 0.0, 1.0);
		tween.Chain().TweenCallback(Callable.From(label.QueueFree));
	}
	private PurchaseGhost Ghost(PlacedBuilding building)
	{
		if (_ghosts.TryGetValue(building, out var node)) return node;
		node = new PurchaseGhost { ZIndex = 4, SelfModulate = GhostTint };
		node.Draw += () => DrawDeployGhost(node, building);
		_ghosts.Add(building, node);
		AddChild(node);
		return node;
	}
	private void RefreshGhost(PlacedBuilding building)
	{
		var node = Ghost(building);
		node.QueueRedraw();
		var demand = building.PendingPartsDemand;
		if (demand.IsEmpty && node.Materials == null) return;
		if (node.Materials == null)
		{
			node.Materials = ConstructionMaterials.CreateForBoard();
			node.Materials.Name = "RequiredItems";
			node.Materials.ZIndex = 3;
			node.AddChild(node.Materials);
		}
		node.Materials.Display(demand);
		if (demand.IsEmpty) return;
		var area = Footprint(building.Cell, building.Size);
		var size = node.Materials.GetCombinedMinimumSize();
		float scale = Mathf.Min(0.75f, area.Size.X / size.X);
		node.Materials.Scale = Vector2.One * scale;
		node.Materials.Position = (area.GetCenter() - size * (scale / 2)).Round();
	}

	private void RemoveGhost(PlacedBuilding building)
	{
		if (!_ghosts.Remove(building, out var node)) return;
		node.Hide();
		node.QueueFree();
	}
	private void ClearPurchaseGhosts()
	{
		foreach (var node in _ghosts.Values) { node.Hide(); node.QueueFree(); }
		_ghosts.Clear();
	}


	private void RefreshProductionLights()
	{
		_machinery?.QueueRedraw();
		_powerControls?.QueueRedraw();
	}

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		TextureFilter = TextureFilterEnum.Nearest;
		Size = CustomMinimumSize = new Vector2(BoardWidth, BoardHeight) * CellSize;
		_floor = CreateFloor(BoardWidth, BoardHeight, _world);
		AddChild(_floor);
		_land = new Node2D { Name = "LandPlots", ZIndex = 1 };
		_land.Draw += DrawCorridors;
		_land.Draw += DrawLandPlots;
		AddChild(_land);
		AddChild(new Node2D { Name = "WaterPipes", ZIndex = 1 });
		_belts = new Node2D { Name = "Logistics", ZIndex = 2 };
		_belts.Draw += DrawBelts;
		AddChild(_belts);
		_machinery = new Node2D { Name = "Buildings", ZIndex = 4 };
		_machinery.Draw += DrawMachinery;
		AddChild(_machinery);
		_ports = new Node2D { Name = "BuildingPorts", ZIndex = 5 };
		_ports.Draw += DrawBuildingPorts;
		AddChild(_ports);
		_items = new Node2D { Name = "Items", ZIndex = 3 };
		_items.Draw += DrawItems;
		AddChild(_items);
		_placementGhost = new Node2D { Name = "PlacementGhost", ZIndex = 5, SelfModulate = GhostTint };
		_placementGhost.Draw += DrawPlacementGhost;
		AddChild(_placementGhost);
		_overlay = new Node2D { Name = "Highlights", ZIndex = 6 };
		_overlay.Draw += DrawOverlay;
		AddChild(_overlay);
		_powerControls = new Node2D { Name = "PowerControls", ZIndex = 8 };
		_powerControls.Draw += DrawPowerControls;
		AddChild(_powerControls);
	}

	private void RebuildFloor()
	{
		Size = CustomMinimumSize = new Vector2(BoardWidth, BoardHeight) * CellSize;
		if (_floor != null)
		{
			RemoveChild(_floor);
			_floor.QueueFree();
		}
		_floor = CreateFloor(BoardWidth, BoardHeight, _world);
		AddChild(_floor);
		MoveChild(_floor, 0);
		_hover = Outside;
	}

	public void Refresh()
	{
		if (_world != null && IsInsideTree())
		{
			foreach (var entry in _ghosts)
				if (_world.At(entry.Key.Cell) != entry.Key || !entry.Key.PendingPurchase)
					_removedGhosts.Add(entry.Key);
			foreach (var removed in _removedGhosts) RemoveGhost(removed);
			_removedGhosts.Clear();
			for (int i = 0; i < _world.Buildings.Count; i++)
				if (_world.Buildings[i].PendingPurchase) RefreshGhost(_world.Buildings[i]);
		}
		RefreshLandPlots();
		_belts?.QueueRedraw();
		_machinery?.QueueRedraw();
		if (PowerMode) _powerControls?.QueueRedraw();
		_overlay?.QueueRedraw();
		_placementGhost?.QueueRedraw();
		_items?.QueueRedraw();
		_ports?.QueueRedraw();
	}

	private void RefreshLandPlots()
	{
		if (_land == null) return;
		var world = _world is { HasLandPlots: true } ? _world : null;
		if (SyncCorridorFlow(world)) _land.QueueRedraw();
		var state = (World: world, Owned: world?.PurchasedPlotCount ?? 0, CoreSize: world == null ? 0 : ResearchManager.Instance.CoreSize,
			Offered: world?.AvailablePlotPurchases > 0);
		if (_landState == state) return;
		bool ownershipChanged = world != _landState.World || state.Owned != _landState.Owned || state.CoreSize != _landState.CoreSize;
		_landState = state;
		if (ownershipChanged && _floor != null && world != null)
			for (int y = 0; y < world.Height; y++)
				for (int x = 0; x < world.Width; x++)
				{
					var cell = new Vector2I(x, y);
					if (world.OwnsCell(cell)) _floor.SetCell(cell, 0, new Vector2I((x + y) & 1, 0));
					else _floor.EraseCell(cell);
				}
		_plotPrice = _landState.Offered ? $"¥{world!.NextPlotPrice}" : "";
		_land.QueueRedraw();
	}

	private bool SyncCorridorFlow(FactoryWorld? world)
	{
		int lanes = FactoryWorld.CorridorCount * FactoryWorld.CorridorWidth;
		if (world == null)
		{
			if (_corridorFlowState == null) return false;
			_corridorFlowState = null;
			return true;
		}
		bool changed = _corridorFlowState == null || _corridorFlowState.Length != lanes;
		if (changed) _corridorFlowState = new byte[lanes];
		for (int corridor = 0; corridor < FactoryWorld.CorridorCount; corridor++)
			for (int lateral = 0; lateral < FactoryWorld.CorridorWidth; lateral++)
			{
				int slot = corridor * FactoryWorld.CorridorWidth + lateral;
				int mask = world.CorridorLaneFlowMask(corridor, lateral);
				if (_corridorFlowState![slot] == mask) continue;
				_corridorFlowState[slot] = (byte)mask;
				changed = true;
			}
		return changed;
	}

	internal void FlashPlot(int plot) => StartPlotFeedback(plot, PlotFlashSeconds, null);

	internal void RevealPlot(int plot, Credits paid) => StartPlotFeedback(plot, PlotRevealSeconds, $"¥{paid}");

	private void StartPlotFeedback(int plot, float seconds, string? paidPrice)
	{
		_plotFeedback ??= new PlotFeedback[FactoryWorld.PlotCount];
		_plotFeedback[plot] = new PlotFeedback { Remaining = seconds, PaidPrice = paidPrice };
		_animatingPlots = true;
		_land!.QueueRedraw();
	}

	private void DrawCorridors()
	{
		if (_world is not { HasLandPlots: true } world) return;
		var style = StyleManager.Instance;
		var canvas = _land!;
		for (int i = 0; i < FactoryWorld.CorridorCount; i++)
		{
			var corridor = FactoryWorld.CorridorAt(i);
			if (!world.CorridorUnlocked(i))
			{
				var reserved = Footprint(corridor.Origin, corridor.Size);
				canvas.DrawRect(reserved, new Color(style.SurfaceRecessed, 0.45f));
				style.DrawHazardHatching(canvas, reserved.Grow(-3),
					new Color(style.BorderStruct, 0.3f), 10f, 2f);
				canvas.DrawRect(reserved, new Color(style.BorderStruct, 0.5f), false, 1);
				continue;
			}
			DrawCorridorDeck(canvas, corridor, style, world, i);
		}
	}

	private static void DrawCorridorDeck(CanvasItem canvas, FactoryWorld.Corridor corridor, StyleManager style, FactoryWorld world, int index)
	{
		const float cell = CellSize;
		var origin = Footprint(corridor.Origin, corridor.Size).Position;
		float totalAlong = (corridor.Length + 2) * cell;
		float bodyAlong0 = cell;
		float bodyAlong1 = totalAlong - cell;
		float bodyLateral0 = cell;
		float bodyLateral1 = (1 + FactoryWorld.CorridorWidth) * cell;

		// Flange plates sit flush against the plot edge; the body joins their middle three cells.
		DrawCorridorFlange(canvas, corridor, origin, 0, style);
		DrawCorridorFlange(canvas, corridor, origin, totalAlong - cell, style);
		var body = CorridorPart(corridor, origin, bodyAlong0, bodyLateral0,
			bodyAlong1 - bodyAlong0, bodyLateral1 - bodyLateral0);
		DrawCorridorPlate(canvas, body, style.CorridorDeck, style.CorridorDeckHighlight,
			style.CorridorDeckShadow, style.OutlineHard);

		// Two expansion seams on the outer rails, with rivets either side.
		for (int seam = 1; seam <= 2; seam++)
		{
			float seamAlong = bodyAlong0 + Mathf.Round(corridor.Length * seam / 3f) * cell;
			var seamRect = CorridorPart(corridor, origin, seamAlong, bodyLateral0 + 2f, 1f,
				bodyLateral1 - bodyLateral0 - 4f);
			canvas.DrawRect(seamRect, new Color(style.CorridorFlangeSeam, 0.55f));
			foreach (float du in new[] { -4f, 3f })
			foreach (float dv in new[] { 1f, bodyLateral1 - bodyLateral0 - 3f })
				canvas.DrawRect(CorridorPart(corridor, origin, seamAlong + du, bodyLateral0 + dv, 2f, 2f),
					style.CorridorDeckShadow);
		}

		// Three independent recessed tracks; each lane carries its own flow arrow.
		for (int lateral = 0; lateral < FactoryWorld.CorridorWidth; lateral++)
		{
			float lateralCenter = bodyLateral0 + lateral * cell + cell * 0.5f;
			var track = CorridorPart(corridor, origin, bodyAlong0 + 2f, lateralCenter - 7f,
				bodyAlong1 - bodyAlong0 - 4f, 14f);
			canvas.DrawRect(track, style.SurfaceRecessed);
			canvas.DrawRect(track, new Color(style.BorderStruct, 0.9f), false, 1f);
			canvas.DrawRect(new Rect2(track.Position.X + 1f, track.Position.Y + 1f, track.Size.X - 2f, 1f),
				style.BevelDark);

			// The track meets the full-cell housings at the flange edges.
			var neckA = CorridorPart(corridor, origin, bodyAlong0, lateralCenter - 6f, 3f, 12f);
			var neckB = CorridorPart(corridor, origin, bodyAlong1 - 3f, lateralCenter - 6f, 3f, 12f);
			DrawCorridorMouth(canvas, neckA, corridor.Horizontal, style);
			DrawCorridorMouth(canvas, neckB, corridor.Horizontal, style);

			var a = CorridorPoint(corridor, origin, bodyAlong0 + 2f, lateralCenter);
			var b = CorridorPoint(corridor, origin, bodyAlong1 - 2f, lateralCenter);
			int flowMask = world.CorridorLaneFlowMask(index, lateral);
			bool forward = (flowMask & 1) != 0;
			bool backward = (flowMask & 2) != 0;
			if (forward && backward)
			{
				var side = (b - a).Normalized().Orthogonal() * 5f;
				DrawFlowArrow(canvas, a - side, b - side, style.SignalCyan);
				DrawFlowArrow(canvas, b + side, a + side, style.SignalCyan);
			}
			else if (backward) DrawFlowArrow(canvas, b, a, style.SignalCyan);
			else if (forward) DrawFlowArrow(canvas, a, b, style.SignalCyan);
		}
	}

	private static Rect2 CorridorPart(FactoryWorld.Corridor corridor, Vector2 origin,
		float along, float lateral, float alongSize, float lateralSize) =>
		corridor.Horizontal
			? new Rect2(origin.X + along, origin.Y + lateral, alongSize, lateralSize)
			: new Rect2(origin.X + lateral, origin.Y + along, lateralSize, alongSize);

	private static Vector2 CorridorPoint(FactoryWorld.Corridor corridor, Vector2 origin,
		float along, float lateral) =>
		corridor.Horizontal
			? new Vector2(origin.X + along, origin.Y + lateral)
			: new Vector2(origin.X + lateral, origin.Y + along);

	private static void DrawCorridorPlate(CanvasItem canvas, Rect2 rect, Color fill,
		Color highlight, Color shadow, Color border)
	{
		canvas.DrawRect(rect, fill);
		if (rect.Size.X > 2f && rect.Size.Y > 2f)
		{
			canvas.DrawRect(new Rect2(rect.Position.X + 1f, rect.Position.Y + 1f, rect.Size.X - 2f, 2f), highlight);
			canvas.DrawRect(new Rect2(rect.Position.X + 1f, rect.End.Y - 3f, rect.Size.X - 2f, 2f), shadow);
		}
		canvas.DrawRect(rect, border, false, 1f);
	}

	private static void DrawCorridorFlange(CanvasItem canvas, FactoryWorld.Corridor corridor,
		Vector2 origin, float flangeAlong, StyleManager style)
	{
		const float cell = CellSize;
		float totalLateral = FactoryWorld.CorridorInterfaceWidth * cell;
		var plate = CorridorPart(corridor, origin, flangeAlong, 0f, cell, totalLateral);
		DrawCorridorPlate(canvas, plate, style.CorridorFlange,
			style.CorridorFlange.Lightened(0.24f), style.CorridorFlange.Darkened(0.18f), style.OutlineHard);

		for (int i = 1; i < FactoryWorld.CorridorInterfaceWidth; i++)
			canvas.DrawRect(CorridorPart(corridor, origin, flangeAlong, i * cell, cell, 1f),
				style.CorridorFlangeSeam);

		// The outer cells are square latch seats; only the middle three carry live ports.
		foreach (int i in new[] { 0, FactoryWorld.CorridorInterfaceWidth - 1 })
		{
			float centerAlong = flangeAlong + cell * 0.5f;
			float centerLateral = i * cell + cell * 0.5f;
			var housing = CorridorPart(corridor, origin, centerAlong - 12f, centerLateral - 12f, 24f, 24f);
			canvas.DrawRect(housing, style.CorridorFlange.Darkened(0.08f));
			canvas.DrawRect(housing, style.OutlineHard, false, 1f);
			var recess = CorridorPart(corridor, origin, centerAlong - 8f, centerLateral - 8f, 16f, 16f);
			style.DrawRecessedWell(canvas, recess, style.SurfaceRecessed, style.BevelLight.Darkened(0.35f));
			var slot = CorridorPart(corridor, origin, centerAlong - 2f, centerLateral - 5f, 4f, 10f);
			canvas.DrawRect(slot, style.CorridorDeckShadow);
			canvas.DrawRect(slot, style.OutlineHard, false, 1f);
			foreach (float du in new[] { -11f, 9f })
			foreach (float dv in new[] { -11f, 9f })
				canvas.DrawRect(CorridorPart(corridor, origin, centerAlong + du, centerLateral + dv, 2f, 2f),
					style.CorridorDeckHighlight);
		}
	}

	private static void DrawCorridorMouth(CanvasItem canvas, Rect2 rect, bool horizontal, StyleManager style)
	{
		canvas.DrawRect(rect, style.SurfaceRecessed);
		var rim = new Color(style.BorderStruct, 0.9f);
		if (horizontal)
		{
			canvas.DrawLine(new(rect.Position.X, rect.Position.Y), new(rect.End.X, rect.Position.Y), rim, 1f);
			canvas.DrawLine(new(rect.Position.X, rect.End.Y), new(rect.End.X, rect.End.Y), rim, 1f);
		}
		else
		{
			canvas.DrawLine(new(rect.Position.X, rect.Position.Y), new(rect.Position.X, rect.End.Y), rim, 1f);
			canvas.DrawLine(new(rect.End.X, rect.Position.Y), new(rect.End.X, rect.End.Y), rim, 1f);
		}
	}

	private static void DrawFlowArrow(CanvasItem canvas, Vector2 a, Vector2 b, Color color)
	{
		const float width = 2f;
		const int count = 5;
		var step = (b - a) / count;
		var along = step.Normalized();
		var side = along.Orthogonal() * 4.5f;
		var halfDepth = along * 3f;
		for (int i = 0; i < count; i++)
		{
			var center = a + step * (i + 0.5f);
			canvas.DrawLine(center + halfDepth, center - halfDepth + side, color, width, true);
			canvas.DrawLine(center + halfDepth, center - halfDepth - side, color, width, true);
		}
	}

	private void DrawLandPlots()
	{
		if (_world is not { HasLandPlots: true } world || !(_landState.Offered || _animatingPlots)) return;
		var style = StyleManager.Instance;
		var canvas = _land!;
		for (int plot = 1; plot < FactoryWorld.PlotCount; plot++)
		{
			var effect = _plotFeedback?[plot] ?? default;
			bool revealing = world.OwnsPlot(plot);
			if (revealing ? effect.Remaining <= 0 || effect.PaidPrice == null : !world.CanPurchasePlot(plot)) continue;
			var rect = Footprint(FactoryWorld.PlotOrigin(plot), Vector2I.One * FactoryWorld.PlotSize);
			float cover = revealing ? Mathf.SmoothStep(0f, 1f, effect.Remaining / PlotRevealSeconds) : 1f;
			float ink = revealing ? Mathf.SmoothStep(0.4f, 1f, effect.Remaining / PlotRevealSeconds) : 1f;
			float flash = revealing ? 0f : Mathf.SmoothStep(0f, 1f, effect.Remaining / PlotFlashSeconds);
			canvas.DrawRect(rect, new Color(style.OutlineHard, cover));
			canvas.DrawRect(rect.Grow(-1), new Color(LockedPlotColor.Lerp(style.SignalCoral, flash), cover));
			var center = rect.GetCenter();
			var foreground = new Color(style.OutlineHard, ink);
			canvas.DrawTexture(_plotLock ??= GD.Load<Texture2D>("res://assets/research_lock.svg"), center - new Vector2(12, 24), foreground);
			canvas.DrawString(style.MonoBoldFont, new Vector2(rect.Position.X, center.Y + 21),
				revealing ? effect.PaidPrice! : _plotPrice, HorizontalAlignment.Center, rect.Size.X, 14, foreground);
		}
	}

	private void DrawItems()
	{
		if (_world == null) return;
		if (Preview is { Playing: true } preview)
		{
			foreach (var belt in preview.FeederBelts)
				if (belt != null) DrawBeltItems(belt);
			foreach (var belt in preview.DrainBelts)
				if (belt != null) DrawBeltItems(belt);
		}
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			if (IsBuildingHidden(building)) continue;
			if (building.Kind == BuildingKind.Belt)
			{
				DrawBeltItems(building);
				continue;
			}
			if (building.Kind == BuildingKind.CorridorPort)
			{
				// A single shared slot feeds four outlets, without junction motion lanes.
				var socket = (Vector2)building.Cell + Vector2.One * 0.5f;
				if (building.GetOutputSlot(0).Item is { } waiting) DrawItem(_items!, waiting, socket);
				for (int port = 0; port < building.OutputPorts.Count; port++)
					if (_world.TryGetDelivery(building, port, out var cargo, out var offset, _itemTickFraction))
						DrawItem(_items!, cargo, socket + offset);
				continue;
			}
			if (building.Definition.IsTransport)
			{
				DrawJunctionItems(building);
				continue;
			}
			if (building.OutputPorts.Count == 0) continue;
			var center = (Vector2)building.Cell + (Vector2)building.Size * 0.5f;

			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				if (_world.TryGetDelivery(building, port, out var shipment, out var offset, _itemTickFraction) &&
					_world.IsLogisticsDelivery(building, port))
					DrawItem(_items!, shipment, center + offset);

				// Use the leaf slot's clock, but the visible building's transformed exit.
				var next = _world.MachineOutputMotion(building, port, _itemTickFraction, out float progress);
				if (next == null) continue;
				var exit = PortEdgeCenter(building.OutputPorts[port]) / CellSize;
				DrawItem(_items!, next, center.Lerp(exit, progress));
			}
		}
	}

	private void DrawJunctionItems(PlacedBuilding junction)
	{
		var center = (Vector2)junction.Cell + Vector2.One * 0.5f;
		for (int inlet = 0; inlet < junction.InputPorts.Count; inlet++)
		{
			if (junction.GetInputSlot(inlet).Item is not { } waiting) continue;
			float progress = junction.JunctionInputProgress(inlet, _world!.CurrentTick, _itemTickFraction);
			var facing = junction.InputPorts[inlet].Facing;
			var offset = junction.Kind == BuildingKind.Crossing
				? CrossingLane.FromEdge(facing, junction.OutputPorts[inlet].Facing, progress)
				: (Vector2)facing * (0.5f * (1 - progress));
			DrawItem(_items!, waiting, center + offset);
		}
		for (int port = 0; port < junction.OutputPorts.Count; port++)
		{
			var exit = (Vector2)junction.OutputPorts[port].Facing * 0.5f;
			if (junction.TryGetJunctionMotion(port, _world!.CurrentTick, _itemTickFraction, out var moving, out float progress))
			{
				var motionOffset = junction.Kind == BuildingKind.Crossing
					? CrossingLane.FromEdge(junction.OutputPorts[port].Facing, junction.InputPorts[port].Facing, 1 - progress)
					: exit * progress;
				DrawItem(_items!, moving, center + motionOffset);
			}
			if (junction.GetOutputSlot(port).Item is { } output) DrawItem(_items!, output, center + exit);
			if (_world.TryGetDelivery(junction, port, out var shipment, out var offset, _itemTickFraction))
				DrawItem(_items!, shipment, center + offset);
		}
	}

	private void DrawBeltItems(PlacedBuilding belt)
	{
		var center = (Vector2)belt.Cell + Vector2.One * 0.5f;
		var facing = (Vector2)belt.OutputPorts[0].Facing;
		for (int port = 0; port < belt.BeltInputSlots.Count; port++)
			if (belt.BeltInputSlots[port] is { } input)
			{
				var entry = (Vector2)belt.InputPorts[belt.DirectionalPort(port)].Facing;
				DrawItem(_items!, input, center + entry * belt.BeltIntakeOffset(_world!.CurrentTick, _itemTickFraction));
			}
		if (belt.BeltMovingItem is { } moving)
			DrawItem(_items!, moving, center + facing * _world!.BeltAVisualOffset(belt, _itemTickFraction));
		if (belt.GetOutputSlot(0).Item is { } output) DrawItem(_items!, output, center + facing * 0.5f);
		if (_world!.TryGetDelivery(belt, 0, out var shipment, out var offset, _itemTickFraction))
			DrawItem(_items!, shipment, center + offset);
	}

	private static void DrawItem(CanvasItem canvas, ItemDefinition item, Vector2 cellCenter)
	{
		var center = cellCenter * CellSize;
		var texture = GetItemTexture(item.Id);
		canvas.DrawTexture(texture, (center - Vector2.One * 8).Round());
		if (item.PackingLevel > 0)
		{
			var style = StyleManager.Instance;
			var rect = new Rect2((center - Vector2.One * 9).Round(), Vector2.One * 18);
			canvas.DrawRect(rect, style.BevelLight, false, 1);
			for (int pip = 0; pip < Math.Min(2, item.PackingLevel); pip++)
				canvas.DrawRect(new Rect2(rect.End.X - 3 - pip * 3, rect.Position.Y, 2, 2), style.InkSecondary);
		}
	}

	private static TileMapLayer CreateFloor(int width, int height, FactoryWorld? world)
	{
		var tileSize = Vector2I.One * CellSize;
		using var image = Image.CreateEmpty(CellSize * 2, CellSize, false, Image.Format.Rgba8);
		image.Fill(StyleManager.Instance.PlotGridLine);
		for (int variant = 0; variant < 2; variant++)
		{
			int x = variant * CellSize;
			var tileFill = variant == 0 ? StyleManager.Instance.PlotTileA : StyleManager.Instance.PlotTileB;
			image.FillRect(new Rect2I(x + 1, 1, CellSize - 1, CellSize - 1), tileFill);
			// Subtle center blueprint calibration dot (2x2px aligned to 2px grid)
			int mid = CellSize / 2;
			image.FillRect(new Rect2I(x + mid - 1, mid - 1, 2, 2), StyleManager.Instance.PlotGridLine.Darkened(0.18f));
		}
		var atlas = new TileSetAtlasSource { Texture = ImageTexture.CreateFromImage(image), TextureRegionSize = tileSize };
		atlas.CreateTile(Vector2I.Zero);
		atlas.CreateTile(Vector2I.Right);
		var tiles = new TileSet { TileSize = tileSize };
		tiles.AddSource(atlas, 0);
		var floor = new TileMapLayer { Name = "Floor", TileSet = tiles, TextureFilter = TextureFilterEnum.Nearest };
		for (int y = 0; y < height; y++)
			for (int x = 0; x < width; x++)
			{
				var cell = new Vector2I(x, y);
				if (world == null || world.OwnsCell(cell))
					floor.SetCell(cell, 0, new Vector2I((x + y) & 1, 0));
			}
		return floor;
	}

	private static Rect2 Footprint(Vector2I cell, Vector2I size) => new((Vector2)(cell * CellSize), (Vector2)(size * CellSize));

	private int BeltMask(Vector2I cell, int rotation, bool mirrored, bool logisticsInputOnly = false)
	{
		int mask = 0;
		for (int i = 0; i < BeltSides.Length; i++)
		{
			var side = new BuildingPort(Vector2I.Zero, BeltSides[i]).InWorld(cell, Vector2I.One, rotation, mirrored).Facing;
			var neighbor = _world?.At(cell + side);
			if (neighbor == null) continue;
			bool connected = HasActivePort(neighbor, i == 0, cell + side, -side, logisticsInputOnly);
			if (connected) mask |= 1 << i;
		}
		return mask;
	}

	private static bool HasActivePort(PlacedBuilding building, bool wantInput, Vector2I cell, Vector2I facing, bool logisticsInputOnly)
	{
		var ports = wantInput ? building.InputPorts : building.OutputPorts;
		for (int i = 0; i < ports.Count; i++)
		{
			if (ports[i] != new BuildingPort(cell, facing)) continue;
			if (wantInput) return building.IsInputPortActive(i);
			if (building.ResolveMachinePort(i, input: false) is not { } output) return false;
			return output.Device.IsOutputEnabled(output.Port) && (!logisticsInputOnly || output.Device.Definition.IsTransport);
		}
		return false;
	}

	private static void DrawBelt(CanvasItem canvas, Rect2 rect, int mask, int rotation, bool mirrored, int variant)
	{
		bool front = (mask & 1) != 0, right = (mask & 2) != 0;
		bool rear = (mask & 4) != 0, left = (mask & 8) != 0;
		Vector2I tile;
		if (left && right)
			tile = new(2, rear ? 1 : 2);
		else if (left || right)
			// Upward exit: (7,2) enters from the left, (4,2) from the right.
			// A rear input makes this a merge instead of a corner.
			tile = rear ? new(1, left ? 1 : 2) : new(left ? 7 : 4, 2);
		else
			tile = new(rear ? 0 : 3, front ? 2 : 1);

		float scale = Mathf.Min(rect.Size.X, rect.Size.Y) / CellSize;
		// The atlas faces up rather than right, so the building-local X reflection is atlas-local Y.
		canvas.DrawSetTransform(rect.GetCenter(), ((rotation + 1) & 3) * Mathf.Pi / 2f, new Vector2(scale, mirrored ? -scale : scale));
		var size = Vector2I.One * CellSize;
		canvas.DrawTextureRectRegion(MachineManager.Instance.BeltArt(variant), new Rect2((Vector2)size * -0.5f, size), new Rect2(tile * CellSize, size));
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}

	private void DrawBelts()
	{
		if (_world == null) return;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			if (building.Kind != BuildingKind.Belt || IsBuildingHidden(building)) continue;
			DrawBuilding(_belts!, building);
		}
	}

	private static void DrawProductionLight(CanvasItem canvas, bool poweredOn, bool producing, Vector2 position)
	{
		var lamp = new Rect2(position, new Vector2(6, 6));
		canvas.DrawRect(lamp, StyleManager.Instance.OutlineHard);
		canvas.DrawRect(lamp.Grow(-1), StyleManager.Instance.ProductionLightColor(poweredOn, producing));
	}

	private void DrawPowerControls()
	{
		if (!PowerMode || _world == null) return;
		var canvas = _powerControls!;
		var settings = GameManager.Instance.Settings;
		foreach (var building in _world.Buildings)
		{
			if (IsBuildingHidden(building)) continue;
			var rect = Footprint(building.Cell, building.Size);
			var key = new Rect2(rect.End.X - 14, rect.Position.Y + 2, 12, 12);
			BuildingPowerButton.DrawKey(canvas, key, building.PoweredOn);
			if (settings.ShowsProductionLight(building))
				DrawProductionLight(canvas, building.PoweredOn, building.IsProducing, key.Position + new Vector2(-8, 3));
		}
	}

	private void DrawMachinery()
	{
		var canvas = _machinery!;
		if (_world == null) return;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			if (building.Kind == BuildingKind.Belt || IsBuildingHidden(building)) continue;
			DrawBuilding(canvas, building);
		}
	}

	private void DrawBuilding(CanvasItem canvas, PlacedBuilding building)
	{
		var rect = Footprint(building.Cell, building.Size);
		if (building.Kind == BuildingKind.Belt)
		{
			DrawBelt(canvas, rect, BeltMask(building.Cell, building.Rotation, building.Mirrored, building.LogisticsInputOnly),
				building.Rotation, building.Mirrored, building.Definition.Variant);
			return;
		}
		bool producing = building.IsProducing;
		DrawMachine(canvas, building.Kind, rect, building.Rotation, producing, variant: building.Definition.Variant, mirrored: building.Mirrored, placed: building);
		if (building.Definition.IsTransport) return;
		if (building.Definition.SourceItemId != null)
		{
			const int inset = 3, height = 9;
			var tagRect = new Rect2(rect.Position.X + inset, rect.End.Y - inset - height, rect.Size.X - 2 * inset, height);
			canvas.DrawRect(tagRect, new Color(StyleManager.Instance.OutlineHard, 0.82f));
			canvas.DrawString(
				StyleManager.Instance.MonoBoldFont,
				tagRect.Position + new Vector2(0, 7),
				building.RemainingStock.ToString(),
				HorizontalAlignment.Center,
				tagRect.Size.X,
				8,
				StyleManager.Instance.InkPrimary);
		}
		bool showLight = !PowerMode && GameManager.Instance.Settings.ShowsProductionLight(building);
		if (building.Blueprint is { } blueprint) DrawBoxBlueprint(canvas, rect, blueprint, showLight);
		if (showLight) DrawProductionLight(canvas, building.PoweredOn, producing, rect.End - new Vector2(10, 10));
	}

	private void DrawOverlay()
	{
		var canvas = _overlay!;
		if (_blueprintBoxLevel > 0)
			DrawBlueprintBoundaryPorts(canvas, _blueprintBoxLevel);

		var selectionColor = DeleteMode ? StyleManager.Instance.SignalCoral : PowerMode ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan;
		foreach (var building in GroupSelection)
			StyleManager.Instance.DrawCornerBrackets(canvas, Footprint(building.Cell, building.Size).Grow(-2), selectionColor, 10f, 2f);
		if (SelectionBox is Rect2I selection)
		{
			var rect = new Rect2(selection.Position * CellSize, selection.Size * CellSize).Grow(-1);
			canvas.DrawRect(rect, new Color(selectionColor, 0.20f));
			StyleManager.Instance.DrawCornerBrackets(canvas, rect, selectionColor, 10f, 2f);
			return; // The marquee replaces the normal pointer highlight and demolition preview.
		}
		if (_inspected != null && _world?.At(_inspected.Cell) == _inspected)
		{
			var inspectedRect = Footprint(_inspected.Cell, _inspected.Size);
			canvas.DrawRect(inspectedRect.Grow(-1), new Color(StyleManager.Instance.SignalCyan, 0.10f));
			StyleManager.Instance.DrawCornerBrackets(canvas, inspectedRect.Grow(-2), StyleManager.Instance.OutlineHard, 12f, 4f);
			StyleManager.Instance.DrawCornerBrackets(canvas, inspectedRect.Grow(-2), StyleManager.Instance.SignalCyan, 10f, 2f);
		}
		if (_hover == Outside) return;

		if (PlacementGroup is { Count: > 0 } group)
		{
			bool groupValid = _world?.CanEditPlace(group, _hover) == true;
			for (int i = 0; i < group.Count; i++)
			{
				var item = group[i];
				var cell = _hover + new Vector2I(item.X, item.Y);
				var rect = Footprint(cell, DrawDefinition(item.Kind, item.Variant).RotatedSize(item.Rotation));
				if (groupValid)
					StyleManager.Instance.DrawCornerBrackets(canvas, rect.Grow(-1), StyleManager.Instance.SignalCyan, 10f, 2f);
				else
				{
					canvas.DrawRect(rect.Grow(-1), new Color(StyleManager.Instance.SignalCoralBacking, 0.58f));
					StyleManager.Instance.DrawHazardHatching(canvas, rect.Grow(-2), new Color(StyleManager.Instance.SignalCoral, 0.36f), 8f, 2f);
				}
			}
			for (int i = 0; i < group.Count; i++)
			{
				var item = group[i];
				DrawPreviewPorts(canvas, DrawDefinition(item.Kind, item.Variant), _hover + new Vector2I(item.X, item.Y),
					item.Rotation, item.Mirrored, BlueprintManager.Instance?.Get(item.BlueprintId) ?? item.StampBlueprint);
			}
			return;
		}
		if (DeleteMode)
		{
			var target = _world?.At(_hover);
			if (target?.Kind == BuildingKind.CorridorPort) return;
			var targetRect = Footprint(target?.Cell ?? _hover, target?.Size ?? Vector2I.One);
			var inner = targetRect.Grow(-2);
			canvas.DrawRect(inner, new Color(StyleManager.Instance.SignalCoralBacking, 0.55f));
			StyleManager.Instance.DrawHazardHatching(canvas, inner, new Color(StyleManager.Instance.SignalCoral, 0.35f), 8f, 2f);
			StyleManager.Instance.DrawCornerBrackets(canvas, inner, StyleManager.Instance.SignalCoral, 10f, 2f);
			if (target != null && target.PendingPurchase)
			{
				StyleManager.Instance.DrawCornerBrackets(canvas, inner, StyleManager.Instance.SignalCyan, 10f, 2f);
				return;
			}
			if (target != null && _world != null)
			{
				string text = $"+¥{_world.RemovalRefund(target)}";
				var font = StyleManager.Instance.MonoBoldFont;
				var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1, 14);
				var position = canvas.GetLocalMousePosition() + new Vector2(16, 16);
				canvas.DrawRect(new Rect2(position - new Vector2(4, 2), textSize + new Vector2(8, 4)), StyleManager.Instance.OutlineHard);
				canvas.DrawString(font, position + new Vector2(0, font.GetAscent(14)), text, HorizontalAlignment.Left, -1, 14, StyleManager.Instance.SignalAmber);
			}
			return;
		}

		if (_selected is not BuildingKind kind)
		{
			int plot = _world?.OuterPlotAt(_hover) ?? -1;
			if (plot >= 0 && !_world!.OwnsPlot(plot))
			{
				if (_world.CanPurchasePlot(plot))
				{
					var rect = Footprint(FactoryWorld.PlotOrigin(plot), Vector2I.One * FactoryWorld.PlotSize);
					StyleManager.Instance.DrawCornerBrackets(canvas, rect.Grow(-3), StyleManager.Instance.InkPrimary, 12f, 2f);
				}
				return;
			}
			var hovered = _world?.At(_hover);
			var highlight = Footprint(hovered?.Cell ?? _hover, hovered?.Size ?? Vector2I.One);
			var bracketColor = hovered != null && PowerMode ? StyleManager.Instance.SignalAmber : hovered != null ? StyleManager.Instance.SignalCyan : StyleManager.Instance.InkSecondary;
			StyleManager.Instance.DrawCornerBrackets(canvas, highlight.Grow(-2), bracketColor, 10f, 2f);
			return;
		}

		var definition = DrawDefinition(kind, _variant);
		var preview = Footprint(_hover, definition.RotatedSize(_rotation));
		var blueprint = PlacementBlueprint;
		bool valid = (PlacementBlueprintId == null || blueprint != null) && _world?.CanEditPlace(definition, _hover, _rotation, blueprint) == true;

		if (valid) StyleManager.Instance.DrawCornerBrackets(canvas, preview.Grow(-1), StyleManager.Instance.SignalCyan, 10f, 2f);
		else
		{
			canvas.DrawRect(preview.Grow(-1), new Color(StyleManager.Instance.SignalCoralBacking, 0.58f));
			StyleManager.Instance.DrawHazardHatching(canvas, preview.Grow(-2), new Color(StyleManager.Instance.SignalCoral, 0.36f), 8f, 2f);
		}

		DrawPreviewPorts(canvas, definition, _hover, _rotation, _mirrored, blueprint);
	}
	private void DrawPlacementGhost()
	{
		var canvas = _placementGhost!;
		if (_hover == Outside || SelectionBox != null || DeleteMode) return;
		if (PlacementGroup is { Count: > 0 } group)
		{
			if (_world?.CanEditPlace(group, _hover) != true) return;
			for (int i = 0; i < group.Count; i++)
			{
				var item = group[i];
				var cell = _hover + new Vector2I(item.X, item.Y);
				if (_world.At(cell)?.Kind == item.Kind) continue;
				var rect = Footprint(cell, DrawDefinition(item.Kind, item.Variant).RotatedSize(item.Rotation));
				DrawMachine(canvas, item.Kind, rect, item.Rotation, variant: item.Variant, mirrored: item.Mirrored);
				if ((BlueprintManager.Instance?.Get(item.BlueprintId) ?? item.StampBlueprint) is { } groupBlueprint)
					DrawBoxBlueprint(canvas, rect, groupBlueprint);
			}
			return;
		}
		if (_selected is not BuildingKind kind) return;
		var definition = DrawDefinition(kind, _variant);
		var blueprint = PlacementBlueprint;
		if ((PlacementBlueprintId != null && blueprint == null) || _world?.CanEditPlace(definition, _hover, _rotation, blueprint) != true) return;
		// A matching placement can still be rotated, but must not tint the finished building.
		if (_world.MatchingBuilding(definition, _hover) is { } existing &&
			existing.Rotation == _rotation && existing.Mirrored == _mirrored) return;
		var preview = Footprint(_hover, definition.RotatedSize(_rotation));
		if (kind == BuildingKind.Belt) DrawBelt(canvas, preview, BeltMask(_hover, _rotation, _mirrored), _rotation, _mirrored, definition.Variant);
		else DrawMachine(canvas, definition.Kind, preview, _rotation, variant: definition.Variant, mirrored: _mirrored);
		if (definition.IsBox && blueprint != null) DrawBoxBlueprint(canvas, preview, blueprint);
	}


	private static void InvalidateDrawDefinitions()
	{
		DrawDefinitions.Clear();
		_drawDefinitionsRevision = PrototypeCatalog.Revision;
	}

	private static BuildingDefinition DrawDefinition(BuildingKind kind, int variant)
	{
		if (_drawDefinitionsRevision != PrototypeCatalog.Revision) InvalidateDrawDefinitions();
		if (!DrawDefinitions.TryGetValue((kind, variant), out var definition))
			DrawDefinitions.Add((kind, variant), definition = MachineManager.Instance.Create(kind, variant));
		return definition;
	}

	public static void DrawMachine(CanvasItem canvas, BuildingKind kind, Rect2 rect, int rotation, bool producing = false, int variant = 0, bool mirrored = false, PlacedBuilding? placed = null)
	{
		if (kind == BuildingKind.Belt)
		{
			DrawBelt(canvas, rect, 0, rotation, mirrored, variant);
			return;
		}
		var definition = placed?.Definition ?? DrawDefinition(kind, variant);
		var rotatedSize = definition.RotatedSize(rotation) * CellSize;
		float scale = Mathf.Min(rect.Size.X / rotatedSize.X, rect.Size.Y / rotatedSize.Y);
		if (scale <= 0) return;
		var center = rect.GetCenter();
		if (kind == BuildingKind.CorridorPort)
		{
			canvas.DrawSetTransform(center, 0, Vector2.One * scale);
			canvas.DrawTexture(MachineManager.Instance.MachineArt(kind), -Vector2.One * (CellSize / 2));
		}
		else if (definition.IsTransport)
		{
			var artScale = new Vector2(mirrored ? -scale : scale, scale);
			canvas.DrawSetTransform(center, 0, Vector2.One * scale);
			canvas.DrawTexture(MachineManager.Instance.JunctionArt, -Vector2.One * (CellSize / 2));
			canvas.DrawSetTransform(center, (rotation & 3) * Mathf.Pi / 2, artScale);
			DrawJunction(canvas, definition, placed);
			canvas.DrawSetTransform(center, 0, Vector2.One * scale);
			DrawTransportLevel(canvas, definition.TransportLevel);
		}
		else
		{
			var baseSize = (Vector2)rotatedSize * scale;
			DrawMetalBase(canvas, new Rect2(center - baseSize * 0.5f, baseSize));
			var size = (Vector2)(definition.Size * CellSize);
			float angle = size.X == size.Y ? 0 : (rotation & 3) * Mathf.Pi / 2;
			canvas.DrawSetTransform(center, angle, Vector2.One * scale);
			var texture = MachineManager.Instance.MachineArt(definition.Kind);
			// Frames are laid out idle first, then working, at the unrotated footprint size.
			int x = producing && texture.GetWidth() > size.X ? (int)size.X : 0;
			canvas.DrawTextureRectRegion(texture, new Rect2(size * -0.5f, size), new Rect2(x, 0, size.X, size.Y));
		}
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}

	private const int JunctionSignalWidth = 2;

	private static void DrawJunction(CanvasItem canvas, BuildingDefinition definition, PlacedBuilding? placed = null)
	{
		const int edge = CellSize / 2;
		bool crossing = definition.Kind == BuildingKind.Crossing;
		for (int port = 0; port < definition.OutputPorts.Count; port++)
		{
			var input = (Vector2)definition.InputPorts[crossing ? port : 0].Facing;
			var output = (Vector2)definition.OutputPorts[port].Facing;
			if (placed != null && !placed.IsOutputEnabled(port))
			{
				var end = output * (edge - 3);
				var cap = output.Orthogonal() * 5;
				DrawTrack(canvas, end - cap, end + cap, 2, StyleManager.Instance.InkMuted);
				continue;
			}
			var color = crossing && port == 1 ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan;
			var arrowTip = output * (edge - 2);
			// Separate the two corner tracks; the outlined upper track bridges straight crossings.
			int trackWidth = crossing ? 6 : 10;
			for (int pass = 0; pass < 3; pass++)
			{
				var stroke = pass == 0 ? StyleManager.Instance.OutlineHard : pass == 1 ? StyleManager.Instance.BorderStruct : color;
				int width = pass == 0 ? trackWidth : pass == 1 ? trackWidth - 2 : JunctionSignalWidth;
				var end = pass == 2 ? arrowTip : output * edge;
				if (crossing && input != -output)
				{
					var a = input * (CellSize * CrossingLane.CornerInset);
					var b = output * (CellSize * CrossingLane.CornerInset);
					DrawTrack(canvas, input * edge, a, width, stroke);
					DrawTrack(canvas, a, a + b, width, stroke);
					DrawTrack(canvas, a + b, b, width, stroke);
					DrawTrack(canvas, b, end, width, stroke);
					DrawTrackJoint(canvas, a, width, stroke);
					DrawTrackJoint(canvas, a + b, width, stroke);
					DrawTrackJoint(canvas, b, width, stroke);
				}
				else
				{
					DrawTrack(canvas, input * edge, Vector2.Zero, width, stroke);
					DrawTrack(canvas, Vector2.Zero, end, width, stroke);
					DrawTrackJoint(canvas, Vector2.Zero, width, stroke);
				}
			}
			DrawTrackArrow(canvas, arrowTip, output, color);
		}
		if (!crossing)
		{
			canvas.DrawRect(new Rect2(-4, -4, 8, 8), StyleManager.Instance.OutlineHard);
			canvas.DrawRect(new Rect2(-2, -2, 4, 4), StyleManager.Instance.SignalAmber);
		}
	}

	private static void DrawTransportLevel(CanvasItem canvas, int level)
	{
		var style = StyleManager.Instance;
		var color = level switch { 1 => style.SignalCyan, 2 => style.SignalAmber, _ => style.SignalCoral };
		canvas.DrawRect(new Rect2(-14, -14, 9, 5), style.OutlineHard);
		for (int i = 0; i < level; i++)
			canvas.DrawRect(new Rect2(-13 + i * 3, -13, 1, 3), color);
	}

	// Junction lanes are orthogonal; rectangles keep the tracks on whole pixels at native size.
	private static void DrawTrack(CanvasItem canvas, Vector2 from, Vector2 to, int width, Color color)
	{
		var start = from.Min(to);
		var size = (to - from).Abs();
		var cross = size.X == 0 ? new Vector2(width, 0) : new Vector2(0, width);
		canvas.DrawRect(new Rect2(start - cross * 0.5f, size + cross), color);
	}

	private static void DrawTrackJoint(CanvasItem canvas, Vector2 center, int width, Color color) =>
		canvas.DrawRect(new Rect2(center - Vector2.One * (width / 2), Vector2.One * width), color);

	private static void DrawTrackArrow(CanvasItem canvas, Vector2 tip, Vector2 direction, Color color)
	{
		var side = direction.Orthogonal();
		var size = (direction * JunctionSignalWidth + side).Abs();
		// The 2 px shaft straddles a pixel boundary. Mirror whole rows about that boundary.
		for (int row = 1; row <= 4; row++)
		{
			var origin = tip - direction * (row + JunctionSignalWidth * 0.5f) - size * 0.5f;
			var spread = side * (row + 0.5f);
			canvas.DrawRect(new Rect2(origin + spread, size), color);
			canvas.DrawRect(new Rect2(origin - spread, size), color);
		}
	}

	private static void DrawBoxBlueprint(CanvasItem canvas, Rect2 rect, BoxBlueprint blueprint, bool showLight = false)
	{
		var style = StyleManager.Instance;
		bool compact = rect.Size.Y <= CellSize;
		int iconSide = compact ? 12 : 28;
		var center = rect.GetCenter();
		var icon = new Rect2(center - Vector2.One * (iconSide / 2), Vector2.One * iconSide);
		// Like the build card, keep the box artwork visible when no mosaic was chosen.
		if (blueprint.Mosaic != default) MosaicArt.Draw(canvas, icon, blueprint.Mosaic);

		int fontSize = compact ? 7 : 9;
		float rightInset = compact && showLight ? 11 : 2;
		var caption = new Rect2(rect.Position.X + 2, icon.End.Y, rect.Size.X - 2 - rightInset, fontSize + 1);
		canvas.DrawRect(caption, new Color(style.OutlineHard, 0.82f));
		float baseline = caption.GetCenter().Y + (style.UiFont.GetAscent(fontSize) - style.UiFont.GetDescent(fontSize)) * 0.5f;
		canvas.DrawString(style.UiFont, new Vector2(caption.Position.X, Mathf.Round(baseline)), blueprint.DisplayName,
			HorizontalAlignment.Center, caption.Size.X, fontSize, style.InkPrimary);
	}


	private static void DrawBlueprintBoundaryPorts(CanvasItem canvas, int boxLevel)
	{
		var ports = BoxGeometry.InteriorPorts(boxLevel);
		for (int i = 0; i < ports.Length; i++)
		{
			var p = ports[i];
			var normal = (Vector2)p.Facing;
			var cellRect = Footprint(p.Cell, Vector2I.One);
			var edgeCenter = cellRect.GetCenter() + normal * (CellSize * 0.5f);
			var tangent = normal.Orthogonal();

			// Highlighted recessed socket along the outer edge of this fixed I/O cell.
			var barA = edgeCenter - tangent * 12f;
			var barB = edgeCenter + tangent * 12f;
			canvas.DrawLine(barA, barB, StyleManager.Instance.OutlineHard, 6f);
			canvas.DrawLine(barA, barB, StyleManager.Instance.SignalCyan, 3f);

			// Small label outside the boundary indicating which exterior box port this connects to.
			var labelPos = edgeCenter + normal * 14f - new Vector2(14, -4);
			canvas.DrawString(
				StyleManager.Instance.MonoBoldFont,
				labelPos,
				BoxGeometry.PortLabel(boxLevel, i),
				HorizontalAlignment.Center,
				28,
				10,
				StyleManager.Instance.SignalCyan);
		}
	}
}
