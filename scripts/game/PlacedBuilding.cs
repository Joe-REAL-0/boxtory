#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal readonly record struct BufferSlot(ItemDefinition? Item, int Count = 0, int Reserved = 0, int Occupied = 0)
{
	internal BufferSlot WithCounts(int count, int reserved) => count + reserved == 0 ? default : new(Item, count, reserved);
}

internal enum StockArea { Input, Output, Inventory }

internal readonly record struct StockLocation(PlacedBuilding Owner, PlacedBuilding Device, StockArea Area, int Index);

public sealed class PlacedBuilding
{
	internal const int WarehouseTypeLimit = 10;
	internal const int WarehouseStackLimit = 50;
	internal const int MachineInputCapacity = 10;
	internal const int MachineOutputCapacity = 1;
	internal const int WarehouseBufferSlots = 4;
	internal const int WarehouseInputCapacity = 50;
	internal const int WarehouseOutputCapacity = 1;
	private readonly BufferSlot[] _warehouseInputs;
	private readonly BufferSlot[] _warehouseOutputs;
	private bool _legacyWarehousePorts;
	private readonly List<ItemDefinition> _input;
	private readonly ItemDefinition?[] _reservedInputs;
	private int _reservedInputCount;
	private readonly ItemDefinition?[] _beltInputs = new ItemDefinition?[3];
	private readonly ItemDefinition?[] _crossingInputs;
	private readonly ItemDefinition?[] _crossingOutputs;
	private int _sendingRoutes;
	private int? _priorityOutputPort;
	private readonly List<ItemDefinition> _output = new(1);
	private readonly Dictionary<string, int> _inventory = new(StringComparer.Ordinal);
	// Staged and in-flight outputs still occupy storage until delivered.
	private readonly Dictionary<string, int>? _warehouseOccupancy;
	private readonly Dictionary<string, int>? _nextOutputByItem;
	private readonly string?[] _outputFilters;
	internal const int ResourceBoxCapacity = 10;
	private BoxBlueprint? _blueprint;
	private readonly ProcessingStage? _machine;
	private readonly ProcessingCore[] _nativeCores = Array.Empty<ProcessingCore>();
	private BoxRuntime? _box;

	public BuildingDefinition Definition { get; }
	public string? BlueprintId => _blueprint?.Id;
	public BoxBlueprint? Blueprint => _blueprint;
	public CompiledBoxData? CompiledBox => _box?.Definition ?? _blueprint?.Compiled;
	internal ProcessingStage? Machine => _machine;
	internal ReadOnlySpan<ProcessingCore> ProcessingCores => _box?.Cores ?? _nativeCores;
	internal BoxRuntime? Box => _box;

	internal bool BlueprintLocked { get; private set; }

	internal BoxRuntime? PrepareBlueprint(BoxBlueprint? blueprint, bool researchLocked)
	{
		if (!Definition.IsBox || researchLocked || blueprint?.Level != Definition.BoxLevel ||
			blueprint.Compiled is not { Version: CompiledBoxData.CurrentVersion } compiled ||
			!HasValidPorts(compiled.ActiveInputPorts, InputPorts.Count, compiled.ActiveOutputPorts, OutputPorts.Count))
			return null;
		return _blueprint?.Id == blueprint.Id && _box?.Definition.Revision == compiled.Revision
			? _box : new BoxRuntime(compiled);
	}

	internal void SetBlueprint(BoxBlueprint? blueprint, bool researchLocked, BoxRuntime? runtime)
	{
		_blueprint = blueprint;
		BlueprintLocked = blueprint != null && researchLocked;
		_box = runtime;
	}

	internal void RestoreBox(BoxRuntime runtime) => _box = runtime;

	private static bool HasValidPorts(List<int> inputs, int inputCount, List<int> outputs, int outputCount)
	{
		foreach (int port in inputs)
			if ((uint)port >= inputCount) return false;
		foreach (int port in outputs)
			if ((uint)port >= outputCount) return false;
		return inputs.Count != 0 || outputs.Count != 0;
	}

	public bool IsInputPortActive(int portIndex)
	{
		if (!Definition.IsBox) return (uint)portIndex < InputPorts.Count;
		return _box?.Definition.ActiveInputPorts.Contains(portIndex) == true;
	}

	public bool IsOutputPortActive(int portIndex)
	{
		if (!Definition.IsBox) return (uint)portIndex < OutputPorts.Count;
		return _box?.Definition.ActiveOutputPorts.Contains(portIndex) == true;
	}

	public BuildingKind Kind => Definition.Kind;
	public Vector2I Cell { get; }
	public int Rotation { get; }
	public bool Mirrored { get; }
	public Vector2I Size => Definition.RotatedSize(Rotation);
	public int RemainingStock => Definition.SourceItemId == null ? 0 : _input.Count + _output.Count;
	public double ProcessingElapsedSeconds => _machine?.FirstActive?.Elapsed ?? 0;
	public double ProcessingDurationSeconds => _machine?.FirstActive?.Duration ?? 0;
	private bool _isProducing;
	public bool IsProducing
	{
		get
		{
			if (_box is not { } box) return _machine?.IsProducing ?? _isProducing;
			foreach (var core in box.Cores)
				foreach (var (_, stage) in core.Stages)
					if (stage.IsProducing) return true;
			return false;
		}
	}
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

	internal int StoredItemValue
	{
		get
		{
			int value = 0;
			if (_box is { } box)
			{
				foreach (var device in box.Devices.Values) value += device.StoredItemValue;
				return value;
			}
			if (_machine is { } machine)
			{
				for (int i = 0; i < machine.InputSlotCount; i++) value += SlotValue(machine.GetInputSlot(i));
				for (int i = 0; i < machine.OutputSlotCount; i++) value += SlotValue(machine.GetOutputSlot(i));
				return value;
			}
			foreach (var item in _input) value += item.Value;
			foreach (var item in _output) value += item.Value;
			if (Kind == BuildingKind.Belt)
				foreach (var item in _beltInputs) value += item?.Value ?? 0;
			foreach (var item in _crossingInputs) value += item?.Value ?? 0;
			foreach (var item in _crossingOutputs) value += item?.Value ?? 0;
			foreach (var slot in _warehouseInputs) value += SlotValue(slot);
			foreach (var slot in _warehouseOutputs) value += SlotValue(slot);
			foreach (var (id, count) in _inventory) value += count * ItemManager.Instance.GetInfo(id).Value;
			return value;
		}
	}

	private static int SlotValue(BufferSlot slot) => slot.Count * (slot.Item?.Value ?? 0);
	private Recipe? _purchaseRecipe;
	public Recipe? PurchaseRecipe
	{
		get => _purchaseRecipe;
		set
		{
			if (value != null && (Kind != BuildingKind.Buyer || !RecipeManager.Instance.PurchaseRecipes.Contains(value)))
				throw new ArgumentException("A buyer can only select a purchase recipe.", nameof(value));
			_purchaseRecipe = value;
		}
	}
	public string? GetOutputFilter(int portIndex) => _outputFilters[portIndex];
	public void SetOutputFilter(int portIndex, string? itemId)
	{
		if (Kind != BuildingKind.Warehouse || portIndex < 0 || portIndex >= OutputPorts.Count)
			throw new ArgumentOutOfRangeException(nameof(portIndex));
		if (_warehouseOutputs[portIndex].Item is { } staged && staged.Id != itemId)
			ReturnStagedWarehouseOutput(portIndex);
		_outputFilters[portIndex] = itemId;
	}
	public int InputCount
	{
		get
		{
			if (_box is { } box)
			{
				int count = 0;
				foreach (var device in box.Devices.Values) count += device.InputCount;
				return count;
			}
			return _machine?.InputCount ?? (Kind switch
			{
				BuildingKind.Belt => CountOccupied(_beltInputs),
				BuildingKind.Crossing => CountOccupied(_crossingInputs),
				BuildingKind.Warehouse => CountBuffered(_warehouseInputs),
				_ => _input.Count,
			});
		}
	}

	internal int InputCapacity => Definition.SourceItemId != null ? ResourceBoxCapacity :
		Kind == BuildingKind.Warehouse ? WarehouseBufferSlots * WarehouseInputCapacity : _machine?.InputCapacity ?? 0;
	internal int OutputCapacity => Definition.SourceItemId != null ? 1 :
		Kind == BuildingKind.Warehouse ? WarehouseBufferSlots * WarehouseOutputCapacity : _machine?.OutputCapacity ?? 0;
	internal int OutputCount
	{
		get
		{
			if (_box is { } box)
			{
				int count = 0;
				foreach (var device in box.Devices.Values) count += device.OutputCount;
				return count;
			}
			return _machine?.OutputCount ?? (Kind == BuildingKind.Warehouse ? CountBuffered(_warehouseOutputs) : _output.Count);
		}
	}
	internal int InputSlotCount => Kind == BuildingKind.Warehouse ? _warehouseInputs.Length : Definition.InputBufferSlots.Count;
	internal int OutputSlotCount => Kind == BuildingKind.Warehouse ? _warehouseOutputs.Length : Definition.OutputBufferSlots.Count;

	internal BufferSlot GetInputSlot(int index) => Definition.SourceItemId != null ? SourceSlot(_input, index) :
		Kind == BuildingKind.Warehouse ? _warehouseInputs[index] : _machine!.GetInputSlot(index);

	internal BufferSlot GetOutputSlot(int index) => Definition.SourceItemId != null ? SourceSlot(_output, index) :
		Kind == BuildingKind.Warehouse ? _warehouseOutputs[index] : _machine!.GetOutputSlot(index);

	private static BufferSlot SourceSlot(List<ItemDefinition> buffer, int index) => index != 0
		? throw new ArgumentOutOfRangeException(nameof(index)) : buffer.Count == 0 ? default : new(buffer[0], buffer.Count);

	internal int AvailableForSale(StockArea area, int index, string itemId)
	{
		var slot = SaleSlot(area, index);
		return slot.Item?.Id == itemId ? Math.Max(0, slot.Count - (area == StockArea.Input ? slot.Occupied : 0)) : 0;
	}

	private BufferSlot SaleSlot(StockArea area, int index)
	{
		if (index < 0 || Definition.IsBox) return default;
		if (area == StockArea.Inventory)
		{
			var ids = ItemManager.Instance.ItemIds;
			return Kind == BuildingKind.Warehouse && index < ids.Count && _inventory.TryGetValue(ids[index], out int count)
				? new(ItemManager.Instance.GetInfo(ids[index]), count) : default;
		}
		if (area != StockArea.Input && area != StockArea.Output) return default;
		bool input = area == StockArea.Input;
		if (_machine is { } machine)
			return index < (input ? machine.InputSlotCount : machine.OutputSlotCount)
				? input ? machine.GetInputSlot(index) : machine.GetOutputSlot(index) : default;
		if (Kind == BuildingKind.Warehouse)
		{
			var slots = input ? _warehouseInputs : _warehouseOutputs;
			return index < slots.Length ? slots[index] : default;
		}
		if (Kind == BuildingKind.Crossing || input && Kind == BuildingKind.Belt)
		{
			var slots = Kind == BuildingKind.Belt ? _beltInputs : input ? _crossingInputs : _crossingOutputs;
			return index < slots.Length && slots[index] is { } item ? new(item, 1) : default;
		}
		return index == 0 ? SourceSlot(input ? _input : _output, index) : default;
	}

	internal void RemoveSoldStock(StockArea area, int index, string itemId, int quantity)
	{
		if (area == StockArea.Inventory)
		{
			DecrementStock(_inventory, itemId, quantity);
			DecrementStock(_warehouseOccupancy!, itemId, quantity);
			return;
		}
		bool input = area == StockArea.Input;
		if (_machine is { } machine)
		{
			machine.RemoveSoldStock(input, index, quantity);
			return;
		}
		if (Kind == BuildingKind.Warehouse)
		{
			var slots = input ? _warehouseInputs : _warehouseOutputs;
			slots[index] = slots[index].WithCounts(slots[index].Count - quantity, slots[index].Reserved);
			if (!input) DecrementStock(_warehouseOccupancy!, itemId, quantity);
			return;
		}
		if (Kind == BuildingKind.Crossing || input && Kind == BuildingKind.Belt)
		{
			var slots = Kind == BuildingKind.Belt ? _beltInputs : input ? _crossingInputs : _crossingOutputs;
			slots[index] = null;
			return;
		}
		var buffer = input ? _input : _output;
		buffer.RemoveRange(buffer.Count - quantity, quantity);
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
		_reservedInputs[ReservationSlot(port)] == null && TransportInputFree(port) && WaitingToSend(port);
	internal bool CanReceiveAt(int port)
	{
		if (Definition.IsBox || (uint)port >= InputPorts.Count || _reservedInputs[ReservationSlot(port)] != null) return false;
		if (Definition.IsTransport) return TransportInputFree(port) && !WaitingToSend(port);
		if (Kind == BuildingKind.Warehouse) return InputCount + _reservedInputCount < InputCapacity;
		if (_machine != null) return _machine.CanReceive;
		return InputCount + _reservedInputCount < _reservedInputs.Length;
	}

	// Single-input buildings share a reservation across all candidate ports (e.g. belt merges).
	private int ReservationSlot(int port) => Definition.AllowsConcurrentInputs ? port : 0;

	internal void ReserveInput(int port, ItemDefinition item)
	{
		_reservedInputs[ReservationSlot(port)] = item;
		_reservedInputCount++;
		if (Kind == BuildingKind.Warehouse)
		{
			ref var slot = ref _warehouseInputs[FindWarehouseInput(item)];
			slot = new(item, slot.Count, slot.Reserved + 1);
		}
		else _machine?.ReserveInput(item.Id);
	}

	private void ReleaseInput(int port, ItemDefinition item, bool arrived)
	{
		_reservedInputs[ReservationSlot(port)] = null;
		_reservedInputCount--;
		if (Kind == BuildingKind.Warehouse)
		{
			foreach (ref var slot in _warehouseInputs.AsSpan())
			{
				if (slot.Item?.Id != item.Id) continue;
				slot = slot.WithCounts(slot.Count + (arrived ? 1 : 0), slot.Reserved - 1);
				break;
			}
		}
		else _machine?.ReleaseInput(item.Id, arrived);
	}

	internal void CancelInput(int port, ItemDefinition item) => ReleaseInput(port, item, arrived: false);

	private int FindWarehouseInput(ItemDefinition item)
	{
		int empty = -1;
		for (int i = 0; i < _warehouseInputs.Length; i++)
		{
			var slot = _warehouseInputs[i];
			if (slot.Item?.Id == item.Id) return slot.Count + slot.Reserved < WarehouseInputCapacity ? i : -1;
			if (slot.Item == null && empty < 0) empty = i;
		}
		return empty;
	}

	internal PlacedBuilding(BuildingDefinition definition, Vector2I cell, int rotation, bool mirrored, bool insideBox = false)
		: this(definition, cell, rotation, mirrored, insideBox, preload: true) { }

	private PlacedBuilding(BuildingDefinition definition, Vector2I cell, int rotation, bool mirrored, bool insideBox, bool preload)
	{
		Definition = definition;
		Cell = cell;
		Rotation = rotation & 3;
		Mirrored = mirrored;
		InputPorts = ResolvePorts(definition.InputPorts);
		OutputPorts = ResolvePorts(definition.OutputPorts);
		int slots = definition.IsBox ? 0 : definition.AllowsConcurrentInputs ? InputPorts.Count : Math.Min(1, InputPorts.Count);
		_reservedInputs = slots == 0 ? Array.Empty<ItemDefinition?>() : new ItemDefinition?[slots];
		_input = new(definition.ProcessingLevel.HasValue || definition.IsBox || Kind == BuildingKind.Warehouse ? 0 : slots);
		if (preload)
			foreach (var item in definition.InitialItems)
				for (int i = 0; i < item.Amount; i++) _input.Add(ItemManager.Instance.Create(item.ResourceId));
		_warehouseInputs = Kind == BuildingKind.Warehouse ? new BufferSlot[WarehouseBufferSlots] : Array.Empty<BufferSlot>();
		_warehouseOutputs = Kind == BuildingKind.Warehouse ? new BufferSlot[WarehouseBufferSlots] : Array.Empty<BufferSlot>();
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
		if (definition.ProcessingLevel.HasValue)
		{
			_machine = new ProcessingStage(definition);
			if (!insideBox) _nativeCores = [ProcessingCore.Native(_machine, InputPorts.Count, OutputPorts.Count)];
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

	private static int CountBuffered(BufferSlot[] slots)
	{
		int count = 0;
		foreach (var slot in slots) count += slot.Count;
		return count;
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

	internal bool CanAcceptAt(int inputPort, ItemDefinition item)
	{
		if (Definition.IsBox || (uint)inputPort >= InputPorts.Count) return false;
		if (Kind == BuildingKind.Warehouse) return FindWarehouseInput(item) >= 0;
		return _machine?.CanAccept(item.Id) ?? Definition.Accepts(item);
	}

	internal bool TryPurchase(int balance, out int cost)
	{
		cost = 0;
		if (PurchaseRecipe is not { } recipe || _output.Count != 0) return false;
		int price = recipe.Inputs[0].Amount;
		if (balance < price) return false;
		_output.Add(ItemManager.Instance.Create(recipe.Outputs[0].ResourceId));
		cost = price;
		_isProducing = true;
		return true;
	}

	private ItemDefinition? OutputItem(int portIndex)
	{
		if (Kind == BuildingKind.Crossing) return _crossingOutputs[portIndex];
		if (Kind == BuildingKind.Splitter && _sendingRoutes != 0) return null;
		if (Kind != BuildingKind.Warehouse) return _output.Count != 0 ? _output[0] : null;
		if ((_sendingRoutes & (1 << portIndex)) != 0 || _outputFilters[portIndex] is not string filter) return null;
		if (_inventory.ContainsKey(filter)) return ItemManager.Instance.GetInfo(filter);
		foreach (var slot in _warehouseOutputs)
			if (slot.Item?.Id == filter) return slot.Item;
		return null;
	}

	internal int NextWarehouseOutput(string itemId) => _nextOutputByItem!.GetValueOrDefault(itemId);

	internal void StageWarehouseOutput(int port)
	{
		if ((_sendingRoutes & (1 << port)) != 0 || _warehouseOutputs[port].Count != 0) return;
		if (_outputFilters[port] is not string id || !_inventory.ContainsKey(id)) return;
		DecrementStock(_inventory, id);
		_warehouseOutputs[port] = new(ItemManager.Instance.GetInfo(id), 1);
	}

	private void ReturnStagedWarehouseOutput(int port)
	{
		var slot = _warehouseOutputs[port];
		if (slot.Item is not { } item) return;
		_inventory[item.Id] = _inventory.GetValueOrDefault(item.Id) + slot.Count;
		_warehouseOutputs[port] = default;
	}

	private void StageRequestedWarehouseOutput(int port)
	{
		if (_warehouseOutputs[port].Count != 0) return;
		string id = _outputFilters[port]!;
		if (!_inventory.ContainsKey(id))
		{
			// A port without downstream demand cannot hold the last item of this type.
			for (int i = 0; i < _warehouseOutputs.Length; i++)
			{
				if (_warehouseOutputs[i].Item?.Id != id) continue;
				ReturnStagedWarehouseOutput(i);
				break;
			}
		}
		StageWarehouseOutput(port);
	}

	internal ItemDefinition BeginDelivery(int portIndex, ItemDefinition item)
	{
		if (Definition.IsTransport)
		{
			_sendingRoutes |= 1 << portIndex;
			_isProducing = true;
			if (Kind == BuildingKind.Crossing) return item;
			if (Kind == BuildingKind.Splitter && portIndex != PriorityOutputPort)
				NextSplitterOutputPort = (portIndex + 1) % OutputPorts.Count;
		}
		if (_machine != null)
		{
			_machine.TakeOutput(item.Id);
			return ItemManager.Instance.Create(item.Id);
		}
		if (Kind == BuildingKind.Warehouse)
		{
			StageRequestedWarehouseOutput(portIndex);
			item = _warehouseOutputs[portIndex].Item!;
			_warehouseOutputs[portIndex] = default;
			_sendingRoutes |= 1 << portIndex;
			_nextOutputByItem![item.Id] = (portIndex + 1) % OutputPorts.Count;
			return ItemManager.Instance.Create(item.Id);
		}
		return item;
	}

	private void EndTransportDelivery(int portIndex)
	{
		_sendingRoutes &= ~(1 << portIndex);
		_isProducing = _sendingRoutes != 0;
	}

	internal void CancelDelivery(int portIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(portIndex);
		_machine?.ReturnOutput(item.Id);
		if (Kind == BuildingKind.Warehouse)
		{
			_sendingRoutes &= ~(1 << portIndex);
			_inventory[item.Id] = _inventory.GetValueOrDefault(item.Id) + 1;
		}
	}

	private static void DecrementStock(Dictionary<string, int> stock, string id, int quantity = 1)
	{
		int count = stock[id] - quantity;
		if (count == 0) stock.Remove(id);
		else stock[id] = count;
	}

	private void ProcessWarehouse()
	{
		var occupancy = _warehouseOccupancy!;
		foreach (ref var slot in _warehouseInputs.AsSpan())
		{
			if (slot.Count == 0) continue;
			string id = slot.Item!.Id;
			int occupied = occupancy.GetValueOrDefault(id);
			if (occupied == 0 && occupancy.Count >= WarehouseTypeLimit) continue;
			int moved = Math.Min(slot.Count, WarehouseStackLimit - occupied);
			if (moved <= 0) continue;
			occupancy[id] = occupied + moved;
			_inventory[id] = _inventory.GetValueOrDefault(id) + moved;
			slot = slot.WithCounts(slot.Count - moved, slot.Reserved);
		}
	}

	internal ItemDefinition? DisplayInput()
	{
		return _machine?.DisplayInput() ?? (_input.Count == 0 ? null : _input[0]);
	}

	internal ItemDefinition? DisplayOutput()
	{
		if (_machine is { } machine)
			for (int i = 0; i < machine.OutputSlotCount; i++)
				if (machine.GetBufferedOutput(i) is { } item) return item;
		return _output.Count == 0 ? null : _output[0];
	}

	// A blocked output retains its item. Return sale income for this tick.
	internal int Process()
	{
		if (_machine != null || Definition.IsBox || Definition.IsTransport) return 0;
		_isProducing = false;
		if (Kind == BuildingKind.Warehouse)
		{
			ProcessWarehouse();
			return 0;
		}
		if (Kind == BuildingKind.Buyer) return 0;
		if (_output.Count != 0) return 0;
		if (Definition.SourceItemId != null)
		{
			if (_input.Count == 0) return 0;
			int last = _input.Count - 1;
			_output.Add(_input[last]);
			_input.RemoveAt(last);
			_isProducing = true;
			return 0;
		}
		if (_input.Count == 0) return 0;
		var item = _input[0];
		_input.Clear();
		return RecipeManager.Instance.GetInfo(RecipeManager.SaleId(item.Id)).Outputs[0].Amount;
	}

	internal ItemDefinition? GetDispatchItem(int outputPort, PlacedBuilding receiver, int inputPort, List<string>? edgeResources)
	{
		if (Definition.IsBox || (uint)outputPort >= OutputPorts.Count) return null;
		if (_machine is { } machine)
		{
			for (int i = 0; i < machine.OutputSlotCount; i++)
				if (machine.GetBufferedOutput(i) is { } product && Eligible(product)) return product;
			return null;
		}
		return OutputItem(outputPort) is { } item && Eligible(item) ? item : null;

		bool Eligible(ItemDefinition item) =>
			(edgeResources == null || edgeResources.Contains(item.Id)) && receiver.CanAcceptAt(inputPort, item);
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
		else if (_machine != null) _machine.CompleteOutput(item.Id);
		else _output.Clear();
		receiver.ReleaseInput(inputPortIndex, item, arrived: true);
		if (receiver.Kind == BuildingKind.Belt)
		{
			receiver._beltInputs[inputPortIndex] = item;
			receiver.NextInputPort = (inputPortIndex + 1) % receiver.InputPorts.Count;
		}
		else if (receiver.Kind == BuildingKind.Crossing)
			receiver._crossingInputs[inputPortIndex] = item;
		else if (receiver._machine == null && receiver.Kind != BuildingKind.Warehouse)
			receiver._input.Add(item);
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
			IsProducing = _isProducing,
			InputBuffer = _input.ConvertAll(item => item.Serialize()),
			OutputBuffer = _output.ConvertAll(item => item.Serialize()),
			BeltInputs = SerializeSlotArray(_beltInputs),
			CrossingInputs = SerializeSlotArray(_crossingInputs),
			CrossingOutputs = SerializeSlotArray(_crossingOutputs),
			InputSlots = SerializeWarehouseSlots(_warehouseInputs),
			OutputSlots = SerializeWarehouseSlots(_warehouseOutputs),
			PriorityOutputPort = _priorityOutputPort,
			NextInputPort = NextInputPort,
			NextSplitterOutputPort = NextSplitterOutputPort,
			Inventory = new Dictionary<string, int>(_inventory, StringComparer.Ordinal),
			NextOutputByItem = _nextOutputByItem != null ? new Dictionary<string, int>(_nextOutputByItem, StringComparer.Ordinal) : null,
			OutputFilters = (string?[])_outputFilters.Clone(),
			PurchaseItemId = PurchaseRecipe?.Outputs[0].ResourceId,
			BlueprintId = _blueprint?.Id,
			Processing = _machine?.Serialize(),
			Box = _box?.Serialize(),
		};
		return data;
	}

	public static PlacedBuilding Deserialize(BuildingSaveData data, Func<string, BoxBlueprint?>? blueprintResolver = null)
		=> Deserialize(data, blueprintResolver, insideBox: false);

	internal static PlacedBuilding Deserialize(BuildingSaveData data, Func<string, BoxBlueprint?>? blueprintResolver, bool insideBox)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		var definition = BuildingCatalog.Get(data.Kind, data.Variant);
		var building = new PlacedBuilding(definition, new Vector2I(data.CellX, data.CellY), data.Rotation, data.Mirrored, insideBox, preload: false)
		{
			_isProducing = !definition.IsBox && !definition.ProcessingLevel.HasValue && data.IsProducing,
			_legacyWarehousePorts = data.Kind == BuildingKind.Warehouse && data.OutputSlots == null,
			_priorityOutputPort = data.Kind == BuildingKind.Splitter ? data.PriorityOutputPort : null,
			NextInputPort = definition.InputPorts.Count > 0 ? Math.Clamp(data.NextInputPort, 0, definition.InputPorts.Count - 1) : 0,
			NextSplitterOutputPort = definition.OutputPorts.Count > 0 ? Math.Clamp(data.NextSplitterOutputPort, 0, definition.OutputPorts.Count - 1) : 0,
			PurchaseRecipe = definition.Kind == BuildingKind.Buyer ? RecipeManager.Instance.FindPurchaseForItem(data.PurchaseItemId) : null
		};

		if (building._machine is { } machine)
		{
			if (data.Processing is { } state) machine.Restore(state);
			else if (data.Machine is { } legacy) machine.RestoreLegacy(legacy);
			else machine.Restore(MigrateMachineBuffers(data, machine), legacyBuffers: true);
		}
		else if (definition.SourceItemId is string sourceId)
		{
			if (data.OutputBuffer is { Count: > 0 } && data.OutputBuffer[0]?.Id == sourceId)
				building._output.Add(ItemManager.Instance.Create(sourceId));
			// Legacy saves held the total (including the staged item) and an empty input buffer.
			int count = data.InputBuffer is { Count: > 0 } inputs ? inputs.Count : data.RemainingStock - building._output.Count;
			count = Math.Clamp(count, 0, ResourceBoxCapacity - building._output.Count);
			for (int i = 0; i < count; i++) building._input.Add(ItemManager.Instance.Create(sourceId));
		}
		else if (!definition.IsBox)
		{
			RestoreBuffer(data.InputBuffer, building._input);
			RestoreBuffer(data.OutputBuffer, building._output);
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

		if (building._warehouseOccupancy != null)
		{
			RestoreWarehouseSlots(data.InputSlots, building._warehouseInputs);
			RestoreWarehouseSlots(data.OutputSlots, building._warehouseOutputs);
			// Legacy warehouse arrivals had already booked space in main storage.
			foreach (var item in building._input)
				building._inventory[item.Id] = building._inventory.GetValueOrDefault(item.Id) + 1;
			building._input.Clear();
			foreach (var (id, count) in building._inventory) building._warehouseOccupancy[id] = count;
			foreach (var slot in building._warehouseOutputs)
				if (slot.Item is { } item)
					building._warehouseOccupancy[item.Id] = building._warehouseOccupancy.GetValueOrDefault(item.Id) + slot.Count;
		}

		if (building._nextOutputByItem != null && data.NextOutputByItem != null)
		{
			foreach (var (id, nextPort) in data.NextOutputByItem)
			{
				if (!ItemManager.Instance.TryGetInfo(id, out _)) continue;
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
				building._outputFilters[building.RestorePortIndex(i)] = filterId != null && ItemManager.Instance.TryGetInfo(filterId, out _) ? filterId : null;
			}
		}

		if (building.Definition.IsBox)
		{
			if (!string.IsNullOrEmpty(data.BlueprintId))
			{
				var resolver = blueprintResolver ?? (id => BlueprintManager.Instance?.Get(id));
				var bp = resolver(data.BlueprintId);
				if (bp != null && bp.Level == building.Definition.BoxLevel)
				{
					bool locked = ResearchManager.Instance.IsBlueprintLocked(bp);
					building.SetBlueprint(bp, locked, building.PrepareBlueprint(bp, locked));
				}
			}
		}
		return building;
	}

	private static void RestoreBuffer(List<ItemSaveData>? saved, List<ItemDefinition> buffer)
	{
		if (saved == null) return;
		foreach (var entry in saved)
			if (ItemDefinition.DeserializeOrNull(entry) is { } item) buffer.Add(item);
	}

	private static BufferSlotSaveData?[]? SerializeWarehouseSlots(BufferSlot[] slots)
	{
		if (slots.Length == 0) return null;
		var result = new BufferSlotSaveData?[slots.Length];
		for (int i = 0; i < slots.Length; i++)
			if (slots[i].Count > 0 && slots[i].Item is { } item)
				result[i] = new() { ItemId = item.Id, Count = slots[i].Count };
		return result;
	}

	private static void RestoreWarehouseSlots(BufferSlotSaveData?[]? saved, BufferSlot[] slots)
	{
		if (saved == null) return;
		for (int i = 0; i < Math.Min(slots.Length, saved.Length); i++)
			if (saved[i] is { Count: > 0 } slot && ItemManager.Instance.TryGetInfo(slot.ItemId, out var item))
				slots[i] = new(item, slot.Count);
	}

	private static ItemSaveData?[] SerializeSlotArray(ItemDefinition?[] slots)
	{
		if (slots.Length == 0) return Array.Empty<ItemSaveData?>();
		var result = new ItemSaveData?[slots.Length];
		for (int i = 0; i < slots.Length; i++)
			result[i] = slots[i]?.Serialize();
		return result;
	}

	private static ProcessingStageSaveData MigrateMachineBuffers(BuildingSaveData data, ProcessingStage machine)
	{
		var state = new ProcessingStageSaveData();
		RestoreStacks(data.InputSlots, data.InputBuffer, state.Inputs);
		RestoreStacks(data.OutputSlots, data.OutputBuffer, state.Outputs);
		string? activeItem = data.InputSlots is { } slots
			? (uint)data.ProcessingSlot < slots.Length ? slots[data.ProcessingSlot]?.ItemId : null
			: data.InputBuffer is { Count: > 0 } items ? items[0]?.Id : null;
		if (activeItem == null || !(data.ProcessingDurationSeconds > 0) || !double.IsFinite(data.ProcessingElapsedSeconds) ||
			!state.Inputs.Exists(slot => slot.ItemId == activeItem))
			return state;
		foreach (var option in machine.Recipes)
		{
			foreach (var ingredient in option.Recipe.Inputs)
			{
				if (ingredient.ResourceId != activeItem) continue;
				state.Jobs.Add(new() { RecipeId = option.Recipe.Id,
					ElapsedSeconds = Math.Max(0, data.ProcessingElapsedSeconds) });
				return state;
			}
		}
		return state;

		static void RestoreStacks(BufferSlotSaveData?[]? slots, List<ItemSaveData>? items, List<ProcessingSlotSaveData> result)
		{
			if (slots != null)
			{
				foreach (var slot in slots)
					if (slot is { Count: > 0 } && ItemManager.Instance.TryGetInfo(slot.ItemId, out _)) Add(result, slot.ItemId, slot.Count);
			}
			else if (items != null)
			{
				foreach (var item in items)
					if (item is { Id.Length: > 0 } && ItemManager.Instance.TryGetInfo(item.Id, out _)) Add(result, item.Id, 1);
			}
		}

		static void Add(List<ProcessingSlotSaveData> slots, string id, int count)
		{
			foreach (var slot in slots)
				if (slot.ItemId == id)
				{
					slot.Count = checked(slot.Count + count);
					return;
				}
			slots.Add(new() { ItemId = id, Count = count });
		}
	}

	internal int RestorePortIndex(int port) => _legacyWarehousePorts
		? BuildingCatalog.RestoreWarehouseDirection(port, Rotation, Mirrored) : port;

	internal bool RestoreOutgoingDelivery(int port, ItemDefinition item, bool migrateMachine, bool nativeSlotSave)
	{
		if (Definition.IsBox || (uint)port >= OutputPorts.Count) return false;
		if (_machine is { } machine)
			return migrateMachine ? machine.RestoreLegacyShipment(item.Id, nativeSlotSave) : machine.ReservedShipmentCount(item.Id) > 0;
		if (Definition.IsTransport || Kind == BuildingKind.Warehouse) _sendingRoutes |= 1 << port;
		if (_warehouseOccupancy != null)
			_warehouseOccupancy[item.Id] = _warehouseOccupancy.GetValueOrDefault(item.Id) + 1;
		return true;
	}

	internal bool CanRestoreInput(int port, ItemDefinition item) =>
		_reservedInputs[ReservationSlot(port)] == null && CanAcceptAt(port, item);

	internal void FinishRestoring()
	{
		_legacyWarehousePorts = false;
		if (Definition.IsTransport) _isProducing = _sendingRoutes != 0;
	}

	private static void DeserializeSlotArray(ItemSaveData?[]? source, ItemDefinition?[] destination)
	{
		if (source == null || destination.Length == 0) return;
		int len = Math.Min(source.Length, destination.Length);
		for (int i = 0; i < len; i++)
			destination[i] = ItemDefinition.DeserializeOrNull(source[i]);
	}

}
