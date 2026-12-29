#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal readonly record struct BufferSlot(ItemDefinition? Item, int Count = 0, int Reserved = 0, int Occupied = 0)
{
	internal BufferSlot WithCounts(int count, int reserved) => count + reserved == 0 ? default : new(Item, count, reserved);
}

internal enum StockArea { Input, Output }

internal readonly record struct StockLocation(PlacedBuilding Owner, PlacedBuilding Device, StockArea Area, int Index);

internal sealed record MachinePort(PlacedBuilding Device, int Port, IReadOnlyList<string>? ResourceIds,
	IReadOnlyList<ProcessingCore> Cores);

public sealed class PlacedBuilding
{
	private readonly BufferSlot[] _warehouseStock;
	private readonly BufferSlot[] _warehouseOutputs;
	private int _warehouseInputCursor;
	private int _sourceOutputCursor;
	private bool _legacyWarehousePorts;
	private bool _legacyBeltOutput;
	private bool _legacyJunctionOutput;
	private readonly List<ItemDefinition> _input;
	// Warehouse reservations record their stack index + 1; other reservations record the item.
	private readonly record struct InputReservation(ItemDefinition? Item = null, int WarehouseStack = 0)
	{
		internal bool Active => Item != null || WarehouseStack != 0;
	}
	private readonly InputReservation[] _reservedInputs;
	private readonly BeltState? _beltState;
	private readonly ItemDefinition?[] _crossingInputs;
	private readonly ItemDefinition?[] _portOutputs;
	internal PlacedBuilding? TransferPartner { get; private set; }

	internal void BindTransferPartner(PlacedBuilding partner)
	{
		if (Kind != BuildingKind.CorridorPort || partner.Kind != BuildingKind.CorridorPort || partner == this ||
			TransferPartner != null || partner.TransferPartner != null)
			throw new InvalidOperationException("A teleporter requires one unpaired counterpart.");
		TransferPartner = partner;
		partner.TransferPartner = this;
	}

	private readonly ItemDefinition?[] _junctionOutputs;
	private readonly JunctionMotion[] _junctionMotions;
	private readonly record struct JunctionMotion(ItemDefinition? Item, long ReadyTick, int DurationTicks);
	private readonly long[] _junctionInputReadyTicks, _junctionOutputReadyTicks;
	private int _sendingRoutes;
	private int? _priorityOutputPort;
	private int _disabledOutputMask;
	private int _connectedOutputMask;
	private bool _logisticsInputOnly;
	private readonly List<ItemDefinition> _output;
	private readonly BufferSlot[] _sourceOutputs;
	// Staged and in-flight outputs reserve space in their original storage stack until delivery.
	private readonly int[] _warehouseOutputSources;
	private readonly Dictionary<string, int>? _nextOutputByItem;
	private readonly string?[] _outputFilters;
	private readonly IReadOnlyList<string>?[] _outputAllowlists;
	private BoxBlueprint? _blueprint;
	private readonly bool _insideBox;
	private ProcessingStage? _machine;
	private ProcessingCore[] _nativeCores = Array.Empty<ProcessingCore>();
	private BoxRuntime? _box;
	private readonly MachinePort?[] _machineInputs;
	private readonly MachinePort?[] _machineOutputs;

	public BuildingDefinition Definition { get; private set; }
	// While the power is off all device deadlines remain relative to this frozen world tick.
	internal long? PowerOffTick { get; private set; }
	public bool PoweredOn => !PowerOffTick.HasValue;
	internal long SimulationTick(long worldTick) => PowerOffTick ?? worldTick;

	internal void SetPowerOffTick(long? stopped, long resumeDelay = 0)
	{
		if (resumeDelay > 0 && PowerOffTick is long paused)
		{
			if (_beltState is { MovingItem: not null } belt) belt.ReadyTick = checked(belt.ReadyTick + resumeDelay);
			if (_beltState is { } intake && intake.IntakeReadyTick > paused)
				intake.IntakeReadyTick = checked(intake.IntakeReadyTick + resumeDelay);
			for (int i = 0; i < _junctionMotions.Length; i++)
				if (_junctionMotions[i] is { Item: not null } motion)
					_junctionMotions[i] = motion with { ReadyTick = checked(motion.ReadyTick + resumeDelay) };
			ResumeSlots(_junctionInputReadyTicks, paused, resumeDelay);
			ResumeSlots(_junctionOutputReadyTicks, paused, resumeDelay);
			_machine?.ResumeLogistics(paused, resumeDelay);
		}
		PowerOffTick = stopped;
		if (_box != null)
			foreach (var device in _box.Devices.Values)
				if (!device._offInBlueprint) device.SetPowerOffTick(stopped, resumeDelay);
	}

	private static void ResumeSlots(long[] readyTicks, long paused, long delay)
	{
		for (int i = 0; i < readyTicks.Length; i++)
			if (readyTicks[i] > paused) readyTicks[i] = checked(readyTicks[i] + delay);
	}
	private bool _offInBlueprint;
	internal void SetLayoutPower(bool off)
	{
		_offInBlueprint = _insideBox && off;
		SetPowerOffTick(off ? 0 : null);
	}
	public string? SelectedRecipeId { get; private set; }
	internal event Action? RecipeSelectionChanged;

	public bool TrySelectRecipe(string? recipeId)
	{
		if (!Definition.RequiresRecipeSelection) return false;
		if (SelectedRecipeId == recipeId) return true;
		if (_machine?.HasCommittedStock == true) return false;
		var recipe = recipeId == null ? null : Definition.FindRecipe(recipeId);
		if (recipeId != null && (recipe == null || !Definition.CanSelectRecipe(recipe))) return false;
		SelectRecipe(recipe);
		return true;
	}

	internal bool RestoreRecipeSelection(string recipeId)
	{
		if (!Definition.RequiresRecipeSelection || Definition.FindRecipe(recipeId) is not { } recipe || _machine?.HasCommittedStock == true) return false;
		SelectRecipe(recipe);
		return true;
	}

	private void SelectRecipe(Recipe? recipe)
	{
		_machine = recipe == null ? null : new ProcessingStage(this, recipe);
		SelectedRecipeId = recipe?.Id;
		_nativeCores = _insideBox || _machine == null ? Array.Empty<ProcessingCore>() :
			[ProcessingCore.Native(_machine, InputPorts.Count, OutputPorts.Count)];
		RefreshMachinePorts();
		RecipeSelectionChanged?.Invoke();
	}
	public string? BlueprintId => _blueprint?.Id;
	public BoxBlueprint? Blueprint => _blueprint;
	public CompiledBoxData? CompiledBox => _box?.Definition ?? _blueprint?.Compiled;
	internal string DeviceLocation(string id) => Blueprint?.DeviceLocation(id, BlueprintManager.Instance.Get) ?? id;
	internal ProcessingStage? Machine => _machine;
	internal ReadOnlySpan<ProcessingCore> ProcessingCores => _box?.Cores ?? _nativeCores;
	internal BoxRuntime? Box => _box;

	internal bool BlueprintLocked { get; private set; }
	public bool PendingPurchase => PendingPurchasePrice.HasValue;
	internal Credits? PendingPurchasePrice { get; set; }
	internal InstallationParts DeliveredParts { get; set; }
	internal InstallationParts ConstructionParts => FactoryWorld.ConstructionParts(Definition, CompiledBox);
	internal InstallationParts PendingPartsDemand => PendingPurchase ? ConstructionParts - DeliveredParts : default;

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
		BindBox(runtime);
	}

	internal void RestoreBox(BoxRuntime runtime) => BindBox(runtime);

	private void BindBox(BoxRuntime? runtime)
	{
		_box = runtime;
		if (runtime != null)
			foreach (var device in runtime.Devices.Values)
				if (!device._offInBlueprint) device.SetPowerOffTick(PowerOffTick);
		RefreshMachinePorts();
	}

	internal MachinePort? ResolveMachinePort(int port, bool input)
	{
		var ports = input ? _machineInputs : _machineOutputs;
		return (uint)port < ports.Length ? ports[port] : null;
	}

	private void RefreshMachinePorts()
	{
		Bind(_machineInputs, input: true);
		Bind(_machineOutputs, input: false);

		void Bind(MachinePort?[] ports, bool input)
		{
			Array.Clear(ports);
			if (!Definition.IsBox)
			{
				for (int port = 0; port < ports.Length; port++)
					ports[port] = new(this, port, null, _nativeCores);
				return;
			}
			if (_box is not { } box) return;
			var graph = box.Definition.TransportGraph;
			foreach (var binding in input ? graph.Inputs : graph.Outputs)
			{
				var cores = new List<ProcessingCore>();
				foreach (var core in box.Cores)
					if (graph.RoutesBetween(binding.PortIndex, core.Id, input).Count != 0) cores.Add(core);
				ports[binding.PortIndex] = new(box.Devices[binding.Endpoint.DeviceId], binding.Endpoint.Port,
					binding.ResourceIds, cores.ToArray());
			}
		}
	}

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
		if (PendingPurchase) return Kind == BuildingKind.ResearchLab && (uint)portIndex < InputPorts.Count && PendingPartsDemand.Transceivers > 0;
		if (Kind == BuildingKind.CorridorPort) return IsOutputConfigured(portIndex);
		if (!Definition.IsBox) return (uint)portIndex < InputPorts.Count;
		return _box?.Definition.TransportGraph.Port(portIndex, input: true) != null;
	}

	public bool IsOutputPortActive(int portIndex)
	{
		if (PendingPurchase) return false;
		if (!Definition.IsBox) return IsOutputEnabled(portIndex);
		if (_box?.Definition.TransportGraph.Port(portIndex, input: false) == null) return false;
		var binding = ResolveMachinePort(portIndex, input: false);
		return binding != null && binding.Device.IsOutputEnabled(binding.Port);
	}

	public BuildingKind Kind => Definition.Kind;
	public Vector2I Cell { get; }
	public int Rotation { get; private set; }
	public bool Mirrored { get; private set; }
	public Vector2I Size => Definition.RotatedSize(Rotation);
 public int RemainingStock => Definition.SourceItemId == null ? 0 : _input.Count + CountBuffered(_sourceOutputs);
	public int ProcessingElapsedTicks => _machine?.FirstActive?.ElapsedTicks ?? 0;
	public int ProcessingDurationTicks => _machine?.FirstActive?.DurationTicks ?? 0;
	internal ItemDefinition? LastSoldItem => _machine?.LastSoldItem;
	private bool _isProducing;
	public bool IsProducing
	{
		get
		{
			if (!PoweredOn) return false;
			if (_box is not { } box) return _machine?.IsProducing ?? _isProducing;
			foreach (var core in box.Cores)
				foreach (var (_, stage) in core.Stages)
					if (stage.IsProducing) return true;
			return false;
		}
	}
	public IReadOnlyList<BuildingPort> InputPorts { get; private set; }
	public IReadOnlyList<BuildingPort> OutputPorts { get; private set; }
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
	public bool LogisticsInputOnly
	{
		get => _logisticsInputOnly;
		set
		{
			if (Kind != BuildingKind.Belt) throw new InvalidOperationException("Only belts support logistics-only inputs.");
			_logisticsInputOnly = value;
		}
	}

	internal bool IsOutputConnected(int portIndex) =>
		Definition.SourceItemId == null || (uint)portIndex < OutputPorts.Count && (_connectedOutputMask & (1 << portIndex)) != 0;

	internal bool IsOutputConfigured(int portIndex) => (uint)portIndex < OutputPorts.Count &&
		(_disabledOutputMask & (1 << portIndex)) == 0;

	public bool IsOutputEnabled(int portIndex) => IsOutputConfigured(portIndex) && IsOutputConnected(portIndex);

	internal void SetOutputConnections(int mask)
	{
		if (Definition.SourceItemId == null) return;
		mask &= (1 << OutputPorts.Count) - 1;
		_connectedOutputMask = mask;
		bool returned = false;
		for (int port = 0; port < OutputPorts.Count; port++)
			if ((mask & (1 << port)) == 0) returned |= ReturnSourceOutputToInput(port);
		if (returned) RestockSourceOutput();
	}

	private bool ReturnSourceOutputToInput(int portIndex)
	{
		var source = _sourceOutputs[portIndex];
		if (source.Count == 0) return false;
		_sourceOutputs[portIndex] = default;
		_input.AddRange(Enumerable.Repeat(source.Item!, source.Count));
		return true;
	}

	public void SetOutputEnabled(int portIndex, bool enabled)
	{
		if ((uint)portIndex >= OutputPorts.Count)
			throw new ArgumentOutOfRangeException(nameof(portIndex));
		if (enabled && !IsOutputConnected(portIndex)) return;
		if (Kind == BuildingKind.CorridorPort && IsOutputConfigured(portIndex) == enabled) return;
		if (enabled) _disabledOutputMask &= ~(1 << portIndex);
		else _disabledOutputMask |= 1 << portIndex;
		if (Kind == BuildingKind.CorridorPort) RecipeSelectionChanged?.Invoke();
		if (!enabled && Kind == BuildingKind.Warehouse && _warehouseOutputs[portIndex].Count != 0)
			ReleaseWarehouseOutput(portIndex, returnItem: true);
		if (!enabled && Kind == BuildingKind.Buyer) _machine!.ReturnBuyerOutput(portIndex);
		if (!enabled && Definition.SourceItemId != null && ReturnSourceOutputToInput(portIndex))
			RestockSourceOutput();
	}
	internal bool HasPackedStock
	{
		get
		{
			if (_box is { } box)
			{
				foreach (var device in box.Devices.Values) if (device.HasPackedStock) return true;
				return false;
			}
			if (_machine is { } machine)
			{
				for (int i = 0; i < machine.InputSlotCount; i++) if (Packed(machine.GetInputSlot(i))) return true;
				for (int i = 0; i < machine.OutputSlotCount; i++) if (Packed(machine.GetOutputSlot(i))) return true;
				return false;
			}
			foreach (var item in _input) if (item.PackingLevel > 0) return true;
			foreach (var item in _output) if (item.PackingLevel > 0) return true;
			foreach (var item in _portOutputs) if (item is { PackingLevel: > 0 }) return true;
			if (_beltState is { } belt)
			{
				foreach (var item in belt.Inputs) if (item is { PackingLevel: > 0 }) return true;
				if (belt.MovingItem is { PackingLevel: > 0 } || belt.Output is { PackingLevel: > 0 }) return true;
			}
			foreach (var item in _crossingInputs) if (item is { PackingLevel: > 0 }) return true;
			foreach (var item in _junctionOutputs) if (item is { PackingLevel: > 0 }) return true;
			foreach (var motion in _junctionMotions) if (motion.Item is { PackingLevel: > 0 }) return true;
			foreach (var slot in _warehouseStock) if (Packed(slot)) return true;
			foreach (var slot in _warehouseOutputs) if (Packed(slot)) return true;
			return false;
		}
	}

	private static bool Packed(BufferSlot slot) => slot.Item is { PackingLevel: > 0 } &&
		(slot.Count > 0 || slot.Reserved > 0 || slot.Occupied > 0);

	internal int BodyRefund => PendingPurchase ? 0 : Definition.Price / 2;

	internal Credits StoredItemValue
	{
		get
		{
			Credits value = 0;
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
			foreach (var item in _input) value += item.LiquidationValue;
			foreach (var item in _output) value += item.LiquidationValue;
			foreach (var item in _portOutputs) if (item is { } portCargo) value += portCargo.LiquidationValue;
			if (_beltState is { } belt)
			{
				foreach (var item in belt.Inputs) value += item?.LiquidationValue ?? 0;
				value += belt.MovingItem?.LiquidationValue ?? 0;
				value += belt.Output?.LiquidationValue ?? 0;
			}
			foreach (var item in _crossingInputs) value += item?.LiquidationValue ?? 0;
			foreach (var item in _junctionOutputs) value += item?.LiquidationValue ?? 0;
			foreach (var motion in _junctionMotions) value += motion.Item?.LiquidationValue ?? 0;
			foreach (var slot in _sourceOutputs) value += SlotValue(slot);
			foreach (var slot in _warehouseStock) value += SlotValue(slot);
			foreach (var slot in _warehouseOutputs) value += SlotValue(slot);
			return value;
		}
	}

	private static Credits SlotValue(BufferSlot slot) => (slot.Item?.LiquidationValue ?? 0) * slot.Count;

	internal IReadOnlyList<BufferSlot> InputSlots { get; }
	public string? GetInputSlotFilter(int index) =>
		(_machine ?? throw new InvalidOperationException("This building has no processing input slots.")).GetInputSlotFilter(index);

	public void SetInputSlotFilter(int index, string? itemId)
	{
		var stage = _machine ?? throw new InvalidOperationException("This building has no processing input slots.");
		if (stage.GetInputSlotFilter(index) == itemId) return;
		stage.SetInputSlotFilter(index, itemId);
		if (!_insideBox)
		{
			_nativeCores = [ProcessingCore.Native(stage, InputPorts.Count, OutputPorts.Count)];
			RefreshMachinePorts();
			RecipeSelectionChanged?.Invoke();
		}
	}

	internal static bool IsValidUploadTarget(BuildingKind kind, int? slot) =>
		slot == null || kind == BuildingKind.Uploader && slot >= 0;

	internal void RestoreUploadTargetSlot(int? slot) { if (_machine != null) _machine.UploadTargetSlot = slot; }
	internal string?[] SerializeInputSlotFilters()
	{
		if (_machine == null) return Array.Empty<string?>();
		var filters = new string?[_machine.InputSlotCount];
		for (int i = 0; i < filters.Length; i++) filters[i] = _machine.GetInputSlotFilter(i);
		return filters;
	}
	internal void RestoreInputSlotFilters(string?[]? filters, string? legacyPurchaseItemId)
	{
		if (filters is { Length: > 0 } && _machine != null)
		{
			// Older buyers had one virtual purchase selector, still stored at index zero.
			if (filters.Length != _machine.InputSlotCount && !(Kind == BuildingKind.Buyer && filters.Length == 1))
				throw new ArgumentException("Input filters do not match the machine's slots.");
			for (int i = 0; i < filters.Length; i++) _machine.SetInputSlotFilter(i, filters[i]);
		}
		else if (Kind == BuildingKind.Buyer && RecipeManager.Instance.FindPurchaseForItem(legacyPurchaseItemId) != null)
			_machine!.SetInputSlotFilter(0, legacyPurchaseItemId);
	}
	public string? GetOutputFilter(int portIndex) => _outputFilters[portIndex];
	public void SetOutputFilter(int portIndex, string? itemId)
	{
		if (Kind != BuildingKind.Warehouse || (uint)portIndex >= OutputPorts.Count)
			throw new ArgumentOutOfRangeException(nameof(portIndex));
		if (_warehouseOutputs[portIndex].Count != 0 && _warehouseOutputs[portIndex].Item!.Id != itemId)
			ReleaseWarehouseOutput(portIndex, returnItem: true);
		_outputFilters[portIndex] = itemId;
	}

	public IReadOnlyList<string>? GetOutputAllowlist(int portIndex) => _outputAllowlists[portIndex];

	internal bool AllowsOutputItem(int portIndex, string id) =>
		Kind != BuildingKind.Splitter || _outputAllowlists[portIndex]?.Contains(id) != false;

	public void SetOutputAllowlist(int portIndex, IReadOnlyList<string>? itemIds)
	{
		if (Kind != BuildingKind.Splitter || (uint)portIndex >= OutputPorts.Count)
			throw new ArgumentOutOfRangeException(nameof(portIndex));
		var items = itemIds?.Distinct(StringComparer.Ordinal).Where(id => ItemManager.Instance.TryGetInfo(id, out _)).ToArray();
		_outputAllowlists[portIndex] = items == null ? null : Array.AsReadOnly(items);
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
				BuildingKind.Belt => CountOccupied(_beltState!.Inputs),
				BuildingKind.Crossing => CountOccupied(_crossingInputs),
				BuildingKind.Warehouse => CountBuffered(_warehouseStock),
				_ => _input.Count,
			});
		}
	}

	internal int InputCapacity => Kind == BuildingKind.CorridorPort ? 0 : Definition.SourceItemId != null ? Definition.InputStackLimit :
		Kind == BuildingKind.Warehouse ? _warehouseStock.Length * Definition.InputStackLimit : Definition.IsTransport
			? (Kind == BuildingKind.Crossing ? InputPorts.Count : 1) : _machine?.InputCapacity ?? 0;
	internal int OutputCapacity => Kind == BuildingKind.CorridorPort ? 1 : Definition.SourceItemId != null ? Definition.OutputStackLimit : Definition.IsTransport ? OutputPorts.Count : _machine?.OutputCapacity ?? 0;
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
			if (_machine != null) return _machine.OutputCount;
			if (Kind == BuildingKind.Warehouse) return CountBuffered(_warehouseOutputs);
			if (Definition.SourceItemId != null) return CountBuffered(_sourceOutputs);
			if (Kind == BuildingKind.Belt) return _beltState!.Output == null ? 0 : 1;
			if (Kind == BuildingKind.CorridorPort) return CountOccupied(_portOutputs);
			if (Definition.IsTransport) return CountOccupied(_junctionOutputs);
			return _output.Count;
		}
	}
	internal int InputSlotCount => Kind == BuildingKind.CorridorPort ? 0 : Kind == BuildingKind.Belt ? 3 : Definition.IsTransport ? InputPorts.Count : Kind == BuildingKind.Warehouse ? _warehouseStock.Length :
		_machine?.InputSlotCount ?? (Definition.RequiresRecipeSelection ? 0 : Definition.InputBufferSlots.Count);
	internal int OutputSlotCount => Kind == BuildingKind.CorridorPort ? 1 : Definition.IsTransport || Kind == BuildingKind.Warehouse || Definition.SourceItemId != null || Kind == BuildingKind.Buyer ? OutputPorts.Count : _machine?.OutputSlotCount ?? (Definition.RequiresRecipeSelection ? 0 : Definition.OutputBufferSlots.Count);
	internal BufferSlot GetOutputSlot(int index) => Kind == BuildingKind.CorridorPort
		? index == 0 && _portOutputs[0] is { } portItem ? new(portItem, 1) : default
		: Kind == BuildingKind.Belt
		? index == 0 && _beltState!.Output is { } item ? new(item, 1) : default
		: Definition.IsTransport ? _junctionOutputs[index] is { } cargo ? new(cargo, 1) : default
		: Kind == BuildingKind.Warehouse ? _warehouseOutputs[index] : Definition.SourceItemId != null ? _sourceOutputs[index] : _machine != null ? _machine.GetOutputSlot(index) : SourceSlot(_output, index);
	internal BufferSlot GetInputSlot(int index) => Kind == BuildingKind.CorridorPort ? default : Kind == BuildingKind.Belt
		? _beltState!.Inputs[index] is { } item ? new(item, 1) : default
		: Kind == BuildingKind.Crossing ? _crossingInputs[index] is { } cargo ? new(cargo, 1) : default
		: Kind == BuildingKind.Splitter ? SourceSlot(_input, index)
		: Definition.SourceItemId != null ? index == 0 && _input.Count > 0 ? new(_input[0], _input.Count) : default
		: Kind == BuildingKind.Warehouse ? _warehouseStock[index] : _machine!.GetInputSlot(index);
	internal long BeltAReadyTick => _beltState!.ReadyTick;
	internal int BeltMovingInput => _beltState!.MovingPort;
	internal ItemDefinition? BeltMovingItem => _beltState!.MovingItem;
	internal float BeltAVisualProgress(long tick, double tickFraction) => _beltState!.MovingItem == null || _beltState.ReadyTick == 0 ? 0 :
		(float)Math.Clamp(1 - ((BeltAReadyTick - SimulationTick(tick)) - (PoweredOn ? tickFraction : 0)) / Definition.HalfTransferTicks, 0, 1);
	internal float BeltIntakeOffset(long tick, double fraction) => _beltState!.IntakeReadyTick == 0 ? 0 :
		0.5f * (1 - MotionProgress(_beltState.IntakeReadyTick, Definition.HalfTransferTicks, tick, fraction));
	internal void SetConnectedBeltInputs(int mask) => _beltState!.ConnectedInputs = mask;
	internal void BeginBeltTick() => _beltState!.BeginTick();
	internal int TakeNextBeltInput() => _reservedInputs[0].Active ? -1 : DirectionalPort(_beltState!.TakeNextInput());
	internal void SetBeltRequestPending(bool pending)
	{
		if (_beltState != null) _beltState.RequestPending = pending;
	}
	// Mirroring reverses handedness, but blueprint and shipment endpoints retain their port numbers.
	// This swap is its own inverse: physical port -> directional slot and slot -> port.
	internal int DirectionalPort(int index) => Kind == BuildingKind.Belt && Mirrored && index is 1 or 2 ? 3 - index : index;

	private static BufferSlot SourceSlot(List<ItemDefinition> buffer, int index) => (uint)index >= buffer.Count
		? default : new(buffer[index], 1);

	private bool HasStockSlot(StockArea area, int index) => area switch
	{
		StockArea.Input => !Definition.IsBox && (uint)index < InputSlotCount,
		StockArea.Output => !Definition.IsBox && (uint)index < OutputSlotCount,
		_ => false
	};

	internal PlayerStack TryTakeStock(StockArea area, int index, string itemId, int packingLevel, int limit)
	{
		if (!HasStockSlot(area, index)) return default;
		bool input = area == StockArea.Input;
		var slot = input ? GetInputSlot(index) : GetOutputSlot(index);
		if (slot.Item is not { } item || item.Id != itemId || item.PackingLevel != packingLevel) return default;
		int count = Math.Min(limit, slot.Count - (input ? slot.Occupied : 0));
		if (count <= 0) return default;
		if (_machine != null) _machine.TakeStock(input, index, count);
		else if (Kind == BuildingKind.Warehouse) _warehouseStock[index] = slot.WithCounts(slot.Count - count, slot.Reserved);
		else if (Definition.SourceItemId != null)
		{
			if (input) _input.RemoveRange(index, count);
			else
			{
				_sourceOutputs[index] = slot.WithCounts(slot.Count - count, slot.Reserved);
				for (int i = 0; i < count; i++) _input.Add(item);
			}
		}
		else if (_beltState is { } belt)
		{
			if (input)
			{
				belt.Inputs[index] = null;
				belt.IntakeReadyTick = 0;
			}
			else belt.Output = null;
		}
		else if (Kind == BuildingKind.CorridorPort) _portOutputs[0] = null;
		else if (Definition.IsTransport && !input) _junctionOutputs[index] = null;
		else if (Kind == BuildingKind.Crossing) _crossingInputs[index] = null;
		else
		{
			var buffer = input ? _input : _output;
			buffer.RemoveAt(index);
		}
		return new(item, count);
	}

	internal int PutStock(StockArea area, int index, ItemDefinition item, int count, long tick)
	{
		if (!HasStockSlot(area, index)) return 0;
		bool input = area == StockArea.Input;
		if (_machine != null) return _machine.PutStock(input, index, item, count);
		if (Kind == BuildingKind.Warehouse)
		{
			ref var stack = ref _warehouseStock[index];
			if (stack.Item != null && !SameItem(stack.Item, item)) return 0;
			count = Math.Min(count, Definition.InputStackLimit - stack.Count - stack.Reserved);
			if (count > 0) stack = new(item, stack.Count + count, stack.Reserved);
			return count;
		}
		if (Definition.SourceItemId is string source)
		{
			if (source != item.Id) return 0;
			if (input)
			{
				if (_input.Count != 0 && !SameItem(_input[0], item)) return 0;
				count = Math.Min(count, InputCapacity - RemainingStock);
				count = Math.Min(count, Definition.InputStackLimit - _input.Count);
				for (int i = 0; i < count; i++) _input.Insert(index, item);
				return count;
			}
			if (_sourceOutputs[index].Item != null && !SameItem(_sourceOutputs[index].Item, item)) return 0;
			count = Math.Min(count, Definition.OutputStackLimit - _sourceOutputs[index].Count);
			_sourceOutputs[index] = new(item, _sourceOutputs[index].Count + count);
			return count;
		}
		if (!Definition.IsTransport || !Definition.Accepts(item)) return 0;
		if (Kind == BuildingKind.CorridorPort)
		{
			if (count <= 0 || _portOutputs[0] != null || TransferPartner?._reservedInputs[0].Active == true) return 0;
			_portOutputs[0] = item;
			return 1;
		}
		if (input)
		{
			// Belt stock indices are directional; reservations use physical ports.
			int port = DirectionalPort(index);
			if (_reservedInputs[ReservationSlot(port)].Active ||
				(_beltState is { } belt ? belt.HasWaitingItem : !TransportInputFree(port) || tick < _junctionInputReadyTicks[port])) return 0;
			PlaceTransportInput(port, item);
			StartJunctionIntake(port, tick);
		}
		else
		{
			if (!IsOutputEnabled(index) || !AllowsOutputItem(index, item.Id) || (_sendingRoutes & (1 << index)) != 0) return 0;
			if (_beltState is { } belt)
			{
				if (belt.MovingItem != null || belt.Output != null) return 0;
				belt.Output = item;
			}
			else
			{
				if (!JunctionOutputFree(index)) return 0;
				_junctionOutputs[index] = item;
			}
		}
		return 1;
	}

	internal int FeedInput(int port, ItemDefinition item, int count, long tick)
	{
		if (Kind == BuildingKind.CorridorPort)
		{
			if (count <= 0 || !CanReceiveAt(port, tick)) return 0;
			AcceptDelivery(port, item, tick);
			return 1;
		}
		if (_machine is { } machine)
		{
			int index = machine.InputSlotFor(item);
			return index < 0 ? 0 : machine.PutStock(true, index, item, count);
		}
		if (Kind == BuildingKind.Warehouse)
		{
			int moved = 0;
			int start = _warehouseStock.Length == 0 ? 0 : _warehouseInputCursor % _warehouseStock.Length;
			for (int i = 0; i < _warehouseStock.Length && moved < count; i++)
			{
				int index = (start + i) % _warehouseStock.Length;
				moved += PutStock(StockArea.Input, index, item, count - moved, tick);
			}
			if (moved > 0) _warehouseInputCursor = (_warehouseInputCursor + 1) % _warehouseStock.Length;
			return moved;
		}
		return Definition.IsTransport && !LogisticsInputOnly ? PutStock(StockArea.Input, DirectionalPort(port), item, count, tick) : 0;
	}

	internal int NextSplitterOutputPort { get; private set; }
	private bool TransportInputFree(int port) => Kind switch
	{
		BuildingKind.Crossing => _crossingInputs[port] == null,
		BuildingKind.CorridorPort => PoweredOn && IsInputPortActive(port) &&
			TransferPartner is { PoweredOn: true } partner && partner._portOutputs[0] == null,
		_ => _input.Count == 0,
	};
	internal bool CanReceiveAt(int port, long tick)
	{
		if (Definition.IsBox || (uint)port >= InputPorts.Count || _reservedInputs[ReservationSlot(port)].Active) return false;
		if (_beltState is { } belt) return !belt.HasWaitingItem && (belt.ConnectedInputs & (1 << DirectionalPort(port))) != 0;
		if (Kind == BuildingKind.CorridorPort) return TransportInputFree(port);
		if (Definition.IsTransport) return TransportInputFree(port) && tick >= _junctionInputReadyTicks[port];
		if (Kind == BuildingKind.Warehouse)
		{
			foreach (ref readonly var slot in _warehouseStock.AsSpan())
				if (slot.Count + slot.Reserved < Definition.InputStackLimit) return true;
			return false;
		}
		if (_machine != null) return _machine.CanReceive;
		return !Definition.RequiresRecipeSelection && _input.Count < _reservedInputs.Length;
	}

	// Single-input buildings share a reservation across all candidate ports (e.g. belt merges).
	private int ReservationSlot(int port) => Definition.AllowsConcurrentInputs ? port : 0;

	internal int? WarehouseSourceSlot(int port) =>
		Kind == BuildingKind.Warehouse && (_sendingRoutes & (1 << port)) != 0 ? _warehouseOutputSources[port] : null;

	internal int? WarehouseDestinationSlot(int port) =>
		Kind == BuildingKind.Warehouse && _reservedInputs[ReservationSlot(port)].WarehouseStack is > 0 and var stack ? stack - 1 : null;

	private void StartJunctionIntake(int port, long tick)
	{
		if (_junctionInputReadyTicks.Length != 0) _junctionInputReadyTicks[port] = checked(tick + Definition.HalfTransferTicks);
	}

	internal void ReserveInput(int port, ItemDefinition item, int? destinationSlot = null, long? arrivalTick = null, long? dispatchTick = null)
	{
		int reservation = ReservationSlot(port);
		if (dispatchTick is long start) StartJunctionIntake(port, start);
		if (_beltState is { } belt && dispatchTick is long sent && arrivalTick == sent)
			belt.IntakeReadyTick = checked(sent + Definition.HalfTransferTicks);
		if (Kind == BuildingKind.Warehouse)
		{
			int index = WarehouseRestoreSlot(item, destinationSlot);
			ref var slot = ref _warehouseStock[index];
			slot = new(item, slot.Count, slot.Reserved + 1);
			_reservedInputs[reservation] = new(WarehouseStack: index + 1);
		}
		else
		{
			_machine?.ReserveInput(item, arrivalTick, destinationSlot);
			_reservedInputs[reservation] = new(Item: item);
		}
	}

	private void ReleaseInput(int port, bool arrived, long? tick = null)
	{
		int reservation = ReservationSlot(port);
		var claim = _reservedInputs[reservation];
		_reservedInputs[reservation] = default;
		if (claim.WarehouseStack != 0)
		{
			ref var slot = ref _warehouseStock[claim.WarehouseStack - 1];
			slot = slot.WithCounts(slot.Count + (arrived ? 1 : 0), slot.Reserved - 1);
		}
		else if (claim.Item is { } item) _machine?.ReleaseInput(item, arrived, tick);
	}

	internal void CancelInput(int port) => ReleaseInput(port, arrived: false);

	internal PlacedBuilding(BuildingDefinition definition, Vector2I cell, int rotation, bool mirrored, bool insideBox = false)
		: this(definition, cell, rotation, mirrored, insideBox, preload: true) { }

	private PlacedBuilding(BuildingDefinition definition, Vector2I cell, int rotation, bool mirrored, bool insideBox, bool preload)
	{
		Definition = definition;
		_insideBox = insideBox;
		Cell = cell;
		Rotation = rotation & 3;
		Mirrored = mirrored;
		InputPorts = ResolvePorts(definition.InputPorts);
		OutputPorts = ResolvePorts(definition.OutputPorts);
		_machineInputs = new MachinePort?[InputPorts.Count];
		_machineOutputs = new MachinePort?[OutputPorts.Count];
		int slots = definition.IsBox ? 0 : definition.AllowsConcurrentInputs ? InputPorts.Count : Math.Min(1, InputPorts.Count);
		_reservedInputs = slots == 0 ? Array.Empty<InputReservation>() : new InputReservation[slots];
		bool warehouse = Kind == BuildingKind.Warehouse;
		_input = new(definition.ProcessingLevel.HasValue || definition.IsBox || warehouse ? 0 : slots);
		_output = new(definition.IsTransport || Kind == BuildingKind.Buyer ? 0 : 1);
		if (Kind == BuildingKind.Belt) _beltState = new BeltState();
		if (preload)
			foreach (var item in definition.InitialItems)
				for (int i = 0; i < item.Amount; i++) _input.Add(ItemManager.Instance.Create(item.ResourceId));
		_warehouseStock = warehouse ? new BufferSlot[definition.InputBufferSlots.Count] : Array.Empty<BufferSlot>();
		InputSlots = warehouse ? Array.AsReadOnly(_warehouseStock) : _warehouseStock;
		_warehouseOutputs = warehouse ? new BufferSlot[definition.OutputBufferSlots.Count] : Array.Empty<BufferSlot>();
		_sourceOutputs = definition.SourceItemId != null ? new BufferSlot[definition.OutputBufferSlots.Count] : Array.Empty<BufferSlot>();
		_outputFilters = warehouse ? new string?[OutputPorts.Count] : Array.Empty<string?>();
		_outputAllowlists = Kind == BuildingKind.Splitter ? new IReadOnlyList<string>?[OutputPorts.Count] : Array.Empty<IReadOnlyList<string>?>();
		_warehouseOutputSources = warehouse ? new int[definition.OutputBufferSlots.Count] : Array.Empty<int>();
		_crossingInputs = Kind == BuildingKind.Crossing ? new ItemDefinition?[InputPorts.Count] : Array.Empty<ItemDefinition?>();
		bool junction = Kind is BuildingKind.Splitter or BuildingKind.Crossing;
		_junctionOutputs = junction ? new ItemDefinition?[OutputPorts.Count] : Array.Empty<ItemDefinition?>();
		_junctionMotions = junction ? new JunctionMotion[OutputPorts.Count] : Array.Empty<JunctionMotion>();
		_junctionInputReadyTicks = junction ? new long[InputPorts.Count] : Array.Empty<long>();
		_junctionOutputReadyTicks = junction ? new long[OutputPorts.Count] : Array.Empty<long>();
		_portOutputs = Kind == BuildingKind.CorridorPort ? new ItemDefinition?[1] : Array.Empty<ItemDefinition?>();
		CrossingInputSlots = Kind == BuildingKind.Crossing ? Array.AsReadOnly(_crossingInputs) : _crossingInputs;
		CrossingOutputSlots = Kind == BuildingKind.Crossing ? Array.AsReadOnly(_junctionOutputs) : Array.Empty<ItemDefinition?>();
		if (Kind == BuildingKind.Warehouse) _nextOutputByItem = new(StringComparer.Ordinal);
		if (definition.ProcessingLevel.HasValue && !definition.RequiresRecipeSelection)
		{
			_machine = new ProcessingStage(this);
			if (!insideBox) _nativeCores = [ProcessingCore.Native(_machine, InputPorts.Count, OutputPorts.Count)];
		}
		RefreshMachinePorts();
		InputBuffer = _input.AsReadOnly();
		OutputBuffer = _output.AsReadOnly();
		BeltInputSlots = _beltState == null ? Array.Empty<ItemDefinition?>() : Array.AsReadOnly(_beltState.Inputs);
	}

	internal void CycleCrossingRoute()
	{
		int variant = Definition.Variant, route = variant % 3;
		Definition = MachineManager.Instance.Create(BuildingKind.Crossing, variant - route + (route + 1) % 3);
		// The two lanes keep their indices (and all cargo/deadlines); only their world ports move.
		SetOrientation(Rotation, Mirrored);
	}

	internal void SetOrientation(int rotation, bool mirrored)
	{
		Rotation = rotation & 3;
		Mirrored = mirrored;
		InputPorts = ResolvePorts(Definition.InputPorts);
		OutputPorts = ResolvePorts(Definition.OutputPorts);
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
		foreach (var slot in slots)
			if (slot != null) count++;
		return count;
	}

	private int FindWarehouseStorageSpace(ItemDefinition item)
	{
		int empty = -1;
		for (int i = 0; i < _warehouseStock.Length; i++)
		{
			var slot = _warehouseStock[i];
			if (SameItem(slot.Item, item) && slot.Count + slot.Reserved < Definition.InputStackLimit) return i;
			if (slot.Item == null && empty < 0) empty = i;
		}
		return empty;
	}

	internal static bool SameItem(ItemDefinition? left, ItemDefinition right) =>
		left?.Id == right.Id && left.PackingLevel == right.PackingLevel;

	// Preview feeders own a fresh item at B; changing supply never replaces an active shipment.
	internal void SetPreviewSupply(ItemDefinition? item)
	{
		if (_sendingRoutes == 0 && (item == null || !SameItem(_beltState!.Output, item)))
			_beltState!.Output = item == null ? null : ItemManager.Instance.Copy(item);
	}

	internal void DiscardPreviewArrival() => _beltState!.Clear();

	internal void ClearItems()
	{
		if (!PoweredOn) PowerOffTick = 0; // Clearing the preview also resets its clock.
		_input.Clear();
		_output.Clear();
		Array.Clear(_reservedInputs);
		_beltState?.Clear();
		Array.Clear(_crossingInputs);
		Array.Clear(_portOutputs);
		Array.Clear(_junctionOutputs);
		Array.Clear(_junctionMotions);
		Array.Clear(_junctionInputReadyTicks);
		Array.Clear(_junctionOutputReadyTicks);
		Array.Clear(_warehouseStock);
		Array.Clear(_sourceOutputs);
		Array.Clear(_warehouseOutputs);
		Array.Clear(_warehouseOutputSources);
		_nextOutputByItem?.Clear();
		_sendingRoutes = NextSplitterOutputPort = 0;
		_isProducing = false;
		_machine?.ClearItems();
		if (_box != null)
			foreach (var device in _box.Devices.Values) device.ClearItems();
	}

	// Old saves can have both a waiting input and a queued shared output. Drain the older item first.
	internal ItemDefinition? SplitterRoutingItem(long tick) => _output.Count != 0 ? _output[0] :
		tick >= _junctionInputReadyTicks[0] ? DisplayInput() : null;

	internal bool JunctionOutputFree(int port) => _junctionOutputs[port] == null && _junctionMotions[port].Item == null;

	internal void RouteSplitterItem(int port, long tick)
	{
		var buffer = _output.Count != 0 ? _output : _input;
		StartJunctionMotion(port, buffer[0], tick);
		buffer.Clear();
		if (port != PriorityOutputPort) NextSplitterOutputPort = (port + 1) % OutputPorts.Count;
	}

	private void StartJunctionMotion(int port, ItemDefinition item, long tick)
	{
		int half = Definition.HalfTransferTicks;
		_junctionMotions[port] = new(item, checked(tick + half), half);
	}

	internal float JunctionInputProgress(int port, long tick, double fraction) =>
		MotionProgress(_junctionInputReadyTicks[port], Definition.HalfTransferTicks, tick, fraction);

	internal float MotionProgress(long ready, int duration, long tick, double fraction) =>
		(float)Math.Clamp(1 - ((ready - SimulationTick(tick)) - (PoweredOn ? fraction : 0)) / duration, 0, 1);

	internal bool TryGetJunctionMotion(int port, long tick, double fraction, out ItemDefinition item, out float progress)
	{
		var motion = _junctionMotions[port];
		item = motion.Item!;
		progress = item == null ? 0 : MotionProgress(motion.ReadyTick, motion.DurationTicks, tick, fraction);
		return item != null;
	}

	internal bool PrepareTransportOutput(long tick)
	{
		if (_beltState is { } belt) return belt.Start(tick, Definition.HalfTransferTicks);
		bool moved = false;
		for (int lane = 0; lane < _crossingInputs.Length; lane++)
		{
			if (_crossingInputs[lane] is not { } item || tick < _junctionInputReadyTicks[lane] || !JunctionOutputFree(lane)) continue;
			StartJunctionMotion(lane, item, tick);
			_crossingInputs[lane] = null;
			moved = true;
		}
		return moved;
	}

	internal bool SettleTransportOutput(long tick)
	{
		if (_beltState is { } belt) return _sendingRoutes == 0 && belt.Settle(tick);
		bool settled = false;
		for (int port = 0; port < _junctionMotions.Length; port++)
		{
			var motion = _junctionMotions[port];
			if (motion.Item == null || tick < motion.ReadyTick || _junctionOutputs[port] != null || (_sendingRoutes & (1 << port)) != 0) continue;
			_junctionOutputs[port] = motion.Item;
			_junctionMotions[port] = default;
			settled = true;
		}
		return settled;
	}

	internal bool CanAcceptAt(int inputPort, ItemDefinition item, long? arrivalTick = null)
	{
		if (Definition.IsBox || (uint)inputPort >= InputPorts.Count) return false;
		if (PendingPurchase) return Kind == BuildingKind.ResearchLab && item is { Id: ResearchManager.TransceiverId, PackingLevel: 0 } && PendingPartsDemand.Transceivers > 0;
		if (Kind == BuildingKind.Warehouse) return FindWarehouseStorageSpace(item) >= 0;
		if (Kind == BuildingKind.CorridorPort) return TransportInputFree(inputPort);
		return _machine?.CanAccept(item, arrivalTick) ?? (!Definition.RequiresRecipeSelection && Definition.Accepts(item));
	}

	internal bool CanRestoreInput(int port, ItemDefinition item, int? destinationSlot = null) =>
		!Definition.IsBox && (uint)port < InputPorts.Count && !_reservedInputs[ReservationSlot(port)].Active &&
		(Kind == BuildingKind.Belt ? _beltState!.Inputs[DirectionalPort(port)] == null && Definition.Accepts(item) :
		Kind == BuildingKind.Warehouse ? WarehouseRestoreSlot(item, destinationSlot) >= 0 :
		Kind == BuildingKind.Uploader ? _machine!.CanAccept(item, destinationSlot: destinationSlot) :
		(!Definition.IsTransport || TransportInputFree(port)) && CanAcceptAt(port, item));

	private ItemDefinition? OutputItem(int portIndex)
	{
		if (Kind == BuildingKind.CorridorPort) return _portOutputs[0];
		if (Kind == BuildingKind.Belt) return _sendingRoutes == 0 ? _beltState!.Output : null;
		if (Definition.IsTransport) return _junctionOutputs[portIndex];
		if (Kind == BuildingKind.Warehouse) return _warehouseOutputs[portIndex].Item;
		if (Definition.SourceItemId != null) return _sourceOutputs[portIndex].Item;
		return _output.Count != 0 ? _output[0] : null;
	}

	internal int NextWarehouseOutput(string itemId) => _nextOutputByItem!.GetValueOrDefault(itemId);

	internal bool StageWarehouseOutput(int port, ItemDefinition? requested = null)
	{
		if (!IsOutputEnabled(port) || (_sendingRoutes & (1 << port)) != 0 || _warehouseOutputs[port].Count != 0) return false;
		if (_outputFilters[port] is not string id) return false;
		int source = FindWarehouseStock(id, requested);
		if (source < 0) return false;
		ref var stock = ref _warehouseStock[source];
		_warehouseOutputSources[port] = source;
		_warehouseOutputs[port] = new(stock.Item, 1);
		stock = stock.WithCounts(stock.Count - 1, stock.Reserved + 1);
		return true;
	}

	private void ReleaseWarehouseOutput(int port, bool returnItem)
	{
		ref var stock = ref _warehouseStock[_warehouseOutputSources[port]];
		stock = stock.WithCounts(stock.Count + (returnItem ? 1 : 0), stock.Reserved - 1);
		_warehouseOutputs[port] = default;
		_sendingRoutes &= ~(1 << port);
	}

	private int FindWarehouseStock(string id, ItemDefinition? requested = null)
	{
		for (int i = 0; i < _warehouseStock.Length; i++)
			if (_warehouseStock[i].Count > 0 && _warehouseStock[i].Item?.Id == id &&
				(requested == null || SameItem(_warehouseStock[i].Item, requested))) return i;
		return -1;
	}

	private void StageRequestedWarehouseOutput(int port, ItemDefinition item)
	{
		if (_warehouseOutputs[port].Count != 0)
		{
			if (SameItem(_warehouseOutputs[port].Item, item)) return;
			ReleaseWarehouseOutput(port, returnItem: true);
		}
		if (FindWarehouseStock(item.Id, item) < 0)
		{
			// A port without downstream demand cannot hold the last item of this type.
			for (int i = 0; i < _warehouseOutputs.Length; i++)
			{
				if (!SameItem(_warehouseOutputs[i].Item, item)) continue;
				ReleaseWarehouseOutput(i, returnItem: true);
				break;
			}
		}
		StageWarehouseOutput(port, item);
	}

internal ItemDefinition BeginDelivery(int portIndex, ItemDefinition item, long tick, bool inFlight = true)
{
	if (Definition.IsTransport)
	{
		_sendingRoutes |= 1 << portIndex;
		_isProducing = true;
		if (Kind == BuildingKind.Belt) _beltState!.Output = null;
		else if (Kind == BuildingKind.CorridorPort) _portOutputs[0] = null;
		else
		{
			_junctionOutputs[portIndex] = null;
			_junctionOutputReadyTicks[portIndex] = checked(tick + Definition.HalfTransferTicks);
		}
	}
	if (_machine != null)
	{
		_machine.TakeOutput(item, tick, Kind == BuildingKind.Buyer ? portIndex : -1);
		return inFlight ? ItemManager.Instance.Copy(item) : item;
	}
	if (Kind == BuildingKind.Warehouse)
	{
		StageRequestedWarehouseOutput(portIndex, item);
		item = _warehouseOutputs[portIndex].Item!;
		_warehouseOutputs[portIndex] = default;
		_sendingRoutes |= 1 << portIndex;
		_nextOutputByItem![item.Id] = (portIndex + 1) % OutputPorts.Count;
		return inFlight ? ItemManager.Instance.Copy(item) : item;
	}
	if (Definition.SourceItemId != null)
	{
		_sourceOutputs[portIndex] = default;
		RestockSourceOutput();
	}
	else if (!Definition.IsTransport) _output.Clear();
	return inFlight ? ItemManager.Instance.Copy(item) : item;
}

	private void EndTransportDelivery(int portIndex)
	{
		_sendingRoutes &= ~(1 << portIndex);
		_isProducing = _sendingRoutes != 0;
	}

	internal void CancelDelivery(int portIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(portIndex);
		if (_beltState is { } belt) belt.Output = item;
		else if (Kind == BuildingKind.CorridorPort) _portOutputs[0] = item;
		else if (Definition.IsTransport) _junctionOutputs[portIndex] = item;
		if (Kind == BuildingKind.Warehouse) ReleaseWarehouseOutput(portIndex, returnItem: true);
		else if (_machine != null) _machine.ReturnOutput(item, Kind == BuildingKind.Buyer ? portIndex : -1);
		else if (Definition.SourceItemId != null)
		{
			_input.Add(item);
			RestockSourceOutput();
		}
	}

	internal ItemDefinition? DisplayInput()
	{
		return _machine?.DisplayInput() ?? (_input.Count == 0 ? null : _input[0]);
	}

	internal ItemDefinition? DisplayOutput()
	{
		if (Kind == BuildingKind.Belt) return _beltState!.Output;
		if (Kind == BuildingKind.CorridorPort) return _portOutputs[0];
		if (_machine is { } machine)
			for (int i = 0; i < machine.OutputSlotCount; i++)
				if (machine.GetBufferedOutput(i) is { } item) return item;
		if (Definition.SourceItemId != null)
			for (int i = 0; i < _sourceOutputs.Length; i++) if (_sourceOutputs[i].Item is { } item) return item;
		return _output.Count == 0 ? null : _output[0];
	}


	internal void RestockSourceOutput()
	{
		_isProducing = false;
		if (_input.Count == 0 || _sourceOutputs.Length == 0) return;
		for (int offset = 0; offset < _sourceOutputs.Length && _input.Count != 0; offset++)
		{
			int port = (_sourceOutputCursor + offset) % _sourceOutputs.Length;
			if (!IsOutputEnabled(port) || _sourceOutputs[port].Count != 0) continue;
			_sourceOutputs[port] = new(_input[^1], 1);
			_sourceOutputCursor = (port + 1) % _sourceOutputs.Length;
			_input.RemoveAt(_input.Count - 1);
			_isProducing = true;
		}
	}

	internal ItemDefinition? GetDispatchItem(int outputPort, PlacedBuilding receiver, int inputPort, IReadOnlyList<string>? edgeResources, long tick, bool stagedOnly = false)
	{
		if (!PoweredOn || !receiver.PoweredOn || Definition.IsBox || !IsOutputEnabled(outputPort) || receiver.LogisticsInputOnly && !Definition.IsTransport) return null;
		if (_junctionOutputReadyTicks.Length != 0 && tick < _junctionOutputReadyTicks[outputPort]) return null;
		long? arrivalTick = receiver.Machine != null ? checked(tick + Definition.TravelTicksTo(receiver.Definition)) : null;
		if (_machine is { } machine)
		{
			if (Kind == BuildingKind.Buyer)
				return (uint)outputPort < machine.OutputSlotCount && machine.GetDispatchableOutput(outputPort, tick) is { } buyerProduct && Eligible(buyerProduct) ? buyerProduct : null;
			for (int i = 0; i < machine.OutputSlotCount; i++)
				if (machine.GetDispatchableOutput(i, tick) is { } product && Eligible(product)) return product;
			return null;
		}
		if (Kind == BuildingKind.Warehouse)
		{
			if ((_sendingRoutes & (1 << outputPort)) != 0 || _outputFilters[outputPort] is not string filter) return null;
			if (_warehouseOutputs[outputPort] is { Count: > 0, Item: { } local } && local.Id == filter && Eligible(local)) return local;
			if (stagedOnly) return null;
			foreach (var slot in _warehouseStock)
				if (slot.Count > 0 && slot.Item is { } stock && stock.Id == filter && Eligible(stock)) return stock;
			foreach (var slot in _warehouseOutputs)
				if (slot.Count > 0 && slot.Item is { } staged && staged.Id == filter && Eligible(staged)) return staged;
			return null;
		}
		return OutputItem(outputPort) is { } item && Eligible(item) ? item : null;

		bool Eligible(ItemDefinition item) =>
			AllowsOutputItem(outputPort, item.Id) &&
			(edgeResources == null || edgeResources.Contains(item.Id)) && receiver.CanAcceptAt(inputPort, item, arrivalTick);
	}

	internal void CompleteOutputDelivery(int outputPortIndex, ItemDefinition item)
	{
		if (Definition.IsTransport) EndTransportDelivery(outputPortIndex);
		if (Kind == BuildingKind.Warehouse) ReleaseWarehouseOutput(outputPortIndex, returnItem: false);
		else if (_machine != null) _machine.CompleteOutput(item, Kind == BuildingKind.Buyer ? outputPortIndex : -1);
		else if (Definition.SourceItemId != null) RestockSourceOutput();
		else if (!Definition.IsTransport) _output.Clear();
	}

	internal void AcceptDelivery(int inputPortIndex, ItemDefinition item, long tick)
	{
		ReleaseInput(inputPortIndex, arrived: true, tick);
		if (Kind == BuildingKind.CorridorPort) TransferPartner!._portOutputs[0] = item;
		else if (Definition.IsTransport) PlaceTransportInput(inputPortIndex, item);
		else if (_machine == null && Kind != BuildingKind.Warehouse) _input.Add(item);
	}

	private void PlaceTransportInput(int port, ItemDefinition item)
	{
		if (_beltState != null)
		{
			int slot = DirectionalPort(port);
			_beltState.Inputs[slot] = item;
			_beltState.NextInput = (slot + 1) % _beltState.Inputs.Length;
		}
		else if (Kind == BuildingKind.Crossing) _crossingInputs[port] = item;
		else _input.Add(item);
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
			PowerOffTick = _insideBox ? null : PowerOffTick,
			RemainingStock = RemainingStock,
			IsProducing = _isProducing,
			InputBuffer = _input.ConvertAll(item => item.Serialize()),
			OutputBuffer = _output.ConvertAll(item => item.Serialize()),
			BeltInputs = _beltState == null ? Array.Empty<ItemSaveData?>() : SerializeSlotArray(_beltState.Inputs),
			BeltOutputs = _beltState == null ? null : [_beltState.Output?.Serialize()],
			BeltAReadyTick = _beltState?.ReadyTick ?? 0,
			BeltIntakeReadyTick = _beltState?.IntakeReadyTick ?? 0,
			BeltNextInput = _beltState?.NextInput ?? 0,
			BeltMotionVersion = _beltState == null ? 0 : BuildingSaveData.CurrentBeltMotionVersion,
			BeltIntakePort = _beltState?.MovingPort ?? -1,
			BeltMovingItem = _beltState?.MovingItem?.Serialize(),
			SplitterOutputs = Kind == BuildingKind.Splitter ? SerializeSlotArray(_junctionOutputs) : null,
			PortOutputs = Kind == BuildingKind.CorridorPort ? SerializeSlotArray(_portOutputs) : null,
			CrossingInputs = SerializeSlotArray(_crossingInputs),
			CrossingOutputs = Kind == BuildingKind.Crossing ? SerializeSlotArray(_junctionOutputs) : Array.Empty<ItemSaveData?>(),
			JunctionMotions = _junctionMotions.Length == 0 ? null : Array.ConvertAll(_junctionMotions,
				motion => motion.Item is { } cargo ? new JunctionMotionSaveData(cargo.Serialize(), motion.ReadyTick, motion.DurationTicks) : null),
			JunctionInputReadyTicks = _junctionInputReadyTicks.Length == 0 ? null : (long[])_junctionInputReadyTicks.Clone(),
			JunctionOutputReadyTicks = _junctionOutputReadyTicks.Length == 0 ? null : (long[])_junctionOutputReadyTicks.Clone(),
			InputSlots = SerializeBufferSlots(_warehouseStock),
			OutputSlots = Kind == BuildingKind.Warehouse ? SerializeBufferSlots(_warehouseOutputs, _warehouseOutputSources) :
				Definition.SourceItemId != null ? SerializeBufferSlots(_sourceOutputs) : null,
			PriorityOutputPort = _priorityOutputPort,
			DisabledOutputMask = _disabledOutputMask,
			LogisticsInputOnly = _logisticsInputOnly,
			NextSplitterOutputPort = NextSplitterOutputPort,
			NextOutputByItem = _nextOutputByItem != null ? new Dictionary<string, int>(_nextOutputByItem, StringComparer.Ordinal) : null,
			OutputFilters = (string?[])_outputFilters.Clone(),
			OutputAllowlists = Kind == BuildingKind.Splitter ? _outputAllowlists.Select(ids => ids?.ToArray()).ToArray() : null,
			SelectedRecipeId = SelectedRecipeId,
			UploadTargetSlot = _machine?.UploadTargetSlot,
			InputSlotFilters = SerializeInputSlotFilters(),
			BlueprintId = _blueprint?.Id,
			PendingPurchase = PendingPurchase,
			PendingPurchasePrice = PendingPurchasePrice,
			DeliveredEnginesLv1 = DeliveredParts.Engines.Level1,
			DeliveredEnginesLv2 = DeliveredParts.Engines.Level2,
			DeliveredSmallEngines = DeliveredParts.SmallEngines,
			DeliveredTransceivers = DeliveredParts.Transceivers,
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
		var definition = MachineManager.Instance.Create(data.Kind, data.Variant);
		var building = new PlacedBuilding(definition, new Vector2I(data.CellX, data.CellY), data.Rotation, data.Mirrored, insideBox, preload: false)
		{
			PowerOffTick = data.PowerOffTick,
			_isProducing = !definition.IsBox && !definition.ProcessingLevel.HasValue && data.IsProducing,
			PendingPurchasePrice = data.PendingPurchase ? data.PendingPurchasePrice ?? definition.PlacementPrice : null,
			DeliveredParts = new(new(data.DeliveredEnginesLv1, data.DeliveredEnginesLv2), data.DeliveredSmallEngines, data.DeliveredTransceivers),
			_legacyWarehousePorts = data.Kind == BuildingKind.Warehouse && data.OutputSlots == null,
			_priorityOutputPort = data.Kind == BuildingKind.Splitter ? data.PriorityOutputPort : null,
			_disabledOutputMask = data.DisabledOutputMask & ((1 << definition.OutputPorts.Count) - 1),
			_logisticsInputOnly = data.Kind == BuildingKind.Belt && data.LogisticsInputOnly,
			NextSplitterOutputPort = definition.OutputPorts.Count > 0 ? Math.Clamp(data.NextSplitterOutputPort, 0, definition.OutputPorts.Count - 1) : 0,
		};
		if (definition.RequiresRecipeSelection)
		{
			string? id = data.SelectedRecipeId ?? InferLegacyRecipe(data, definition);
			if (id != null && !building.RestoreRecipeSelection(id)) throw new ArgumentException($"Unknown saved recipe '{id}' for {definition.Kind}.");
			if (id == null && (data.Processing is { } processing && processing.PendingFunds != 0 || data.Machine is { PendingFunds: not 0 } || data.IsProducing))
				throw new ArgumentException("Saved manufacturing activity has no identifiable recipe.");
		}
		building.RestoreInputSlotFilters(data.InputSlotFilters, data.PurchaseItemId);
		building.RestoreUploadTargetSlot(data.UploadTargetSlot);

		if (building._machine is { } machine)
		{
			if (data.Processing is { } state) machine.Restore(state);
			else if (data.Machine is { } legacy) machine.RestoreLegacy(legacy);
			else machine.Restore(MigrateMachineBuffers(data, machine));
		}
		else if (definition.SourceItemId is string sourceId)
		{
			int staged = 0;
			if (data.OutputSlots is { } outputSlots && outputSlots.Length == building._sourceOutputs.Length)
			{
				for (int port = 0; port < outputSlots.Length; port++)
				{
					if (outputSlots[port] is not { Count: > 0, PackingLevel: >= 0 } saved || saved.ItemId != sourceId ||
						!ItemManager.Instance.TryGetInfo(sourceId, out _)) continue;
					int count = Math.Min(saved.Count, definition.OutputStackLimit);
					building._sourceOutputs[port] = new(ItemManager.Instance.Create(sourceId, saved.PackingLevel), count);
					staged += count;
				}
			}
			else if (data.OutputBuffer is { Count: > 0 } && data.OutputBuffer[0]?.Id == sourceId &&
				ItemDefinition.DeserializeOrNull(data.OutputBuffer[0]) is { } output)
			{
				building._output.Add(output);
				if (building._sourceOutputs.Length != 0)
				{
					building._sourceOutputs[0] = new(output, Math.Min(1, definition.OutputStackLimit));
					staged = building._sourceOutputs[0].Count;
					building._output.Clear();
				}
			}
			if (data.InputBuffer is { Count: > 0 } inputs)
			{
				foreach (var saved in inputs)
				{
					if (building._input.Count + building._output.Count + staged >= building.InputCapacity) break;
					if (saved?.Id == sourceId && ItemDefinition.DeserializeOrNull(saved) is { } input) building._input.Add(input);
				}
			}
			else
			{
				// Legacy saves held total stock, including the staged output, without individual inputs.
				int count = Math.Clamp(data.RemainingStock - staged - building._output.Count, 0,
					building.InputCapacity - staged - building._output.Count);
				for (int i = 0; i < count; i++) building._input.Add(ItemManager.Instance.Create(sourceId));
			}
		}
		else if (!definition.IsBox && building.Kind is not (BuildingKind.Warehouse or BuildingKind.Belt or BuildingKind.CorridorPort))
		{
			RestoreItems(data.InputBuffer, building._input);
			RestoreItems(data.OutputBuffer, building._output);
		}

		if (building._beltState is { } belt) building.RestoreBelt(data, belt);
		DeserializeSlotArray(data.CrossingInputs, building._crossingInputs);
		DeserializeSlotArray(data.PortOutputs, building._portOutputs);
		DeserializeSlotArray(data.SplitterOutputs ?? data.CrossingOutputs, building._junctionOutputs);
		if (data.JunctionInputReadyTicks is { } inputsReady)
			Array.Copy(inputsReady, building._junctionInputReadyTicks, Math.Min(inputsReady.Length, building._junctionInputReadyTicks.Length));
		if (data.JunctionOutputReadyTicks is { } outputsReady)
			Array.Copy(outputsReady, building._junctionOutputReadyTicks, Math.Min(outputsReady.Length, building._junctionOutputReadyTicks.Length));
		if (data.JunctionMotions is { } motions)
		{
			for (int port = 0; port < Math.Min(motions.Length, building._junctionMotions.Length); port++)
				if (motions[port] is { } motion && ItemDefinition.DeserializeOrNull(motion.Item) is { } item)
					// Previously junctions took a whole belt period per half-cell. Finish those motions at their saved speed.
					building._junctionMotions[port] = new(item, motion.ReadyTick, motion.DurationTicks > 0 ? motion.DurationTicks : definition.TransferTicks);
		}
		else building._legacyJunctionOutput = building._junctionOutputs.Length != 0;

		if (building.Kind == BuildingKind.Warehouse) building.RestoreWarehouse(data);
		else if (building.Kind == BuildingKind.Splitter)
			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				if (data.OutputAllowlists != null && port < data.OutputAllowlists.Length)
					building.SetOutputAllowlist(port, data.OutputAllowlists[port]);
				else if (data.OutputFilters != null && port < data.OutputFilters.Length && data.OutputFilters[port] is string legacy)
					building.SetOutputAllowlist(port, [legacy]);
			}
		if (definition.IsBox && !string.IsNullOrEmpty(data.BlueprintId))
		{
			var resolver = blueprintResolver ?? (id => BlueprintManager.Instance?.Get(id));
			var blueprint = resolver(data.BlueprintId);
			if (data.Box is { Definition: { } installed } snapshot && installed.Revision == snapshot.Revision &&
				installed.Devices.Any(d => d.Layout.HasLegacyUploaderSlots))
			{
				if (blueprint != null) BlueprintCompiler.PreserveUploaderRevision(installed, blueprint.Compiled);
				if (blueprint == null || blueprint.Compiled.LegacyUploaderRevision != snapshot.Revision)
				{
					// A deleted or revised library entry can leave the installed graph as the only copy.
					BlueprintCompiler.UpgradeInstalledUploader(installed);
					snapshot.Revision = installed.Revision;
				}
			}
			if ((building.PendingPurchase || blueprint == null) && data.Box?.Definition is { } planned &&
				planned.Revision == data.Box.Revision && blueprint?.Compiled.Revision != planned.Revision &&
				(blueprint == null || !BlueprintCompiler.MatchesPreviousRevision(blueprint.Compiled, planned.Revision)))
				blueprint = new BoxBlueprint { Id = data.BlueprintId, Name = blueprint?.DisplayName ?? data.BlueprintId, Level = definition.BoxLevel, Compiled = planned };
			if (blueprint != null && blueprint.Level == definition.BoxLevel)
			{
				bool locked = ResearchManager.Instance.IsBlueprintLocked(blueprint);
				building.SetBlueprint(blueprint, locked, building.PrepareBlueprint(blueprint, locked));
			}
		}
		var delivered = building.DeliveredParts;
		if (!delivered.Covers(default) ||
			!(building.PendingPurchase ? building.ConstructionParts : default).Covers(delivered))
			throw new ArgumentException("Invalid materials deposited at a construction plan.");
		return building;
	}

	private static string? InferLegacyRecipe(BuildingSaveData data, BuildingDefinition definition)
	{
		if (data.Processing?.Jobs is { Count: > 0 } jobs) return jobs[0].RecipeId;
		if (data.Machine?.Jobs.FirstOrDefault(job => job != null) is { } active)
			return active.RecipeId ?? definition.Recipes[active.RecipeIndex].Id;
		string? ingredient = data.Processing?.Inputs.FirstOrDefault()?.ItemId ?? data.Machine?.Inputs.Keys.FirstOrDefault()
			?? data.InputSlots?.ElementAtOrDefault(data.ProcessingSlot)?.ItemId ?? data.InputBuffer?.FirstOrDefault()?.Id;
		string? product = data.Processing?.Outputs.FirstOrDefault()?.ItemId ?? data.Machine?.Outputs.Keys.FirstOrDefault()
			?? data.Machine?.ReservedOutputs.Keys.FirstOrDefault() ?? data.OutputSlots?.FirstOrDefault(s => s != null)?.ItemId ?? data.OutputBuffer?.FirstOrDefault()?.Id;
		if (ingredient == null && product == null) return null;
		foreach (var recipe in definition.Recipes)
			if (ingredient != null ? recipe.Inputs.Any(a => a.ResourceId == ingredient) : recipe.Outputs.Any(a => a.ResourceId == product)) return recipe.Id;
		throw new ArgumentException($"Saved inventory for {definition.Kind} does not match any supported recipe.");
	}

	private void RestoreBelt(BuildingSaveData data, BeltState belt)
	{
		int version = data.BeltMotionVersion;
		_legacyBeltOutput = version < BuildingSaveData.CurrentBeltMotionVersion;
		DeserializeSlotArray(data.BeltInputs, belt.Inputs);
		if (belt.HasWaitingItem) belt.IntakeReadyTick = data.BeltIntakeReadyTick;
		int movingPort = data.BeltIntakePort;
		if (version < 3)
		{
			// The old dual latch was [A,B]; the earlier list was [B,A].
			belt.Output = ItemDefinition.DeserializeOrNull(data.BeltOutputs is { } pair
				? pair.ElementAtOrDefault(1) : data.OutputBuffer?.ElementAtOrDefault(0));
			belt.MovingItem = ItemDefinition.DeserializeOrNull(data.BeltOutputs is { } center
				? center.ElementAtOrDefault(0) : data.OutputBuffer?.ElementAtOrDefault(1));
			int next = Math.Clamp(data.NextInputPort, 0, 2);
			movingPort = DirectionalPort((next + 2) % 3);
			if (Mirrored) (belt.Inputs[1], belt.Inputs[2]) = (belt.Inputs[2], belt.Inputs[1]);
			belt.NextInput = DirectionalPort(next);
		}
		else
		{
			belt.Output = ItemDefinition.DeserializeOrNull(data.BeltOutputs?.ElementAtOrDefault(0));
			belt.NextInput = Math.Clamp(data.BeltNextInput, 0, 2);
			if (version >= BuildingSaveData.CurrentBeltMotionVersion)
				belt.MovingItem = ItemDefinition.DeserializeOrNull(data.BeltMovingItem);
			else if ((uint)movingPort < belt.Inputs.Length && data.BeltAReadyTick > 0)
			{
				// Version 3 kept the moving item in the directional waiting slot.
				belt.MovingItem = belt.Inputs[movingPort];
				belt.Inputs[movingPort] = null;
			}
		}
		if (belt.MovingItem != null)
		{
			belt.MovingPort = (uint)movingPort < belt.Inputs.Length ? movingPort : 0;
			belt.ReadyTick = Math.Max(0, data.BeltAReadyTick);
		}
	}

	private void RestoreWarehouse(BuildingSaveData data)
	{
		if (data.InputSlots is { } currentSlots && currentSlots.Length == _warehouseStock.Length)
		{
			for (int i = 0; i < currentSlots.Length; i++)
				if (currentSlots[i] is { Count: > 0, PackingLevel: >= 0 } saved && ItemManager.Instance.TryGetInfo(saved.ItemId, out _))
					_warehouseStock[i] = new(ItemManager.Instance.Create(saved.ItemId, saved.PackingLevel), Math.Min(saved.Count, Definition.InputStackLimit));
		}
		else
		{
			// Merge the old main inventory and any stock waiting in its separate input buffer.
			if (data.Inventory != null)
				foreach (var (id, count) in data.Inventory) RestoreWarehouseStock(id, count);
			if (data.InputSlots != null)
			{
				foreach (var saved in data.InputSlots)
					if (saved != null) RestoreWarehouseStock(saved.ItemId, saved.Count, saved.PackingLevel);
			}
			else if (data.InputBuffer != null)
			{
				foreach (var saved in data.InputBuffer)
					if (saved != null) RestoreWarehouseStock(saved.Id, 1, saved.PackingLevel);
			}
		}

		if (data.NextOutputByItem != null)
		{
			foreach (var (id, nextPort) in data.NextOutputByItem)
				if (ItemManager.Instance.TryGetInfo(id, out _))
				{
					int port = Math.Clamp(nextPort, 0, _warehouseOutputs.Length - 1);
					_nextOutputByItem![id] = _legacyWarehousePorts
						? (RestorePortIndex((port + _warehouseOutputs.Length - 1) % _warehouseOutputs.Length) + 1) % _warehouseOutputs.Length
						: port;
				}
		}

		if (data.OutputFilters != null)
			for (int i = 0; i < Math.Min(data.OutputFilters.Length, _outputFilters.Length); i++)
				if (data.OutputFilters[i] is string id && ItemManager.Instance.TryGetInfo(id, out _))
					_outputFilters[RestorePortIndex(i)] = id;

		if (data.OutputSlots == null) return;
		for (int port = 0; port < Math.Min(data.OutputSlots.Length, _warehouseOutputs.Length); port++)
		{
			if (data.OutputSlots[port] is not { Count: > 0, PackingLevel: >= 0 } saved ||
				!ItemManager.Instance.TryGetInfo(saved.ItemId, out _)) continue;
			var item = ItemManager.Instance.Create(saved.ItemId, saved.PackingLevel);
			if (IsOutputEnabled(port) && saved.ItemId == _outputFilters[port] && RestoreWarehouseOutputReservation(port, item!, saved.WarehouseSourceSlot))
				_warehouseOutputs[port] = new(item, 1);
			else
				RestoreWarehouseStock(saved.ItemId, saved.Count, saved.PackingLevel);
		}
	}

	private void RestoreWarehouseStock(string id, int count, int packingLevel = 0)
	{
		if (count <= 0 || packingLevel < 0 || !ItemManager.Instance.TryGetInfo(id, out _)) return;
		var item = ItemManager.Instance.Create(id, packingLevel);
		while (count > 0)
		{
			int index = FindWarehouseStorageSpace(item);
			if (index < 0) return;
			ref var stock = ref _warehouseStock[index];
			int take = Math.Min(count, Definition.InputStackLimit - stock.Count - stock.Reserved);
			stock = new(item, stock.Count + take, stock.Reserved);
			count -= take;
		}
	}

	private int WarehouseRestoreSlot(ItemDefinition item, int? savedIndex)
	{
		if (savedIndex is not int index) return FindWarehouseStorageSpace(item);
		if ((uint)index >= _warehouseStock.Length) return -1;
		var slot = _warehouseStock[index];
		return (slot.Item == null || SameItem(slot.Item, item)) && slot.Count + slot.Reserved < Definition.InputStackLimit ? index : -1;
	}

	private bool RestoreWarehouseOutputReservation(int port, ItemDefinition item, int? savedIndex)
	{
		int index = WarehouseRestoreSlot(item, savedIndex);
		if (index < 0) return false;
		_warehouseOutputSources[port] = index;
		ref var stock = ref _warehouseStock[index];
		stock = new(item, stock.Count, stock.Reserved + 1);
		return true;
	}

	private static BufferSlotSaveData?[]? SerializeBufferSlots(BufferSlot[] slots, int[]? warehouseSources = null)
	{
		if (slots.Length == 0) return null;
		var result = new BufferSlotSaveData?[slots.Length];
		for (int i = 0; i < slots.Length; i++)
			if (slots[i].Item is { } item) result[i] = new()
			{
				ItemId = item.Id, PackingLevel = item.PackingLevel, Count = slots[i].Count,
				WarehouseSourceSlot = warehouseSources is { Length: > 0 } ? warehouseSources[i] : null,
			};
		return result;
	}

	private static void RestoreItems(List<ItemSaveData>? savedItems, List<ItemDefinition> buffer)
	{
		if (savedItems == null) return;
		foreach (var saved in savedItems)
			if (ItemDefinition.DeserializeOrNull(saved) is { } item) buffer.Add(item);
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
		int activePackingLevel = data.InputSlots is { } inputSlots
			? (uint)data.ProcessingSlot < inputSlots.Length ? inputSlots[data.ProcessingSlot]?.PackingLevel ?? 0 : 0
			: data.InputBuffer is { Count: > 0 } inputItems ? inputItems[0]?.PackingLevel ?? 0 : 0;
		if (activeItem == null || !(data.ProcessingDurationSeconds > 0) || !double.IsFinite(data.ProcessingElapsedSeconds) ||
			!state.Inputs.Exists(slot => slot.ItemId == activeItem && slot.PackingLevel == activePackingLevel))
			return state;
		foreach (var option in machine.Recipes)
		{
			foreach (var ingredient in option.Recipe.Inputs)
			{
				if (!ingredient.Matches(ItemManager.Instance.Create(activeItem, activePackingLevel))) continue;
				state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ItemId = activeItem, PackingLevel = activePackingLevel,
					ElapsedSeconds = Math.Max(0, data.ProcessingElapsedSeconds), DurationSeconds = data.ProcessingDurationSeconds });
				return state;
			}
		}
		return state;

		static void RestoreStacks(BufferSlotSaveData?[]? slots, List<ItemSaveData>? items, List<ProcessingSlotSaveData> result)
		{
			if (slots != null)
			{
				foreach (var slot in slots)
					if (slot is { Count: > 0, PackingLevel: >= 0 } && ItemManager.Instance.TryGetInfo(slot.ItemId, out _)) Add(result, slot.ItemId, slot.Count, slot.PackingLevel);
			}
			else if (items != null)
			{
				foreach (var item in items)
					if (item is { Id.Length: > 0, PackingLevel: >= 0 } && ItemManager.Instance.TryGetInfo(item.Id, out _)) Add(result, item.Id, 1, item.PackingLevel);
			}
		}

		static void Add(List<ProcessingSlotSaveData> slots, string id, int count, int packingLevel)
		{
			foreach (var slot in slots)
				if (slot.ItemId == id && slot.PackingLevel == packingLevel)
				{
					slot.Count = checked(slot.Count + count);
					return;
				}
			slots.Add(new() { ItemId = id, PackingLevel = packingLevel, Count = count });
		}
	}

	internal int RestorePortIndex(int port) => _legacyWarehousePorts
		? MachineManager.RestoreWarehouseDirection(port, Rotation, Mirrored) : port;

	internal bool RestoreOutgoingDelivery(int port, ItemDefinition item, bool migrateMachine, bool nativeSlotSave, int? warehouseSource = null)
	{
		if (Definition.IsBox || (uint)port >= OutputPorts.Count) return false;
		if (_machine is { } machine)
			return migrateMachine ? machine.RestoreLegacyShipment(item, nativeSlotSave) : machine.ReservedShipmentCount(item) > 0;
		if (_beltState is { Output: { } queued } belt)
		{
			if (!_legacyBeltOutput || !SameItem(queued, item)) return false;
			// Old saves kept a copy of the outgoing shipment at B until arrival.
			belt.Output = null;
		}
		if (_junctionOutputs.Length != 0)
		{
			var buffered = Kind == BuildingKind.Splitter && _legacyJunctionOutput && _output.Count != 0 ? _output[0] : _junctionOutputs[port];
			if (buffered != null)
			{
				if (!_legacyJunctionOutput || !SameItem(buffered, item)) return false;
				if (Kind == BuildingKind.Splitter) _output.Clear();
				_junctionOutputs[port] = null;
			}
		}
		if (Kind == BuildingKind.Warehouse &&
			(_warehouseOutputs[port].Count != 0 || !RestoreWarehouseOutputReservation(port, item, warehouseSource))) return false;
		if (Definition.IsTransport || Kind == BuildingKind.Warehouse) _sendingRoutes |= 1 << port;
		return true;
	}

	internal void FinishRestoring()
	{
		_legacyWarehousePorts = false;
		_legacyBeltOutput = false;
		_legacyJunctionOutput = false;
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
