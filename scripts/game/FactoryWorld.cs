#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed partial class FactoryWorld
{
	public const int DefaultWidth = 5;
	public const int DefaultHeight = 5;
	public const int StartingMoney = 100;

	public int Width { get; }
	public int Height { get; }
	public bool FreeBuild { get; }


	private readonly PlacedBuilding?[,] _cells;
	private readonly List<PlacedBuilding> _buildings = new();
	private readonly BuildingManager _buildingManager = new();
	private bool _boundToGameManager;
	private BlueprintPreview? _preview;
	private readonly record struct Inlet(PlacedBuilding Receiver, int Port);
	private readonly record struct Outlet(PlacedBuilding Sender, int Port);
	private readonly record struct DispatchLink(Outlet Outlet, Inlet Inlet, IReadOnlyList<string>? Resources);
	// Visual only: the item still belongs to the sender until Dispatch reserves the belt input.
	private readonly record struct DockMotion(Inlet Inlet, ItemDefinition Item, long StartTick)
	{
		public float Distance(long tick, double fraction = 0) =>
			(float)Math.Clamp((tick - StartTick + fraction) / Inlet.Receiver.Definition.HalfTransferTicks, 0, 0.5);
	}
	private readonly Dictionary<Outlet, DockMotion> _docks = new();
	private readonly List<DispatchLink> _machineBeltLinks = new();
	private readonly record struct Delivery(Inlet Inlet, ItemDefinition Item, long ArrivalTick, int TravelTicks, long Sequence, float DockDistance);
	private readonly Dictionary<Outlet, Delivery> _inFlight = new();
	private long _deliverySequence;
	private bool _topologyDirty = true;
	private bool _releasedProcessingOutput;
	private readonly List<PlacedBuilding> _devices = new();
	private readonly List<(ProcessingCore Core, PlacedBuilding Owner)> _processingCores = new();
	private readonly Dictionary<Inlet, DispatchLink> _incoming = new();
	private readonly Dictionary<Outlet, DispatchLink> _outgoing = new();
	private readonly Dictionary<PlacedBuilding, (PlacedBuilding Owner, string Id)> _owners = new();
	private readonly List<string> _loadWarnings = new();
	public IReadOnlyList<string> LoadWarnings { get; }
	private readonly List<Outlet> _arrivals = new();
	private readonly Queue<PlacedBuilding> _openReceivers = new();
	private readonly Dictionary<Outlet, byte> _warehouseRequests = new();
	private readonly Dictionary<Outlet, byte> _splitterRequests = new();
	private readonly HashSet<Outlet> _examinedOutlets = new();

	public long CurrentTick => _buildingManager.CurrentTick;

	public bool HasMovingItems => _inFlight.Count != 0;
	public event Action<PlacedBuilding, int>? FundsGained;
	public event Action<PlacedBuilding>? PurchaseCompleted;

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
			float progress = (float)Math.Clamp(1 - ((shipment.ArrivalTick - CurrentTick) - tickFraction) / shipment.TravelTicks, 0, 1);
			if (source.Kind == BuildingKind.Belt)
				progress = 0.5f + progress * 0.5f;
			else if (!source.IsTransport && shipment.Inlet.Receiver.Kind == BuildingKind.Belt)
			{
				// Finish at belt speed regardless of how far the waiting item has emerged.
				// At the boundary (d = 0.5) this is exactly a linear half-cell transfer.
				float d = shipment.DockDistance;
				progress += (1 - progress) * (d + (0.5f - d) * progress);
			}
			else if (shipment.Inlet.Receiver.Kind == BuildingKind.Belt)
			{
				// Junction -> belt: each half-cell uses the speed of the cell it is in.
				float elapsed = progress * shipment.TravelTicks;
				progress = elapsed <= source.HalfTransferTicks ? 0.5f * elapsed / source.HalfTransferTicks :
					0.5f + 0.5f * (elapsed - source.HalfTransferTicks) / shipment.Inlet.Receiver.Definition.HalfTransferTicks;
			}
			position = (Vector2)(start.Cell - sender.Cell) + Vector2.One * 0.5f - (Vector2)sender.Size * 0.5f + (Vector2)start.Facing * progress;
			cargo = shipment.Item;
			return true;
		}
	}

	internal bool IsLogisticsDelivery(PlacedBuilding sender, int port)
	{
		if (!TryResolvePort(sender, port, input: false, out var device, out int output, out _) ||
			!_inFlight.TryGetValue(new Outlet(device, output), out var delivery)) return false;
		var receiver = delivery.Inlet.Receiver;
		return device.Definition.IsTransport || receiver.Definition.IsTransport;
	}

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

	internal bool TryGetBeltOffer(PlacedBuilding sender, int port, out ItemDefinition item)
	{
		item = null!;
		if (!TryResolvePort(sender, port, input: false, out var device, out int output, out _) ||
			!_outgoing.TryGetValue(new Outlet(device, output), out var link) ||
			link.Inlet.Receiver.Kind != BuildingKind.Belt || link.Inlet.Receiver.BeltInputSlots[link.Inlet.Receiver.DirectionalPort(link.Inlet.Port)] != null) return false;
		// Offers ignore free input capacity: a blocked belt must still show what is waiting.
		item = DispatchItem(link)!;
		return item != null;
	}
	public IReadOnlyList<PlacedBuilding> Buildings { get; }
	private int _money;
	private int _earned;
	public int Money
	{
		get => _money;
		private set
		{
			if (_money == value) return;
			_money = value;
			if (_boundToGameManager) GameManager.Instance.SetEconomyState(_money, _earned);
		}
	}
	internal bool TrySpend(int amount)
	{
		if (Money < amount) return false;
		Money -= amount;
		return true;
	}

	public int Earned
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
		_cells = new PlacedBuilding?[width, height];
		Buildings = _buildings.AsReadOnly();
		LoadWarnings = _loadWarnings.AsReadOnly();
		_money = bindToGameManager ? GameManager.Instance.StartingFunds : StartingMoney;
		BindToGameManager(bindToGameManager);
	}

	// Stage the configured starting state without rebinding the existing session before its save succeeds.
	internal static FactoryWorld CreateForSession(GameManager game) => new()
	{
		_money = game.StartingFunds,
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
		CanPlace(MachineManager.Instance.GetInfo(kind, variant), cell, rotation);

	internal int PlacementCost(BuildingDefinition definition, Vector2I cell, int rotation, out PlacedBuilding? replaced)
	{
		replaced = ReplaceableBelt(definition, cell);
		if (FreeBuild || MatchingBuilding(definition, cell, rotation) != null) return 0;
		if (replaced == null || replaced.PendingPurchase) return definition.PlacementPrice;
		// A crossing exchanges the belt body at full price; its cargo is still sold.
		int exchangeCredit = definition.Kind == BuildingKind.Crossing ? replaced.Definition.Price : replaced.Definition.Price / 2;
		return definition.PlacementPrice - exchangeCredit - InventorySaleValue(replaced);
	}

	internal int RemovalRefund(PlacedBuilding building) => FreeBuild || building.PendingPurchase ? 0 :
		building.Definition.Price / 2 + InventorySaleValue(building, includeBeltIntakes: true);

	private int InventorySaleValue(PlacedBuilding building, bool includeBeltIntakes = false)
	{
		int value = building.StoredItemValue;
		foreach (var (outlet, shipment) in _inFlight)
			if ((ShipmentOwnsItem(outlet.Sender) && BelongsTo(outlet.Sender, building)) ||
				includeBeltIntakes && IsIncomingBeltDelivery(building, outlet, shipment))
				value += shipment.Item.Value;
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
			shipment.Inlet.Receiver.AcceptDelivery(shipment.Inlet.Port, shipment.Item);
		}
		_arrivals.Clear();
	}

	// Other senders retain a copy of the shipped item in their output until arrival.
	private static bool ShipmentOwnsItem(PlacedBuilding sender) =>
		sender.Machine != null || sender.Kind is BuildingKind.Warehouse or BuildingKind.Belt;

	private void CreditFunds(PlacedBuilding building, int sale, int bodyRefund = 0)
	{
		int total = sale + bodyRefund;
		if (total == 0 || _preview != null) return;
		Money += total;
		Earned += sale;
		FundsGained?.Invoke(building, total);
		SettlePendingPurchases();
	}

	internal static bool CanAffordPlacement(int funds, int cost)
	{
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) return true;
#endif
		return funds >= cost;
	}

	private PlacedBuilding? MatchingBuilding(BuildingDefinition definition, Vector2I cell, int rotation) =>
		At(cell) is { } building && building.Cell == cell && building.Kind == definition.Kind &&
		building.Definition.Variant == definition.Variant && building.Size == definition.RotatedSize(rotation) ? building : null;

	private PlacedBuilding? ReplaceableBelt(BuildingDefinition definition, Vector2I cell) =>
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
		if (cell.X < 0 || cell.Y < 0 || cell.X > Width - size.X || cell.Y > Height - size.Y) return false;
		if (MatchingBuilding(definition, cell, rotation) != null || ReplaceableBelt(definition, cell) != null) return true;
		for (int x = cell.X; x < cell.X + size.X; x++)
			for (int y = cell.Y; y < cell.Y + size.Y; y++) if (_cells[x, y] != null) return false;
		return true;
	}

	public bool TryPlace(BuildingKind kind, Vector2I cell, int rotation, int variant = 0, bool mirrored = false)
	{
		var definition = MachineManager.Instance.Create(kind, variant);
		if (!CanPlace(definition, cell, rotation)) return false;
		if (MatchingBuilding(definition, cell, rotation) is { } existing)
			return OrientBuilding(existing, rotation, mirrored, recordEdit: false);
		ApplyPlacement(new PlacedBuilding(definition, cell, rotation, mirrored), edit: null);
		SettlePendingPurchases();
		return true;
	}

	public bool TryRemove(Vector2I cell)
	{
		var building = At(cell);
		if (building == null || HasPackedCargo(building))
			return false;
		SettleBeltIntakesForDemolition(building);
		int sale = FreeBuild || building.PendingPurchase ? 0 : InventorySaleValue(building);
		Remove(building);
		CreditFunds(building, sale, FreeBuild || building.PendingPurchase ? 0 : building.Definition.Price / 2);
		return true;
	}

	internal int AvailableForSale(StockLocation location, string itemId)
	{
		if (FreeBuild || string.IsNullOrEmpty(itemId) || !ItemManager.Instance.TryGetInfo(itemId, out _) ||
			!IsLiveStockLocation(location)) return 0;
		var device = location.Device;
		int count = device.AvailableForSale(location.Area, location.Index, itemId);
		if (count == 0 || location.Area != StockArea.Output || ShipmentOwnsItem(device))
			return count;
		// These senders retain the shipped item in their visible output until arrival.
		foreach (var (outlet, _) in _inFlight)
			if (outlet.Sender == device && (device.Kind != BuildingKind.Crossing || outlet.Port == location.Index)) return 0;
		return count;
	}

	internal bool TrySell(StockLocation location, string itemId, int quantity)
	{
		if (quantity <= 0 || quantity > AvailableForSale(location, itemId)) return false;
		var device = location.Device;
		device.RemoveSoldStock(location.Area, location.Index, quantity);
		if (device == location.Owner && device.Definition.SourceItemId != null && device.RemainingStock == 0)
			Remove(device);
		CreditFunds(location.Owner, ItemManager.Instance.GetInfo(itemId).Value * quantity);
		return true;
	}

	private bool IsLiveStockLocation(StockLocation location)
	{
		if (location.Owner is not { PendingPurchase: false } owner || location.Device is not { } device ||
			At(owner.Cell) != owner || !_buildings.Contains(owner)) return false;
		if (device == owner) return !owner.Definition.IsBox;
		if (owner.Box is not { } box) return false;
		foreach (var liveDevice in box.Devices.Values)
			if (liveDevice == device) return true;
		return false;
	}

	private void Remove(PlacedBuilding building)
	{
		CancelDeliveriesFor(building);
		FillFootprint(building, null);
		_buildings.Remove(building);
		building.RecipeSelectionChanged -= InvalidateRecipeTopology;
		_topologyDirty = true;
	}

	public bool AssignBoxBlueprint(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		if (!box.Definition.IsBox || box.PendingPurchase || At(box.Cell) != box) return false;
		bool locked = blueprint != null && !FreeBuild && ResearchManager.Instance.IsBlueprintLocked(blueprint);
		var next = box.PrepareBlueprint(blueprint, locked);
		if (next == box.Box)
		{
			box.SetBlueprint(blueprint, locked, next);
			return true;
		}
		if (HasPackedCargo(box)) return false;
		int sale = FreeBuild ? 0 : InventorySaleValue(box);
		int installationCost = FreeBuild ? 0 : next?.Definition.InstallationCost ?? 0;
		if (!CanAffordPlacement(Money, installationCost - sale)) return false;
		CancelDeliveriesFor(box);
		box.SetBlueprint(blueprint, locked, next);
		_topologyDirty = true;
		Money -= installationCost;
		CreditFunds(box, sale);
		return true;
	}

	internal void RefreshLockedBoxes()
	{
		foreach (var building in _buildings)
			if (building.BlueprintLocked) AssignBoxBlueprint(building, building.Blueprint);
	}

	private void CancelDeliveriesFor(PlacedBuilding building)
	{
		_arrivals.Clear();
		foreach (var (outlet, dock) in _docks)
			if (BelongsTo(outlet.Sender, building) || BelongsTo(dock.Inlet.Receiver, building)) _docks.Remove(outlet);
		foreach (var (outlet, delivery) in _inFlight)
			if (BelongsTo(outlet.Sender, building) || BelongsTo(delivery.Inlet.Receiver, building)) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			outlet.Sender.CancelDelivery(outlet.Port, delivery.Item);
			delivery.Inlet.Receiver.CancelInput(delivery.Inlet.Port);
		}
		_arrivals.Clear();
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

	private void RefreshTopology()
	{
		if (!_topologyDirty) return;
		_topologyDirty = false;
		_devices.Clear();
		_processingCores.Clear();
		_owners.Clear();
		_incoming.Clear();
		_outgoing.Clear();
		_machineBeltLinks.Clear();
		foreach (var building in _buildings)
		{
			if (building.PendingPurchase) continue;
			if (!building.Definition.IsBox) _devices.Add(building);
			foreach (var core in building.ProcessingCores) _processingCores.Add((core, building));
			if (building.Box is not { } box) continue;
			foreach (var (id, device) in box.Devices)
			{
				_devices.Add(device);
				_owners.Add(device, (building, id));
			}
			foreach (var (outlet, edge) in box.Definition.TransportGraph.OutgoingHops)
				AddLink(new Outlet(box.Devices[outlet.DeviceId], outlet.Port),
					new Inlet(box.Devices[edge.To.DeviceId], edge.To.Port), edge.ResourceIds);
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

	private void AddLink(Outlet outlet, Inlet inlet, IReadOnlyList<string>? resources)
	{
		var link = new DispatchLink(outlet, inlet, resources);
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

	internal bool AdvanceMachines(bool researchWasQueued)
	{
		bool changed = false;
		foreach (var (core, owner) in _processingCores)
		{
			int income = 0;
			foreach (var (_, stage) in core.Stages)
			{
				bool wasProducing = stage.IsProducing;
				changed |= stage.AdvanceTicks(1, researchWasQueued);
				changed |= wasProducing != stage.IsProducing;
				income += stage.DrainFunds();
			}
			CreditFunds(owner, income);
			changed |= income != 0;
		}
		return changed;
	}

	internal bool StartMachines()
	{
		bool changed = false;
		int balance = Money;
		foreach (var (core, _) in _processingCores)
			foreach (var (_, stage) in core.Stages)
			{
				bool wasProducing = stage.IsProducing;
				stage.Start(ref balance);
				changed |= wasProducing != stage.IsProducing;
			}
		Money = balance;
		// Zero-tick market recipes may settle as soon as they start.
		foreach (var (core, owner) in _processingCores)
		{
			int sale = 0;
			foreach (var (_, stage) in core.Stages) sale += stage.DrainFunds();
			CreditFunds(owner, sale);
			changed |= sale != 0;
		}
		return changed;
	}

	internal bool SettleArrivals()
	{
		_arrivals.Clear();
		foreach (var (outlet, delivery) in _inFlight)
			if (delivery.ArrivalTick <= CurrentTick) _arrivals.Add(outlet);
		if (_arrivals.Count > 1) _arrivals.Sort(CompareArrivals);
		// Release every due B before any arriving item can reuse a vacating A slot.
		foreach (var outlet in _arrivals) outlet.Sender.CompleteOutputDelivery(outlet.Port, _inFlight[outlet].Item);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			var sender = outlet.Sender;
			var (receiver, port) = delivery.Inlet;
			receiver.AcceptDelivery(port, delivery.Item);
			if (_preview == null && sender.Definition.SourceItemId != null && sender.RemainingStock == 0 && !_owners.ContainsKey(sender))
			{
				FillFootprint(sender, null);
				_buildings.Remove(sender);
				_topologyDirty = true;
			}
		}
		RefreshTopology();
		return _arrivals.Count != 0;
	}

	private int CompareArrivals(Outlet a, Outlet b) => _inFlight[a].Sequence.CompareTo(_inFlight[b].Sequence);

	internal bool ScheduleDeliveries()
	{
		_preview?.PrepareBelts();
		long before = _deliverySequence;
		bool changed = false;
		// Settle every completed motion before resolving demand, regardless of placement order.
		foreach (var belt in _buildingManager.TransportOrder)
			changed |= belt.SettleTransportOutput(CurrentTick);
		foreach (var building in _buildingManager.ProductionBuildings)
			if (building.InputPorts.Count != 0) _openReceivers.Enqueue(building);
		foreach (var belt in _buildingManager.TransportOrder)
		{
			if (belt.Kind == BuildingKind.Belt)
			{
				belt.BeginBeltTick();
				changed |= belt.PrepareTransportOutput(CurrentTick);
			}
			_openReceivers.Enqueue(belt);
		}

		// Resolve downstream demand first so building placement order cannot pick the warehouse outlet.
		do
		{
			while (_openReceivers.TryDequeue(out var receiver))
			{
				RequestInputs(receiver);
			}
			// A splitter dispatch opens demand further upstream, including on warehouse outlets.
			if (_splitterRequests.Count != 0) DispatchNextSplitterRequest();
			else DispatchWarehouseRequests();
		} while (_openReceivers.Count != 0 || _splitterRequests.Count != 0 || _warehouseRequests.Count != 0);

		// Resolve downstream demand first; idle filtered ports can stage what remains.
		foreach (var building in _buildingManager.ProductionBuildings)
			if (building.Kind == BuildingKind.Warehouse)
				for (int port = 0; port < building.OutputPorts.Count; port++) changed |= building.StageWarehouseOutput(port);
		if (_releasedProcessingOutput)
		{
			_releasedProcessingOutput = false;
			StartMachines();
		}
		UpdateMachineDocks();
		return changed || before != _deliverySequence;
	}

	private ItemDefinition? WaitingDockItem(DispatchLink link)
	{
		// Warehouse routing may borrow another port's stock on demand. Only draw cargo staged at this port.
		var (sender, port) = link.Outlet;
		return _inFlight.ContainsKey(link.Outlet) ? null : sender.GetDispatchItem(port, link.Inlet.Receiver, link.Inlet.Port, link.Resources, stagedOnly: true);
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
			if (!_incoming.TryGetValue(new Inlet(receiver, input), out var link) || !CanReceive(link)) continue;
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

	private void DispatchNextSplitterRequest()
	{
		_examinedOutlets.Clear();
		foreach (var outlet in _splitterRequests.Keys)
		{
			if (!TryChooseSplitterRequest(outlet.Sender, out var chosen)) continue;
			var link = _outgoing[chosen];
			Dispatch(link, DispatchItem(link)!);
			for (int port = 0; port < chosen.Sender.OutputPorts.Count; port++)
			{
				var other = new Outlet(chosen.Sender, port);
				if (_splitterRequests.Remove(other) && port != chosen.Port)
					RetryMerge(_outgoing[other].Inlet.Receiver);
			}
			return;
		}

		// Reservations on other ports may have used the last space for an item type.
		foreach (var outlet in _splitterRequests.Keys) RetryMerge(_outgoing[outlet].Inlet.Receiver);
		_splitterRequests.Clear();
	}

	private void RetryMerge(PlacedBuilding receiver)
	{
		receiver.SetBeltRequestPending(false);
		if (!receiver.Definition.AllowsConcurrentInputs && receiver.InputPorts.Count > 1)
			_openReceivers.Enqueue(receiver);
	}

	private bool TryChooseSplitterRequest(PlacedBuilding splitter, out Outlet chosen)
	{
		int? priority = splitter.PriorityOutputPort;
		if (priority is int preferred && TryChooseOutlet(new Outlet(splitter, preferred), out chosen)) return true;
		for (int i = 0; i < splitter.OutputPorts.Count; i++)
		{
			int port = (splitter.NextSplitterOutputPort + i) % splitter.OutputPorts.Count;
			if (port != priority && TryChooseOutlet(new Outlet(splitter, port), out chosen)) return true;
		}
		chosen = default;
		return false;
	}

	// A full preferred branch is not necessarily blocked: dispatching a downstream splitter
	// can open this input in the same event. A merge can also switch suppliers if its first
	// choice sends elsewhere. Resolve that downstream decision before choosing a fallback.
	private bool TryChooseOutlet(Outlet outlet, out Outlet chosen)
	{
		chosen = default;
		if (!_examinedOutlets.Add(outlet)) return false; // A closed transport loop has no demand of its own.
		if (!_outgoing.TryGetValue(outlet, out var link) || DispatchItem(link) == null) return false;
		var (next, input) = link.Inlet;
		if (_splitterRequests.ContainsKey(outlet) && CanReceive(link) && DispatchItem(link) != null)
		{
			chosen = outlet;
			return true;
		}

		if (!next.Definition.IsTransport) return false;
		if (CanReceive(link) && next.InputPorts.Count > 1 && !next.Definition.AllowsConcurrentInputs)
		{
			foreach (var alternative in _splitterRequests.Keys)
				if (alternative != outlet && _outgoing[alternative].Inlet.Receiver == next)
					return TryChooseSplitterRequest(alternative.Sender, out chosen);
		}
		if (!next.InputWaitsForDispatch(input)) return false;
		if (next.Kind == BuildingKind.Splitter) return TryChooseSplitterRequest(next, out chosen);
		int route = next.Kind == BuildingKind.Crossing ? input : 0;
		return TryChooseOutlet(new Outlet(next, route), out chosen);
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

	private static bool CanReceive(DispatchLink link) => link.Inlet.Receiver.CanReceiveAt(link.Inlet.Port);

	private ItemDefinition? DispatchItem(DispatchLink link) => _inFlight.ContainsKey(link.Outlet) ||
		!link.Outlet.Sender.CanDispatchAt(link.Outlet.Port, CurrentTick) ? null :
		link.Outlet.Sender.GetDispatchItem(link.Outlet.Port, link.Inlet.Receiver, link.Inlet.Port, link.Resources);

	private void Dispatch(DispatchLink link, ItemDefinition item)
	{
		var outlet = link.Outlet;
		var (receiver, input) = link.Inlet;
		float dockDistance = _docks.Remove(outlet, out var dock) && dock.Inlet == link.Inlet && PlacedBuilding.SameItem(dock.Item, item)
			&& PlacedBuilding.SameItem(WaitingDockItem(link), item) ? dock.Distance(CurrentTick) : 0;
		item = outlet.Sender.BeginDelivery(outlet.Port, item, CurrentTick);
		_releasedProcessingOutput |= outlet.Sender.Machine != null;
		receiver.ReserveInput(input, item);
		int travel = outlet.Sender.Definition.TravelTicksTo(receiver.Definition);
		_inFlight.Add(outlet, new Delivery(link.Inlet, item, checked(CurrentTick + travel), travel, ++_deliverySequence, dockDistance));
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
			Money = _money,
			Earned = _earned,
			WorldTick = CurrentTick,
			Buildings = _buildings.ConvertAll(b => b.Serialize()),
			InFlightDeliveries = new List<InFlightDeliverySaveData>(_inFlight.Count)
		};

		foreach (var (outlet, delivery) in _inFlight.OrderBy(pair => pair.Value.Sequence))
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
				Item = delivery.Item.Serialize(),
				RemainingArrivalTicks = checked((int)(delivery.ArrivalTick - CurrentTick)),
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
		var world = new FactoryWorld(width, height, freeBuild: false, bindToGameManager: false)
		{
			_money = data.Money,
			Earned = data.Earned,
		};
		world._buildingManager.CurrentTick = Math.Max(0L, data.WorldTick ?? checked((long)Math.Floor(data.WorldTime * BuildingManager.TicksPerSecond)));

		var migratedMachines = new Dictionary<PlacedBuilding, bool>();
		var resetBoxes = new HashSet<PlacedBuilding>();
		var legacyBoxes = new HashSet<PlacedBuilding>();
		if (data.Buildings != null)
		{
			foreach (var savedBuilding in data.Buildings)
			{
				var building = PlacedBuilding.Deserialize(savedBuilding, blueprintResolver);
				var end = building.Cell + building.Size;
				if (building.Cell.X < 0 || building.Cell.Y < 0 || end.X > world.Width || end.Y > world.Height)
					continue;
				world.AddBuilding(building);
				if (building.Machine != null && savedBuilding.Processing == null && savedBuilding.Machine == null)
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
								building.RestoreBox(new BoxRuntime(box.Definition, snapshot));
								foreach (var (id, savedDevice) in snapshot.Devices)
									if (building.Box!.Devices[id].Machine != null && savedDevice.Processing == null && savedDevice.Machine == null)
										migratedMachines.Add(building.Box.Devices[id], savedDevice.OutputSlots != null);
								restored = true;
							}
							else if (BoxRuntime.MigrateLegacy(box.Definition, savedBuilding) is { } migrated)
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
						resetBoxes.Add(building);
						world._loadWarnings.Add(building.BlueprintLocked
							? $"盒子 ({building.Cell.X + 1}, {building.Cell.Y + 1}) 的蓝图包含未解锁科技的建筑，解锁后自动运行。"
							: $"盒子 ({building.Cell.X + 1}, {building.Cell.Y + 1}) 的蓝图版本或槽位不匹配，运行状态已重置。");
					}
				}
			}
		}
		world.RefreshTopology();

		if (data.InFlightDeliveries != null)
		{
			foreach (var savedDelivery in data.InFlightDeliveries)
			{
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
				int remaining = Math.Max(0, savedDelivery.RemainingArrivalTicks ?? LegacyTravelTicks(savedDelivery.RemainingArrivalSeconds));
				if (!ResolveSavedPort(receiverAddress, savedDelivery.ReceiverDevice, savedDelivery.ReceiverInputPort, true,
					out var receiver, out int input) || !world._outgoing.TryGetValue(outlet, out var link) ||
					link.Inlet != new Inlet(receiver, input) || (link.Resources != null && !link.Resources.Contains(item.Id)) ||
					!receiver.CanRestoreInput(input, item, savedDelivery.WarehouseDestinationSlot))
				{
					sender.CancelDelivery(output, item);
					continue;
				}
				receiver.ReserveInput(input, item, savedDelivery.WarehouseDestinationSlot);
				int travel = Math.Max(remaining, savedDelivery.TravelTicks is > 0 ? savedDelivery.TravelTicks.Value :
					savedDelivery.TravelSeconds > 0 ? LegacyTravelTicks(savedDelivery.TravelSeconds) : BuildingManager.TravelTicks);
				long sequence = savedDelivery.Sequence > 0 ? savedDelivery.Sequence : world._deliverySequence + 1;
				world._deliverySequence = Math.Max(world._deliverySequence, sequence);
				world._inFlight.Add(outlet, new Delivery(link.Inlet, item, checked(world.CurrentTick + remaining), travel, sequence,
					Math.Clamp(savedDelivery.DockDistance, 0, 0.5f)));
			}
		}

		static int LegacyTravelTicks(double seconds) => checked((int)Math.Ceiling(Math.Max(0, seconds) * BuildingManager.TicksPerSecond));

		foreach (var device in world._devices) device.FinishRestoring();
		// Slot saves can hold a waiting ingredient without an active job. Rebuild
		// output reservations before deciding whether processing can start.
		foreach (var machine in migratedMachines.Keys) machine.Machine!.Start(ref world._money);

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
