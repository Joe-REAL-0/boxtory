#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed partial class FactoryWorld
{
	public const int DefaultWidth = 5;
	public const int DefaultHeight = 5;
	public const int StartingMoney = 200;

	public int Width { get; }
	public int Height { get; }
	public bool FreeBuild { get; }

	// The initial plot is centered in the fixed map; buying land never moves this origin.
	internal Vector2I MapCoordinate(Vector2I cell) => MapCoordinate(cell, new(Width / 2, Height / 2));
	internal static Vector2I MapCoordinate(Vector2I cell, Vector2I origin) => new(cell.X - origin.X, origin.Y - cell.Y);
	internal PlayerInventory Inventory { get; } = new();
#if BOXTORY_DEBUG
	internal bool DebugResearchOverride { get; set; }
#endif


	private readonly PlacedBuilding?[,] _cells;
	private readonly List<PlacedBuilding> _buildings = new();
	private readonly BuildingManager _buildingManager = new();
	private bool _boundToGameManager;
	private BlueprintPreview? _preview;
	private readonly record struct Inlet(PlacedBuilding Receiver, int Port);
	private readonly record struct Outlet(PlacedBuilding Sender, int Port);
	private readonly record struct DispatchLink(Outlet Outlet, Inlet Inlet, IReadOnlyList<string>? Resources, int ProcessTicks = 0);
	// Visual only: the item still belongs to the sender until Dispatch reserves the belt input.
	private readonly record struct DockMotion(Inlet Inlet, ItemDefinition Item, long StartTick)
	{
		public float Distance(long tick, double fraction = 0) =>
			(float)Math.Clamp((tick - StartTick + fraction) / Inlet.Receiver.Definition.HalfTransferTicks, 0, 0.5);
	}
	private readonly Dictionary<Outlet, DockMotion> _docks = new();
	private readonly List<DispatchLink> _machineBeltLinks = new();
	private readonly record struct Delivery(Inlet Inlet, ItemDefinition Item, long ArrivalTick, int TravelTicks, long Sequence, float DockDistance, int? HeldTicks = null);
	private readonly Dictionary<Outlet, Delivery> _inFlight = new();
	private readonly record struct ProcessCargo(PlacedBuilding Owner, Outlet Outlet, Delivery Delivery);
	private readonly PriorityQueue<ProcessCargo, (long Tick, long Sequence)> _processCargo = new();
	// Old saves can contain physical belt cargo. Stop feeding those routes until they drain.
	private readonly List<(BoxRuntime Box, BlueprintProcessRoute Route)> _drainingRoutes = new();
	private long _deliverySequence;
	private bool _topologyDirty = true;
	private bool _releasedProcessingOutput;
	private readonly List<PlacedBuilding> _devices = new();
	private readonly List<(ProcessingCore Core, PlacedBuilding Owner)> _processingCores = new();
	private readonly List<ProcessingStage> _researchStations = new();
	private readonly Dictionary<Inlet, DispatchLink> _incoming = new();
	private readonly Dictionary<Outlet, DispatchLink> _outgoing = new();
	private readonly Dictionary<PlacedBuilding, (PlacedBuilding Owner, string Id)> _owners = new();
	private readonly List<string> _loadWarnings = new();
	public IReadOnlyList<string> LoadWarnings { get; }
	private readonly List<Outlet> _arrivals = new();
	private readonly Queue<PlacedBuilding> _openReceivers = new();
	private readonly Dictionary<Outlet, byte> _warehouseRequests = new();
	private readonly HashSet<PlacedBuilding> _routingSplitters = new();
	private readonly Dictionary<Outlet, byte> _splitterRequests = new();

	public long CurrentTick => _buildingManager.CurrentTick;
	internal int ResearchSpeedPerTick
	{
		get
		{
			RefreshTopology();
			int speed = ResearchManager.BaseSpeedPerTick;
			foreach (var stage in _researchStations)
				if (stage.IsAccelerating) speed++;
			return speed;
		}
	}

	public bool HasMovingItems => _inFlight.Count != 0 || _processCargo.Count != 0;
	public event Action<PlacedBuilding, Credits>? FundsGained;
	internal event Action<Vector2I>? MachineSold;
	public event Action<PlacedBuilding>? PurchaseCompleted;
	internal event Action<PlacedBuilding>? BoxInstalled;
	public event Action<PlacedBuilding>? BuildingPowerChanged;

	public void SetBuildingPower(PlacedBuilding building, bool poweredOn)
	{
		if (building.PoweredOn == poweredOn || At(building.Cell) != building) return;
		long delay = CurrentTick - building.SimulationTick(CurrentTick);
		building.SetPowerOffTick(poweredOn ? null : CurrentTick, delay);
		RefreshProcessDeadlines(building, delay);
		if (!poweredOn) _sounds?.Forget(building);
		// Keep both reservations. Only the first stop freezes a shipment, and both ends must restart it.
		foreach (var (outlet, delivery) in _inFlight)
		{
			var receiver = delivery.Inlet.Receiver;
			if (outlet.Sender.PoweredOn && receiver.PoweredOn)
			{
				if (delivery.HeldTicks is not int left) continue;
				long arrival = checked(CurrentTick + left);
				if (receiver.Machine is { } stage) arrival = stage.RebookPhysicalInput(delivery.Item, arrival);
				_inFlight[outlet] = delivery with { HeldTicks = null, ArrivalTick = arrival };
			}
			else if (!delivery.HeldTicks.HasValue)
			{
				receiver.Machine?.HoldPhysicalInput(delivery.Item);
				_inFlight[outlet] = delivery with { HeldTicks = checked((int)(delivery.ArrivalTick - CurrentTick)) };
			}
		}
		BuildingPowerChanged?.Invoke(building);
	}

	// Folded process routes never cross a box boundary. Park its cargo behind all live deadlines;
	// on restart shift those deadlines by the same delay as the destination's reserved slots.
	private void RefreshProcessDeadlines(PlacedBuilding owner, long delay)
	{
		if (owner.Box == null) return;
		foreach (var (entry, _) in _processCargo.UnorderedItems)
		{
			if (entry.Owner != owner) continue;
			var entries = _processCargo.UnorderedItems.ToArray();
			_processCargo.Clear();
			for (int i = 0; i < entries.Length; i++)
			{
				var cargo = entries[i].Element;
				if (cargo.Owner != owner) continue;
				var delivery = cargo.Delivery with { ArrivalTick = checked(cargo.Delivery.ArrivalTick + delay) };
				entries[i] = (cargo with { Delivery = delivery }, (owner.PoweredOn ? delivery.ArrivalTick : long.MaxValue, delivery.Sequence));
			}
			_processCargo.EnqueueRange(entries);
			break;
		}
	}

	public bool TryGetDelivery(PlacedBuilding sender, int port, out ItemDefinition item, out Vector2 offset, double tickFraction = 0)
	{
		if (sender.Definition.IsBox)
		{
			if (!TryResolvePort(sender, port, input: false, out var device, out int leafPort, out _))
			{
				item = null!;
				offset = Vector2.Zero;
				return false;
			}
			if (!_inFlight.TryGetValue(new Outlet(device, leafPort), out var outgoing) ||
				(_owners.TryGetValue(outgoing.Inlet.Receiver, out var owner) && owner.Owner == sender))
			{
				item = null!;
				offset = Vector2.Zero;
				return false;
			}
			return Display(outgoing, device.Definition, out item, out offset);
		}
		if (!_inFlight.TryGetValue(new Outlet(sender, port), out var delivery))
		{
			item = null!;
			offset = Vector2.Zero;
			return false;
		}
		return Display(delivery, sender.Definition, out item, out offset);

		bool Display(Delivery shipment, BuildingDefinition source, out ItemDefinition cargo, out Vector2 position)
		{
			var start = sender.OutputPorts[port];
			double left = shipment.HeldTicks is int held ? held : shipment.ArrivalTick - CurrentTick - tickFraction;
			float progress = (float)Math.Clamp(1 - left / shipment.TravelTicks, 0, 1);
			var outletCenter = (Vector2)(start.Cell - sender.Cell) + Vector2.One * 0.5f - (Vector2)sender.Size * 0.5f;
			var (receiver, inlet) = shipment.Inlet;
			// A crossing inside a box is hidden: keep that shipment on the visible shell's port axis.
			if (receiver.Kind == BuildingKind.Crossing && !_owners.ContainsKey(receiver))
			{
				position = outletCenter + (Vector2)start.Facing + CrossingLane.FromEdge(
					receiver.InputPorts[inlet].Facing, receiver.OutputPorts[inlet].Facing, progress);
				cargo = shipment.Item;
				return true;
			}
			if (source.IsTransport || receiver.Kind is BuildingKind.Splitter or BuildingKind.Crossing)
				progress = 0.5f + progress * 0.5f;
			else if (receiver.Kind == BuildingKind.Belt)
			{
				// Finish at belt speed regardless of how far the waiting item has emerged.
				// At the boundary (d = 0.5) this is exactly a linear half-cell transfer.
				float d = shipment.DockDistance;
				progress += (1 - progress) * (d + (0.5f - d) * progress);
			}
			position = outletCenter + (Vector2)start.Facing * progress;
			cargo = shipment.Item;
			return true;
		}
	}

	internal bool IsLogisticsDelivery(PlacedBuilding sender, int port) =>
		TryResolvePort(sender, port, input: false, out var device, out int output, out _) &&
		_inFlight.TryGetValue(new Outlet(device, output), out var delivery) &&
		(device.Definition.IsTransport || delivery.Inlet.Receiver.Definition.IsTransport);

	internal float BeltAVisualOffset(PlacedBuilding belt, double tickFraction) =>
		0.5f * belt.BeltAVisualProgress(CurrentTick, tickFraction);

	internal bool TryGetMachineBeltDock(PlacedBuilding sender, int port, out ItemDefinition? item, out float distance, double tickFraction = 0)
	{
		item = null;
		distance = 0;
		if (!TryResolvePort(sender, port, input: false, out var device, out int output, out _) ||
			device.Definition.IsTransport || !_outgoing.TryGetValue(new Outlet(device, output), out var link) ||
			link.Inlet.Receiver.Kind != BuildingKind.Belt || _inFlight.ContainsKey(link.Outlet)) return false;
		if (_docks.TryGetValue(link.Outlet, out var dock) && dock.Inlet == link.Inlet && PlacedBuilding.SameItem(WaitingDockItem(link), dock.Item))
		{
			item = dock.Item;
			distance = dock.Distance(CurrentTick, tickFraction);
		}
		return true;
	}

	internal ItemDefinition? BoxBeltOffer(PlacedBuilding box, int port)
	{
		if (!TryResolvePort(box, port, input: false, out var device, out int output, out _) || !device.Definition.IsTransport ||
			!_outgoing.TryGetValue(new Outlet(device, output), out var link) || link.Inlet.Receiver.Kind != BuildingKind.Belt) return null;
		var (belt, inlet) = link.Inlet;
		return belt.BeltInputSlots[belt.DirectionalPort(inlet)] == null ? DispatchItem(link) : null;
	}

	public IReadOnlyList<PlacedBuilding> Buildings { get; }
	private Credits _money;
	private Credits _earned;
	public Credits Money
	{
		get => _money;
		private set => SetMoney(value);
	}
	public bool TrySpend(Credits amount)
	{
		if (amount < 0 || Money < amount) return false;
		Money -= amount;
		return true;
	}

	internal int SpendResearchCredits(int requested)
	{
		if (Money <= 0) return 0;
		if (Money < requested) requested = Money.ToInt32Checked();
		Money -= requested;
		return requested;
	}

	public Credits Earned
	{
		get => _earned;
		private set
		{
			if (_earned == value) return;
			_earned = value;
			if (_boundToGameManager)
				GameManager.Instance.SetEconomyState(_money, _earned);
		}
	}

	public FactoryWorld(int width = DefaultWidth, int height = DefaultHeight, bool freeBuild = false, bool bindToGameManager = false)
	{
		Width = width;
		Height = height;
		FreeBuild = freeBuild;
		_cashFlow = freeBuild ? Array.Empty<CashFlowTick>() : new CashFlowTick[FlowWindow];
		_cells = new PlacedBuilding?[width, height];
		Buildings = _buildings.AsReadOnly();
		LoadWarnings = _loadWarnings.AsReadOnly();
		_money = bindToGameManager ? GameManager.Instance.StartingFunds : StartingMoney;
		BindToGameManager(bindToGameManager);
	}

	// Stage the configured starting state without rebinding the existing session before its save succeeds.
	internal static FactoryWorld CreateForSession(GameManager game) => new(MapSize, MapSize)
	{
		_money = game.StartingFunds,
		_purchasedPlots = 0,
	};

	internal void AttachPreview(BlueprintPreview preview)
	{
		if (!FreeBuild || _boundToGameManager || _preview != null)
			throw new InvalidOperationException("A blueprint preview requires its own unbound free-build world.");
		_preview = preview;
		_topologyDirty = true;
	}

	internal void InvalidatePreviewConnections() => _topologyDirty = true;

	internal void ClearPreviewItems()
	{
		_inFlight.Clear();
		_processCargo.Clear();
		_docks.Clear();
		_arrivals.Clear();
		foreach (var building in _buildings) building.ClearItems();
		// Undo restores these building instances, including any cargo they held at removal.
		foreach (var edit in _editHistory)
			foreach (var removed in edit.Removed) removed.ClearItems();
		_deliverySequence = 0;
		_buildingManager.CurrentTick = 0;
		_releasedProcessingOutput = false;
	}

	public void BindToGameManager(bool bound)
	{
		if (bound && _preview != null) throw new InvalidOperationException("A blueprint preview cannot bind to session funds.");
		_boundToGameManager = bound;
		if (_boundToGameManager)
			GameManager.Instance.SetEconomyState(_money, _earned);
	}

	public PlacedBuilding? At(Vector2I cell) =>
		cell.X >= 0 && cell.X < Width && cell.Y >= 0 && cell.Y < Height ? _cells[cell.X, cell.Y] : null;

	public bool TryCycleCrossingRoute(PlacedBuilding building)
	{
		if (building.Kind != BuildingKind.Crossing || building.PendingPurchase || At(building.Cell) != building) return false;
		var oldInputs = building.InputPorts;
		var oldOutputs = building.OutputPorts;
		building.CycleCrossingRoute();
		foreach (var (outlet, delivery) in _inFlight)
		{
			var inlet = delivery.Inlet;
			if ((outlet.Sender == building && oldOutputs[outlet.Port] != building.OutputPorts[outlet.Port]) ||
				(inlet.Receiver == building && oldInputs[inlet.Port] != building.InputPorts[inlet.Port]))
				CancelDelivery(outlet, delivery);
		}
		_topologyDirty = true;
		_preview?.RefreshConnections(preserveCargo: true);
		return true;
	}

	internal int WarehouseInputMask(PlacedBuilding? building)
	{
		if (building?.Kind != BuildingKind.Warehouse) return 0;
		int mask = 0;
		for (int i = 0; i < building.OutputPorts.Count; i++)
		{
			var opposite = building.OutputPorts[i].Opposite;
			var neighbor = At(opposite.Cell);
			if (neighbor == null) continue;
			for (int j = 0; j < neighbor.OutputPorts.Count; j++)
			{
				if (neighbor.OutputPorts[j] != opposite || !neighbor.IsOutputPortActive(j)) continue;
				// A warehouse's bidirectional dock only supplies its neighbor once configured.
				if (neighbor.Kind != BuildingKind.Warehouse || neighbor.GetOutputFilter(j) != null)
					mask |= 1 << i;
				break;
			}
		}
		return mask;
	}

	public bool CanPlace(BuildingKind kind, Vector2I cell, int rotation, int variant = 0) =>
		CanEditPlace(MachineManager.Instance.GetInfo(kind, variant), cell, rotation, null);

	internal Credits PlacementCost(BuildingDefinition definition, PlacedBuilding? replaced)
	{
		if (replaced == null || replaced.PendingPurchase) return definition.PlacementPrice;
		// A crossing exchanges the belt body at full price; its cargo is still sold.
		int exchangeCredit = definition.Kind == BuildingKind.Crossing ? replaced.Definition.Price : replaced.BodyRefund;
		return definition.PlacementPrice - exchangeCredit - InventorySaleValue(replaced);
	}

	internal Credits RemovalRefund(PlacedBuilding building) => FreeBuild || building.PendingPurchase ? 0 :
		building.BodyRefund + InventorySaleValue(building, includeBeltIntakes: true);

	private Credits InventorySaleValue(PlacedBuilding building, bool includeBeltIntakes = false)
	{
		Credits value = building.StoredItemValue;
		foreach (var (outlet, shipment) in _inFlight)
			if ((ShipmentOwnsItem(outlet.Sender) && BelongsTo(outlet.Sender, building)) ||
				includeBeltIntakes && IsIncomingBeltDelivery(building, outlet, shipment))
				value += shipment.Item.LiquidationValue;
		foreach (var (cargo, _) in _processCargo.UnorderedItems)
			if (cargo.Owner == building) value += cargo.Delivery.Item.LiquidationValue;
		return value;
	}

	private bool IsIncomingBeltDelivery(PlacedBuilding building, Outlet outlet, Delivery shipment) =>
		!building.Definition.IsTransport && outlet.Sender.Kind == BuildingKind.Belt &&
		BelongsTo(shipment.Inlet.Receiver, building) && !BelongsTo(outlet.Sender, building);

	private void SettleBeltIntakesForDemolition(PlacedBuilding building)
	{
		if (building.Definition.IsTransport) return;
		_arrivals.Clear();
		foreach (var (outlet, shipment) in _inFlight)
			if (IsIncomingBeltDelivery(building, outlet, shipment)) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var shipment);
			outlet.Sender.CompleteOutputDelivery(outlet.Port, shipment.Item);
			// Keep the cargo with the removed machine so undo can restore it without reviving the animation.
			shipment.Inlet.Receiver.AcceptDelivery(shipment.Inlet.Port, shipment.Item, CurrentTick);
		}
		_arrivals.Clear();
	}

	// Other senders retain a copy of the shipped item in their output until arrival.
	private static bool ShipmentOwnsItem(PlacedBuilding sender) =>
		sender.Definition.IsTransport || sender.Machine != null || sender.Kind == BuildingKind.Warehouse ||
		sender.Definition.SourceItemId != null;

	internal void CreditPlayerSale(Credits value) => CreditFunds(null, value);

	private void CreditFunds(PlacedBuilding? building, Credits sale, int bodyRefund = 0, bool silentSettlement = false)
	{
		Credits total = sale + bodyRefund;
		if (total == 0 || _preview != null) return;
		SetMoney(Money + total, saleIncome: sale > 0);
		Earned += sale;
		if (building != null) FundsGained?.Invoke(building, total);
		SettlePendingPurchases(silent: silentSettlement);
	}

	internal static bool CanAffordPlacement(Credits funds, Credits cost)
	{
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) return true;
#endif
		return funds >= cost;
	}

	internal PlacedBuilding? MatchingBuilding(BuildingDefinition definition, Vector2I cell) =>
		At(cell) is { } building && building.Cell == cell && building.Kind == definition.Kind &&
		building.Definition.Variant == definition.Variant ? building : null;

	internal PlacedBuilding? ReplaceableBelt(BuildingDefinition definition, Vector2I cell) =>
		definition.Size == Vector2I.One && definition.Kind is BuildingKind.Crossing or BuildingKind.Splitter &&
		At(cell) is { Kind: BuildingKind.Belt } belt ? belt : null;

	internal bool HasPackedCargo(PlacedBuilding building)
	{
		if (building.HasPackedStock) return true;
		foreach (var (outlet, shipment) in _inFlight)
			if (shipment.Item.PackingLevel > 0 && (BelongsTo(outlet.Sender, building) ||
				IsIncomingBeltDelivery(building, outlet, shipment))) return true;
		return false;
	}

	private bool CanPlace(BuildingDefinition definition, Vector2I cell, int rotation)
	{
		if (!FreeBuild && definition.Locked) return false;
		if (ReplaceableBelt(definition, cell) is { } belt && HasPackedCargo(belt)) return false;
		var size = definition.RotatedSize(rotation);
		if (!OwnsFootprint(cell, size)) return false;
		var matching = MatchingBuilding(definition, cell);
		if (ReplaceableBelt(definition, cell) != null) return true;
		for (int x = cell.X; x < cell.X + size.X; x++)
			for (int y = cell.Y; y < cell.Y + size.Y; y++)
				if (_cells[x, y] is { } occupant && occupant != matching) return false;
		return true;
	}

	public bool TryPlace(BuildingKind kind, Vector2I cell, int rotation, int variant = 0, bool mirrored = false)
	{
		var definition = MachineManager.Instance.Create(kind, variant);
		if (!CanEditPlace(definition, cell, rotation, null)) return false;
		if (MatchingBuilding(definition, cell) is { } existing)
			return OrientBuilding(existing, rotation, mirrored, recordEdit: false);
		ApplyPlacement(new PlacedBuilding(definition, cell, rotation, mirrored), edit: null);
		SettlePendingPurchases();
		return true;
	}

	private bool CanDemolish(PlacedBuilding building)
	{
		// An unfinished job still owns its inputs, not its claimed outputs. Removing
		// the owner stops every stage; keep the jobs intact off the map for undo.
		foreach (var core in building.ProcessingCores)
			foreach (var (_, stage) in core.Stages)
				if (stage.HasActiveJobs) return true;
		return !HasPackedCargo(building);
	}

	public bool TryRemove(Vector2I cell)
	{
		var building = At(cell);
		if (building == null || !CanDemolish(building) || !Inventory.TryChangeBagParts(building.DeliveredParts))
			return false;
		SettleBeltIntakesForDemolition(building);
		Credits sale = FreeBuild || building.PendingPurchase ? 0 : InventorySaleValue(building);
		Remove(building);
		if (!building.DeliveredParts.IsEmpty) Inventory.BagChanged();
		CreditFunds(building, sale, FreeBuild ? 0 : building.BodyRefund);
		return true;
	}

	internal PlayerStack TryTakeStock(StockLocation location, string itemId, int packingLevel, int limit = 1)
	{
		if (limit <= 0 || !CanTransferStock(location)) return default;
		var device = location.Device;
		var taken = device.TryTakeStock(location.Area, location.Index, itemId, packingLevel, limit);
		if (taken.Count > 0 && device == location.Owner && device.Definition.SourceItemId != null && device.RemainingStock == 0)
			Remove(device);
		return taken;
	}

	internal int PutStock(StockLocation location, ItemDefinition item, int count) =>
		count > 0 && CanTransferStock(location) ? location.Device.PutStock(location.Area, location.Index, item, count, CurrentTick) : 0;

	internal bool CanTransferStock(StockLocation location)
	{
		if (FreeBuild || !IsLiveStockLocation(location) || !location.Device.PoweredOn) return false;
		// A finite source retains its staged item until the delivery settles.
		return location.Area != StockArea.Output || location.Device.Definition.SourceItemId == null ||
			!_inFlight.ContainsKey(new Outlet(location.Device, 0));
	}

	internal int FeedMachine(PlacedBuilding building, ItemDefinition item, int count)
	{
		if (FreeBuild || count <= 0 || !building.PoweredOn || At(building.Cell) != building) return 0;
		if (building.PendingPurchase)
		{
			if (item.PackingLevel != 0) return 0;
			var demand = building.PendingPartsDemand;
			int accepted = Math.Min(count, item.Id switch {
				FoldingEngines.Level1Id => demand.Engines.Level1,
				FoldingEngines.Level2Id => demand.Engines.Level2,
				InstallationParts.SmallEngineId => demand.SmallEngines,
				ResearchManager.TransceiverId => demand.Transceivers,
				_ => 0,
			});
			building.DeliveredParts += new InstallationParts(new EngineStock(
				item.Id == FoldingEngines.Level1Id ? accepted : 0, item.Id == FoldingEngines.Level2Id ? accepted : 0),
				item.Id == InstallationParts.SmallEngineId ? accepted : 0, item.Id == ResearchManager.TransceiverId ? accepted : 0);
			return accepted;
		}
		int moved = 0;
		for (int port = 0; port < building.InputPorts.Count && moved < count; port++)
		{
			if (!TryResolvePort(building, port, input: true, out var device, out int inlet, out var resources) ||
				!device.PoweredOn || resources != null && !resources.Contains(item.Id)) continue;
			moved += device.FeedInput(inlet, item, count - moved, CurrentTick);
		}
		return moved;
	}

	internal bool IsLiveStockLocation(StockLocation location)
	{
		if (location.Owner is not { PendingPurchase: false } owner || location.Device is not { } device ||
			At(owner.Cell) != owner) return false;
		if (device == owner) return !owner.Definition.IsBox;
		if (owner.Box is not { } box) return false;
		foreach (var liveDevice in box.Devices.Values)
			if (liveDevice == device) return true;
		return false;
	}

	private void Remove(PlacedBuilding building)
	{
		CancelDeliveriesFor(building);
		SettleRemovedProcessCargo(building);
		FillFootprint(building, null);
		_buildings.Remove(building);
		if (building.PendingPurchase) _pendingPurchaseCount--;
		building.RecipeSelectionChanged -= InvalidateRecipeTopology;
		_topologyDirty = true;
		_sounds?.Forget(building);
	}

	// Library refreshes and reconstructed layouts rebind boxes without a deployment cue.
	public bool AssignBoxBlueprint(PlacedBuilding box, BoxBlueprint? blueprint) => ApplyBoxBlueprint(box, blueprint, installing: false);
	internal bool InstallBoxBlueprint(PlacedBuilding box, BoxBlueprint? blueprint) => ApplyBoxBlueprint(box, blueprint, installing: true);

	private bool ApplyBoxBlueprint(PlacedBuilding box, BoxBlueprint? blueprint, bool installing)
	{
		if (!box.Definition.IsBox || box.PendingPurchase || At(box.Cell) != box) return false;
		bool locked = blueprint != null && !FreeBuild && ResearchManager.Instance.IsBlueprintLocked(blueprint);
		var next = box.PrepareBlueprint(blueprint, locked);
		if (next == box.Box)
		{
			box.SetBlueprint(blueprint, locked, next);
			return true;
		}
		if (box.Box is { } installed && box.BlueprintId == blueprint?.Id && next?.Definition.RequiresInstallationParts == true)
			installed.PreserveInstalledDefinition = true;
		if (HasPackedCargo(box)) return false;
		Credits sale = FreeBuild ? 0 : InventorySaleValue(box);
		Credits installationCost = FreeBuild ? 0 : next?.Definition.InstallationCost ?? 0;
		var parts = BlueprintRebindParts(box.Box?.Definition, next?.Definition);
		if (!CanAffordPlacement(Money, installationCost - sale) || !TryPayParts(parts)) return false;
		CancelDeliveriesFor(box);
		SettleRemovedProcessCargo(box);
		_sounds?.Forget(box);
		box.SetBlueprint(blueprint, locked, next);
		_topologyDirty = true;
		Money -= installationCost;
		CreditFunds(box, sale, silentSettlement: !installing);
		if (!FreeBuild && !parts.IsEmpty) Inventory.BagChanged();
		if (installing && !FreeBuild && next != null) BoxInstalled?.Invoke(box);
		return true;
	}

	internal void RefreshLockedBoxes()
	{
		Inventory.RetryDeferredEngines();
		foreach (var building in _buildings)
		{
			if (!building.BlueprintLocked || building.Blueprint is not { } blueprint) continue;
			if (!building.PendingPurchase) InstallBoxBlueprint(building, blueprint);
			else if (!ResearchManager.Instance.IsBlueprintLocked(blueprint))
				building.SetBlueprint(blueprint, false, building.PrepareBlueprint(blueprint, false));
		}
	}

	private void CancelDeliveriesFor(PlacedBuilding building)
	{
		_arrivals.Clear();
		foreach (var (outlet, dock) in _docks)
			if (BelongsTo(outlet.Sender, building) || BelongsTo(dock.Inlet.Receiver, building)) _docks.Remove(outlet);
		foreach (var (outlet, delivery) in _inFlight)
			if (BelongsTo(outlet.Sender, building) || BelongsTo(delivery.Inlet.Receiver, building)) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
			CancelDelivery(outlet, _inFlight[outlet]);
		_arrivals.Clear();
	}

	private void CancelDelivery(Outlet outlet, Delivery delivery)
	{
		_inFlight.Remove(outlet);
		outlet.Sender.CancelDelivery(outlet.Port, delivery.Item);
		delivery.Inlet.Receiver.CancelInput(delivery.Inlet.Port);
	}

	private bool BelongsTo(PlacedBuilding device, PlacedBuilding building) => device == building ||
		(_owners.TryGetValue(device, out var owner) && owner.Owner == building);

	private static bool TryResolvePort(PlacedBuilding building, int port, bool input, out PlacedBuilding device,
		out int leafPort, out IReadOnlyList<string>? resources)
	{
		var binding = building.ResolveMachinePort(port, input);
		device = binding?.Device ?? building;
		leafPort = binding?.Port ?? port;
		resources = binding?.ResourceIds;
		return binding != null;
	}

	private void BindBoxLinks(PlacedBuilding owner, BoxRuntime box, bool physicalOnly)
	{
		var graph = box.Definition.TransportGraph;
		var bypass = new HashSet<CompiledEndpoint>();
		var foldedBelts = new HashSet<string>(StringComparer.Ordinal);
		if (!physicalOnly)
			foreach (var route in graph.ProcessRoutes)
			{
				bypass.Add(route.From);
				if (HasPhysicalCargo(box, route))
				{
					_drainingRoutes.Add((box, route));
					continue;
				}
				foreach (string id in route.BeltIds) foldedBelts.Add(id);
				AddLink(new(box.Devices[route.From.DeviceId], route.From.Port),
					new(box.Devices[route.To.DeviceId], route.To.Port), route.ResourceIds, route.TravelTicks);
			}
		foreach (var (id, device) in box.Devices)
		{
			_owners.Add(device, (owner, id));
			if (!foldedBelts.Contains(id)) _devices.Add(device);
		}
		foreach (var (outlet, edge) in graph.OutgoingHops)
			if (!bypass.Contains(outlet) && !foldedBelts.Contains(outlet.DeviceId))
				AddLink(new(box.Devices[outlet.DeviceId], outlet.Port), new(box.Devices[edge.To.DeviceId], edge.To.Port), edge.ResourceIds);
	}

	private bool HasPhysicalCargo(BoxRuntime box, BlueprintProcessRoute route)
	{
		if (_inFlight.ContainsKey(new(box.Devices[route.From.DeviceId], route.From.Port))) return true;
		foreach (string id in route.BeltIds)
		{
			var belt = box.Devices[id];
			if (belt.InputCount != 0 || belt.BeltMovingItem != null || belt.OutputCount != 0 || _inFlight.ContainsKey(new(belt, 0))) return true;
		}
		return false;
	}

	private bool TryDispatchProcess(DispatchLink link)
	{
		var sender = link.Outlet.Sender;
		var source = sender.Machine!;
		long arrival = checked(CurrentTick + link.ProcessTicks);
		for (int slot = 0; slot < source.OutputSlotCount; slot++)
		{
			if (source.GetDispatchableOutput(slot, CurrentTick) is not { } item ||
				!sender.AllowsOutputItem(link.Outlet.Port, item.Id) || (link.Resources != null && !link.Resources.Contains(item.Id)) ||
				!link.Inlet.Receiver.Machine!.CanReserveProcessInput(item, arrival)) continue;
			EnqueueProcessCargo(link, item, arrival, ++_deliverySequence);
			source.TakeProcessOutput(item, CurrentTick, sender.Kind == BuildingKind.Buyer ? slot : -1);
			_releasedProcessingOutput = true;
			return true;
		}
		return false;
	}

	private void EnqueueProcessCargo(DispatchLink link, ItemDefinition item, long arrival, long sequence, int? destinationSlot = null)
	{
		link.Inlet.Receiver.Machine!.ReserveProcessInput(item, arrival, destinationSlot);
		var delivery = new Delivery(link.Inlet, item, arrival, link.ProcessTicks, sequence, 0);
		var owner = _owners[link.Outlet.Sender].Owner;
		_processCargo.Enqueue(new(owner, link.Outlet, delivery), (owner.PoweredOn ? arrival : long.MaxValue, sequence));
	}

	private void SettleRemovedProcessCargo(PlacedBuilding owner)
	{
		if (owner.Box == null || _processCargo.Count == 0) return;
		// Keep paid-for cargo with the removed box for undo; its receiving capacity was already reserved.
		List<(ProcessCargo Element, (long, long) Priority)>? retained = null;
		foreach (var (cargo, _) in _processCargo.UnorderedItems)
		{
			if (cargo.Owner != owner) continue;
			var shipment = cargo.Delivery;
			shipment.Inlet.Receiver.Machine!.ReleaseProcessInput(shipment.Item, true, shipment.ArrivalTick, settleEarly: true);
			retained ??= new(_processCargo.Count - 1);
		}
		if (retained == null) return;
		foreach (var entry in _processCargo.UnorderedItems)
			if (entry.Element.Owner != owner) retained.Add(entry);
		_processCargo.Clear();
		_processCargo.EnqueueRange(retained);
	}

	private void RefreshTopology(bool physicalOnly = false)
	{
		if (!_topologyDirty) return;
		_topologyDirty = false;
		_devices.Clear();
		_processingCores.Clear();
		_researchStations.Clear();
		_owners.Clear();
		_incoming.Clear();
		_outgoing.Clear();
		_machineBeltLinks.Clear();
		_drainingRoutes.Clear();
		foreach (var building in _buildings)
		{
			if (building.PendingPurchase) continue;
			if (!building.Definition.IsBox) _devices.Add(building);
			foreach (var core in building.ProcessingCores)
			{
				_processingCores.Add((core, building));
				foreach (var (_, stage) in core.Stages)
					if (stage.Definition.Kind == BuildingKind.ResearchLab)
					{
						if (FreeBuild) stage.IsPreview = true;
						else _researchStations.Add(stage);
					}
			}
			if (building.Box is not { } box) continue;
			BindBoxLinks(building, box, physicalOnly);
		}
		foreach (var building in _buildings)
		{
			if (building.PendingPurchase) continue;
			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				if (!TryResolvePort(building, port, input: false, out var sender, out int output, out var sendItems)) continue;
				var opposite = building.OutputPorts[port].Opposite;
				if (At(opposite.Cell) is not { PendingPurchase: false } neighbor || neighbor == building) continue;
				for (int candidate = 0; candidate < neighbor.InputPorts.Count; candidate++)
				{
					if (neighbor.InputPorts[candidate] != opposite ||
						!TryResolvePort(neighbor, candidate, input: true, out var receiver, out int input, out var receiveItems)) continue;
					var resources = IntersectResources(sendItems, receiveItems);
					if (resources is not { Count: 0 }) AddLink(new Outlet(sender, output), new Inlet(receiver, input), resources);
					break;
				}
			}
		}
		foreach (var device in _devices)
		{
			if (device.Definition.SourceItemId == null) continue;
			int connected = 0;
			for (int port = 0; port < device.OutputPorts.Count; port++)
				if (_outgoing.ContainsKey(new Outlet(device, port))) connected |= 1 << port;
			device.SetOutputConnections(connected);
		}
		if (_preview != null)
		{
			foreach (var device in _devices)
				if (device.Machine is { } stage) stage.IsPreview = true;
			_preview.ConnectBelts();
		}
		_buildingManager.Rebuild(this, _devices);
		foreach (var (outlet, dock) in _docks)
			if (!_outgoing.TryGetValue(outlet, out var link) || link.Inlet != dock.Inlet) _docks.Remove(outlet);
		foreach (var belt in _buildingManager.TransportOrder)
		{
			if (belt.Kind != BuildingKind.Belt) continue;
			int mask = 0;
			for (int port = 0; port < belt.InputPorts.Count; port++)
				if (_incoming.ContainsKey(new Inlet(belt, port))) mask |= 1 << belt.DirectionalPort(port);
			belt.SetConnectedBeltInputs(mask);
		}
	}

	internal void ConnectPreviewBelt(PlacedBuilding belt, BlueprintBoundary boundary, bool input, bool overrideAdmission)
	{
		if (boundary.Owner.ResolveMachinePort(boundary.Port, input) is not { } binding) return;
		if (input)
			AddLink(new(belt, 0), new(binding.Device, binding.Port), overrideAdmission ? null : binding.ResourceIds);
		else
		{
			_devices.Add(belt); // The exterior drain requests output like any other downstream belt.
			AddLink(new(binding.Device, binding.Port), new(belt, 0), binding.ResourceIds);
		}
	}

	private static IReadOnlyList<string>? IntersectResources(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
	{
		if (a == null) return b;
		if (b == null) return a;
		var common = new List<string>(Math.Min(a.Count, b.Count));
		foreach (string item in a)
			if (b.Contains(item)) common.Add(item);
		return common;
	}

	private void AddLink(Outlet outlet, Inlet inlet, IReadOnlyList<string>? resources, int processTicks = 0)
	{
		var link = new DispatchLink(outlet, inlet, resources, processTicks);
		_outgoing.Add(outlet, link);
		_incoming.Add(inlet, link);
		if (!outlet.Sender.Definition.IsTransport && inlet.Receiver.Kind == BuildingKind.Belt) _machineBeltLinks.Add(link);
	}
	private void FillFootprint(PlacedBuilding footprint, PlacedBuilding? occupant)
	{
		var end = footprint.Cell + footprint.Size;
		for (int x = footprint.Cell.X; x < end.X; x++)
			for (int y = footprint.Cell.Y; y < end.Y; y++)
				_cells[x, y] = occupant;
	}

	public bool AdvanceTicks(int ticks) => _preview is not { Playing: false } && _buildingManager.AdvanceTicks(this, ticks);

	internal PlacedBuilding? UpstreamTransport(PlacedBuilding receiver, int port) =>
		_incoming.TryGetValue(new Inlet(receiver, port), out var link) && link.Outlet.Sender.Definition.IsTransport
			? link.Outlet.Sender : null;

	internal bool HasConnectedOutput(PlacedBuilding device)
	{
		for (int port = 0; port < device.OutputPorts.Count; port++)
			if (_outgoing.ContainsKey(new Outlet(device, port))) return true;
		return false;
	}

	internal void RefreshUnlockedTopology()
	{
		RefreshLockedBoxes();
		RefreshTopology();
	}

	private bool SettleMarketIncome(PlacedBuilding owner, Credits income)
	{
		if (income == 0) return false;
		CreditFunds(owner, income);
		if (income > 0) MachineSold?.Invoke(owner.Cell);
		if (_sounds != null) SoundTriggers.Pulse(SoundCue.Income, owner.Cell);
		return true;
	}

	internal bool AdvanceMachines()
	{
		bool changed = false;
		foreach (var (core, owner) in _processingCores)
		{
			Credits income = 0;
			foreach (var (_, stage) in core.Stages)
			{
				bool wasProducing = stage.IsProducing;
				changed |= stage.AdvanceTicks(1, this);
				if (_sounds != null && (wasProducing || stage.LastCompletedTick == CurrentTick)) _sounds.Production(owner, stage);
				changed |= wasProducing != stage.IsProducing;
				income += stage.DrainFunds();
			}
			changed |= SettleMarketIncome(owner, income);
		}
		return changed;
	}

	internal bool StartMachines()
	{
		bool changed = false;
		Credits balance = Money;
		foreach (var (core, owner) in _processingCores)
			foreach (var (_, stage) in core.Stages)
			{
				bool wasBlocked = stage.IsOutputBlocked;
				bool started = stage.Start(ref balance, this);
				changed |= started;
				if (started && _sounds != null && (stage.IsProducing || stage.LastCompletedTick == CurrentTick)) _sounds.Production(owner, stage);
				changed |= wasBlocked != stage.IsOutputBlocked;
			}
		Money = balance;
		// Zero-tick market recipes may settle as soon as they start.
		foreach (var (core, owner) in _processingCores)
		{
			Credits sale = 0;
			foreach (var (_, stage) in core.Stages) sale += stage.DrainFunds();
			changed |= SettleMarketIncome(owner, sale);
		}
		return changed;
	}

	internal bool SettleArrivals()
	{
		_arrivals.Clear();
		bool recovered = Inventory.RetryDeferredEngines();
		bool purchased = SettlePendingPurchases(allowStationDelivery: true);
		foreach (var (outlet, delivery) in _inFlight)
		{
			if (delivery.HeldTicks.HasValue) continue;
			if (delivery.ArrivalTick <= CurrentTick) _arrivals.Add(outlet);
		}
		if (_arrivals.Count > 1) _arrivals.Sort(CompareArrivals);
		// Release every due B before any arriving item can reuse a vacating A slot.
		foreach (var outlet in _arrivals) outlet.Sender.CompleteOutputDelivery(outlet.Port, _inFlight[outlet].Item);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			var sender = outlet.Sender;
			var (receiver, port) = delivery.Inlet;
			receiver.AcceptDelivery(port, delivery.Item, CurrentTick);
			if (_preview == null && sender.Definition.SourceItemId != null && sender.RemainingStock == 0 && !_owners.ContainsKey(sender))
			{
				FillFootprint(sender, null);
				_buildings.Remove(sender);
				_topologyDirty = true;
			}
		}
		bool processArrived = false;
		while (_processCargo.TryPeek(out var cargo, out var due) && due.Tick <= CurrentTick)
		{
			_processCargo.Dequeue();
			cargo.Delivery.Inlet.Receiver.Machine!.ReleaseProcessInput(cargo.Delivery.Item, true, due.Tick);
			processArrived = true;
		}
		foreach (var (box, route) in _drainingRoutes)
			if (!HasPhysicalCargo(box, route)) { _topologyDirty = true; break; }
		RefreshTopology();
		return recovered || purchased || processArrived || _arrivals.Count != 0;
	}

	private int CompareArrivals(Outlet a, Outlet b) => _inFlight[a].Sequence.CompareTo(_inFlight[b].Sequence);

	internal bool ScheduleDeliveries()
	{
		foreach (var building in _buildingManager.ProductionBuildings)
			if (building.PoweredOn && building.Definition.SourceItemId != null) building.RestockSourceOutput();
		long before = _deliverySequence;
		bool changed = false;
		// Settle every completed motion before resolving demand, regardless of placement order.
		foreach (var transport in _buildingManager.TransportOrder)
			if (transport.PoweredOn) changed |= transport.SettleTransportOutput(CurrentTick);
		foreach (var building in _buildingManager.ProductionBuildings)
			if (building.PoweredOn && building.InputPorts.Count != 0) _openReceivers.Enqueue(building);
		foreach (var transport in _buildingManager.TransportOrder)
		{
			if (!transport.PoweredOn) continue;
			if (transport.Kind == BuildingKind.Belt) transport.BeginBeltTick();
			changed |= transport.PrepareTransportOutput(CurrentTick);
			_openReceivers.Enqueue(transport);
		}

		ResolveInputRequests(includeWarehouse: false);
		// Dispatch staged outlets before choosing a route for the center slot.
		foreach (var transport in _buildingManager.TransportOrder)
			if (transport.Kind == BuildingKind.Splitter) changed |= TryRouteSplitter(transport);
		ResolveInputRequests(includeWarehouse: true);

		// Resolve downstream demand first; idle filtered ports can stage what remains.
		foreach (var building in _buildingManager.ProductionBuildings)
			if (building.PoweredOn && building.Kind == BuildingKind.Warehouse)
				for (int port = 0; port < building.OutputPorts.Count; port++) changed |= building.StageWarehouseOutput(port);
		if (_releasedProcessingOutput)
		{
			_releasedProcessingOutput = false;
			StartMachines();
		}
		UpdateMachineDocks();
		_sounds?.EndTick();
		return changed || before != _deliverySequence;
	}

	private void ResolveInputRequests(bool includeWarehouse)
	{
		do
		{
			while (_openReceivers.TryDequeue(out var receiver)) RequestInputs(receiver);
			if (_splitterRequests.Count != 0) DispatchSplitterRequests();
			else if (includeWarehouse) DispatchWarehouseRequests();
		} while (_openReceivers.Count != 0 || _splitterRequests.Count != 0 || includeWarehouse && _warehouseRequests.Count != 0);
	}

	private ItemDefinition? WaitingDockItem(DispatchLink link)
	{
		// Warehouse routing may borrow another port's stock on demand. Only draw cargo staged at this port.
		var (sender, port) = link.Outlet;
		return _inFlight.ContainsKey(link.Outlet) ? null : sender.GetDispatchItem(port, link.Inlet.Receiver, link.Inlet.Port, link.Resources, CurrentTick, stagedOnly: true);
	}

	private void UpdateMachineDocks()
	{
		foreach (var link in _machineBeltLinks)
		{
			if (CanReceive(link) || WaitingDockItem(link) is not { } item)
				_docks.Remove(link.Outlet);
			else if (!_docks.TryGetValue(link.Outlet, out var dock) || !PlacedBuilding.SameItem(dock.Item, item))
				_docks[link.Outlet] = new DockMotion(link.Inlet, item, CurrentTick);
		}
	}

	private void RequestInputs(PlacedBuilding receiver)
	{
		bool belt = receiver.Kind == BuildingKind.Belt;
		for (int offset = 0; offset < receiver.InputPorts.Count; offset++)
		{
			int input = belt ? receiver.TakeNextBeltInput() : offset;
			if (input < 0) break;
			if (!_incoming.TryGetValue(new Inlet(receiver, input), out var link) || !link.Outlet.Sender.PoweredOn) continue;
			if (link.ProcessTicks != 0)
			{
				if (TryDispatchProcess(link) && !receiver.Definition.AllowsConcurrentInputs && receiver.Kind != BuildingKind.Packer) break;
			}
			if (!CanReceive(link)) continue;
			var outlet = link.Outlet;
			var sender = outlet.Sender;
			if (DispatchItem(link) is not { } item) continue;
			if (belt && sender.Kind is BuildingKind.Warehouse or BuildingKind.Splitter)
				receiver.SetBeltRequestPending(true);
			if (sender.Kind == BuildingKind.Warehouse)
				_warehouseRequests[outlet] = 0;
			else if (sender.Kind == BuildingKind.Splitter)
				_splitterRequests[outlet] = 0;
			else
				Dispatch(link, item);
			if (!receiver.Definition.AllowsConcurrentInputs) break;
		}
	}

	private void DispatchSplitterRequests()
	{
		// Staged outputs are independent. Try them in port order, not receiver traversal order.
		foreach (var first in _splitterRequests.Keys)
			for (int port = 0; port < first.Sender.OutputPorts.Count; port++)
			{
				var outlet = new Outlet(first.Sender, port);
				if (!_splitterRequests.Remove(outlet)) continue;
				var link = _outgoing[outlet];
				if (CanReceive(link) && DispatchItem(link) is { } item) Dispatch(link, item);
				else RetryMerge(link.Inlet.Receiver);
			}
	}

	private void RetryMerge(PlacedBuilding receiver)
	{
		receiver.SetBeltRequestPending(false);
		if (!receiver.Definition.AllowsConcurrentInputs && receiver.InputPorts.Count > 1)
			_openReceivers.Enqueue(receiver);
	}

	private bool TryRouteSplitter(PlacedBuilding splitter)
	{
		if (!splitter.PoweredOn || splitter.SplitterRoutingItem(CurrentTick) is not { } item || !_routingSplitters.Add(splitter)) return false;
		int stagingPort = -1;
		bool routed = splitter.PriorityOutputPort is int preferred && TryRoute(preferred);
		for (int i = 0; !routed && i < splitter.OutputPorts.Count; i++)
		{
			int port = (splitter.NextSplitterOutputPort + i) % splitter.OutputPorts.Count;
			if (port != splitter.PriorityOutputPort) routed = TryRoute(port);
		}
		if (!routed && stagingPort >= 0)
		{
			splitter.RouteSplitterItem(stagingPort, CurrentTick);
			routed = true;
		}
		_routingSplitters.Remove(splitter);
		if (routed) _openReceivers.Enqueue(splitter);
		return routed;

		bool TryRoute(int port)
		{
			if (!splitter.IsOutputEnabled(port) || !splitter.AllowsOutputItem(port, item.Id) ||
				!_outgoing.TryGetValue(new Outlet(splitter, port), out var link) || !link.Inlet.Receiver.PoweredOn ||
				(link.Resources != null && !link.Resources.Contains(item.Id)) || !link.Inlet.Receiver.CanAcceptAt(link.Inlet.Port, item)) return false;
			var receiver = link.Inlet.Receiver;
			if (!splitter.JunctionOutputFree(port))
			{
				// This output may be waiting on a downstream splitter that can release its inlet now.
				// A splitter has just one inlet, so no merge arbitration can be bypassed here.
				if (receiver.Kind != BuildingKind.Splitter || DispatchItem(link) is not { } staged ||
					(!CanReceive(link) && !TryRouteSplitter(receiver)) || !CanReceive(link)) return false;
				Dispatch(link, staged);
				if (!splitter.JunctionOutputFree(port)) return false; // A cancellation can restore B ahead of another moving item.
			}
			// A shipment from this very outlet releases the target at or before our internal handoff.
			// Otherwise prefer a ready branch, but stage one item locally if every branch is blocked.
			long arrivalTick = checked(CurrentTick + splitter.Definition.HalfTransferTicks + splitter.Definition.TravelTicksTo(receiver.Definition));
			if ((!CanReceive(link) || !receiver.CanAcceptAt(link.Inlet.Port, item, arrivalTick)) && !_inFlight.ContainsKey(link.Outlet) &&
				(receiver.Kind != BuildingKind.Splitter || !TryRouteSplitter(receiver) || !CanReceive(link)))
			{
				if (stagingPort < 0) stagingPort = port;
				return false;
			}
			splitter.RouteSplitterItem(port, CurrentTick);
			return true;
		}
	}

	private void DispatchWarehouseRequests()
	{
		// Remove each item group's requests as we visit it. Dictionary permits removal during enumeration.
		foreach (var first in _warehouseRequests.Keys)
		{
			var warehouse = first.Sender;
			string id = warehouse.GetOutputFilter(first.Port)!;
			int start = warehouse.NextWarehouseOutput(id);
			int ports = warehouse.OutputPorts.Count;
			for (int i = 0; i < ports; i++)
			{
				int port = (start + i) % ports;
				var outlet = new Outlet(warehouse, port);
				if (warehouse.GetOutputFilter(port) != id || !_warehouseRequests.Remove(outlet)) continue;
				var link = _outgoing[outlet];
				var (receiver, input) = link.Inlet;
				if (CanReceive(link) && DispatchItem(link) is { } item)
					Dispatch(link, item);
				else RetryMerge(receiver);
			}
		}
	}

	private bool CanReceive(DispatchLink link) => link.Inlet.Receiver.CanReceiveAt(link.Inlet.Port, CurrentTick);

	private ItemDefinition? DispatchItem(DispatchLink link) => _inFlight.ContainsKey(link.Outlet) ? null :
		link.Outlet.Sender.GetDispatchItem(link.Outlet.Port, link.Inlet.Receiver, link.Inlet.Port, link.Resources, CurrentTick);

	private void Dispatch(DispatchLink link, ItemDefinition item)
	{
		var outlet = link.Outlet;
		var (receiver, input) = link.Inlet;
		float dockDistance = _docks.Remove(outlet, out var dock) && dock.Inlet == link.Inlet && PlacedBuilding.SameItem(dock.Item, item)
			&& PlacedBuilding.SameItem(WaitingDockItem(link), item) ? dock.Distance(CurrentTick) : 0;
		item = outlet.Sender.BeginDelivery(outlet.Port, item, CurrentTick);
		_releasedProcessingOutput |= outlet.Sender.Machine != null;
		int travel = outlet.Sender.Definition.TravelTicksTo(receiver.Definition);
		long arrival = checked(CurrentTick + travel);
		receiver.ReserveInput(input, item, arrivalTick: arrival, dispatchTick: CurrentTick);
		_inFlight.Add(outlet, new Delivery(link.Inlet, item, arrival, travel, ++_deliverySequence, dockDistance));
		if (outlet.Sender.Definition.IsTransport)
		{
			// B leaving lets A move immediately, concurrently with this shipment.
			outlet.Sender.PrepareTransportOutput(CurrentTick);
			_openReceivers.Enqueue(outlet.Sender);
		}
	}

	public FactoryWorldSaveData Serialize()
	{
		var data = new FactoryWorldSaveData
		{
			Width = Width,
			Height = Height,
			PurchasedPlots = _purchasedPlots,
			Money = _money,
			Earned = _earned,
			HasEmergencyLoan = HasEmergencyLoan,
			TicksWithoutReceipts = _ticksWithoutReceipts,
			AidCooldownTicksRemaining = _aidCooldownTicksRemaining,
			RecentCashFlow = SaveCashFlow(),
			Inventory = Inventory.Serialize(),
			WorldTick = CurrentTick,
			Buildings = _buildings.ConvertAll(b => b.Serialize()),
			InFlightDeliveries = new List<InFlightDeliverySaveData>(_inFlight.Count + _processCargo.Count)
		};

		foreach (var (outlet, delivery) in _inFlight) Save(outlet, delivery, false);
		foreach (var (cargo, _) in _processCargo.UnorderedItems) Save(cargo.Outlet, cargo.Delivery, true);
		data.InFlightDeliveries.Sort(static (a, b) => a.Sequence.CompareTo(b.Sequence));

		void Save(Outlet outlet, Delivery delivery, bool processTransfer)
		{
			var sender = SavedAddress(outlet.Sender);
			var receiver = SavedAddress(delivery.Inlet.Receiver);
			data.InFlightDeliveries.Add(new InFlightDeliverySaveData
			{
				SenderX = sender.Cell.X,
				SenderY = sender.Cell.Y,
				SenderDevice = sender.Id,
				SenderPort = outlet.Port,
				ReceiverX = receiver.Cell.X,
				ReceiverY = receiver.Cell.Y,
				ReceiverDevice = receiver.Id,
				ReceiverInputPort = delivery.Inlet.Port,
				WarehouseSourceSlot = outlet.Sender.WarehouseSourceSlot(outlet.Port),
				WarehouseDestinationSlot = delivery.Inlet.Receiver.WarehouseDestinationSlot(delivery.Inlet.Port),
				UploaderDestinationSlot = delivery.Inlet.Receiver.Kind == BuildingKind.Uploader
					? delivery.Inlet.Receiver.Machine!.ReservedInputSlot(delivery.Item, processTransfer ? delivery.ArrivalTick : null) : null,
				ProcessTransfer = processTransfer,
				Item = delivery.Item.Serialize(),
				RemainingArrivalTicks = delivery.HeldTicks ?? checked((int)(delivery.ArrivalTick - delivery.Inlet.Receiver.SimulationTick(CurrentTick))),
				TravelTicks = delivery.TravelTicks,
				Sequence = delivery.Sequence,
				DockDistance = delivery.DockDistance,
			});
		}

		foreach (var (outlet, dock) in _docks)
		{
			if (!_outgoing.TryGetValue(outlet, out var link) || !PlacedBuilding.SameItem(WaitingDockItem(link), dock.Item)) continue;
			var (cell, deviceId) = SavedAddress(outlet.Sender);
			(data.WaitingDocks ??= new()).Add(new DockMotionSaveData
			{
				SenderX = cell.X, SenderY = cell.Y, SenderDevice = deviceId, SenderPort = outlet.Port,
				ItemId = dock.Item.Id, PackingLevel = dock.Item.PackingLevel, StartTick = dock.StartTick,
			});
		}

		return data;
	}

	private (Vector2I Cell, string? Id) SavedAddress(PlacedBuilding device) => _owners.TryGetValue(device, out var address)
		? (address.Owner.Cell, address.Id) : (device.Cell, null);

	public static FactoryWorld Deserialize(FactoryWorldSaveData data, bool bindToGameManager = false, Func<string, BoxBlueprint?>? blueprintResolver = null)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		int width = data.Width > 0 ? data.Width : DefaultWidth;
		int height = data.Height > 0 ? data.Height : DefaultHeight;
		if (data.PurchasedPlots.HasValue && (width != MapSize || height != MapSize))
			throw new ArgumentException("Invalid land map dimensions.");
		var world = new FactoryWorld(width, height, freeBuild: false, bindToGameManager: false)
		{
			_money = data.Money,
			_purchasedPlots = data.PurchasedPlots,
			Earned = data.Earned,
		};
		world.Inventory.Restore(data.Inventory, new(data.UploadedEnginesLv1, data.UploadedEnginesLv2));
		if (world.Inventory.HasDeferredEngines)
			world._loadWarnings.Add("game.some_folding_engines_from_this_save_could_not_fit_in_the_backpack_unlock");
		world._buildingManager.CurrentTick = Math.Max(0L, data.WorldTick ?? checked((long)Math.Floor(data.WorldTime * BuildingManager.TicksPerSecond)));
		world.RestoreCashFlow(data);

		var migratedMachines = new Dictionary<PlacedBuilding, bool>();
		var resetBoxes = new HashSet<PlacedBuilding>();
		var legacyBoxes = new HashSet<PlacedBuilding>();
		if (data.Buildings != null)
		{
			foreach (var savedBuilding in data.Buildings)
			{
				if (savedBuilding.PowerOffTick is long paused && (paused < 0 || paused > world.CurrentTick))
					throw new ArgumentException("Invalid building power-off tick.");
				var building = PlacedBuilding.Deserialize(savedBuilding, blueprintResolver);
				if (!world.OwnsFootprint(building.Cell, building.Size))
					throw new ArgumentException("Saved building extends outside the owned factory floor.");
				world.AddBuilding(building);
				if (!building.PendingPurchase && building.Machine != null && savedBuilding.Processing == null && savedBuilding.Machine == null)
					migratedMachines.Add(building, savedBuilding.OutputSlots != null);
				if (!string.IsNullOrEmpty(savedBuilding.BlueprintId) && building.Definition.IsBox)
				{
					bool restored = false;
					if (building.Box is { } box)
					{
						try
						{
							if (savedBuilding.Box is { } snapshot)
							{
								var definition = box.Definition;
								if (snapshot.Definition is { } installed && installed.Revision == snapshot.Revision &&
									snapshot.Revision != definition.Revision && !BlueprintCompiler.MatchesPreviousRevision(definition, snapshot.Revision))
								{
									if (ResearchManager.Instance.IsBlueprintLocked(new BoxBlueprint { Compiled = installed }))
										throw new ArgumentException("The installed blueprint contains locked machines.");
									definition = installed;
								}
								building.RestoreBox(new BoxRuntime(definition, snapshot)
								{
									PreserveInstalledDefinition = snapshot.Definition != null,
								});
								foreach (var (id, savedDevice) in snapshot.Devices)
									if (!building.PendingPurchase && building.Box!.Devices[id].Machine != null && savedDevice.Processing == null && savedDevice.Machine == null)
										migratedMachines.Add(building.Box.Devices[id], savedDevice.OutputSlots != null);
								restored = true;
							}
							else if (box.Definition.PackerCount == 0 && BoxRuntime.MigrateLegacy(box.Definition, savedBuilding) is { } migrated)
							{
								building.RestoreBox(migrated);
								legacyBoxes.Add(building);
								restored = true;
							}
						}
						catch (ArgumentException) { }
					}
					if (!restored)
					{
						if (building.Box?.Definition.RequiresInstallationParts == true)
							building.SetBlueprint(building.Blueprint, building.BlueprintLocked, null);
						resetBoxes.Add(building);
						world._loadWarnings.Add(building.BlueprintLocked
							? L10n.Format("game.box_its_blueprint_contains_locked_buildings_production_starts_once_their", world.MapCoordinate(building.Cell))
							: building.Box == null && building.CompiledBox?.RequiresInstallationParts == true
								? L10n.Format("game.box_its_blueprint_has_changed_select_the_blueprint_again_and_pay_the_ins", world.MapCoordinate(building.Cell))
								: L10n.Format("game.box_production_progress_could_not_be_restored_check_the_machines_and_the", world.MapCoordinate(building.Cell)));
					}
				}
			}
		}
		world.RefreshTopology(physicalOnly: true);

		if (data.InFlightDeliveries != null)
		{
			foreach (var savedDelivery in data.InFlightDeliveries)
			{
				if (savedDelivery.ProcessTransfer) continue;
				var senderAddress = world.At(new Vector2I(savedDelivery.SenderX, savedDelivery.SenderY));
				var receiverAddress = world.At(new Vector2I(savedDelivery.ReceiverX, savedDelivery.ReceiverY));
				var item = ItemDefinition.DeserializeOrNull(savedDelivery.Item);
				if (item == null || !ResolveSavedPort(senderAddress, savedDelivery.SenderDevice, savedDelivery.SenderPort, false,
					out var sender, out int output)) continue;
				var outlet = new Outlet(sender, output);
				if (world._inFlight.ContainsKey(outlet)) continue;
				bool migrate = migratedMachines.TryGetValue(sender, out bool nativeSlotSave);
				if (legacyBoxes.Contains(senderAddress!) && sender.Machine is { } stage && stage.ReservedShipmentCount(item) == 0)
					migrate = nativeSlotSave = true;
				if (!sender.RestoreOutgoingDelivery(output, item, migrate, nativeSlotSave, savedDelivery.WarehouseSourceSlot)) continue;
				int remaining = Math.Max(1, savedDelivery.RemainingArrivalTicks ?? LegacyTravelTicks(savedDelivery.RemainingArrivalSeconds));
				if (!ResolveSavedPort(receiverAddress, savedDelivery.ReceiverDevice, savedDelivery.ReceiverInputPort, true,
					out var receiver, out int input) || !world._outgoing.TryGetValue(outlet, out var link) ||
					link.Inlet != new Inlet(receiver, input) || (link.Resources != null && !link.Resources.Contains(item.Id)) ||
					!receiver.CanRestoreInput(input, item, savedDelivery.UploaderDestinationSlot ?? savedDelivery.WarehouseDestinationSlot))
				{
					sender.CancelDelivery(output, item);
					continue;
				}
				bool held = !receiver.PoweredOn || !sender.PoweredOn;
				long arrival = checked(world.CurrentTick + remaining);
				receiver.ReserveInput(input, item, savedDelivery.UploaderDestinationSlot ?? savedDelivery.WarehouseDestinationSlot, held ? long.MaxValue : arrival);
				int travel = savedDelivery.TravelTicks is > 0 ? savedDelivery.TravelTicks.Value :
					Math.Max(remaining, savedDelivery.TravelSeconds > 0 ? LegacyTravelTicks(savedDelivery.TravelSeconds) : BuildingManager.TravelTicks);
				long sequence = savedDelivery.Sequence > 0 ? savedDelivery.Sequence : world._deliverySequence + 1;
				world._deliverySequence = Math.Max(world._deliverySequence, sequence);
				world._inFlight.Add(outlet, new Delivery(link.Inlet, item, arrival, travel, sequence,
					Math.Clamp(savedDelivery.DockDistance, 0, 0.5f), held ? remaining : null));
			}
		}

		static int LegacyTravelTicks(double seconds) => checked((int)Math.Ceiling(Math.Max(0, seconds) * BuildingManager.TicksPerSecond));

		world._topologyDirty = true;
		world.RefreshTopology();
		if (data.InFlightDeliveries != null)
			foreach (var saved in data.InFlightDeliveries)
			{
				if (!saved.ProcessTransfer) continue;
				var owner = world.At(new(saved.SenderX, saved.SenderY));
				if (owner == null || resetBoxes.Contains(owner)) continue;
				if (owner.Box == null || saved.SenderX != saved.ReceiverX || saved.SenderY != saved.ReceiverY ||
					!ResolveSavedPort(owner, saved.SenderDevice, saved.SenderPort, false, out var sender, out int output) ||
					!ResolveSavedPort(owner, saved.ReceiverDevice, saved.ReceiverInputPort, true, out var receiver, out int input) ||
					!world._outgoing.TryGetValue(new(sender, output), out var link) || link.Inlet != new Inlet(receiver, input) ||
					link.ProcessTicks == 0 || saved.TravelTicks != link.ProcessTicks || saved.RemainingArrivalTicks is not int left ||
					left <= 0 || left > link.ProcessTicks || ItemDefinition.DeserializeOrNull(saved.Item) is not { } item ||
					(link.Resources != null && !link.Resources.Contains(item.Id)))
					throw new ArgumentException("Invalid saved process shipment.");
				long arrival = checked(owner.SimulationTick(world.CurrentTick) + left);
				world.EnqueueProcessCargo(link, item, arrival, saved.Sequence, saved.UploaderDestinationSlot);
				world._deliverySequence = Math.Max(world._deliverySequence, saved.Sequence);
			}

		foreach (var device in world._devices) device.FinishRestoring();
		// Slot saves can hold a waiting ingredient without an active job. Rebuild
		// output reservations before deciding whether processing can start.
		foreach (var machine in migratedMachines.Keys) machine.Machine!.Start(ref world._money, world);

		if (data.WaitingDocks != null)
			foreach (var saved in data.WaitingDocks)
			{
				if (!ResolveSavedPort(world.At(new(saved.SenderX, saved.SenderY)), saved.SenderDevice, saved.SenderPort, false,
					out var sender, out int port) || sender.Definition.IsTransport ||
					!world._outgoing.TryGetValue(new(sender, port), out var link) || link.Inlet.Receiver.Kind != BuildingKind.Belt ||
					world.WaitingDockItem(link) is not { } item || item.Id != saved.ItemId || item.PackingLevel != saved.PackingLevel) continue;
				world._docks[link.Outlet] = new(link.Inlet, item, Math.Clamp(saved.StartTick, 0, world.CurrentTick));
			}

		if (bindToGameManager)
			world.BindToGameManager(true);

		return world;

		bool ResolveSavedPort(PlacedBuilding? address, string? deviceId, int savedPort, bool input, out PlacedBuilding device, out int port)
		{
			device = null!;
			port = savedPort;
			if (address is not { PendingPurchase: false } || resetBoxes.Contains(address)) return false;
			if (deviceId != null)
			{
				if (address.Box is not { } box || !box.Devices.TryGetValue(deviceId, out var leaf)) return false;
				device = leaf;
			}
			else
			{
				if ((uint)savedPort >= (input ? address.InputPorts.Count : address.OutputPorts.Count)) return false;
				if (!TryResolvePort(address, address.RestorePortIndex(savedPort), input, out device, out port, out _)) return false;
				if (address.Definition.IsBox && !legacyBoxes.Contains(address)) return false;
			}
			return (uint)port < (input ? device.InputPorts.Count : device.OutputPorts.Count);
		}
	}
}
