#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed class PlacedBuilding
{
	internal const int WarehouseTypeLimit = 10;
	internal const int WarehouseStackLimit = 50;
	internal const int MachineInputCapacity = 10;
	private readonly List<ItemDefinition> _input;
	private readonly bool[] _reservedInputs;
	private int _reservedInputCount;
	private readonly ItemDefinition?[] _beltInputs = new ItemDefinition?[3];
	private readonly ItemDefinition?[] _crossingInputs;
	private readonly ItemDefinition?[] _crossingOutputs;
	private int _sendingRoutes;
	private int? _priorityOutputPort;
	private readonly List<ItemDefinition> _output = new(1);
	private readonly Dictionary<string, int> _inventory = new(StringComparer.Ordinal);
	// Occupied storage includes inventory, arrivals awaiting the next tick, and in-flight inputs.
	private readonly Dictionary<string, int>? _warehouseOccupancy;
	private readonly Dictionary<string, int>? _nextOutputByItem;
	private readonly string?[] _outputFilters = new string?[4];
	internal const int ResourceBoxCapacity = 10;
	private const double BaseProcessingSeconds = 2.0;
	internal const int BoxPortInputCapacity = 10;

	// Factory Box runtime state (black-box compiled recipe execution)
	private BoxBlueprint? _blueprint;
	private List<ItemDefinition>[]? _boxInputs;
	private ItemDefinition?[]? _boxOutputs;
	private double[]? _boxRouteElapsed;
	private double[]? _boxRouteDuration;
	private int[]? _boxRouteRemaining;
	private bool[]? _boxRouteActive;
	private int _pendingBoxSaleIncome;

	public BuildingDefinition Definition { get; }
	public string? BlueprintId => _blueprint?.Id;
	public BoxBlueprint? Blueprint => _blueprint;
	public CompiledBoxData? CompiledBox => _blueprint?.Compiled;

	public void AssignBlueprint(BoxBlueprint? blueprint)
	{
		if (!Definition.IsBox) return;
		if (blueprint != null && blueprint.Level != Definition.BoxLevel)
			throw new ArgumentException($"Blueprint level {blueprint.Level} does not match box level {Definition.BoxLevel}.");
		_blueprint = blueprint;
		if (_boxInputs != null)
			for (int i = 0; i < _boxInputs.Length; i++) _boxInputs[i].Clear();
		if (_boxOutputs != null)
			Array.Clear(_boxOutputs);
		_pendingBoxSaleIncome = 0;
		var routes = blueprint?.Compiled.Routes;
		int count = routes?.Count ?? 0;
		_boxRouteElapsed = count == 0 ? Array.Empty<double>() : new double[count];
		_boxRouteDuration = count == 0 ? Array.Empty<double>() : new double[count];
		_boxRouteRemaining = count == 0 ? Array.Empty<int>() : new int[count];
		_boxRouteActive = count == 0 ? Array.Empty<bool>() : new bool[count];
		if (routes != null)
		{
			for (int i = 0; i < count; i++)
				_boxRouteRemaining[i] = routes[i].MaxBatchCount;
		}
		IsProducing = false;
		ProcessingElapsedSeconds = 0;
		ProcessingDurationSeconds = 0;
	}

	public bool IsInputPortActive(int portIndex)
	{
		if (!Definition.IsBox) return (uint)portIndex < InputPorts.Count;
		return _blueprint?.Compiled.ActiveInputPorts.Contains(portIndex) == true;
	}

	public bool IsOutputPortActive(int portIndex)
	{
		if (!Definition.IsBox) return (uint)portIndex < OutputPorts.Count;
		return _blueprint?.Compiled.ActiveOutputPorts.Contains(portIndex) == true;
	}

	public int BoxInputCountAt(int portIndex) => _boxInputs != null && (uint)portIndex < _boxInputs.Length ? _boxInputs[portIndex].Count : 0;
	public ItemDefinition? BoxOutputAt(int portIndex) => _boxOutputs != null && (uint)portIndex < _boxOutputs.Length ? _boxOutputs[portIndex] : null;
	public BuildingKind Kind => Definition.Kind;
	public Vector2I Cell { get; }
	public int Rotation { get; }
	public bool Mirrored { get; }
	public Vector2I Size => Definition.RotatedSize(Rotation);
	public int RemainingStock { get; private set; }
	public double ProcessingElapsedSeconds { get; private set; }
	public double ProcessingDurationSeconds { get; private set; }
	public bool IsProducing { get; private set; }
	public IReadOnlyList<BuildingPort> InputPorts { get; }
	public IReadOnlyList<BuildingPort> OutputPorts { get; }
	public IReadOnlyList<ItemDefinition> InputBuffer { get; }
	public IReadOnlyList<ItemDefinition> OutputBuffer { get; }
	public IReadOnlyList<ItemDefinition?> BeltInputSlots { get; }
	public IReadOnlyList<ItemDefinition?> CrossingInputSlots { get; }
	public IReadOnlyList<ItemDefinition?> CrossingOutputSlots { get; }
	public int? PriorityOutputPort
	{
		get => _priorityOutputPort;
		set
		{
			if (Kind != BuildingKind.Splitter || value is int port && (uint)port >= OutputPorts.Count)
				throw new ArgumentOutOfRangeException(nameof(value));
			_priorityOutputPort = value;
		}
	}
	public IReadOnlyDictionary<string, int> Inventory { get; }
	public string? PurchaseItemId { get; set; }
	public string? GetOutputFilter(int portIndex) => _outputFilters[portIndex];
	public void SetOutputFilter(int portIndex, string? itemId)
	{
		if (Kind != BuildingKind.Warehouse || portIndex < 0 || portIndex >= OutputPorts.Count)
			throw new ArgumentOutOfRangeException(nameof(portIndex));
		_outputFilters[portIndex] = itemId;
	}
	public int InputCount => Kind switch
	{
		BuildingKind.Belt => CountOccupied(_beltInputs),
		BuildingKind.Crossing => CountOccupied(_crossingInputs),
		BuildingKind.BoxLv1 or BuildingKind.BoxLv2 => CountBoxInputs(),
		_ => _input.Count,
	};

	private int CountBoxInputs()
	{
		if (_boxInputs == null) return 0;
		int total = 0;
		for (int i = 0; i < _boxInputs.Length; i++) total += _boxInputs[i].Count;
		return total;
	}
	internal int NextInputPort { get; private set; }
	internal int NextSplitterOutputPort { get; private set; }
	private bool TransportInputFree(int port) => Kind switch
	{
		BuildingKind.Crossing => _crossingInputs[port] == null,
		BuildingKind.Belt => CountOccupied(_beltInputs) == 0,
		_ => _input.Count == 0,
	};
	private bool WaitingToSend(int port) => Kind == BuildingKind.Crossing
		? _crossingOutputs[port] != null && (_sendingRoutes & (1 << port)) == 0
		: _output.Count != 0 && _sendingRoutes == 0;

	// Dispatching this lane's buffered output would immediately open its input.
	internal bool InputWaitsForDispatch(int port) => Definition.IsTransport &&
		!_reservedInputs[ReservationSlot(port)] && TransportInputFree(port) && WaitingToSend(port);
	internal bool CanReceiveAt(int port)
	{
		if (_reservedInputs[ReservationSlot(port)]) return false;
		if (Definition.IsTransport) return TransportInputFree(port) && !WaitingToSend(port);
		if (Kind == BuildingKind.Warehouse) return true; // Capacity depends on the incoming item.
		if (Definition.IsBox)
			return IsInputPortActive(port) && _boxInputs != null && _boxInputs[port].Count < BoxPortInputCapacity;
		int capacity = Definition.ProcessingLevel.HasValue ? MachineInputCapacity : _reservedInputs.Length;
		return InputCount + _reservedInputCount < capacity;
	}

	// Single-input buildings share a reservation across all candidate ports (e.g. belt merges).
	private int ReservationSlot(int port) => Definition.AllowsConcurrentInputs ? port : 0;

	internal void ReserveInput(int port, ItemDefinition item)
	{
		_reservedInputs[ReservationSlot(port)] = true;
		_reservedInputCount++;
		if (_warehouseOccupancy != null)
			_warehouseOccupancy[item.Id] = _warehouseOccupancy.GetValueOrDefault(item.Id) + 1;
	}

	private void ReleaseInput(int port)
	{
		_reservedInputs[ReservationSlot(port)] = false;
		_reservedInputCount--;
	}

	internal void CancelInput(int port, ItemDefinition item)
	{
		ReleaseInput(port);
		if (_warehouseOccupancy != null) DecrementStock(_warehouseOccupancy, item.Id);
	}

	internal PlacedBuilding(BuildingDefinition definition, Vector2I cell, int rotation, bool mirrored)
	{
		Definition = definition;
		RemainingStock = definition.SourceItemId == null ? 0 : ResourceBoxCapacity;
		Cell = cell;
		Rotation = rotation & 3;
		Mirrored = mirrored;
		InputPorts = ResolvePorts(definition.InputPorts);
		OutputPorts = ResolvePorts(definition.OutputPorts);
		int slots = definition.AllowsConcurrentInputs ? InputPorts.Count : Math.Min(1, InputPorts.Count);
		_reservedInputs = slots == 0 ? Array.Empty<bool>() : new bool[slots];
		_input = new(definition.ProcessingLevel.HasValue ? MachineInputCapacity : slots);
		_crossingInputs = Kind == BuildingKind.Crossing ? new ItemDefinition?[InputPorts.Count] : Array.Empty<ItemDefinition?>();
		_crossingOutputs = Kind == BuildingKind.Crossing ? new ItemDefinition?[OutputPorts.Count] : Array.Empty<ItemDefinition?>();
		CrossingInputSlots = Kind == BuildingKind.Crossing ? Array.AsReadOnly(_crossingInputs) : _crossingInputs;
		CrossingOutputSlots = Kind == BuildingKind.Crossing ? Array.AsReadOnly(_crossingOutputs) : _crossingOutputs;
		if (Kind == BuildingKind.Warehouse)
		{
			_warehouseOccupancy = new(StringComparer.Ordinal);
			_nextOutputByItem = new(StringComparer.Ordinal);
		}
		if (Definition.IsBox)
		{
			_boxInputs = new List<ItemDefinition>[InputPorts.Count];
			for (int i = 0; i < _boxInputs.Length; i++) _boxInputs[i] = new List<ItemDefinition>(BoxPortInputCapacity);
			_boxOutputs = new ItemDefinition?[OutputPorts.Count];
		}
		InputBuffer = _input.AsReadOnly();
		OutputBuffer = _output.AsReadOnly();
		BeltInputSlots = Array.AsReadOnly(_beltInputs);
		Inventory = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(_inventory);
	}

	private IReadOnlyList<BuildingPort> ResolvePorts(IReadOnlyList<BuildingPort> localPorts)
	{
		var result = new BuildingPort[localPorts.Count];
		for (int i = 0; i < result.Length; i++)
			result[i] = localPorts[i].InWorld(Cell, Definition.Size, Rotation, Mirrored);
		return Array.AsReadOnly(result);
	}
	private static int CountOccupied(ItemDefinition?[] slots)
	{
		int count = 0;
		for (int i = 0; i < slots.Length; i++)
			if (slots[i] != null) count++;
		return count;
	}

	internal void PrepareTransportOutput()
	{
		if (Kind == BuildingKind.Crossing)
		{
			for (int route = 0; route < _crossingInputs.Length; route++)
			{
				if (_crossingOutputs[route] != null || _crossingInputs[route] == null) continue;
				_crossingOutputs[route] = _crossingInputs[route];
				_crossingInputs[route] = null;
			}
			return;
		}
		if (_output.Count != 0) return;
		if (Kind == BuildingKind.Splitter)
		{
			if (_input.Count == 0) return;
			_output.Add(_input[0]);
			_input.Clear();
			return;
		}
		for (int i = 0; i < _beltInputs.Length; i++)
		{
			if (_beltInputs[i] is not ItemDefinition item) continue;
			_output.Add(item);
			_beltInputs[i] = null;
			return;
		}
	}

	internal bool CanAccept(ItemDefinition item) => _warehouseOccupancy != null
		? (_warehouseOccupancy.TryGetValue(item.Id, out int count) ? count < WarehouseStackLimit : _warehouseOccupancy.Count < WarehouseTypeLimit)
		: Definition.Accepts(item);

	internal bool CanAcceptAt(int inputPort, ItemDefinition item)
	{
		if (!Definition.IsBox) return CanAccept(item);
		if (_blueprint == null) return false;
		var routes = _blueprint.Compiled.Routes;
		for (int i = 0; i < routes.Count; i++)
			if (routes[i].InputPortIndex == inputPort && routes[i].InputItemId == item.Id)
				return true;
		return false;
	}
	internal bool TryPurchase(int balance, out int cost)
	{
		cost = 0;
		if (Definition.IsBox) return TryStartSelfGeneratingBoxRoutes(balance, out cost);
		if (Kind != BuildingKind.Buyer || _output.Count != 0 || PurchaseItemId == null) return false;
		var price = ItemManager.Instance.GetInfo(PurchaseItemId).Value;
		if (balance < price) return false;
		_output.Add(ItemManager.Instance.Create(PurchaseItemId));
		cost = price;
		IsProducing = true;
		return true;
	}

	private bool TryStartSelfGeneratingBoxRoutes(int balance, out int totalCost)
	{
		totalCost = 0;
		if (_blueprint == null || _boxRouteActive == null || _boxRouteDuration == null || _boxRouteElapsed == null || _boxRouteRemaining == null)
			return false;
		var routes = _blueprint.Compiled.Routes;
		bool startedAny = false;
		for (int i = 0; i < routes.Count; i++)
		{
			var r = routes[i];
			if (r.InputPortIndex >= 0 || _boxRouteActive[i]) continue;
			if (r.MaxBatchCount > 0 && _boxRouteRemaining[i] <= 0) continue;
			if (r.OutputPortIndex >= 0 && _boxOutputs![r.OutputPortIndex] != null) continue;
			if (r.PurchaseCost > 0 && balance - totalCost < r.PurchaseCost) continue;
			totalCost += r.PurchaseCost;
			_boxRouteActive[i] = true;
			_boxRouteElapsed[i] = 0;
			_boxRouteDuration[i] = Math.Max(0.1, r.DurationSeconds);
			startedAny = true;
		}
		if (startedAny) UpdateBoxProgressSummary();
		return startedAny;
	}

	private ItemDefinition? OutputItem(int portIndex)
	{
		if (Kind == BuildingKind.Crossing) return _crossingOutputs[portIndex];
		if (Kind == BuildingKind.Splitter && _sendingRoutes != 0) return null;
		if (Definition.IsBox) return _boxOutputs != null && (uint)portIndex < _boxOutputs.Length ? _boxOutputs[portIndex] : null;
		if (Kind != BuildingKind.Warehouse) return _output.Count != 0 ? _output[0] : null;
		var filter = _outputFilters[portIndex];
		return filter != null && _inventory.TryGetValue(filter, out int amount) && amount > 0
			? ItemManager.Instance.GetInfo(filter) : null;
	}

	internal int NextWarehouseOutput(string itemId) => _nextOutputByItem!.GetValueOrDefault(itemId);

	internal ItemDefinition BeginDelivery(int portIndex)
	{
		if (Definition.IsTransport)
		{
			_sendingRoutes |= 1 << portIndex;
			IsProducing = true;
			if (Kind == BuildingKind.Crossing) return _crossingOutputs[portIndex]!;
			if (Kind == BuildingKind.Splitter && portIndex != PriorityOutputPort)
				NextSplitterOutputPort = (portIndex + 1) % OutputPorts.Count;
		}
		if (Definition.IsBox)
		{
			var boxItem = _boxOutputs![portIndex]!;
			_boxOutputs[portIndex] = null;
			StartBoxInputRoutesIfReady();
			return boxItem;
		}
		if (Kind == BuildingKind.Warehouse)
		{
			var id = _outputFilters[portIndex]!;
			DecrementStock(_inventory, id);
			_nextOutputByItem![id] = (portIndex + 1) % OutputPorts.Count;
			// Keep its capacity reserved until arrival so a cancelled shipment can return.
			return ItemManager.Instance.Create(id);
		}
		var item = _output[0];
		if (Definition.ProcessingLevel.HasValue)
		{
			_output.Clear();
			StartProcessingIfReady();
		}
		return item;
	}

	private void EndTransportDelivery(int portIndex)
	{
		_sendingRoutes &= ~(1 << portIndex);
		IsProducing = _sendingRoutes != 0;
	}

	internal void CancelDelivery(int portIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(portIndex);
		if (Definition.IsBox) _boxOutputs![portIndex] = item;
		if (Kind == BuildingKind.Warehouse) _inventory[item.Id] = _inventory.GetValueOrDefault(item.Id) + 1;
		if (Definition.ProcessingLevel.HasValue) _output.Add(item);
	}

	internal static double ProcessingDurationFor(int machineLevel, int itemLevel) => (itemLevel - machineLevel) switch
	{
		<= 0 => BaseProcessingSeconds,
		1 => BaseProcessingSeconds * 1.25,
		2 => BaseProcessingSeconds * 3.0,
		_ => throw new ArgumentOutOfRangeException(nameof(itemLevel)),
	};

	private void StartProcessingIfReady()
	{
		if (Definition.ProcessingLevel is not int level || ProcessingDurationSeconds > 0 || _output.Count != 0 || _input.Count == 0) return;
		ProcessingDurationSeconds = ProcessingDurationFor(level, _input[0].ProcessingDifficulty);
		IsProducing = true;
	}

	private static void DecrementStock(Dictionary<string, int> stock, string id)
	{
		int count = stock[id] - 1;
		if (count == 0) stock.Remove(id);
		else stock[id] = count;
	}

	private void ProcessWarehouse()
	{
		foreach (var item in _input)
			_inventory[item.Id] = _inventory.GetValueOrDefault(item.Id) + 1;
		_input.Clear();
	}

	// The running job stays at the head of the input queue until conversion.
	internal bool AdvanceProcessing(double delta)
	{
		if (Definition.IsBox) return AdvanceBoxProcessing(delta);
		if (ProcessingDurationSeconds == 0) return false;
		ProcessingElapsedSeconds = Math.Min(ProcessingElapsedSeconds + delta, ProcessingDurationSeconds);
		// A cancelled shipment may have returned to the output while this job was running.
		if (ProcessingDurationSeconds - ProcessingElapsedSeconds > 1e-9 || _output.Count != 0) return false;
		_output.Add(ItemManager.Instance.Create(Definition.ProductFor(_input[0].Id)));
		_input.RemoveAt(0);
		ProcessingElapsedSeconds = ProcessingDurationSeconds = 0;
		IsProducing = false;
		return true;
	}

	internal double NextProcessingDeadlineRemaining()
	{
		if (Definition.IsBox)
		{
			if (_blueprint == null || _boxRouteActive == null || _boxRouteDuration == null || _boxRouteElapsed == null)
				return double.PositiveInfinity;
			var routes = _blueprint.Compiled.Routes;
			double min = double.PositiveInfinity;
			for (int i = 0; i < routes.Count; i++)
			{
				if (!_boxRouteActive[i]) continue;
				if (routes[i].OutputPortIndex >= 0 && _boxOutputs![routes[i].OutputPortIndex] != null) continue;
				double rem = Math.Max(0, _boxRouteDuration[i] - _boxRouteElapsed[i]);
				if (rem < min) min = rem;
			}
			return min;
		}
		if (ProcessingDurationSeconds == 0 || _output.Count != 0) return double.PositiveInfinity;
		return Math.Max(0, ProcessingDurationSeconds - ProcessingElapsedSeconds);
	}

	private void StartBoxInputRoutesIfReady()
	{
		if (_blueprint == null || _boxInputs == null || _boxRouteActive == null || _boxRouteDuration == null || _boxRouteElapsed == null || _boxRouteRemaining == null)
			return;
		var routes = _blueprint.Compiled.Routes;
		for (int i = 0; i < routes.Count; i++)
		{
			var r = routes[i];
			if (r.InputPortIndex < 0 || _boxRouteActive[i]) continue;
			if (r.MaxBatchCount > 0 && _boxRouteRemaining[i] <= 0) continue;
			if (r.OutputPortIndex >= 0 && _boxOutputs![r.OutputPortIndex] != null) continue;
			var queue = _boxInputs[r.InputPortIndex];
			int idx = -1;
			for (int q = 0; q < queue.Count; q++)
			{
				if (queue[q].Id == r.InputItemId) { idx = q; break; }
			}
			if (idx < 0) continue;
			queue.RemoveAt(idx);
			_boxRouteActive[i] = true;
			_boxRouteElapsed[i] = 0;
			_boxRouteDuration[i] = Math.Max(0.1, r.DurationSeconds);
		}
		UpdateBoxProgressSummary();
	}

	private bool AdvanceBoxProcessing(double delta)
	{
		if (_blueprint == null || _boxRouteActive == null || _boxRouteDuration == null || _boxRouteElapsed == null || _boxRouteRemaining == null)
			return false;
		var routes = _blueprint.Compiled.Routes;
		bool completedAny = false;
		for (int i = 0; i < routes.Count; i++)
		{
			if (!_boxRouteActive[i]) continue;
			_boxRouteElapsed[i] = Math.Min(_boxRouteElapsed[i] + delta, _boxRouteDuration[i]);
			if (_boxRouteDuration[i] - _boxRouteElapsed[i] > 1e-9) continue;
			var r = routes[i];
			if (r.OutputPortIndex >= 0)
			{
				if (_boxOutputs![r.OutputPortIndex] != null) continue;
				_boxOutputs[r.OutputPortIndex] = ItemManager.Instance.Create(r.OutputItemId!);
			}
			else if (r.SaleIncome > 0)
			{
				_pendingBoxSaleIncome += r.SaleIncome;
			}
			if (r.MaxBatchCount > 0) _boxRouteRemaining[i]--;
			_boxRouteActive[i] = false;
			_boxRouteElapsed[i] = 0;
			_boxRouteDuration[i] = 0;
			completedAny = true;
		}
		if (completedAny) StartBoxInputRoutesIfReady();
		UpdateBoxProgressSummary();
		return completedAny;
	}

	private void UpdateBoxProgressSummary()
	{
		if (_boxRouteActive == null || _boxRouteDuration == null || _boxRouteElapsed == null)
		{
			IsProducing = false;
			ProcessingElapsedSeconds = 0;
			ProcessingDurationSeconds = 0;
			return;
		}
		bool active = false;
		double bestRatio = -1;
		double bestElapsed = 0, bestDur = 0;
		for (int i = 0; i < _boxRouteActive.Length; i++)
		{
			if (!_boxRouteActive[i]) continue;
			active = true;
			double ratio = _boxRouteDuration[i] > 0 ? _boxRouteElapsed[i] / _boxRouteDuration[i] : 1;
			if (ratio > bestRatio) { bestRatio = ratio; bestElapsed = _boxRouteElapsed[i]; bestDur = _boxRouteDuration[i]; }
		}
		IsProducing = active;
		ProcessingElapsedSeconds = bestElapsed;
		ProcessingDurationSeconds = bestDur;
	}

	// A blocked output retains its item. Return sale income for this tick.
	internal int Process()
	{
		if (Definition.IsBox)
		{
			int income = _pendingBoxSaleIncome;
			_pendingBoxSaleIncome = 0;
			StartBoxInputRoutesIfReady();
			return income;
		}
		if (Definition.ProcessingLevel.HasValue || Definition.IsTransport) return 0;
		IsProducing = false;
		if (Kind == BuildingKind.Warehouse)
		{
			ProcessWarehouse();
			return 0;
		}
		if (Kind == BuildingKind.Buyer) return 0;
		if (_output.Count != 0) return 0;
		if (Definition.SourceItemId is string resourceId)
		{
			if (RemainingStock <= 0) return 0;
			_output.Add(ItemManager.Instance.Create(resourceId));
			IsProducing = true;
			return 0;
		}
		if (_input.Count == 0) return 0;
		var item = _input[0];
		_input.Clear();
		return item.Value; // Market is the only remaining input consumer.
	}

	internal int FindOutputFor(PlacedBuilding receiver, int inputPortIndex)
	{
		if (!Definition.IsTransport && !receiver.Definition.IsTransport && Kind != BuildingKind.Warehouse && receiver.Kind != BuildingKind.Warehouse && Kind != BuildingKind.Buyer && !Definition.IsBox && !receiver.Definition.IsBox)
			return -1;
		var input = receiver.InputPorts[inputPortIndex];
		var requiredOutput = input.Opposite;
		for (int i = 0; i < OutputPorts.Count; i++)
		{
			if (OutputPorts[i] == requiredOutput && OutputItem(i) is ItemDefinition item && receiver.CanAcceptAt(inputPortIndex, item)) return i;
		}
		return -1;
	}

	internal void DeliverTo(int outputPortIndex, PlacedBuilding receiver, int inputPortIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(outputPortIndex);
		if (Kind == BuildingKind.Warehouse) DecrementStock(_warehouseOccupancy!, item.Id);
		else if (Kind == BuildingKind.Crossing) _crossingOutputs[outputPortIndex] = null;
		else if (!Definition.ProcessingLevel.HasValue && !Definition.IsBox) _output.Clear();
		receiver.ReleaseInput(inputPortIndex);
		if (receiver.Kind == BuildingKind.Belt)
		{
			receiver._beltInputs[inputPortIndex] = item;
			receiver.NextInputPort = (inputPortIndex + 1) % receiver.InputPorts.Count;
		}
		else if (receiver.Kind == BuildingKind.Crossing)
			receiver._crossingInputs[inputPortIndex] = item;
		else if (receiver.Definition.IsBox)
		{
			receiver._boxInputs![inputPortIndex].Add(item);
			receiver.StartBoxInputRoutesIfReady();
		}
		else
		{
			receiver._input.Add(item);
			receiver.StartProcessingIfReady();
		}
		if (Definition.SourceItemId != null) RemainingStock--;
	}

	public BuildingSaveData Serialize()
	{
		var data = new BuildingSaveData
		{
			Kind = Kind,
			Variant = Definition.Variant,
			CellX = Cell.X,
			CellY = Cell.Y,
			Rotation = Rotation,
			Mirrored = Mirrored,
			RemainingStock = RemainingStock,
			ProcessingElapsedSeconds = ProcessingElapsedSeconds,
			ProcessingDurationSeconds = ProcessingDurationSeconds,
			IsProducing = IsProducing,
			InputBuffer = _input.ConvertAll(item => item.Serialize()),
			OutputBuffer = _output.ConvertAll(item => item.Serialize()),
			BeltInputs = SerializeSlotArray(_beltInputs),
			CrossingInputs = SerializeSlotArray(_crossingInputs),
			CrossingOutputs = SerializeSlotArray(_crossingOutputs),
			ReservedInputs = (bool[])_reservedInputs.Clone(),
			ReservedInputCount = _reservedInputCount,
			SendingRoutes = _sendingRoutes,
			PriorityOutputPort = _priorityOutputPort,
			NextInputPort = NextInputPort,
			NextSplitterOutputPort = NextSplitterOutputPort,
			Inventory = new Dictionary<string, int>(_inventory, StringComparer.Ordinal),
			WarehouseOccupancy = _warehouseOccupancy != null ? new Dictionary<string, int>(_warehouseOccupancy, StringComparer.Ordinal) : null,
			NextOutputByItem = _nextOutputByItem != null ? new Dictionary<string, int>(_nextOutputByItem, StringComparer.Ordinal) : null,
			OutputFilters = (string?[])_outputFilters.Clone(),
			PurchaseItemId = PurchaseItemId,
			BlueprintId = _blueprint?.Id,
			BoxInputs = SerializeBoxInputs(_boxInputs),
			BoxOutputs = _boxOutputs != null ? SerializeSlotArray(_boxOutputs) : null,
			BoxRouteElapsed = _boxRouteElapsed != null ? (double[])_boxRouteElapsed.Clone() : null,
			BoxRouteDuration = _boxRouteDuration != null ? (double[])_boxRouteDuration.Clone() : null,
			BoxRouteRemaining = _boxRouteRemaining != null ? (int[])_boxRouteRemaining.Clone() : null,
			BoxRouteActive = _boxRouteActive != null ? (bool[])_boxRouteActive.Clone() : null,
			PendingBoxSaleIncome = _pendingBoxSaleIncome
		};
		return data;
	}

	public static PlacedBuilding Deserialize(BuildingSaveData data, Func<string, BoxBlueprint?>? blueprintResolver = null)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		var definition = BuildingCatalog.Get(data.Kind, data.Variant);
		var building = new PlacedBuilding(definition, new Vector2I(data.CellX, data.CellY), data.Rotation, data.Mirrored)
		{
			RemainingStock = Math.Max(0, data.RemainingStock),
			ProcessingElapsedSeconds = Math.Max(0.0, data.ProcessingElapsedSeconds),
			ProcessingDurationSeconds = Math.Max(0.0, data.ProcessingDurationSeconds),
			IsProducing = data.IsProducing,
			_sendingRoutes = data.SendingRoutes,
			_priorityOutputPort = data.Kind == BuildingKind.Splitter ? data.PriorityOutputPort : null,
			NextInputPort = definition.InputPorts.Count > 0 ? Math.Clamp(data.NextInputPort, 0, definition.InputPorts.Count - 1) : 0,
			NextSplitterOutputPort = definition.OutputPorts.Count > 0 ? Math.Clamp(data.NextSplitterOutputPort, 0, definition.OutputPorts.Count - 1) : 0,
			PurchaseItemId = data.PurchaseItemId
		};

		if (data.InputBuffer != null)
		{
			foreach (var savedItem in data.InputBuffer)
				if (ItemDefinition.DeserializeOrNull(savedItem) is ItemDefinition item)
					building._input.Add(item);
		}

		if (data.OutputBuffer != null)
		{
			foreach (var savedItem in data.OutputBuffer)
				if (ItemDefinition.DeserializeOrNull(savedItem) is ItemDefinition item)
					building._output.Add(item);
		}

		DeserializeSlotArray(data.BeltInputs, building._beltInputs);
		DeserializeSlotArray(data.CrossingInputs, building._crossingInputs);
		DeserializeSlotArray(data.CrossingOutputs, building._crossingOutputs);

		if (data.ReservedInputs != null)
		{
			int len = Math.Min(data.ReservedInputs.Length, building._reservedInputs.Length);
			for (int i = 0; i < len; i++)
				building._reservedInputs[i] = data.ReservedInputs[i];
		}
		building._reservedInputCount = Math.Max(0, data.ReservedInputCount);

		if (data.Inventory != null)
		{
			foreach (var (id, count) in data.Inventory)
				if (count > 0 && ItemManager.Instance.TryGetInfo(id, out _))
					building._inventory[id] = count;
		}

		if (building._warehouseOccupancy != null)
		{
			var sourceOccupancy = data.WarehouseOccupancy ?? data.Inventory;
			if (sourceOccupancy != null)
			{
				foreach (var (id, count) in sourceOccupancy)
					if (count > 0 && ItemManager.Instance.TryGetInfo(id, out _))
						building._warehouseOccupancy[id] = count;
			}
		}

		if (building._nextOutputByItem != null && data.NextOutputByItem != null)
		{
			foreach (var (id, nextPort) in data.NextOutputByItem)
				if (ItemManager.Instance.TryGetInfo(id, out _))
					building._nextOutputByItem[id] = Math.Clamp(nextPort, 0, Math.Max(0, building.OutputPorts.Count - 1));
		}

		if (data.OutputFilters != null)
		{
			int len = Math.Min(data.OutputFilters.Length, building._outputFilters.Length);
			for (int i = 0; i < len; i++)
			{
				string? filterId = data.OutputFilters[i];
				building._outputFilters[i] = filterId != null && ItemManager.Instance.TryGetInfo(filterId, out _) ? filterId : null;
			}
		}

		if (building.Definition.IsBox)
		{
			if (!string.IsNullOrEmpty(data.BlueprintId))
			{
				var resolver = blueprintResolver ?? (id => BlueprintManager.Instance?.Get(id));
				var bp = resolver(data.BlueprintId);
				if (bp != null && bp.Level == building.Definition.BoxLevel)
					building.AssignBlueprint(bp);
			}
			if (building._boxInputs != null && data.BoxInputs != null)
			{
				int ports = Math.Min(building._boxInputs.Length, data.BoxInputs.Count);
				for (int p = 0; p < ports; p++)
				{
					if (data.BoxInputs[p] == null) continue;
					foreach (var savedItem in data.BoxInputs[p])
						if (ItemDefinition.DeserializeOrNull(savedItem) is ItemDefinition item)
							building._boxInputs[p].Add(item);
				}
			}
			if (building._boxOutputs != null)
				DeserializeSlotArray(data.BoxOutputs, building._boxOutputs);
			if (building._boxRouteActive != null && building._boxRouteElapsed != null &&
				building._boxRouteDuration != null && building._boxRouteRemaining != null &&
				data.BoxRouteActive != null && data.BoxRouteActive.Length == building._boxRouteActive.Length)
			{
				int routes = building._boxRouteActive.Length;
				for (int i = 0; i < routes; i++)
				{
					building._boxRouteActive[i] = data.BoxRouteActive[i];
					if (data.BoxRouteElapsed != null && i < data.BoxRouteElapsed.Length)
						building._boxRouteElapsed[i] = Math.Max(0.0, data.BoxRouteElapsed[i]);
					if (data.BoxRouteDuration != null && i < data.BoxRouteDuration.Length)
						building._boxRouteDuration[i] = Math.Max(0.0, data.BoxRouteDuration[i]);
					if (data.BoxRouteRemaining != null && i < data.BoxRouteRemaining.Length)
						building._boxRouteRemaining[i] = Math.Max(0, data.BoxRouteRemaining[i]);
				}
			}
			building._pendingBoxSaleIncome = Math.Max(0, data.PendingBoxSaleIncome);
			building.UpdateBoxProgressSummary();
		}

		return building;
	}

	private static ItemSaveData?[] SerializeSlotArray(ItemDefinition?[] slots)
	{
		if (slots.Length == 0) return Array.Empty<ItemSaveData?>();
		var result = new ItemSaveData?[slots.Length];
		for (int i = 0; i < slots.Length; i++)
			result[i] = slots[i]?.Serialize();
		return result;
	}

	private static List<List<ItemSaveData>>? SerializeBoxInputs(List<ItemDefinition>[]? inputs)
	{
		if (inputs == null) return null;
		var result = new List<List<ItemSaveData>>(inputs.Length);
		for (int i = 0; i < inputs.Length; i++)
			result.Add(inputs[i].ConvertAll(item => item.Serialize()));
		return result;
	}

	private static void DeserializeSlotArray(ItemSaveData?[]? source, ItemDefinition?[] destination)
	{
		if (source == null || destination.Length == 0) return;
		int len = Math.Min(source.Length, destination.Length);
		for (int i = 0; i < len; i++)
			destination[i] = ItemDefinition.DeserializeOrNull(source[i]);
	}


}
