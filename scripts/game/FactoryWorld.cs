#nullable enable
using System;
using System.Collections.Generic;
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
	private double _nextTick = DefaultTickSeconds;
	private bool _boundToGameManager;
	private double CurrentTickSeconds => _boundToGameManager ? GameManager.Instance.TickDurationSeconds : DefaultTickSeconds;
	private double CurrentTravelSeconds => _boundToGameManager ? GameManager.Instance.TravelDurationSeconds : DefaultTravelSeconds;
	private readonly record struct Outlet(PlacedBuilding Sender, int Port);
	private readonly Dictionary<Outlet, (PlacedBuilding Receiver, int Input, ItemDefinition Item, double Arrival)> _inFlight = new();
	private readonly List<Outlet> _arrivals = new();
	private readonly Queue<PlacedBuilding> _openReceivers = new();
	private readonly Dictionary<Outlet, (PlacedBuilding Receiver, int Input)> _warehouseRequests = new();
	private readonly Dictionary<Outlet, (PlacedBuilding Receiver, int Input)> _splitterRequests = new();
	private readonly HashSet<Outlet> _examinedOutlets = new();

	public bool HasMovingItems => _inFlight.Count != 0;

	public bool TryGetDelivery(PlacedBuilding sender, int port, out ItemDefinition item, out Vector2 offset)
	{
		if (!_inFlight.TryGetValue(new Outlet(sender, port), out var delivery))
		{
			item = null!;
			offset = Vector2.Zero;
			return false;
		}
		var start = sender.OutputPorts[port].Cell;
		var end = delivery.Receiver.InputPorts[delivery.Input].Cell;
		double travel = CurrentTravelSeconds;
		float progress = travel > 1e-6 ? (float)Math.Clamp(1.0 - (delivery.Arrival - _time) / travel, 0.0, 1.0) : 1f;
		offset = (Vector2)(start - sender.Cell - sender.Size / 2) + (Vector2)(end - start) * progress;
		item = delivery.Item;
		return true;
	}
	public IReadOnlyList<PlacedBuilding> Buildings { get; }
	private int _money = StartingMoney;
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
		_boundToGameManager = bindToGameManager;
		if (_boundToGameManager)
		{
			_money = GameManager.Instance.StartingFunds;
			_nextTick = CurrentTickSeconds;
			GameManager.Instance.SetEconomyState(_money, _earned);
		}
	}

	public void BindToGameManager(bool bound)
	{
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
				if (neighbor.OutputPorts[j] != opposite) continue;
				// A warehouse's bidirectional dock only supplies its neighbor once configured.
				if (neighbor.Kind != BuildingKind.Warehouse || neighbor.GetOutputFilter(j) != null)
					mask |= 1 << i;
				break;
			}
		}
		return mask;
	}

	public bool CanPlace(BuildingKind kind, Vector2I cell, int rotation, int variant = 0) =>
		CanPlace(BuildingCatalog.Get(kind, variant), cell, rotation, out _);

	private bool CanPlace(BuildingDefinition definition, Vector2I cell, int rotation, out PlacedBuilding? replaced)
	{
		replaced = null;
		var size = definition.RotatedSize(rotation);
		if (cell.X < 0 || cell.Y < 0 ||
			cell.X > Width - size.X || cell.Y > Height - size.Y)
			return false;
		if (size == Vector2I.One && definition.Kind is BuildingKind.Crossing or BuildingKind.Splitter &&
			_cells[cell.X, cell.Y] is { Kind: BuildingKind.Belt } belt)
		{
			replaced = belt;
			return FreeBuild || Money >= definition.Price - belt.Definition.Price / 2;
		}
		for (int x = cell.X; x < cell.X + size.X; x++)
			for (int y = cell.Y; y < cell.Y + size.Y; y++)
				if (_cells[x, y] != null)
					return false;
		return FreeBuild || Money >= definition.Price;
	}

	public bool TryPlace(BuildingKind kind, Vector2I cell, int rotation, int variant = 0, bool mirrored = false)
	{
		var definition = BuildingCatalog.Get(kind, variant);
		if (!CanPlace(definition, cell, rotation, out var replaced))
			return false;
		var building = new PlacedBuilding(definition, cell, rotation, mirrored);
		if (replaced != null) Remove(replaced);
		FillFootprint(building, building);
		_buildings.Add(building);
		if (!FreeBuild) Money -= building.Definition.Price;
		return true;
	}

	public bool TryRemove(Vector2I cell)
	{
		var building = At(cell);
		if (building == null)
			return false;
		Remove(building);
		return true;
	}

	private void Remove(PlacedBuilding building)
	{
		_arrivals.Clear();
		foreach (var (outlet, delivery) in _inFlight)
			if (outlet.Sender == building || delivery.Receiver == building) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			if (outlet.Sender != building) outlet.Sender.CancelDelivery(outlet.Port, delivery.Item);
			delivery.Receiver.CancelInput(delivery.Input, delivery.Item);
		}
		FillFootprint(building, null);
		_buildings.Remove(building);
		if (!FreeBuild) Money += building.Definition.Price / 2;
	}

	public void AssignBoxBlueprint(PlacedBuilding box, BoxBlueprint? blueprint)
	{
		if (!box.Definition.IsBox) return;
		_arrivals.Clear();
		foreach (var (outlet, delivery) in _inFlight)
			if (outlet.Sender == box || delivery.Receiver == box) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			if (outlet.Sender != box) outlet.Sender.CancelDelivery(outlet.Port, delivery.Item);
			delivery.Receiver.CancelInput(delivery.Input, delivery.Item);
		}
		box.AssignBlueprint(blueprint);
	}
	private void FillFootprint(PlacedBuilding footprint, PlacedBuilding? occupant)
	{
		var end = footprint.Cell + footprint.Size;
		for (int x = footprint.Cell.X; x < end.X; x++)
			for (int y = footprint.Cell.Y; y < end.Y; y++)
				_cells[x, y] = occupant;
	}

	// Transport and processing use their own deadlines; supply and trade run on ticks.
	public bool Advance(double delta)
	{
		bool changed = false;
		double end = _time + delta;
		while (_time < end)
		{
			if (_nextTick - _time > CurrentTickSeconds)
				_nextTick = _time + CurrentTickSeconds;
			double next = Math.Min(end, _nextTick);
			foreach (var delivery in _inFlight.Values) next = Math.Min(next, delivery.Arrival);
			foreach (var machine in _buildings)
			{
				double rem = machine.NextProcessingDeadlineRemaining();
				if (!double.IsPositiveInfinity(rem))
					next = Math.Min(next, _time + rem);
			}
			bool completed = AdvanceProcessing(next - _time);
			_time = next;
			bool arrived = FinishDeliveries();
			bool tickDue = _time >= _nextTick;
			if (tickDue)
			{
				_nextTick += CurrentTickSeconds;
				Tick();
			}
			if (tickDue || completed || arrived)
			{
				ScheduleDeliveries(tickDue);
				changed = true;
			}
		}
		return changed;
	}

	private bool AdvanceProcessing(double delta)
	{
		bool completed = false;
		foreach (var building in _buildings) completed |= building.AdvanceProcessing(delta);
		return completed;
	}

	private bool FinishDeliveries()
	{
		_arrivals.Clear();
		foreach (var (outlet, delivery) in _inFlight)
			if (delivery.Arrival <= _time) _arrivals.Add(outlet);
		foreach (var outlet in _arrivals)
		{
			_inFlight.Remove(outlet, out var delivery);
			var sender = outlet.Sender;
			sender.DeliverTo(outlet.Port, delivery.Receiver, delivery.Input, delivery.Item);
			if (sender.Definition.SourceItemId != null && sender.RemainingStock == 0)
			{
				FillFootprint(sender, null);
				_buildings.Remove(sender);
			}
		}
		return _arrivals.Count != 0;
	}

	private void Tick()
	{
		foreach (var building in _buildings)
		{
			int sale = building.Process();
			Money += sale;
			Earned += sale;
		}
		foreach (var building in _buildings)
		{
			if (building.TryPurchase(Money, out int cost)) Money -= cost;
		}
	}

	private void ScheduleDeliveries(bool tickDue)
	{
		foreach (var building in _buildings)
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
	}

	private void RequestInputs(PlacedBuilding receiver, bool tickDue)
	{
		for (int offset = 0; offset < receiver.InputPorts.Count; offset++)
		{
			int input = (receiver.NextInputPort + offset) % receiver.InputPorts.Count;
			if (!receiver.CanReceiveAt(input)) continue;
			var port = receiver.InputPorts[input];
			var sender = At(port.Cell + port.Facing);
			if (sender == null) continue;
			if (!tickDue && !receiver.Definition.IsTransport && !sender.Definition.IsTransport && !sender.Definition.ProcessingLevel.HasValue && !sender.Definition.IsBox) continue;
			int output = sender.FindOutputFor(receiver, input);
			var outlet = new Outlet(sender, output);
			if (output < 0 || _inFlight.ContainsKey(outlet)) continue;
			if (sender.Kind == BuildingKind.Warehouse)
				_warehouseRequests[outlet] = (receiver, input);
			else if (sender.Kind == BuildingKind.Splitter)
				_splitterRequests[outlet] = (receiver, input);
			else
				Dispatch(outlet, receiver, input);
			if (!receiver.Definition.AllowsConcurrentInputs) break;
		}
	}

	private void DispatchNextSplitterRequest()
	{
		_examinedOutlets.Clear();
		foreach (var outlet in _splitterRequests.Keys)
		{
			if (!TryChooseSplitterRequest(outlet.Sender, out var chosen)) continue;
			var request = _splitterRequests[chosen];
			Dispatch(chosen, request.Receiver, request.Input);
			for (int port = 0; port < chosen.Sender.OutputPorts.Count; port++)
			{
				if (_splitterRequests.Remove(new Outlet(chosen.Sender, port), out var other) && port != chosen.Port)
					RetryMerge(other.Receiver);
			}
			return;
		}

		// Reservations on other ports may have used the last space for an item type.
		foreach (var request in _splitterRequests.Values) RetryMerge(request.Receiver);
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
		if (_splitterRequests.TryGetValue(outlet, out var request) && request.Receiver.CanReceiveAt(request.Input) &&
			outlet.Sender.FindOutputFor(request.Receiver, request.Input) == outlet.Port)
		{
			chosen = outlet;
			return true;
		}

		var opposite = outlet.Sender.OutputPorts[outlet.Port].Opposite;
		var next = At(opposite.Cell);
		if (next == null || !next.Definition.IsTransport) return false;
		for (int input = 0; input < next.InputPorts.Count; input++)
		{
			if (next.InputPorts[input] != opposite) continue;
			if (next.CanReceiveAt(input) && next.InputPorts.Count > 1 && !next.Definition.AllowsConcurrentInputs)
			{
				foreach (var alternative in _splitterRequests)
					if (alternative.Value.Receiver == next && alternative.Key != outlet)
						return TryChooseSplitterRequest(alternative.Key.Sender, out chosen);
			}
			if (!next.InputWaitsForDispatch(input)) return false;
			if (next.Kind == BuildingKind.Splitter) return TryChooseSplitterRequest(next, out chosen);
			int route = next.Kind == BuildingKind.Crossing ? input : 0;
			return TryChooseOutlet(new Outlet(next, route), out chosen);
		}
		return false;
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
				if (warehouse.GetOutputFilter(port) != id || !_warehouseRequests.Remove(outlet, out var request)) continue;
				var (receiver, input) = request;
				if (receiver.CanReceiveAt(input) && warehouse.FindOutputFor(receiver, input) == port)
					Dispatch(outlet, receiver, input);
				else if (!receiver.Definition.AllowsConcurrentInputs)
					_openReceivers.Enqueue(receiver); // A merge can still pull from a different supplier.
			}
		}
	}

	private void Dispatch(Outlet outlet, PlacedBuilding receiver, int input)
	{
		var item = outlet.Sender.BeginDelivery(outlet.Port);
		receiver.ReserveInput(input, item);
		_inFlight.Add(outlet, (receiver, input, item, _time + CurrentTravelSeconds));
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

		foreach (var (outlet, delivery) in _inFlight)
		{
			data.InFlightDeliveries.Add(new InFlightDeliverySaveData
			{
				SenderX = outlet.Sender.Cell.X,
				SenderY = outlet.Sender.Cell.Y,
				SenderPort = outlet.Port,
				ReceiverX = delivery.Receiver.Cell.X,
				ReceiverY = delivery.Receiver.Cell.Y,
				ReceiverInputPort = delivery.Input,
				Item = delivery.Item.Serialize(),
				RemainingArrivalSeconds = Math.Max(0.0, delivery.Arrival - _time)
			});
		}

		return data;
	}

	public static FactoryWorld Deserialize(FactoryWorldSaveData data, bool bindToGameManager = false, Func<string, BoxBlueprint?>? blueprintResolver = null)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		int width = data.Width > 0 ? data.Width : DefaultWidth;
		int height = data.Height > 0 ? data.Height : DefaultHeight;
		var world = new FactoryWorld(width, height, freeBuild: false, bindToGameManager: false)
		{
			_money = data.Money,
			_earned = data.Earned,
			_time = Math.Max(0.0, data.WorldTime),
		};
		world._nextTick = world._time + Math.Max(0.0, data.RemainingToNextTickSeconds);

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
			}
		}

		if (data.InFlightDeliveries != null)
		{
			foreach (var savedDelivery in data.InFlightDeliveries)
			{
				var sender = world.At(new Vector2I(savedDelivery.SenderX, savedDelivery.SenderY));
				var receiver = world.At(new Vector2I(savedDelivery.ReceiverX, savedDelivery.ReceiverY));
				var item = ItemDefinition.DeserializeOrNull(savedDelivery.Item);
				if (sender == null || receiver == null || item == null) continue;
				if ((uint)savedDelivery.SenderPort >= sender.OutputPorts.Count) continue;
				if ((uint)savedDelivery.ReceiverInputPort >= receiver.InputPorts.Count) continue;
				var outlet = new Outlet(sender, savedDelivery.SenderPort);
				if (world._inFlight.ContainsKey(outlet)) continue;
				world._inFlight.Add(outlet, (receiver, savedDelivery.ReceiverInputPort, item, world._time + Math.Max(0.0, savedDelivery.RemainingArrivalSeconds)));
			}
		}

		if (bindToGameManager)
			world.BindToGameManager(true);

		return world;
	}
}
