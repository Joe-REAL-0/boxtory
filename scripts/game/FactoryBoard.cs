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
	// Godot can construct this script before the style autoload enters the tree.
	private static Texture2D? _beltAtlas, _beltAtlasLv2, _beltAtlasLv3, _junctionArt;
	private static readonly Dictionary<BuildingKind, Texture2D> MachineAtlases = new();
	private static readonly Color Copper = new("dc875b");
	private static readonly Color Iron = new("9bb7c8");
	private static readonly Color SingularityOre = new("78698e");
	private readonly record struct ItemArt(Texture2D Texture, Rect2I Bounds);
	private static readonly Dictionary<string, ItemArt> ComponentArt = new(StringComparer.Ordinal);
	private static ItemArt? _copperOreArt, _ironOreArt, _copperIngotArt, _ironIngotArt;
	private static readonly Dictionary<(BuildingKind Kind, int Variant), BuildingDefinition> DrawDefinitions = new();
	private static long _drawDefinitionsRevision = -1;
	private FactoryWorld? _world;
	private Vector2I _hover = Outside;
	private Vector2 _refundPointer;
	private Node2D? _belts;
	private Node2D? _machinery;
	private Node2D? _overlay;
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
	private int _rotation;
	private int _variant;
	private bool _mirrored;
	private bool _deleteMode;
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

	private readonly Dictionary<PlacedBuilding, Node2D> _ghosts = new();
	private readonly HashSet<PlacedBuilding> _fadingPurchases = new();
	private readonly List<PlacedBuilding> _removedGhosts = new();
	private IReadOnlyList<PlacedBuilding> _groupSelection = Array.Empty<PlacedBuilding>();
	private Rect2I? _selectionBox;
	private IReadOnlyList<BlueprintBuildingData>? _placementGroup;
	internal IReadOnlyList<PlacedBuilding> GroupSelection { get => _groupSelection; set { _groupSelection = value; _overlay?.QueueRedraw(); } }
	internal Rect2I? SelectionBox { get => _selectionBox; set { _selectionBox = value; Refresh(); } }
	internal IReadOnlyList<BlueprintBuildingData>? PlacementGroup { get => _placementGroup; set { _placementGroup = value; Refresh(); } }
	public static Texture2D GetItemTexture(string itemId) => GetItemArt(itemId).Texture;

	private static ItemArt GetItemArt(string itemId) => itemId switch
	{
		ItemManager.CopperOreId => _copperOreArt ??= CreateMetalArt(Copper, false),
		ItemManager.IronOreId => _ironOreArt ??= CreateMetalArt(Iron, false),
		ItemManager.CopperIngotId => _copperIngotArt ??= CreateMetalArt(Copper, true),
		ItemManager.IronIngotId => _ironIngotArt ??= CreateMetalArt(Iron, true),
		_ => GetComponentArt(itemId)
	};

	private static ItemArt GetComponentArt(string id)
	{
		if (ComponentArt.TryGetValue(id, out var art)) return art;
		using var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
		image.Fill(Colors.Transparent);
		void Bar(int x, int y, int w, int h, Color color) => image.FillRect(new Rect2I(x, y, w, h), color);
		var dark = StyleManager.Instance.OutlineHard;
		switch (id)
		{
			case "carbon_ore": case "graphite":
				return ComponentArt[id] = CreateMetalArt(new Color("53525a"), id == "graphite");
			case ItemManager.SingularityOreId:
				return ComponentArt[id] = CreateMetalArt(SingularityOre, false);
			case ItemManager.SingularityCrystalId:
				var crystal = new Color("ad8de4");
				Bar(6, 1, 4, 14, dark); Bar(4, 3, 8, 10, dark); Bar(2, 6, 12, 4, dark);
				Bar(6, 2, 4, 12, crystal); Bar(4, 5, 8, 6, crystal); Bar(5, 5, 3, 4, crystal.Lightened(.4f)); break;
			case "singularity_wafer":
				Bar(2, 3, 12, 5, Colors.Black); Bar(2, 3, 12, 1, Iron); break;
			case "iron_plate": case "copper_foil":
				var metal = id == "iron_plate" ? Iron : Copper;
				Bar(1, 5, 14, 7, dark); Bar(2, 5, 12, 5, metal); Bar(3, 5, 10, 1, metal.Lightened(.3f)); break;
			case "iron_rotor": case "electric_motor":
				Bar(0, 7, 16, 3, Iron); Bar(3, 3, 10, 10, dark); Bar(4, 4, 8, 8, Iron);
				for (int x = 5; x < 12; x += 3) Bar(x, 4, 1, 8, id == "iron_rotor" ? dark : Copper); break;
			case "copper_wire": case "copper_coil":
				Bar(1, 10, 14, 2, Copper);
				for (int x = 2; x < 13; x += id == "copper_wire" ? 8 : 3) Bar(x, 4, 2, 8, Copper);
				Bar(2, 3, 11, 2, Copper.Lightened(.2f)); break;
			case "singularity_battery":
				Bar(5, 1, 6, 2, Copper); Bar(3, 3, 10, 12, dark); Bar(4, 4, 8, 10, Iron);
				Bar(5, 7, 6, 5, Colors.Black); break;
			default: throw new ArgumentOutOfRangeException(nameof(id), id, "Unrecognized item icon.");
		}
		return ComponentArt[id] = new(ImageTexture.CreateFromImage(image), image.GetUsedRect());
	}

	private static ItemArt CreateMetalArt(Color metal, bool ingot)
	{
		// '.' transparent, '#' outline, '-' shadow, '+' metal, '*' polished face.
		const string oreShape =
			"......####......" +
			"....##***+#....." +
			"..##****+++#...." +
			".#***++++--#...." +
			".#*+++++---###.." +
			".#+++++---#**+#." +
			"..#++----#**+++#" +
			"..#-----##+++--#" +
			"...#####.#++--#." +
			"..........####..";
		const string ingotShape =
			"....###########." +
			"...#*********+#." +
			"..#*********+--#" +
			".#*********+---#" +
			"#++++++++++---#." +
			"#++++++++++--#.." +
			"#----------##..." +
			".##########.....";

		using var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
		image.Fill(Colors.Transparent);
		string shape = ingot ? ingotShape : oreShape;
		int top = (16 - shape.Length / 16) / 2;
		var shadow = metal.Darkened(0.38f);
		var light = metal.Lightened(0.40f);
		for (int i = 0; i < shape.Length; i++)
		{
			if (shape[i] == '.') continue;
			var color = shape[i] switch { '#' => StyleManager.Instance.OutlineHard, '-' => shadow, '*' => light, _ => metal };
			image.SetPixel(i % 16, top + i / 16, color);
		}
		return new(ImageTexture.CreateFromImage(image), image.GetUsedRect());
	}

	private static Texture2D GetBeltAtlas(int variant) => variant switch
	{
		0 => _beltAtlas ??= LoadArt("res://assets/conveyors.png"),
		1 => _beltAtlasLv2 ??= LoadArt("res://assets/conveyors_lv2.png"),
		2 => _beltAtlasLv3 ??= LoadArt("res://assets/conveyors_lv3.png"),
		_ => throw new ArgumentOutOfRangeException(nameof(variant))
	};

	private static Texture2D LoadArt(string path) => ResourceLoader.Load<Texture2D>(path)
		?? throw new InvalidOperationException($"Unable to load factory art: {path}");

	public FactoryWorld World
	{
		get => _world!;
		set
		{
			bool sizeChanged = _world == null || _world.Width != value.Width || _world.Height != value.Height;
			if (_world != value)
			{
				if (IsInsideTree() && _world != null) { _world.FundsGained -= OnFundsGained; _world.PurchaseCompleted -= OnPurchaseCompleted; }
				ClearIncomeLabels();
				ClearPurchaseTweens();
				_world = value;
				_itemTick = -1;
				_itemTickFraction = 0;
				if (IsInsideTree()) { _world.FundsGained += OnFundsGained; _world.PurchaseCompleted += OnPurchaseCompleted; }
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
		if (_world != null) { _world.FundsGained += OnFundsGained; _world.PurchaseCompleted += OnPurchaseCompleted; }
	}
	public override void _ExitTree()
	{
		PrototypeCatalog.Changed -= InvalidateDrawDefinitions;
		GameManager.Instance.SettingsChanged -= RefreshProductionLights;
		if (_world != null) { _world.FundsGained -= OnFundsGained; _world.PurchaseCompleted -= OnPurchaseCompleted; }
		ClearPurchaseTweens();
		ClearIncomeLabels();
	}

	public override void _Process(double delta)
	{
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

	private void OnFundsGained(PlacedBuilding building, int amount)
	{
		if (_overlay == null || !IsVisibleInTree()) return;
		var font = StyleManager.Instance.MonoBoldFont;
		string text = $"+¥{amount}";
		var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1, 14);
		var label = new Label
		{
			Text = text,
			MouseFilter = MouseFilterEnum.Ignore,
			Size = textSize,
			Position = new Vector2((building.Cell.X + building.Size.X * 0.5f) * CellSize - textSize.X * 0.5f,
				building.Cell.Y * CellSize - textSize.Y)
		};
		label.AddThemeFontOverride("font", font);
		label.AddThemeFontSizeOverride("font_size", 14);
		label.AddThemeColorOverride("font_color", StyleManager.Instance.SignalAmber);
		label.AddThemeColorOverride("font_outline_color", StyleManager.Instance.OutlineHard);
		label.AddThemeConstantOverride("outline_size", 2);
		_overlay.AddChild(label);
		var tween = label.CreateTween().SetParallel();
		tween.TweenProperty(label, "position", label.Position + new Vector2(0, -35), 1.0);
		tween.TweenProperty(label, "modulate:a", 0.0, 1.0);
		tween.Chain().TweenCallback(Callable.From(label.QueueFree));
	}
	private Node2D Ghost(PlacedBuilding building)
	{
		if (_ghosts.TryGetValue(building, out var node)) return node;
		node = new Node2D { ZIndex = 4, Modulate = new Color(0.30f, 0.68f, 1f, 0.54f) };
		node.Draw += () => {
			var rect = Footprint(building.Cell, building.Size);
			if (building.Kind == BuildingKind.Belt) DrawBelt(node, rect, BeltMask(building.Cell, building.Rotation, building.Mirrored), building.Rotation, building.Mirrored, building.Definition.Variant);
			else DrawMachine(node, building.Kind, rect, building.Rotation, variant: building.Definition.Variant, mirrored: building.Mirrored);
		};
		_ghosts.Add(building, node);
		AddChild(node);
		return node;
	}
	private void OnPurchaseCompleted(PlacedBuilding building)
	{
		if (_world?.At(building.Cell) != building) return;
		var node = Ghost(building);
		_fadingPurchases.Add(building);
		var tween = node.CreateTween();
		tween.TweenProperty(node, "modulate", Colors.White, 0.65).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.TweenCallback(Callable.From(() => {
			if (_ghosts.GetValueOrDefault(building) != node) return;
			RemoveGhost(building);
			Refresh();
		}));
		Refresh();
	}
	private void RemoveGhost(PlacedBuilding building)
	{
		if (!_ghosts.Remove(building, out var node)) return;
		_fadingPurchases.Remove(building);
		node.Hide();
		node.QueueFree();
	}
	private void ClearPurchaseTweens()
	{
		foreach (var node in _ghosts.Values) { node.Hide(); node.QueueFree(); }
		_ghosts.Clear();
		_fadingPurchases.Clear();
	}


	private void RefreshProductionLights() => _machinery?.QueueRedraw();

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		TextureFilter = TextureFilterEnum.Nearest;
		Size = CustomMinimumSize = new Vector2(BoardWidth, BoardHeight) * CellSize;
		_floor = CreateFloor(BoardWidth, BoardHeight);
		AddChild(_floor);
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
		_overlay = new Node2D { Name = "Highlights", ZIndex = 6 };
		_overlay.Draw += DrawOverlay;
		AddChild(_overlay);
	}

	private void RebuildFloor()
	{
		Size = CustomMinimumSize = new Vector2(BoardWidth, BoardHeight) * CellSize;
		if (_floor != null)
		{
			RemoveChild(_floor);
			_floor.QueueFree();
		}
		_floor = CreateFloor(BoardWidth, BoardHeight);
		AddChild(_floor);
		MoveChild(_floor, 0);
		_hover = Outside;
	}

	public void Refresh()
	{
		if (_world != null && IsInsideTree())
		{
			foreach (var entry in _ghosts)
				if (_world.At(entry.Key.Cell) != entry.Key || (entry.Key.PendingPurchase && _fadingPurchases.Contains(entry.Key)))
					_removedGhosts.Add(entry.Key);
			foreach (var removed in _removedGhosts) RemoveGhost(removed);
			_removedGhosts.Clear();
			for (int i = 0; i < _world.Buildings.Count; i++)
				if (_world.Buildings[i].PendingPurchase) Ghost(_world.Buildings[i]).QueueRedraw();
		}
		_belts?.QueueRedraw();
		_machinery?.QueueRedraw();
		_overlay?.QueueRedraw();
		_items?.QueueRedraw();
		_ports?.QueueRedraw();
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
		foreach (var building in _world.Buildings)
		{
			if (building.PendingPurchase || _ghosts.ContainsKey(building)) continue;
			if (building.Kind == BuildingKind.Belt)
			{
				DrawBeltItems(building);
				continue;
			}
			if (building.Definition.IsTransport)
			{
				DrawJunctionItems(building);
				continue;
			}
			var center = (Vector2)building.Cell + (Vector2)building.Size * 0.5f;

			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				if (_world.TryGetMachineBeltDock(building, port, out var dockItem, out float distance, _itemTickFraction))
				{
					if (dockItem != null)
					{
						var outlet = building.OutputPorts[port];
						DrawItem(_items!, dockItem, (Vector2)outlet.Cell + Vector2.One * 0.5f + (Vector2)outlet.Facing * distance, onBelt: true);
					}
					continue;
				}
				if (!_world.TryGetDelivery(building, port, out var shipment, out var offset, _itemTickFraction))
				{
					if (building.Definition.IsBox && _world.BoxBeltOffer(building, port) is { } offered)
					{
						var exit = building.OutputPorts[port];
						DrawItem(_items!, offered, (Vector2)exit.Cell + Vector2.One * 0.5f + (Vector2)exit.Facing * 0.5f, onBelt: true);
					}
					continue;
				}
				// Direct machine transfers have no visible cargo; only logistics deliveries do.
				if (!_world.IsLogisticsDelivery(building, port)) continue;
				DrawItem(_items!, shipment, center + offset, onBelt: true);
			}
		}
	}

	private void DrawJunctionItems(PlacedBuilding junction)
	{
		var center = (Vector2)junction.Cell + Vector2.One * 0.5f;
		for (int inlet = 0; inlet < junction.InputPorts.Count; inlet++)
			if (junction.GetInputSlot(inlet).Item is { } waiting) DrawItem(_items!, waiting, center, onBelt: true);
		for (int port = 0; port < junction.OutputPorts.Count; port++)
		{
			var exit = (Vector2)junction.OutputPorts[port].Facing * 0.5f;
			if (junction.TryGetJunctionMotion(port, _world!.CurrentTick, _itemTickFraction, out var moving, out float progress))
				DrawItem(_items!, moving, center + exit * progress, onBelt: true);
			if (junction.GetOutputSlot(port).Item is { } output) DrawItem(_items!, output, center + exit, onBelt: true);
			if (_world.TryGetDelivery(junction, port, out var shipment, out var offset, _itemTickFraction))
				DrawItem(_items!, shipment, center + offset, onBelt: true);
		}
	}

	private void DrawBeltItems(PlacedBuilding belt)
	{
		var center = (Vector2)belt.Cell + Vector2.One * 0.5f;
		var facing = (Vector2)belt.OutputPorts[0].Facing;
		for (int port = 0; port < belt.BeltInputSlots.Count; port++)
			if (belt.BeltInputSlots[port] is { } input) DrawItem(_items!, input, center, onBelt: true);
		if (belt.BeltMovingItem is { } moving)
			DrawItem(_items!, moving, center + facing * _world!.BeltAVisualOffset(belt, _itemTickFraction), onBelt: true);
		if (belt.GetOutputSlot(0).Item is { } output) DrawItem(_items!, output, center + facing * 0.5f, onBelt: true);
		if (_world!.TryGetDelivery(belt, 0, out var shipment, out var offset, _itemTickFraction))
			DrawItem(_items!, shipment, center + offset, onBelt: true);
	}

	private static void DrawItem(CanvasItem canvas, ItemDefinition item, Vector2 cellCenter, bool onBelt = false)
	{
		var art = GetItemArt(item.Id);
		var center = cellCenter * CellSize;
		if (onBelt)
		{
			// Size the visible silhouette, independent of the icon's transparent margins.
			var bounds = art.Bounds;
			var size = (Vector2)bounds.Size * (CellSize * 0.5f / Math.Max(bounds.Size.X, bounds.Size.Y));
			canvas.DrawTextureRectRegion(art.Texture, new Rect2(center - size * 0.5f, size), bounds);
		}
		else
			canvas.DrawTextureRect(art.Texture, new Rect2(center - Vector2.One * 8, Vector2.One * 16), false);
		if (item.PackingLevel > 0)
		{
			var rect = new Rect2(center - Vector2.One * 10, Vector2.One * 20);
			canvas.DrawRect(rect, StyleManager.Instance.SignalCyan, false, 2);
			canvas.DrawLine(rect.Position + new Vector2(10, 0), rect.Position + new Vector2(10, 20), StyleManager.Instance.SignalCyan, 2);
		}
	}

	private static TileMapLayer CreateFloor(int width, int height)
	{
		var tileSize = Vector2I.One * CellSize;
		using var image = Image.CreateEmpty(CellSize * 2, CellSize, false, Image.Format.Rgba8);
		image.Fill(StyleManager.Instance.BoardGridLine);
		for (int variant = 0; variant < 2; variant++)
		{
			int x = variant * CellSize;
			var tileFill = variant == 0 ? StyleManager.Instance.BoardTileA : StyleManager.Instance.BoardTileB;
			image.FillRect(new Rect2I(x + 1, 1, CellSize - 1, CellSize - 1), tileFill);
			// Subtle center blueprint calibration dot (2x2px aligned to 2px grid)
			int mid = CellSize / 2;
			image.FillRect(new Rect2I(x + mid - 1, mid - 1, 2, 2), StyleManager.Instance.BoardGridLine.Darkened(0.18f));
		}
		var atlas = new TileSetAtlasSource { Texture = ImageTexture.CreateFromImage(image), TextureRegionSize = tileSize };
		atlas.CreateTile(Vector2I.Zero);
		atlas.CreateTile(Vector2I.Right);
		var tiles = new TileSet { TileSize = tileSize };
		tiles.AddSource(atlas, 0);
		var floor = new TileMapLayer { Name = "Floor", TileSet = tiles, TextureFilter = TextureFilterEnum.Nearest };
		for (int y = 0; y < height; y++)
			for (int x = 0; x < width; x++)
				floor.SetCell(new Vector2I(x, y), 0, new Vector2I((x + y) & 1, 0));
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
		canvas.DrawTextureRectRegion(GetBeltAtlas(variant), new Rect2((Vector2)size * -0.5f, size), new Rect2(tile * CellSize, size));
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}

	private void DrawBelts()
	{
		if (_world == null) return;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var belt = _world.Buildings[i];
			if (!belt.Definition.IsTransport || belt.PendingPurchase || _ghosts.ContainsKey(belt)) continue;
			var rect = Footprint(belt.Cell, belt.Size);
			if (belt.Kind == BuildingKind.Belt)
				DrawBelt(_belts!, rect, BeltMask(belt.Cell, belt.Rotation, belt.Mirrored, belt.LogisticsInputOnly), belt.Rotation, belt.Mirrored, belt.Definition.Variant);
			else if (belt.Kind == BuildingKind.Crossing) DrawCrossingLayer(_belts!, belt, rect, cover: false);
			else DrawMachine(_belts!, belt.Kind, rect, belt.Rotation, variant: belt.Definition.Variant, mirrored: belt.Mirrored, placed: belt);
		}
	}

	private static void DrawProductionLight(CanvasItem canvas, bool producing, Rect2 rect)
	{
		var lampRect = new Rect2(rect.End - new Vector2(10, 10), new Vector2(6, 6));
		canvas.DrawRect(lampRect, StyleManager.Instance.OutlineHard);
		canvas.DrawRect(lampRect.Grow(-1), StyleManager.Instance.ProductionLightColor(producing));
	}

	private void DrawMachinery()
	{
		var canvas = _machinery!;
		if (_world != null)
		{
			for (int i = 0; i < _world.Buildings.Count; i++)
			{
				var building = _world.Buildings[i];
				if (building.PendingPurchase || _ghosts.ContainsKey(building)) continue;
				if (building.Kind == BuildingKind.Crossing) DrawCrossingLayer(canvas, building, Footprint(building.Cell, building.Size), cover: true);
				if (building.Definition.IsTransport) continue;
				var rect = Footprint(building.Cell, building.Size);
				bool producing = building.IsProducing;
				DrawMachine(canvas, building.Kind, rect, building.Rotation, producing, variant: building.Definition.Variant, mirrored: building.Mirrored);
				if (building.Definition.SourceItemId != null)
				{
					var tagRect = new Rect2(rect.Position + new Vector2(3, 3), new Vector2(CellSize - 6, 9));
					canvas.DrawRect(tagRect, new Color(StyleManager.Instance.OutlineHard, 0.82f));
					canvas.DrawString(
						StyleManager.Instance.MonoBoldFont,
						tagRect.Position + new Vector2(0, 7),
						$"{building.RemainingStock}/{building.InputCapacity}",
						HorizontalAlignment.Center,
						tagRect.Size.X,
						8,
						StyleManager.Instance.InkPrimary);
				}
				if (GameManager.Instance.Settings.ShowsProductionLight(building))
					DrawProductionLight(canvas, producing, rect);
				if (building.Definition.IsBox)
				{
					DrawBoxOverlayOnMachinery(canvas, building, rect);
				}
			}
		}
	}

	private void DrawOverlay()
	{
		var canvas = _overlay!;
		if (_blueprintBoxLevel > 0)
			DrawBlueprintBoundaryPorts(canvas, _blueprintBoxLevel);

		var selectionColor = DeleteMode ? StyleManager.Instance.SignalCoral : StyleManager.Instance.SignalCyan;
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
				DrawMachine(canvas, item.Kind, rect, item.Rotation, variant: item.Variant, mirrored: item.Mirrored);
				var color = groupValid ? StyleManager.Instance.SignalCyan : StyleManager.Instance.SignalCoral;
				canvas.DrawRect(rect, new Color(color, 0.35f));
				StyleManager.Instance.DrawCornerBrackets(canvas, rect.Grow(-2), color, 10f, 2f);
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
			var hovered = _world?.At(_hover);
			var highlight = Footprint(hovered?.Cell ?? _hover, hovered?.Size ?? Vector2I.One);
			if (hovered != null && hovered == _inspected) return;
			var bracketColor = hovered != null ? StyleManager.Instance.SignalCyan : StyleManager.Instance.InkSecondary;
			StyleManager.Instance.DrawCornerBrackets(canvas, highlight.Grow(-2), bracketColor, 10f, 2f);
			return;
		}

		var definition = DrawDefinition(kind, _variant);
		var preview = Footprint(_hover, definition.RotatedSize(_rotation));
		bool valid = _world?.CanPlace(kind, _hover, _rotation, _variant) == true;
		Color accent = valid ? StyleManager.Instance.SignalCyan : StyleManager.Instance.SignalCoral;

		if (valid)
		{
			if (kind == BuildingKind.Belt) DrawBelt(canvas, preview, BeltMask(_hover, _rotation, _mirrored), _rotation, _mirrored, definition.Variant);
			else DrawMachine(canvas, definition.Kind, preview, _rotation, variant: definition.Variant, mirrored: _mirrored);
			canvas.DrawRect(preview, new Color(StyleManager.Instance.BgCanvas, 0.36f));
			canvas.DrawRect(preview, new Color(StyleManager.Instance.SignalCyan, 0.12f));
		}
		else
		{
			canvas.DrawRect(preview.Grow(-1), new Color(StyleManager.Instance.SignalCoralBacking, 0.58f));
			StyleManager.Instance.DrawHazardHatching(canvas, preview.Grow(-2), new Color(StyleManager.Instance.SignalCoral, 0.36f), 8f, 2f);
		}

		StyleManager.Instance.DrawCornerBrackets(canvas, preview.Grow(-2), StyleManager.Instance.OutlineHard, 12f, 4f);
		StyleManager.Instance.DrawCornerBrackets(canvas, preview.Grow(-2), accent, 10f, 2f);

		DrawPreviewPorts(canvas, definition, _hover, _rotation, _mirrored);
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
		var size = (Vector2)(definition.Size * CellSize);
		var local = new Rect2(size * -0.5f, size);
		canvas.DrawSetTransform(center, (rotation & 3) * Mathf.Pi / 2, new Vector2(mirrored ? -scale : scale, scale));
		if (definition.IsTransport)
		{
			DrawJunctionHousing(canvas);
			DrawJunction(canvas, definition, placed);
		}
		else
		{
			DrawMetalBase(canvas, local);
			var texture = GetMachineAtlas(definition.Kind);
			// Frames are laid out idle first, then working, at the unrotated footprint size.
			int x = producing && texture.GetWidth() > size.X ? (int)size.X : 0;
			canvas.DrawTextureRectRegion(texture, local, new Rect2(x, 0, size.X, size.Y));
		}
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}

	private static Texture2D GetMachineAtlas(BuildingKind kind)
	{
		if (MachineAtlases.TryGetValue(kind, out var texture)) return texture;
		string name = kind switch
		{
			BuildingKind.SingularityOreSource => "singularity_ore_source",
			BuildingKind.CopperSource => "copper_ore_source",
			BuildingKind.IronSource => "iron_ore_source",
			BuildingKind.Processor => "processor",
			BuildingKind.Furnace => "furnace",
			BuildingKind.Assembler => "assembler",
			BuildingKind.Market => "market",
			BuildingKind.Warehouse => "warehouse",
			BuildingKind.Buyer => "buyer",
			BuildingKind.BoxLv1 => "box_lv1",
			BuildingKind.BoxLv2 => "box_lv2",
			BuildingKind.ResearchLab => "research_lab",
			BuildingKind.Packer => "packer",
			BuildingKind.Unpacker => "unpacker",
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		};
		texture = LoadArt($"res://assets/machines/{name}.png");
		MachineAtlases.Add(kind, texture);
		return texture;
	}

	private static void DrawCrossingLayer(CanvasItem canvas, PlacedBuilding crossing, Rect2 rect, bool cover)
	{
		float scale = Mathf.Min(rect.Size.X, rect.Size.Y) / CellSize;
		canvas.DrawSetTransform(rect.GetCenter(), (crossing.Rotation & 3) * Mathf.Pi / 2, new Vector2(crossing.Mirrored ? -scale : scale, scale));
		// Leave the housing below cargo; the crossing tracks mask it as it passes under them.
		if (cover) DrawJunction(canvas, crossing.Definition, crossing);
		else DrawJunctionHousing(canvas);
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}

	private static void DrawJunctionHousing(CanvasItem canvas)
	{
		canvas.DrawTexture(_junctionArt ??= LoadArt("res://assets/machines/junction.png"), -Vector2.One * (CellSize / 2));
	}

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
			// Separate the two corner tracks; the outlined upper track bridges straight crossings.
			int trackWidth = crossing ? 6 : 10;
			for (int pass = 0; pass < 3; pass++)
			{
				var stroke = pass == 0 ? StyleManager.Instance.OutlineHard : pass == 1 ? StyleManager.Instance.BorderStruct : color;
				int width = pass == 0 ? trackWidth : pass == 1 ? trackWidth - 2 : 2;
				if (crossing && input != -output)
				{
					var a = input * 7;
					var b = output * 7;
					DrawTrack(canvas, input * edge, a, width, stroke);
					DrawTrack(canvas, a, a + b, width, stroke);
					DrawTrack(canvas, a + b, b, width, stroke);
					DrawTrack(canvas, b, output * edge, width, stroke);
					DrawTrackJoint(canvas, a, width, stroke);
					DrawTrackJoint(canvas, a + b, width, stroke);
					DrawTrackJoint(canvas, b, width, stroke);
				}
				else
				{
					DrawTrack(canvas, input * edge, Vector2.Zero, width, stroke);
					DrawTrack(canvas, Vector2.Zero, output * edge, width, stroke);
					DrawTrackJoint(canvas, Vector2.Zero, width, stroke);
				}
			}
			DrawTrackArrow(canvas, output * (edge - 3), output, color);
		}
		if (!crossing)
		{
			canvas.DrawRect(new Rect2(-4, -4, 8, 8), StyleManager.Instance.OutlineHard);
			canvas.DrawRect(new Rect2(-2, -2, 4, 4), StyleManager.Instance.SignalAmber);
		}
		DrawTransportLevel(canvas, definition.TransportLevel);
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

	private static void DrawTrackArrow(CanvasItem canvas, Vector2 center, Vector2 direction, Color color)
	{
		var side = direction.Orthogonal();
		for (int i = 1; i < 4; i++)
		{
			var tip = center - direction * (i - 1);
			canvas.DrawRect(new Rect2(tip + side * i, Vector2.One), color);
			canvas.DrawRect(new Rect2(tip - side * i, Vector2.One), color);
		}
	}

	private static void DrawBoxOverlayOnMachinery(CanvasItem canvas, PlacedBuilding box, Rect2 rect)
	{
		if (box.Blueprint != null)
		{
			string tag = box.Blueprint.Name;
			if (tag.Length > 6) tag = tag[..6];
			var tagRect = new Rect2(rect.Position + new Vector2(2, 2), new Vector2(rect.Size.X - 4, 13));
			canvas.DrawRect(tagRect, new Color(StyleManager.Instance.OutlineHard, 0.80f));
			canvas.DrawString(
				StyleManager.Instance.UiFont,
				rect.Position + new Vector2(2, 12),
				tag,
				HorizontalAlignment.Center,
				rect.Size.X - 4,
				9,
				StyleManager.Instance.InkPrimary);
		}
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
