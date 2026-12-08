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

	public BuildingDefinition Definition { get; }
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
		_ => _input.Count,
	};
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

	internal bool TryPurchase(int balance, out int cost)
	{
		cost = 0;
		if (Kind != BuildingKind.Buyer || _output.Count != 0 || PurchaseItemId == null) return false;
		var price = ItemManager.Instance.GetInfo(PurchaseItemId).Value;
		if (balance < price) return false;
		_output.Add(ItemManager.Instance.Create(PurchaseItemId));
		cost = price;
		IsProducing = true;
		return true;
	}

	private ItemDefinition? OutputItem(int portIndex)
	{
		if (Kind == BuildingKind.Crossing) return _crossingOutputs[portIndex];
		if (Kind == BuildingKind.Splitter && _sendingRoutes != 0) return null;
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

	// A blocked output retains its item. Return sale income for this tick.
	internal int Process()
	{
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
		if (!Definition.IsTransport && !receiver.Definition.IsTransport && Kind != BuildingKind.Warehouse && receiver.Kind != BuildingKind.Warehouse && Kind != BuildingKind.Buyer)
			return -1;
		var input = receiver.InputPorts[inputPortIndex];
		var requiredOutput = input.Opposite;
		for (int i = 0; i < OutputPorts.Count; i++)
		{
			if (OutputPorts[i] == requiredOutput && OutputItem(i) is ItemDefinition item && receiver.CanAccept(item)) return i;
		}
		return -1;
	}

	internal void DeliverTo(int outputPortIndex, PlacedBuilding receiver, int inputPortIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(outputPortIndex);
		if (Kind == BuildingKind.Warehouse) DecrementStock(_warehouseOccupancy!, item.Id);
		else if (Kind == BuildingKind.Crossing) _crossingOutputs[outputPortIndex] = null;
		else if (!Definition.ProcessingLevel.HasValue) _output.Clear();
		receiver.ReleaseInput(inputPortIndex);
		if (receiver.Kind == BuildingKind.Belt)
		{
			receiver._beltInputs[inputPortIndex] = item;
			receiver.NextInputPort = (inputPortIndex + 1) % receiver.InputPorts.Count;
		}
		else if (receiver.Kind == BuildingKind.Crossing)
			receiver._crossingInputs[inputPortIndex] = item;
		else
		{
			receiver._input.Add(item);
			receiver.StartProcessingIfReady();
		}
		if (Definition.SourceItemId != null) RemainingStock--;
	}


}
