#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal readonly record struct BufferSlot(ItemDefinition? Item, int Count, int Reserved = 0)
{
	internal BufferSlot WithCounts(int count, int reserved) => count + reserved == 0 ? default : new(Item, count, reserved);
}

public sealed class PlacedBuilding
{
	internal const int WarehouseTypeLimit = 10;
	internal const int WarehouseStackLimit = 50;
	internal const int MachineInputCapacity = 10;
	internal const int MachineOutputCapacity = 1;
	internal const int WarehouseBufferSlots = 4;
	internal const int WarehouseInputCapacity = 50;
	internal const int WarehouseOutputCapacity = 1;
	private const int BlockedSlot = -1;
	private const int NoAdmittedSlot = -2;
	private readonly BufferSlot[] _inputSlots;
	private readonly BufferSlot[] _outputSlots;
	private int _processingSlot;
	private readonly List<ItemDefinition> _input;
	private readonly bool[] _reservedInputs;
	private readonly ItemDefinition?[] _beltInputs = new ItemDefinition?[3];
	private readonly ItemDefinition?[] _crossingInputs;
	private readonly ItemDefinition?[] _crossingOutputs;
	private int _sendingRoutes;
	private int? _priorityOutputPort;
	private readonly List<ItemDefinition> _output = new(1);
	private readonly Dictionary<string, int> _inventory = new(StringComparer.Ordinal);
	// Staged and in-flight outputs still reserve space in storage so they can be returned.
	private readonly Dictionary<string, int>? _warehouseOccupancy;
	private readonly Dictionary<string, int>? _nextOutputByItem;
	private readonly string?[] _outputFilters;
	private bool _legacyWarehousePorts;
	internal const int ResourceBoxCapacity = 10;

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
	public int ResearchProgress { get; private set; }
	public IReadOnlyList<BuildingPort> InputPorts { get; }
	public IReadOnlyList<BuildingPort> OutputPorts { get; }
	public IReadOnlyList<ItemDefinition> InputBuffer { get; }
	public IReadOnlyList<ItemDefinition> OutputBuffer { get; }
	internal IReadOnlyList<BufferSlot> InputSlots { get; }
	internal IReadOnlyList<BufferSlot> OutputSlots { get; }
	internal ItemDefinition? ProcessingInput => FindProcessingInputSlot(requireOutputSpace: false) is >= 0 and var index ? _inputSlots[index].Item : null;
	internal int OutputCount => _outputSlots.Length == 0 ? _output.Count : CountBuffered(_outputSlots);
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
		if (_outputSlots[portIndex].Count != 0 && _outputSlots[portIndex].Item!.Id != itemId)
			ReturnStagedWarehouseOutput(portIndex);
		_outputFilters[portIndex] = itemId;
	}
	public int InputCount => Kind switch
	{
		BuildingKind.Belt => CountOccupied(_beltInputs),
		BuildingKind.Crossing => CountOccupied(_crossingInputs),
		_ => _inputSlots.Length == 0 ? _input.Count : CountBuffered(_inputSlots),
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
		if (Kind == BuildingKind.ResearchLab) return _inputSlots[0].Count == 0;
		return _inputSlots.Length != 0 || _input.Count == 0;
	}

	// Single-input buildings share a reservation across all candidate ports (e.g. belt merges).
	private int ReservationSlot(int port) => Definition.AllowsConcurrentInputs ? port : 0;

	internal void ReserveInput(int port, ItemDefinition item)
	{
		_reservedInputs[ReservationSlot(port)] = true;
		if (_inputSlots.Length == 0) return;
		ref var slot = ref _inputSlots[FindInputSlot(item, InputSlotCapacity)];
		slot = new(item, slot.Count, slot.Reserved + 1);
	}

	private void ReleaseInput(int port, ItemDefinition item, bool arrived)
	{
		_reservedInputs[ReservationSlot(port)] = false;
		if (_inputSlots.Length == 0) return;
		ref var slot = ref _inputSlots[FindInputSlot(item, int.MaxValue)];
		slot = slot.WithCounts(slot.Count + (arrived ? 1 : 0), slot.Reserved - 1);
	}

	internal void CancelInput(int port, ItemDefinition item) => ReleaseInput(port, item, arrived: false);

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
		int inputSlots = Kind == BuildingKind.Warehouse ? WarehouseBufferSlots : definition.InputBufferSlots.Count;
		int outputSlots = Kind == BuildingKind.Warehouse ? WarehouseBufferSlots : definition.OutputBufferSlots.Count;
		_input = new(inputSlots == 0 ? slots : 0);
		_inputSlots = inputSlots == 0 ? Array.Empty<BufferSlot>() : new BufferSlot[inputSlots];
		_outputSlots = outputSlots == 0 ? Array.Empty<BufferSlot>() : new BufferSlot[outputSlots];
		InputSlots = inputSlots == 0 ? _inputSlots : Array.AsReadOnly(_inputSlots);
		OutputSlots = outputSlots == 0 ? _outputSlots : Array.AsReadOnly(_outputSlots);
		_outputFilters = Kind == BuildingKind.Warehouse ? new string?[WarehouseBufferSlots] : Array.Empty<string?>();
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
			result[i] = Kind == BuildingKind.Warehouse ? new(Cell, localPorts[i].Facing) : localPorts[i].InWorld(Cell, Definition.Size, Rotation, Mirrored);
		return Array.AsReadOnly(result);
	}
	private static int CountOccupied(ItemDefinition?[] slots)
	{
		int count = 0;
		for (int i = 0; i < slots.Length; i++)
			if (slots[i] != null) count++;
		return count;
	}

	private static int CountBuffered(BufferSlot[] slots)
	{
		int count = 0;
		foreach (var slot in slots) count += slot.Count;
		return count;
	}

	internal int InputSlotCapacity => Kind switch
	{
		BuildingKind.Warehouse => WarehouseInputCapacity,
		BuildingKind.ResearchLab => 1,
		_ => MachineInputCapacity,
	};

	private int FindInputSlot(ItemDefinition item, int capacity) =>
		FindSlot(_inputSlots, item, capacity, Definition.InputBufferSlots);

	private int FindOutputSlot(ItemDefinition item, int capacity, bool includeReservations = true) =>
		FindSlot(_outputSlots, item, capacity, Definition.OutputBufferSlots, includeReservations);

	// A type owns at most one slot, including while a transfer has reserved the empty stack.
	private static int FindSlot(BufferSlot[] slots, ItemDefinition item, int capacity,
		IReadOnlyList<BufferSlotDefinition>? definitions = null, bool includeReservations = true)
	{
		int empty = BlockedSlot;
		bool admitted = false;
		for (int i = 0; i < slots.Length; i++)
		{
			if (definitions is { Count: > 0 } && !definitions[i].Accepts(item.Id)) continue;
			admitted = true;
			var slot = slots[i];
			if (slot.Item?.Id == item.Id)
				return slot.Count + (includeReservations ? slot.Reserved : 0) < capacity ? i : BlockedSlot;
			if ((slot.Item == null || (!includeReservations && slot.Count == 0)) && empty < 0) empty = i;
		}
		return admitted ? empty : NoAdmittedSlot;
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

	// Restoring a previously admitted shipment must not recheck the current research value.
	internal bool CanBufferProcessingInput(ItemDefinition item) =>
		Definition.CanProcess(item) && FindInputSlot(item, InputSlotCapacity) >= 0;

	internal bool CanAccept(ItemDefinition item) => Definition.ProcessingLevel.HasValue
		? CanBufferProcessingInput(item) && (Kind != BuildingKind.ResearchLab || ResearchManager.Instance.GetResearchValue(item) > 0)
		: ItemManager.Instance.TryGetInfo(item.Id, out _) &&
			(_inputSlots.Length == 0 || FindInputSlot(item, InputSlotCapacity) >= 0);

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

	private ItemDefinition? OutputItem(int portIndex, PlacedBuilding receiver)
	{
		if (Kind == BuildingKind.Warehouse)
		{
			if (_outputFilters[portIndex] is not string filter || !HasWarehouseStock(filter)) return null;
			var item = ItemManager.Instance.GetInfo(filter);
			return receiver.CanAccept(item) ? item : null;
		}
		if (Definition.ProcessingLevel.HasValue)
		{
			foreach (var slot in _outputSlots)
				if (slot.Count > 0 && receiver.CanAccept(slot.Item!)) return slot.Item;
			return null;
		}
		var buffered = Kind switch
		{
			BuildingKind.Crossing => _crossingOutputs[portIndex],
			BuildingKind.Splitter when _sendingRoutes != 0 => null,
			_ => _output.Count != 0 ? _output[0] : null,
		};
		return buffered != null && receiver.CanAccept(buffered) ? buffered : null;
	}

	internal int NextWarehouseOutput(string itemId) => _nextOutputByItem!.GetValueOrDefault(itemId);

	internal void StageWarehouseOutput(int port)
	{
		if ((_sendingRoutes & (1 << port)) != 0 || _outputSlots[port].Count >= WarehouseOutputCapacity) return;
		if (_outputFilters[port] is not string id || !_inventory.ContainsKey(id)) return;
		DecrementStock(_inventory, id);
		_outputSlots[port] = new(ItemManager.Instance.GetInfo(id), 1);
	}

	private void ReturnStagedWarehouseOutput(int port)
	{
		var slot = _outputSlots[port];
		if (slot.Count == 0) return;
		var id = slot.Item!.Id;
		_inventory[id] = _inventory.GetValueOrDefault(id) + slot.Count;
		_outputSlots[port] = default;
	}

	private bool HasWarehouseStock(string id)
	{
		if (_inventory.ContainsKey(id)) return true;
		foreach (var slot in _outputSlots)
			if (slot.Item?.Id == id) return true;
		return false;
	}

	internal void StageRequestedWarehouseOutput(int port, string id)
	{
		if (_outputSlots[port].Count != 0) return;
		if (!_inventory.ContainsKey(id))
		{
			// An idle port must not lock up the last item when a sibling has downstream demand.
			for (int i = 0; i < _outputSlots.Length; i++)
			{
				if (_outputSlots[i].Item?.Id != id) continue;
				ReturnStagedWarehouseOutput(i);
				break;
			}
		}
		StageWarehouseOutput(port);
	}

	internal ItemDefinition BeginDelivery(int portIndex, PlacedBuilding receiver)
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
			var item = _outputSlots[portIndex].Item!;
			_outputSlots[portIndex] = default;
			_sendingRoutes |= 1 << portIndex;
			_nextOutputByItem![item.Id] = (portIndex + 1) % OutputPorts.Count;
			return item;
		}
		if (Definition.ProcessingLevel.HasValue)
		{
			var item = OutputItem(portIndex, receiver)!;
			ref var slot = ref _outputSlots[FindOutputSlot(item, int.MaxValue)];
			slot = slot.WithCounts(slot.Count - 1, slot.Reserved + 1);
			StartProcessingIfReady();
			return item;
		}
		return _output[0];
	}

	private void EndTransportDelivery(int portIndex)
	{
		_sendingRoutes &= ~(1 << portIndex);
		IsProducing = _sendingRoutes != 0;
	}

	internal void CancelDelivery(int portIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(portIndex);
		if (Kind == BuildingKind.Warehouse)
		{
			_sendingRoutes &= ~(1 << portIndex);
			_inventory[item.Id] = _inventory.GetValueOrDefault(item.Id) + 1;
		}
		if (Definition.ProcessingLevel.HasValue) ReleaseMachineOutput(item, cancelled: true);
	}

	private void ReleaseMachineOutput(ItemDefinition item, bool cancelled)
	{
		ref var slot = ref _outputSlots[FindOutputSlot(item, int.MaxValue)];
		slot = slot.WithCounts(slot.Count + (cancelled ? 1 : 0), slot.Reserved - 1);
		StartProcessingIfReady();
	}

	private double ProcessingDurationFor(int machineLevel, int itemLevel) => (itemLevel - machineLevel) switch
	{
		<= 0 => Definition.BaseProcessingSeconds,
		1 => Definition.BaseProcessingSeconds * 1.25,
		2 => Definition.BaseProcessingSeconds * 3.0,
		_ => throw new ArgumentOutOfRangeException(nameof(itemLevel)),
	};

	private void StartProcessingIfReady()
	{
		if (Definition.ProcessingLevel is not int level || ProcessingDurationSeconds > 0) return;
		int slot = FindProcessingInputSlot(requireOutputSpace: true);
		if (slot < 0) return;
		_processingSlot = slot;
		int itemLevel = _inputSlots[slot].Item!.ProcessingDifficulty;
		ProcessingDurationSeconds = Kind == BuildingKind.ResearchLab
			? Definition.BaseProcessingSeconds * (1 << Math.Max(0, itemLevel - level))
			: ProcessingDurationFor(level, itemLevel);
		IsProducing = true;
	}

	private ItemDefinition ProductForInput(int slot) => ItemManager.Instance.GetInfo(Definition.ProductFor(_inputSlots[slot].Item!.Id));

	private bool HasProcessingOutputSpace(int inputSlot, bool includeReservations) => Kind == BuildingKind.ResearchLab ||
		FindOutputSlot(ProductForInput(inputSlot), MachineOutputCapacity, includeReservations) != BlockedSlot;

	private int FindProcessingInputSlot(bool requireOutputSpace)
	{
		if (ProcessingDurationSeconds > 0) return _processingSlot;
		for (int offset = 0; offset < _inputSlots.Length; offset++)
		{
			int slot = (_processingSlot + offset) % _inputSlots.Length;
			if (_inputSlots[slot].Count > 0 && Definition.CanProcess(_inputSlots[slot].Item!) &&
				(!requireOutputSpace || HasProcessingOutputSpace(slot, includeReservations: false)))
				return slot;
		}
		return -1;
	}

	internal bool CanFinishProcessing => ProcessingDurationSeconds > 0 &&
		HasProcessingOutputSpace(_processingSlot, includeReservations: true);

	private static void DecrementStock(Dictionary<string, int> stock, string id)
	{
		int count = stock[id] - 1;
		if (count == 0) stock.Remove(id);
		else stock[id] = count;
	}

	private void ProcessWarehouse()
	{
		var occupancy = _warehouseOccupancy!;
		for (int i = 0; i < _inputSlots.Length; i++)
		{
			ref var slot = ref _inputSlots[i];
			if (slot.Count == 0) continue;
			var id = slot.Item!.Id;
			int occupied = occupancy.GetValueOrDefault(id);
			if (occupied == 0 && occupancy.Count >= WarehouseTypeLimit) continue;
			int move = Math.Min(slot.Count, WarehouseStackLimit - occupied);
			if (move <= 0) continue;
			occupancy[id] = occupied + move;
			_inventory[id] = _inventory.GetValueOrDefault(id) + move;
			slot = slot.WithCounts(slot.Count - move, slot.Reserved);
		}
	}

	// Keep the current ingredient in its slot until conversion commits.
	internal bool AdvanceProcessing(double delta, out int researchPointsGained)
	{
		researchPointsGained = 0;
		if (ProcessingDurationSeconds == 0) return false;
		ProcessingElapsedSeconds = Math.Min(ProcessingElapsedSeconds + delta, ProcessingDurationSeconds);
		if (ProcessingDurationSeconds - ProcessingElapsedSeconds > 1e-9) return false;
		ref var input = ref _inputSlots[_processingSlot];
		if (Kind == BuildingKind.ResearchLab)
		{
			ResearchProgress += ResearchManager.Instance.ConsumeForResearch(input.Item!.Id);
			researchPointsGained = ResearchProgress / 100;
			ResearchProgress %= 100;
		}
		else
		{
			var product = ProductForInput(_processingSlot);
			int output = FindOutputSlot(product, MachineOutputCapacity);
			if (output == BlockedSlot) return false;
			// No slot admits this product: finish the recipe without buffering it.
			if (output >= 0) _outputSlots[output] = new(product, _outputSlots[output].Count + 1);
		}
		input = input.WithCounts(input.Count - 1, input.Reserved);
		_processingSlot = (_processingSlot + 1) % _inputSlots.Length;
		ProcessingElapsedSeconds = ProcessingDurationSeconds = 0;
		IsProducing = false;
		StartProcessingIfReady();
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
			if (OutputPorts[i] == requiredOutput && OutputItem(i, receiver) != null) return i;
		}
		return -1;
	}

	internal void DeliverTo(int outputPortIndex, PlacedBuilding receiver, int inputPortIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(outputPortIndex);
		if (Kind == BuildingKind.Warehouse)
		{
			_sendingRoutes &= ~(1 << outputPortIndex);
			DecrementStock(_warehouseOccupancy!, item.Id);
		}
		else if (Kind == BuildingKind.Crossing) _crossingOutputs[outputPortIndex] = null;
		else if (Definition.ProcessingLevel.HasValue) ReleaseMachineOutput(item, cancelled: false);
		else _output.Clear();
		receiver.ReleaseInput(inputPortIndex, item, arrived: true);
		if (receiver.Kind == BuildingKind.Belt)
		{
			receiver._beltInputs[inputPortIndex] = item;
			receiver.NextInputPort = (inputPortIndex + 1) % receiver.InputPorts.Count;
		}
		else if (receiver.Kind == BuildingKind.Crossing)
			receiver._crossingInputs[inputPortIndex] = item;
		else if (receiver._inputSlots.Length == 0) receiver._input.Add(item);
		else receiver.StartProcessingIfReady();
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
			ResearchProgress = ResearchProgress,
			InputBuffer = _input.ConvertAll(item => item.Serialize()),
			OutputBuffer = _output.ConvertAll(item => item.Serialize()),
			BeltInputs = SerializeSlotArray(_beltInputs),
			CrossingInputs = SerializeSlotArray(_crossingInputs),
			CrossingOutputs = SerializeSlotArray(_crossingOutputs),
			InputSlots = SerializeBufferSlots(_inputSlots),
			OutputSlots = SerializeBufferSlots(_outputSlots),
			ProcessingSlot = _processingSlot,
			PriorityOutputPort = _priorityOutputPort,
			NextInputPort = NextInputPort,
			NextSplitterOutputPort = NextSplitterOutputPort,
			Inventory = new Dictionary<string, int>(_inventory, StringComparer.Ordinal),
			NextOutputByItem = _nextOutputByItem != null ? new Dictionary<string, int>(_nextOutputByItem, StringComparer.Ordinal) : null,
			OutputFilters = (string?[])_outputFilters.Clone(),
			PurchaseItemId = PurchaseItemId
		};
		return data;
	}

	public static PlacedBuilding Deserialize(BuildingSaveData data)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		var definition = BuildingCatalog.Get(data.Kind, data.Variant);
		var building = new PlacedBuilding(definition, new Vector2I(data.CellX, data.CellY), data.Rotation, data.Mirrored)
		{
			RemainingStock = Math.Max(0, data.RemainingStock),
			ProcessingElapsedSeconds = Math.Max(0.0, data.ProcessingElapsedSeconds),
			ProcessingDurationSeconds = Math.Max(0.0, data.ProcessingDurationSeconds),
			IsProducing = data.IsProducing,
			_legacyWarehousePorts = data.Kind == BuildingKind.Warehouse && data.OutputSlots == null,
			ResearchProgress = Math.Clamp(data.ResearchProgress, 0, 99),
			_priorityOutputPort = data.Kind == BuildingKind.Splitter ? data.PriorityOutputPort : null,
			NextInputPort = definition.InputPorts.Count > 0 ? Math.Clamp(data.NextInputPort, 0, definition.InputPorts.Count - 1) : 0,
			NextSplitterOutputPort = definition.OutputPorts.Count > 0 ? Math.Clamp(data.NextSplitterOutputPort, 0, definition.OutputPorts.Count - 1) : 0,
			PurchaseItemId = data.PurchaseItemId is string purchaseId && ItemManager.Instance.TryGetInfo(purchaseId, out _) ? purchaseId : null
		};

		if (definition.ProcessingLevel.HasValue)
		{
			int activeSlot = RestoreMachineBuffer(data.InputSlots, data.InputBuffer, building._inputSlots,
				definition.InputBufferSlots, building.InputSlotCapacity, building.ProcessingDurationSeconds > 0 ? data.ProcessingSlot : -1);
			RestoreMachineBuffer(data.OutputSlots, data.OutputBuffer, building._outputSlots, definition.OutputBufferSlots, MachineOutputCapacity);
			building._processingSlot = activeSlot >= 0 ? activeSlot : Math.Clamp(data.ProcessingSlot, 0, Math.Max(0, building._inputSlots.Length - 1));
			if (activeSlot < 0 || !definition.CanProcess(building._inputSlots[activeSlot].Item!))
				building.ProcessingElapsedSeconds = building.ProcessingDurationSeconds = 0;
		}
		else
		{
			RestoreBuffer(data.InputSlots, building._inputSlots, building._legacyWarehousePorts ? null : data.InputBuffer, building._input);
			RestoreBuffer(data.OutputSlots, building._outputSlots, data.OutputBuffer, building._output);
			building.ProcessingElapsedSeconds = building.ProcessingDurationSeconds = 0;
		}

		DeserializeSlotArray(data.BeltInputs, building._beltInputs);
		DeserializeSlotArray(data.CrossingInputs, building._crossingInputs);
		DeserializeSlotArray(data.CrossingOutputs, building._crossingOutputs);

		if (data.Inventory != null)
		{
			foreach (var (id, count) in data.Inventory)
				if (count > 0 && ItemManager.Instance.TryGetInfo(id, out _))
					building._inventory[id] = count;
		}

		// V1 arrivals already reserved main storage and could span more than four item types.
		if (building._legacyWarehousePorts && data.InputBuffer != null)
			foreach (var saved in data.InputBuffer)
				if (ItemDefinition.DeserializeOrNull(saved) is { } item)
					building._inventory[item.Id] = building._inventory.GetValueOrDefault(item.Id) + 1;

		if (building._warehouseOccupancy != null)
		{
			foreach (var (id, count) in building._inventory) building._warehouseOccupancy[id] = count;
			foreach (var slot in building._outputSlots)
				if (slot.Count > 0)
				{
					var id = slot.Item!.Id;
					building._warehouseOccupancy[id] = building._warehouseOccupancy.GetValueOrDefault(id) + slot.Count;
				}
		}

		if (building._nextOutputByItem != null && data.NextOutputByItem != null)
		{
			foreach (var (id, nextPort) in data.NextOutputByItem)
				if (ItemManager.Instance.TryGetInfo(id, out _))
				{
					int port = Math.Clamp(nextPort, 0, WarehouseBufferSlots - 1);
					building._nextOutputByItem[id] = building._legacyWarehousePorts
						? (building.RestorePortIndex((port + WarehouseBufferSlots - 1) % WarehouseBufferSlots) + 1) % WarehouseBufferSlots
						: port;
				}
		}

		if (data.OutputFilters != null)
		{
			int len = Math.Min(data.OutputFilters.Length, building._outputFilters.Length);
			for (int i = 0; i < len; i++)
			{
				string? filterId = data.OutputFilters[i];
				if (filterId != null && ItemManager.Instance.TryGetInfo(filterId, out _))
					building.SetOutputFilter(building.RestorePortIndex(i), filterId);
			}
		}

		return building;
	}

	internal int RestorePortIndex(int port)
	{
		if (!_legacyWarehousePorts) return port;
		// Old saves numbered local ports left, up, right, down, then transformed them.
		var localPort = Definition.OutputPorts[(port + WarehouseBufferSlots - 1) % WarehouseBufferSlots];
		return BuildingCatalog.WarehouseDirectionIndex(localPort.InWorld(Cell, Definition.Size, Rotation, Mirrored).Facing);
	}

	internal bool RestoreOutgoingDelivery(int port, ItemDefinition item)
	{
		if (Definition.IsTransport || Kind == BuildingKind.Warehouse) _sendingRoutes |= 1 << port;
		if (Kind == BuildingKind.Warehouse)
			_warehouseOccupancy![item.Id] = _warehouseOccupancy.GetValueOrDefault(item.Id) + 1;
		if (Definition.ProcessingLevel.HasValue)
		{
			int index = FindOutputSlot(item, MachineOutputCapacity);
			if (index < 0) return false;
			ref var slot = ref _outputSlots[index];
			slot = new(item, slot.Count, slot.Reserved + 1);
		}
		return true;
	}

	internal void FinishRestoring()
	{
		_legacyWarehousePorts = false;
		if (Definition.IsTransport) IsProducing = _sendingRoutes != 0;
		if (Definition.ProcessingLevel.HasValue)
		{
			IsProducing = ProcessingDurationSeconds > 0;
			StartProcessingIfReady();
		}
	}

	private static BufferSlotSaveData?[]? SerializeBufferSlots(BufferSlot[] slots)
	{
		if (slots.Length == 0) return null;
		var result = new BufferSlotSaveData?[slots.Length];
		for (int i = 0; i < slots.Length; i++)
			if (slots[i].Item is { } item) result[i] = new() { ItemId = item.Id, Count = slots[i].Count };
		return result;
	}

	// Slots may have moved or merged. Give the active ingredient first claim on its new slot.
	private static int RestoreMachineBuffer(BufferSlotSaveData?[]? savedSlots, List<ItemSaveData>? oldBuffer,
		BufferSlot[] slots, IReadOnlyList<BufferSlotDefinition> definitions, int capacity, int activeSavedSlot = -1)
	{
		int activeSlot = -1;
		int count = savedSlots?.Length ?? oldBuffer?.Count ?? 0;
		int first = (uint)activeSavedSlot < (uint)count ? activeSavedSlot : 0;
		for (int offset = 0; offset < count; offset++)
		{
			int i = offset == 0 ? first : offset <= first ? offset - 1 : offset;
			string? id = savedSlots == null ? oldBuffer![i]?.Id : savedSlots[i]?.ItemId;
			int amount = savedSlots == null ? 1 : savedSlots[i]?.Count ?? 0;
			// In-flight deliveries restore their own reservations after the buildings are loaded.
			if (amount <= 0 || id == null || !ItemManager.Instance.TryGetInfo(id, out var item)) continue;
			int index = FindSlot(slots, item!, capacity, definitions);
			if (index < 0) continue;
			slots[index] = new(item, slots[index].Count + Math.Min(amount, capacity - slots[index].Count));
			if (i == activeSavedSlot) activeSlot = index;
		}
		return activeSlot;
	}

	private static void RestoreBuffer(BufferSlotSaveData?[]? savedSlots, BufferSlot[] slots, List<ItemSaveData>? oldBuffer, List<ItemDefinition> buffer)
	{
		if (savedSlots != null)
		{
			for (int i = 0; i < Math.Min(savedSlots.Length, slots.Length); i++)
				if (savedSlots[i] is { Count: >= 0 } saved && ItemManager.Instance.TryGetInfo(saved.ItemId, out var item))
					slots[i] = new(item, saved.Count);
			return;
		}
		if (oldBuffer == null) return;
		foreach (var saved in oldBuffer)
		{
			var item = ItemDefinition.DeserializeOrNull(saved);
			if (item == null) continue;
			if (slots.Length == 0) buffer.Add(item);
			else
			{
				ref var slot = ref slots[FindSlot(slots, item, int.MaxValue)];
				slot = new(item, slot.Count + 1);
			}
		}
	}

	private static ItemSaveData?[] SerializeSlotArray(ItemDefinition?[] slots)
	{
		if (slots.Length == 0) return Array.Empty<ItemSaveData?>();
		var result = new ItemSaveData?[slots.Length];
		for (int i = 0; i < slots.Length; i++)
			result[i] = slots[i]?.Serialize();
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
