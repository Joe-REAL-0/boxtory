#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed class FactoryWorld
{
	public const int DefaultWidth = 5;
	public const int DefaultHeight = 5;
	public const int StartingMoney = 100;

	public int Width { get; }
	public int Height { get; }
	public bool FreeBuild { get; }

	private readonly PlacedBuilding?[,] _cells;
	private readonly List<PlacedBuilding> _buildings = new();
	public const double DefaultTickSeconds = 0.65;
	public const double DefaultTravelSeconds = 0.45;
	private double _time;
	private double _nextTick;
	private bool _boundToGameManager;
	private BlueprintPreview? _preview;
	private double CurrentTickSeconds => _boundToGameManager ? GameManager.Instance.TickDurationSeconds : DefaultTickSeconds;
	private double CurrentTravelSeconds => _boundToGameManager ? GameManager.Instance.TravelDurationSeconds : DefaultTravelSeconds;
	private readonly record struct Inlet(PlacedBuilding Receiver, int Port);
	private readonly record struct Outlet(PlacedBuilding Sender, int Port);
	private readonly record struct DispatchLink(Outlet Outlet, Inlet Inlet, List<string>? Resources);
	private readonly record struct Delivery(Inlet Inlet, ItemDefinition Item, double Arrival, double Travel, long Sequence);
	private readonly Dictionary<Outlet, Delivery> _inFlight = new();
	private long _deliverySequence;
	private bool _topologyDirty = true;
	private bool _releasedProcessingOutput;
	private bool _hadResearchProject;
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

	public bool HasMovingItems => _inFlight.Count != 0;
	public event Action<PlacedBuilding, int>? FundsGained;

	public bool TryGetDelivery(PlacedBuilding sender, int port, out ItemDefinition item, out Vector2 offset)
	{
		if (sender.Definition.IsBox)
		{
			if (!TryResolvePort(sender, port, input: false, out var device, out int leafPort, out _))
			{
				item = null!;
				offset = Vector2.Zero;
				return false;
			}
			if (!TryGetDeliveryOn(new Outlet(device, leafPort), out var outgoing) ||
				(_owners.TryGetValue(outgoing.Inlet.Receiver, out var owner) && owner.Owner == sender))
			{
				item = null!;
				offset = Vector2.Zero;
				return false;
			}
			return Display(outgoing, out item, out offset);
		}
		if (!TryGetDeliveryOn(new Outlet(sender, port), out var delivery))
		{
			item = null!;
			offset = Vector2.Zero;
			return false;
		}
		return Display(delivery, out item, out offset);

		bool Display(Delivery shipment, out ItemDefinition cargo, out Vector2 position)
		{
			var start = sender.OutputPorts[port];
			float progress = shipment.Travel > 1e-6 ? (float)Math.Clamp(1.0 - (shipment.Arrival - _time) / shipment.Travel, 0.0, 1.0) : 1f;
			position = (Vector2)(start.Cell - sender.Cell - sender.Size / 2) + (Vector2)start.Facing * progress;
			cargo = shipment.Item;
			return true;
		}
	}

	private bool TryGetDeliveryOn(Outlet outlet, out Delivery delivery) => _inFlight.TryGetValue(outlet, out delivery);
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
			if (_boundToGameManager)
				GameManager.Instance.SetEconomyState(_money, _earned);
		}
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
		_nextTick = bindToGameManager ? GameManager.Instance.TickDurationSeconds : DefaultTickSeconds;
		BindToGameManager(bindToGameManager);
	}

	// Stage the configured starting state without rebinding the existing session before its save succeeds.
	internal static FactoryWorld CreateForSession(GameManager game) => new()
	{
		_money = game.StartingFunds,
		_nextTick = game.TickDurationSeconds,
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
		_arrivals.Clear();
		foreach (var building in _buildings) building.ClearItems();
		_deliverySequence = 0;
		_time = 0;
		_nextTick = CurrentTickSeconds;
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
		CanPlace(BuildingCatalog.Get(kind, variant), cell, rotation, out _, out _);

	internal int PlacementCost(BuildingDefinition definition, Vector2I cell, out PlacedBuilding? replaced)
	{
		replaced = definition.Size == Vector2I.One && definition.Kind is BuildingKind.Crossing or BuildingKind.Splitter &&
			At(cell) is { Kind: BuildingKind.Belt } belt ? belt : null;
		if (FreeBuild) return 0;
		if (replaced == null) return definition.PlacementPrice;
		// A crossing exchanges the belt body at full price; its cargo is still sold.
		int exchangeCredit = definition.Kind == BuildingKind.Crossing ? replaced.Definition.Price : replaced.Definition.Price / 2;
		return definition.PlacementPrice - exchangeCredit - InventorySaleValue(replaced);
	}

	internal int RemovalRefund(PlacedBuilding building) => FreeBuild ? 0 : building.Definition.Price / 2 + InventorySaleValue(building);

	private int InventorySaleValue(PlacedBuilding building)
	{
		int value = building.StoredItemValue;
		// Only machines and warehouses take the item out of its slot at dispatch.
		// All other senders retain it in their output buffer until arrival.
		foreach (var (outlet, shipment) in _inFlight)
			if ((outlet.Sender.Machine != null || outlet.Sender.Kind == BuildingKind.Warehouse) && BelongsTo(outlet.Sender, building))
				value += shipment.Item.Value;
		return value;
	}

	private void CreditFunds(PlacedBuilding building, int sale, int bodyRefund = 0)
	{
		int total = sale + bodyRefund;
		if (total == 0 || _preview != null) return;
		Money += total;
		Earned += sale;
		FundsGained?.Invoke(building, total);
	}

	internal static bool CanAffordPlacement(int funds, int cost)
	{
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) return true;
#endif
		return funds >= cost;
	}

	private bool CanPlace(BuildingDefinition definition, Vector2I cell, int rotation, out PlacedBuilding? replaced, out int cost)
	{
		cost = PlacementCost(definition, cell, out replaced);
		if (!FreeBuild && definition.Locked) return false;
		var size = definition.RotatedSize(rotation);
		if (cell.X < 0 || cell.Y < 0 ||
			cell.X > Width - size.X || cell.Y > Height - size.Y)
			return false;
		if (!CanAffordPlacement(Money, cost)) return false;
		if (replaced != null) return true;
		for (int x = cell.X; x < cell.X + size.X; x++)
			for (int y = cell.Y; y < cell.Y + size.Y; y++)
				if (_cells[x, y] != null)
					return false;
		return true;
	}

	public bool TryPlace(BuildingKind kind, Vector2I cell, int rotation, int variant = 0, bool mirrored = false)
	{
		var definition = BuildingCatalog.Get(kind, variant);
		if (!CanPlace(definition, cell, rotation, out var replaced, out int cost))
			return false;
		var building = new PlacedBuilding(definition, cell, rotation, mirrored);
		if (replaced != null)
		{
			int sale = FreeBuild ? 0 : InventorySaleValue(replaced);
			Remove(replaced);
			cost += sale; // PlacementCost already applied the sale to the price preview.
			CreditFunds(replaced, sale);
		}
		FillFootprint(building, building);
		_buildings.Add(building);
		_topologyDirty = true;
		Money -= cost;
		return true;
	}

	public bool TryRemove(Vector2I cell)
	{
		var building = At(cell);
		if (building == null)
			return false;
		int sale = FreeBuild ? 0 : InventorySaleValue(building);
		Remove(building);
		CreditFunds(building, sale, FreeBuild ? 0 : building.Definition.Price / 2);
		return true;
	}

	internal int AvailableForSale(StockLocation location, string itemId)
	{
		if (FreeBuild || string.IsNullOrEmpty(itemId) || !ItemManager.Instance.TryGetInfo(itemId, out _) ||
			!IsLiveStockLocation(location)) return 0;
		var device = location.Device;
		int count = device.AvailableForSale(location.Area, location.Index, itemId);
		if (count == 0 || location.Area != StockArea.Output || device.Machine != null || device.Kind == BuildingKind.Warehouse)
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
		if (location.Owner is not { } owner || location.Device is not { } device ||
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
		_topologyDirty = true;
	}

	public bool AssignBoxBlueprint(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		if (!box.Definition.IsBox || At(box.Cell) != box) return false;
		bool locked = blueprint != null && !FreeBuild && ResearchManager.Instance.IsBlueprintLocked(blueprint);
		var next = box.PrepareBlueprint(blueprint, locked);
		if (next == box.Box)
		{
			box.SetBlueprint(blueprint, locked, next);
			return true;
		}
		int sale = FreeBuild ? 0 : InventorySaleValue(box);
		int installationCost = FreeBuild ? 0 : next?.Definition.InstallationCost ?? 0;
		if (!CanAffordPlacement(Money, installationCost - sale)) return false;
		CancelDeliveriesFor(box);
		box.SetBlueprint(blueprint, locked, next);
		_topologyDirty = true;
		CreditFunds(box, sale);
		Money -= installationCost;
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
		foreach (var (outlet, delivery) in _inFlight)
			if (BelongsTo(outlet.Sender, building) || BelongsTo(delivery.Inlet.Receiver, building)) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			if (!BelongsTo(outlet.Sender, building)) outlet.Sender.CancelDelivery(outlet.Port, delivery.Item);
			delivery.Inlet.Receiver.CancelInput(delivery.Inlet.Port);
		}

	}

	private bool BelongsTo(PlacedBuilding device, PlacedBuilding building) => device == building ||
		(_owners.TryGetValue(device, out var owner) && owner.Owner == building);

	private static bool TryResolvePort(PlacedBuilding building, int port, bool input, out PlacedBuilding device,
		out int leafPort, out List<string>? resources)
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
		foreach (var building in _buildings)
		{
			if (!building.Definition.IsBox) _devices.Add(building);
			foreach (var core in building.ProcessingCores) _processingCores.Add((core, building));
			if (building.Box is not { } box) continue;
			foreach (var (id, device) in box.Devices)
			{
				_devices.Add(device);
				_owners.Add(device, (building, id));
			}
			foreach (var edge in box.Definition.Edges)
				AddLink(new Outlet(box.Devices[edge.From.DeviceId], edge.From.Port),
					new Inlet(box.Devices[edge.To.DeviceId], edge.To.Port), edge.ResourceIds);
		}
		foreach (var building in _buildings)
		{
			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				if (!TryResolvePort(building, port, input: false, out var sender, out int output, out var sendItems)) continue;
				var opposite = building.OutputPorts[port].Opposite;
				if (At(opposite.Cell) is not { } neighbor || neighbor == building) continue;
				for (int candidate = 0; candidate < neighbor.InputPorts.Count; candidate++)
				{
					if (neighbor.InputPorts[candidate] != opposite ||
						!TryResolvePort(neighbor, candidate, input: true, out var receiver, out int input, out var receiveItems)) continue;
					List<string>? resources = IntersectResources(sendItems, receiveItems);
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

	private static List<string>? IntersectResources(List<string>? a, List<string>? b) =>
		a == null ? b : b == null ? a : a.FindAll(b.Contains);

	private void AddLink(Outlet outlet, Inlet inlet, List<string>? resources)
	{
		var link = new DispatchLink(outlet, inlet, resources);
		_outgoing.Add(outlet, link);
		_incoming.Add(inlet, link);
	}
	private void FillFootprint(PlacedBuilding footprint, PlacedBuilding? occupant)
	{
		var end = footprint.Cell + footprint.Size;
		for (int x = footprint.Cell.X; x < end.X; x++)
			for (int y = footprint.Cell.Y; y < end.Y; y++)
				_cells[x, y] = occupant;
	}

	// Transport and processing use their own deadlines; finite supply and storage run on ticks.
	public bool Advance(double delta)
	{
		if (delta <= 0 || _preview is { Playing: false }) return false;
		RefreshTopology();
		// Opening the queue is a machine event: a buffered study needn't wait for the supply tick.
		bool changed = _preview == null && !_hadResearchProject && ResearchManager.Instance.Queue.Count != 0;
		if (changed)
		{
			int balance = Money;
			foreach (var device in _devices)
				if (device.Kind == BuildingKind.ResearchLab) device.Machine!.Start(ref balance);
			Money = balance;
		}
		double end = _time + delta;
		while (_time < end)
		{
			if (_nextTick - _time > CurrentTickSeconds)
				_nextTick = _time + CurrentTickSeconds;
			double next = Math.Min(end, _nextTick);
			foreach (var delivery in _inFlight.Values) next = Math.Min(next, delivery.Arrival);
			foreach (var (core, _) in _processingCores)
				next = Math.Min(next, _time + core.DeadlineRemaining());
			bool completed = AdvanceProcessing(next - _time, ref changed);
			_time = next;
			bool arrived = FinishDeliveries();
			if (arrived) AdvanceProcessing(0, ref changed); // An arrival can free a process's shipping slot.
			bool tickDue = _time >= _nextTick;
			if (tickDue)
			{
				_nextTick += CurrentTickSeconds;
				Tick();
			}
			if (tickDue || completed || arrived)
			{
				RunMachines();
				ScheduleDeliveries(tickDue);
				if (_releasedProcessingOutput)
				{
					_releasedProcessingOutput = false;
					StartMachines();
				}
				changed = true;
			}
		}
		_hadResearchProject = _preview == null && ResearchManager.Instance.Queue.Count != 0;
		return changed;
	}

	private bool AdvanceProcessing(double delta, ref bool activityChanged)
	{
		bool completed = false;
		var research = ResearchManager.Instance;
		int unlockCount = research.UnlockCount;
		bool researchWasQueued = research.Queue.Count != 0;
		foreach (var (core, _) in _processingCores) completed |= core.Advance(delta, researchWasQueued, ref activityChanged);
		if (research.UnlockCount != unlockCount)
		{
			RefreshLockedBoxes();
			RefreshTopology();
		}
		return completed;
	}

	private void RunMachines()
	{
		foreach (var (core, owner) in _processingCores) CreditFunds(owner, core.DrainFunds());
		StartMachines();
	}

	private void StartMachines()
	{
		int balance = Money;
		foreach (var (core, _) in _processingCores) core.Start(ref balance);
		Money = balance;
		foreach (var (core, owner) in _processingCores) CreditFunds(owner, core.DrainFunds());
	}

	private bool FinishDeliveries()
	{
		_arrivals.Clear();
		foreach (var (outlet, delivery) in _inFlight)
			if (delivery.Arrival <= _time) _arrivals.Add(outlet);
		if (_arrivals.Count > 1) _arrivals.Sort(CompareArrivals);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			var sender = outlet.Sender;
			sender.DeliverTo(outlet.Port, delivery.Inlet.Receiver, delivery.Inlet.Port, delivery.Item);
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

	private void Tick()
	{
		foreach (var building in _devices) building.ProcessSupplyAndStorage();
	}

	private void ScheduleDeliveries(bool tickDue)
	{
		_preview?.PrepareBelts();
		foreach (var building in _devices)
		{
			if (building.InputPorts.Count == 0) continue;
			// Promote after the entire arrival batch: a lane may send and receive at the same time.
			if (building.Definition.IsTransport) building.PrepareTransportOutput();
			_openReceivers.Enqueue(building);
		}

		// Resolve downstream demand first so building placement order cannot pick the warehouse outlet.
		do
		{
			while (_openReceivers.TryDequeue(out var receiver))
				RequestInputs(receiver, tickDue);
			// A splitter dispatch opens demand further upstream, including on warehouse outlets.
			if (_splitterRequests.Count != 0) DispatchNextSplitterRequest();
			else DispatchWarehouseRequests();
		} while (_openReceivers.Count != 0 || _splitterRequests.Count != 0 || _warehouseRequests.Count != 0);

		// Resolve downstream demand first; idle filtered ports can stage what remains.
		foreach (var building in _devices)
			if (building.Kind == BuildingKind.Warehouse)
				for (int port = 0; port < building.OutputPorts.Count; port++) building.StageWarehouseOutput(port);
	}

	private void RequestInputs(PlacedBuilding receiver, bool tickDue)
	{
		for (int offset = 0; offset < receiver.InputPorts.Count; offset++)
		{
			int input = (receiver.NextInputPort + offset) % receiver.InputPorts.Count;
			if (!receiver.CanReceiveAt(input)) continue;
			if (!_incoming.TryGetValue(new Inlet(receiver, input), out var link)) continue;
			var outlet = link.Outlet;
			var sender = outlet.Sender;
			if (!tickDue && !receiver.Definition.IsTransport && !sender.Definition.IsTransport && !sender.Definition.ProcessingLevel.HasValue) continue;
			if (DispatchItem(link) is not { } item) continue;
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
		if (_splitterRequests.ContainsKey(outlet) && next.CanReceiveAt(input) && DispatchItem(link) != null)
		{
			chosen = outlet;
			return true;
		}

		if (!next.Definition.IsTransport) return false;
		if (next.CanReceiveAt(input) && next.InputPorts.Count > 1 && !next.Definition.AllowsConcurrentInputs)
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
				if (receiver.CanReceiveAt(input) && DispatchItem(link) is { } item)
					Dispatch(link, item);
				else if (!receiver.Definition.AllowsConcurrentInputs)
					_openReceivers.Enqueue(receiver); // A merge can still pull from a different supplier.
			}
		}
	}

	private ItemDefinition? DispatchItem(DispatchLink link) => _inFlight.ContainsKey(link.Outlet) ? null :
		link.Outlet.Sender.GetDispatchItem(link.Outlet.Port, link.Inlet.Receiver, link.Inlet.Port, link.Resources);

	private void Dispatch(DispatchLink link, ItemDefinition item)
	{
		var outlet = link.Outlet;
		var (receiver, input) = link.Inlet;
		item = outlet.Sender.BeginDelivery(outlet.Port, item);
		_releasedProcessingOutput |= outlet.Sender.Machine != null;
		receiver.ReserveInput(input, item);
		double travel = CurrentTravelSeconds;
		_inFlight.Add(outlet, new Delivery(link.Inlet, item, _time + travel, travel, ++_deliverySequence));
		if (outlet.Sender.Definition.IsTransport) _openReceivers.Enqueue(outlet.Sender);
	}

	public FactoryWorldSaveData Serialize()
	{
		var data = new FactoryWorldSaveData
		{
			Width = Width,
			Height = Height,
			Money = _money,
			Earned = _earned,
			WorldTime = _time,
			RemainingToNextTickSeconds = Math.Max(0.0, _nextTick - _time),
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
				RemainingArrivalSeconds = Math.Max(0.0, delivery.Arrival - _time),
				TravelSeconds = delivery.Travel,
				Sequence = delivery.Sequence,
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
			_time = Math.Max(0.0, data.WorldTime),
		};
		world._nextTick = world._time + Math.Max(0.0, data.RemainingToNextTickSeconds);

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
				world.FillFootprint(building, building);
				world._buildings.Add(building);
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
				if (legacyBoxes.Contains(senderAddress!) && sender.Machine is { } stage && stage.ReservedShipmentCount(item.Id) == 0)
					migrate = nativeSlotSave = true;
				if (!sender.RestoreOutgoingDelivery(output, item, migrate, nativeSlotSave, savedDelivery.WarehouseSourceSlot)) continue;
				if (!ResolveSavedPort(receiverAddress, savedDelivery.ReceiverDevice, savedDelivery.ReceiverInputPort, true,
					out var receiver, out int input) || !world._outgoing.TryGetValue(outlet, out var link) ||
					link.Inlet != new Inlet(receiver, input) || (link.Resources != null && !link.Resources.Contains(item.Id)) ||
					!receiver.CanRestoreInput(input, item, savedDelivery.WarehouseDestinationSlot))
				{
					sender.CancelDelivery(output, item);
					continue;
				}
				receiver.ReserveInput(input, item, savedDelivery.WarehouseDestinationSlot);
				double remaining = Math.Max(0.0, savedDelivery.RemainingArrivalSeconds);
				double travel = savedDelivery.TravelSeconds > 0 ? savedDelivery.TravelSeconds : Math.Max(DefaultTravelSeconds, remaining);
				long sequence = savedDelivery.Sequence > 0 ? savedDelivery.Sequence : world._deliverySequence + 1;
				world._deliverySequence = Math.Max(world._deliverySequence, sequence);
				world._inFlight.Add(outlet, new Delivery(link.Inlet, item, world._time + remaining, travel, sequence));
			}
		}

		foreach (var device in world._devices) device.FinishRestoring();
		// Slot saves can hold a waiting ingredient without an active job. Rebuild
		// output reservations before deciding whether processing can start.
		foreach (var machine in migratedMachines.Keys) machine.Machine!.Start(ref world._money);

		if (bindToGameManager)
			world.BindToGameManager(true);

		return world;

		bool ResolveSavedPort(PlacedBuilding? address, string? deviceId, int savedPort, bool input, out PlacedBuilding device, out int port)
		{
			device = null!;
			port = savedPort;
			if (address == null || resetBoxes.Contains(address)) return false;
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
