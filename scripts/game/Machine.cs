#nullable enable
using System;
using System.Collections.Generic;

public sealed class MachineJobState
{
	public int RecipeIndex { get; set; }
	public string? RecipeId { get; set; }
	public double ElapsedSeconds { get; set; } // Legacy save field.
}

// Read-only legacy shape: old saves stored pooled recipe groups and shipment counts.
public sealed class MachineState
{
	public Dictionary<string, int> Inputs { get; set; } = new(StringComparer.Ordinal);
	public Dictionary<string, int> Outputs { get; set; } = new(StringComparer.Ordinal);
	// Completed items currently in transit retain their output slots until the shipment settles.
	public Dictionary<string, int> ReservedOutputs { get; set; } = new(StringComparer.Ordinal);
	public bool KeepsActiveInputs { get; set; }
	public List<MachineJobState?> Jobs { get; set; } = new();
	public List<List<int>> RemainingBatches { get; set; } = new();
	public List<int> NextRecipes { get; set; } = new();
	public int NextGroup { get; set; }
	public int PendingFunds { get; set; }
}

public sealed class ProcessingSlotSaveData
{
	public string ItemId { get; set; } = "";
	public int PackingLevel { get; set; }
	public int? SlotIndex { get; set; }
	// Input counts include ingredients held by active jobs.
	public int Count { get; set; }
	// Only output shipments are saved here; incoming reservations come from world deliveries.
	public int Reserved { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
	public long LogisticsReadyTick { get; set; }
}

public sealed class ProcessingJobSaveData
{
	public string RecipeId { get; set; } = "";
	public int PackingLevel { get; set; }
	public string ItemId { get; set; } = "";
	public int ElapsedTicks { get; set; }
	public int? DurationTicks { get; set; }
	// Physical inputs already committed to this batch, in recipe order.
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public int[]? InputAmounts { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
	public bool StreamingStudy { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public double? ElapsedSeconds { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public double? DurationSeconds { get; set; }
}

public sealed class ProcessingStageSaveData
{
	public List<ProcessingSlotSaveData> Inputs { get; set; } = new();
	public List<ProcessingSlotSaveData> Outputs { get; set; } = new();
	public List<ProcessingJobSaveData> Jobs { get; set; } = new();
	public Credits PendingFunds { get; set; }
}

// Recipe IDs are unique within a core; each process claims only its own stage's slots.
internal sealed class ProcessingCore
{
	internal string Id { get; }
	internal (string Id, ProcessingStage Stage)[] Stages { get; }
	internal IReadOnlyList<CoreBoundaryRoute> EntryRoutes { get; }
	internal IReadOnlyList<CoreBoundaryRoute> ExitRoutes { get; }
	internal bool HasInternalSupply { get; }

	internal ProcessingCore(string id, (string Id, ProcessingStage Stage)[] stages,
		IReadOnlyList<CoreBoundaryRoute> entryRoutes, IReadOnlyList<CoreBoundaryRoute> exitRoutes, bool hasInternalSupply = false)
	{
		if (stages.Length == 0) throw new ArgumentException("A core must contain at least one processing stage.");
		if (stages.Length > 1)
		{
			var recipes = new HashSet<string>(StringComparer.Ordinal);
			foreach (var (_, stage) in stages)
				foreach (var recipe in stage.Recipes)
					if (recipe.Enabled && !recipes.Add(recipe.Recipe.Id)) throw new ArgumentException($"Duplicate recipe '{recipe.Recipe.Id}' in core '{id}'.");
		}
		Id = id;
		Stages = stages;
		EntryRoutes = entryRoutes;
		ExitRoutes = exitRoutes;
		HasInternalSupply = hasInternalSupply;
	}

	internal static ProcessingCore Native(ProcessingStage stage, int inputPorts, int outputPorts)
	{
		const string id = "0";
		var entries = new List<CoreBoundaryRoute>(inputPorts * stage.InputSlotCount);
		for (int port = 0; port < inputPorts; port++)
			foreach (var item in ItemManager.Instance.ItemIds)
				if (stage.InputSlotFor(item) is >= 0 and var slot)
					entries.Add(new(port, item, id, id, slot, Array.Empty<CompiledEdge>()));
		var exits = new List<CoreBoundaryRoute>(outputPorts * stage.OutputSlotCount);
		for (int port = 0; port < outputPorts; port++)
			foreach (var item in ItemManager.Instance.ItemIds)
				if (stage.OutputSlotFor(item) is >= 0 and var slot)
					exits.Add(new(port, item, id, id, slot, Array.Empty<CompiledEdge>()));
		return new(id, [(id, stage)], entries, exits);
	}
}

// A preallocated process for one recipe. Active jobs hold stage-local claims until settlement.
internal sealed class ProcessOption
{
	internal readonly record struct Claim(int Slot, ItemDefinition Item, int Amount);

	internal Recipe Recipe { get; }
	internal bool IsStudy => Recipe.ResearchOutputMultiplier != 0;
	internal bool IsAccelerating => IsStudy && ActiveItemId == ResearchManager.TransceiverId;
	internal int DurationTicks { get; set; }
	internal int ElapsedTicks { get; set; }
	internal bool Active { get; set; }
	internal int PackingLevel { get; set; }
	internal string? ActiveItemId { get; set; }
	internal int ActiveInputCount { get; set; }
	internal int ActiveOutputCount { get; set; }
	private readonly ProcessingStage _stage;
	internal bool Enabled => _stage.IsEnabled(this);
	internal readonly Claim[] Inputs;
	internal readonly Claim[] Outputs;
	internal readonly Claim[] ActiveInputs;
	internal readonly Claim[] ActiveOutputs;
	internal readonly int FundsCost;
	internal readonly int FundsYield;
	internal Credits FundsYieldAt(int packingLevel) => RecipeManager.Instance.ScalePacked(FundsYield, packingLevel);
	internal double DisplayFundsYield => FundsYield * Math.Pow(RecipeManager.Instance.UnitsPerPack, Active ? PackingLevel : 0);
	internal readonly bool LooseOnly;

	internal ProcessOption(ProcessingStage stage, Recipe recipe, Claim[] inputs, Claim[] outputs, int fundsCost, int fundsYield)
	{
		_stage = stage;
		Recipe = recipe;
		Inputs = inputs;
		Outputs = outputs;
		ActiveInputs = new Claim[recipe.Inputs.Count];
		ActiveOutputs = new Claim[stage.Definition.Kind == BuildingKind.Buyer ? stage.OutputSlotCount : recipe.Outputs.Count];
		FundsCost = fundsCost;
		FundsYield = fundsYield;
		foreach (var input in recipe.Inputs)
		{
			// Physical inputs share one packing level. Reject packs at admission, before they can block a slot.
			for (int i = 0; i < input.WildcardIds.Count; i++)
				if (input.WildcardIds[i] == RecipeManager.PackingLevelZeroWildcard) { LooseOnly = true; break; }
		}
		foreach (var output in recipe.Outputs)
			if (FoldingEngines.LevelOf(output.ResourceId) != 0) LooseOnly = true;
	}
}

internal sealed class ProcessingStage
{
	internal static readonly int LogisticsIntervalTicks = 2 * BuildingDefinition.HalfTransferTicksFor(BuildingKind.Belt, 0);
	internal static double LogisticsItemsPerMinute => (double)(BuildingManager.TicksPerSecond * 60) / LogisticsIntervalTicks;
	internal bool IsTradeStation => Definition.Kind is BuildingKind.Buyer or BuildingKind.Market;
	internal bool HasOutputCooldown => !IsTradeStation && Definition.Kind is not (BuildingKind.Packer or BuildingKind.Unpacker);

	private struct Slot
	{
		// Buffered/in-flight stock and the next job's output claim can have different types.
		internal ItemDefinition? Item;
		internal ItemDefinition? ClaimedItem;
		internal int Count;
		internal long LogisticsReadyTick;
		internal long? PhysicalArrivalTick;
		internal List<long>? ProcessArrivalTicks;
		internal int Reserved;
		internal int Occupied;

		internal readonly BufferSlot ForDisplay => new(Count != 0 || Reserved != 0 ? Item : ClaimedItem, Count, Reserved, Occupied);
	}

	internal void ResumeLogistics(long stopped, long delay)
	{
		foreach (ref var slot in _inputs.AsSpan())
		{
			if (slot.LogisticsReadyTick > stopped) slot.LogisticsReadyTick = checked(slot.LogisticsReadyTick + delay);
			if (slot.ProcessArrivalTicks is { } arrivals)
				for (int i = 0; i < arrivals.Count; i++) arrivals[i] = checked(arrivals[i] + delay);
		}
		foreach (ref var slot in _outputs.AsSpan())
			if (slot.LogisticsReadyTick > stopped) slot.LogisticsReadyTick = checked(slot.LogisticsReadyTick + delay);
	}
	private readonly Slot[] _inputs;
	private readonly Slot[] _outputs;
	private readonly ProcessOption[] _recipes;
	private readonly string?[] _inputFilters;
	private readonly IReadOnlyList<BufferSlotDefinition> _inputDefinitions;
	private readonly IReadOnlyList<BufferSlotDefinition> _outputDefinitions;
	private int _activeJobs;
	private int _buyerOutputCursor;
	private int _runningJobs; // Excludes finished jobs whose outputs cannot settle yet.
	private bool _blockedOnStart;
	private Credits _pendingFunds;
	internal ItemDefinition? LastSoldItem { get; private set; }
	internal bool IsPreview { get; set; }
	internal int? UploadTargetSlot { get; set; }
	// Kept separately from IsProducing: zero-duration recipes can commit entirely inside Start.
	internal long LastCompletedTick { get; private set; } = -1;
	internal bool IsAccelerating => PoweredOn && FirstActive is { IsAccelerating: true } active && active.ElapsedTicks < active.DurationTicks && !AccelerationNeedsProject;
	private bool AccelerationNeedsProject => !IsPreview && ResearchManager.Instance.Queue.Count == 0;
	internal bool AccelerationPaused => Definition.Kind == BuildingKind.ResearchLab && AccelerationNeedsProject && DisplayInput()?.Id == ResearchManager.TransceiverId;
	internal bool StudyPausedForStorage => Definition.Kind == BuildingKind.ResearchLab && !IsPreview &&
		ResearchManager.Instance.IsDataStorageFull && DisplayInput()?.Id != ResearchManager.TransceiverId;

	private readonly PlacedBuilding _device;
	internal bool PoweredOn => _device.PoweredOn;
	internal BuildingDefinition Definition => _device.Definition;
	internal IReadOnlyList<ProcessOption> Recipes => _recipes;
	internal int InputCount { get; private set; }
	internal int OutputCount { get; private set; }
	internal int InputSlotCount => _inputs.Length;
	internal int OutputSlotCount => _outputs.Length;

	private int InputLimit(int index) => _inputDefinitions[index].RecipeCapacity ?? Definition.InputStackLimit;
	private int OutputLimit(int index) => _outputDefinitions[index].RecipeCapacity ?? Definition.OutputStackLimit;
	internal int InputCapacity { get; }
	internal int OutputCapacity { get; }

	internal bool HasActiveJobs => _activeJobs != 0;
	internal bool IsProducing => PoweredOn && _runningJobs != 0 && !StudyPausedForStorage && !AccelerationPaused;
	internal bool IsOutputBlocked => _blockedOnStart || _activeJobs > _runningJobs;
	internal bool HasCommittedStock
	{
		get
		{
			if (_activeJobs != 0 || InputCount != 0 || OutputCount != 0 || _pendingFunds != 0) return true;
			foreach (ref readonly var slot in _inputs.AsSpan()) if (slot.Reserved != 0) return true;
			foreach (ref readonly var slot in _outputs.AsSpan()) if (slot.Reserved != 0) return true;
			return false;
		}
	}
	internal ProcessOption? FirstActive
	{
		get
		{
			if (_activeJobs != 0)
				foreach (var option in _recipes)
					if (option.Active) return option;
			return null;
		}
	}

	internal ProcessingStage(PlacedBuilding device, Recipe? selected = null)
	{
		_device = device;
		var definition = device.Definition;
		if (definition.RequiresRecipeSelection != (selected != null)) throw new ArgumentException("A primitive stage needs a selected recipe.");
		_inputDefinitions = selected == null ? definition.InputBufferSlots : RecipeSlots(selected.Inputs);
		_outputDefinitions = selected == null ? definition.OutputBufferSlots : RecipeSlots(selected.Outputs);
		_inputs = _inputDefinitions.Count == 0 ? Array.Empty<Slot>() : new Slot[_inputDefinitions.Count];
		_outputs = _outputDefinitions.Count == 0 ? Array.Empty<Slot>() : new Slot[_outputDefinitions.Count];
		_inputFilters = _inputs.Length == 0 ? Array.Empty<string?>() : new string?[_inputs.Length];
		for (int i = 0; i < _inputs.Length; i++)
		{
			_inputFilters[i] = _inputDefinitions[i].FilterItemId;
			InputCapacity += InputLimit(i);
		}
		for (int i = 0; i < _outputs.Length; i++) OutputCapacity += OutputLimit(i);
		_recipes = new ProcessOption[selected == null ? definition.Recipes.Count : 1];
		for (int i = 0; i < _recipes.Length; i++)
		{
			var recipe = selected ?? definition.Recipes[i];
			var inputClaims = BindClaims(recipe.Inputs, _inputDefinitions, definition.InputStackLimit, out int fundsCost);
			int fundsYield = 0;
			var outputClaims = definition.Kind == BuildingKind.Buyer ? Array.Empty<ProcessOption.Claim>() : BindClaims(recipe.Outputs, _outputDefinitions, definition.OutputStackLimit, out fundsYield);
			_recipes[i] = new(this, recipe, inputClaims, outputClaims, fundsCost, fundsYield);
		}
	}

	private static BufferSlotDefinition[] RecipeSlots(IReadOnlyList<ResourceAmount> amounts)
	{
		int count = 0;
		foreach (var amount in amounts) if (amount.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId)) count++;
		if (count == 0) return Array.Empty<BufferSlotDefinition>();
		var result = new BufferSlotDefinition[count];
		int i = 0;
		foreach (var amount in amounts)
			if (amount.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId))
				result[i++] = new(string.IsNullOrEmpty(amount.ResourceId) ? null : amount.ResourceId, checked(2 * amount.Amount));
		return result;
	}

	private static ProcessOption.Claim[] BindClaims(IReadOnlyList<ResourceAmount> amounts,
		IReadOnlyList<BufferSlotDefinition> slots, int defaultCapacity, out int funds)
	{
		funds = 0;
		int count = 0;
		foreach (var amount in amounts)
		{
			if (amount.ResourceId == RecipeManager.FundsId) { funds = amount.Amount; continue; }
			if (amount.ResourceId == RecipeManager.ResearchDataId) continue;
			if (!string.IsNullOrEmpty(amount.ResourceId))
			{
				if (FindSlot(slots, amount.ResourceId) >= 0) count++;
			}
			else foreach (var id in ItemManager.Instance.ItemIds) if (FindSlot(slots, id) >= 0) count++;
		}
		if (count == 0) return Array.Empty<ProcessOption.Claim>();
		var claims = new ProcessOption.Claim[count];
		int index = 0;
		foreach (var amount in amounts)
		{
			if (amount.ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId) continue;
			if (!string.IsNullOrEmpty(amount.ResourceId)) Bind(amount.ResourceId, amount.Amount);
			else foreach (var id in ItemManager.Instance.ItemIds) Bind(id, amount.Amount);
		}
		return claims;

		void Bind(string id, int amount)
		{
			int slot = FindSlot(slots, id);
			if (slot < 0) return;
			if (amount > (slots[slot].RecipeCapacity ?? defaultCapacity))
				throw new ArgumentException($"Recipe resource '{id}' cannot fit in its processing slot.");
			claims[index++] = new(slot, ItemManager.Instance.Create(id), amount);
		}
	}

	private static int FindSlot(IReadOnlyList<BufferSlotDefinition> slots, string resource)
	{
		int any = -1;
		for (int i = 0; i < slots.Count; i++)
		{
			if (slots[i].FilterItemId == resource) return i;
			if (any < 0 && slots[i].FilterItemId == null) any = i;
		}
		return any;
	}
	internal int InputSlotFor(string resource)
	{
		if (Definition.Kind != BuildingKind.Uploader)
			foreach (var option in _recipes)
				foreach (var claim in option.Inputs)
					if (claim.Item.Id == resource && InputSlotAccepts(claim.Slot, resource)) return claim.Slot;
		int any = -1;
		for (int i = 0; i < _inputFilters.Length; i++)
		{
			if (_inputFilters[i] == resource) return i;
			if (any < 0 && _inputFilters[i] == null) any = i;
		}
		return any;
	}
	internal int InputSlotFor(ItemDefinition item) => ReceivingSlot(item, 1);

	// Uploader slots are interchangeable stacks, not ingredient-specific lanes. Keep using
	// a compatible stack first; reservations bind the full identity, including packing level.
	private int ReceivingSlot(ItemDefinition item, int amount, long? arrivalTick = null, bool process = false)
	{
		if (Definition.Kind is BuildingKind.Market or BuildingKind.Buyer)
		{
			for (int i = 0; i < _inputs.Length; i++)
			{
				ref readonly var slot = ref _inputs[i];
				if (CanFitInput(i, item, amount) &&
					(arrivalTick is not long tick || Definition.Kind == BuildingKind.Buyer || CanSchedulePhysicalInput(in slot, tick))) return i;
			}
			return -1;
		}
		if (Definition.Kind != BuildingKind.Uploader) return InputSlotFor(item.Id);
		int empty = -1;
		for (int i = 0; i < _inputs.Length; i++)
		{
			ref readonly var slot = ref _inputs[i];
			if (!InputSlotAccepts(i, item.Id) || !CanFitInput(i, item, amount) ||
				arrivalTick is long tick && (process ? ProcessGap(in slot, tick) < 0 : !CanSchedulePhysicalInput(in slot, tick))) continue;
			if (slot.Count != 0 || slot.Reserved != 0) return i;
			if (empty < 0) empty = i;
		}
		return empty;
	}

	internal int ReservedInputSlot(ItemDefinition item, long? processArrival)
	{
		if (Definition.Kind != BuildingKind.Uploader) return InputSlotFor(item.Id);
		for (int i = 0; i < _inputs.Length; i++)
		{
			ref readonly var slot = ref _inputs[i];
			if (processArrival is long tick ? slot.ProcessArrivalTicks?.BinarySearch(tick) >= 0 :
				slot.Reserved > (slot.ProcessArrivalTicks?.Count ?? 0)) return i;
		}
		throw new InvalidOperationException("Uploader input reservation is missing.");
	}
	internal int OutputSlotFor(string resource) => Definition.Kind == BuildingKind.Buyer ? 0 : SlotFor(resource, output: true);
	internal int OutputSlotFor(ItemDefinition item) => OutputSlotFor(item.Id);
	internal int SlotFor(string resource, bool output)
	{
		foreach (var option in _recipes)
			foreach (var claim in output ? option.Outputs : option.Inputs)
				if (claim.Item.Id == resource) return claim.Slot;
		return -1;
	}


	internal BufferSlot GetInputSlot(int index) => _inputs[index].ForDisplay;
	internal string? GetInputSlotFilter(int index) => _inputFilters[index];
	internal string? GetOutputSlotFilter(int index) => _outputDefinitions[index].FilterItemId;

	internal void SetInputSlotFilter(int index, string? itemId)
	{
		if ((uint)index >= _inputs.Length) throw new ArgumentOutOfRangeException(nameof(index));
		if (_inputFilters[index] == itemId) return;
		if (Definition.Kind == BuildingKind.Market) throw new InvalidOperationException("Sales stations sell automatically; their input is not configurable.");
		if (itemId != null && (!ItemManager.Instance.TryGetInfo(itemId, out _) ||
			Definition.Kind == BuildingKind.Buyer && RecipeManager.Instance.FindPurchaseForItem(itemId) == null))
			throw new ArgumentException($"Unknown filter item '{itemId}'.", nameof(itemId));
		if (Definition.Kind != BuildingKind.Buyer && HasCommittedStock)
			throw new InvalidOperationException("Cannot change a physical input filter while the stage holds stock or reservations.");
		_inputFilters[index] = itemId;
	}

	private bool InputSlotAccepts(int index, string id) => _inputFilters[index] == null || _inputFilters[index] == id;
	private bool AcceptsInputItem(int index, ItemDefinition item) => InputSlotAccepts(index, item.Id) && Definition.Accepts(item) &&
		(item.PackingLevel == 0 || _recipes.Length != 1 || !_recipes[0].LooseOnly);

	internal bool IsEnabled(ProcessOption option)
	{
		if (!RecipeManager.Instance.IsUnlocked(option.Recipe.Id)) return false;
		if (Definition.Kind == BuildingKind.Uploader) return true;
		if (option.IsStudy) return true; // A physical sample need not have its manufacturing technology unlocked.
		if (Definition.Kind == BuildingKind.Buyer)
			return ItemManager.Instance.IsUnlocked(option.Recipe.Outputs[0].ResourceId) && _inputFilters[0] == option.Recipe.Outputs[0].ResourceId;
		foreach (var output in option.Recipe.Outputs)
			if (output.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId) &&
				!string.IsNullOrEmpty(output.ResourceId) && !ItemManager.Instance.IsUnlocked(output.ResourceId)) return false;
		foreach (var input in option.Recipe.Inputs)
		{
			if (input.ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId) continue;
			if (!string.IsNullOrEmpty(input.ResourceId))
			{
				if (!ItemManager.Instance.IsUnlocked(input.ResourceId) || InputSlotFor(input.ResourceId) < 0) return false;
				continue;
			}
			bool candidate = false;
			foreach (var claim in option.Inputs)
				if (ItemManager.Instance.IsUnlocked(claim.Item.Id) && InputSlotFor(claim.Item.Id) >= 0) { candidate = true; break; }
			if (!candidate) return false;
		}
		return true;
	}
	internal BufferSlot GetOutputSlot(int index) => _outputs[index].ForDisplay;
	internal ItemDefinition? GetBufferedOutput(int index) => _outputs[index].Count != 0 ? _outputs[index].Item : null;
	internal ItemDefinition? GetDispatchableOutput(int index, long tick) =>
		Definition.Kind == BuildingKind.Buyer
			? (uint)index < _outputs.Length && _device.IsOutputEnabled(index) && _outputs[index].LogisticsReadyTick <= tick ? GetBufferedOutput(index) : null
			: (Definition.Kind is BuildingKind.Packer or BuildingKind.Unpacker || _outputs[index].LogisticsReadyTick <= tick) ? GetBufferedOutput(index) : null;

	internal float OutputProgress(int index, long tick, double fraction) =>
		_device.MotionProgress(_outputs[index].LogisticsReadyTick, LogisticsIntervalTicks, tick, fraction);

	internal void TakeStock(bool input, int index, int count)
	{
		ref var slot = ref (input ? ref _inputs[index] : ref _outputs[index]);
		slot.Count -= count;
		if (input) InputCount -= count;
		else OutputCount -= count;
	}

	internal int PutStock(bool input, int index, ItemDefinition item, int count)
	{
		ref var slot = ref (input ? ref _inputs[index] : ref _outputs[index]);
		if (slot.Count + slot.Reserved != 0 && !SameItem(slot.Item, item)) return 0;
		if (input)
		{
			// The buyer's input filter selects a purchase recipe; it isn't physical storage.
			if (Definition.Kind == BuildingKind.Buyer || !AcceptsInputItem(index, item)) return 0;
			count = Math.Min(count, InputLimit(index) - slot.Count - slot.Reserved);
		}
		else
		{
			// Delivery settlement looks up a product's slot by ID. Never accept an unroutable output.
			if (OutputSlotFor(item) != index || !_outputDefinitions[index].Accepts(item.Id) ||
				slot.Occupied != 0 && !SameItem(slot.ClaimedItem, item)) return 0;
			count = Math.Min(count, OutputLimit(index) - slot.Count - slot.Reserved - slot.Occupied);
		}
		if (count <= 0) return 0;
		slot.Item = item;
		slot.Count += count;
		if (input) InputCount += count;
		else OutputCount += count;
		return count;
	}

	private bool CanFitInput(int index, ItemDefinition item, int amount)
	{
		ref readonly var slot = ref _inputs[index];
		return (slot.Count == 0 && slot.Reserved == 0 || SameItem(slot.Item, item)) &&
			amount <= InputLimit(index) - slot.Count - slot.Reserved;
	}

	private static bool SameItem(ItemDefinition? left, ItemDefinition? right) =>
		left != null && right != null && left.Id == right.Id && left.PackingLevel == right.PackingLevel;

	internal bool CanReceive
	{
		get
		{
			for (int i = 0; i < _inputs.Length; i++)
				if (_inputs[i].Count + _inputs[i].Reserved < InputLimit(i)) return true;
			return false;
		}
	}

	internal bool CanAccept(ItemDefinition item, long? arrivalTick = null, int? destinationSlot = null)
	{
		int index = destinationSlot ?? ReceivingSlot(item, 1, arrivalTick);
		if ((uint)index >= _inputs.Length || !AcceptsInputItem(index, item)) return false;
		ref readonly var slot = ref _inputs[index];
		return (arrivalTick is not long tick || IsTradeStation || Definition.Kind == BuildingKind.Packer || CanSchedulePhysicalInput(in slot, tick)) &&
			CanFitInput(index, item, 1);
	}
	internal bool Accept(ItemDefinition item, int amount = 1)
	{
		if (amount <= 0) return false;
		int index = ReceivingSlot(item, amount);
		if (index < 0 || !AcceptsInputItem(index, item) || !CanFitInput(index, item, amount)) return false;
		_inputs[index].Item = ItemManager.Instance.Copy(item);
		_inputs[index].Count += amount;
		InputCount += amount;
		return true;
	}

	private static bool CanSchedulePhysicalInput(in Slot slot, long arrivalTick) =>
		slot.Reserved == (slot.ProcessArrivalTicks?.Count ?? 0) && ProcessArrivalGap(in slot, arrivalTick) >= 0;

	// Keep deadlines ordered so a shorter route can deliver before a longer one already in flight.
private static int ProcessArrivalGap(in Slot slot, long arrivalTick)
{
    if (arrivalTick < slot.LogisticsReadyTick) return -1;
    if (slot.ProcessArrivalTicks is not { Count: > 0 } arrivals) return 0;
    int index = arrivals.BinarySearch(arrivalTick);
    if (index >= 0) return -1;
    index = ~index;
    if (index > 0 && arrivalTick - arrivals[index - 1] < LogisticsIntervalTicks ||
        index < arrivals.Count && arrivals[index] - arrivalTick < LogisticsIntervalTicks) return -1;
    return index;
}

private bool HasInputCooldown => Definition.Kind is not BuildingKind.Packer;

private int ProcessGap(in Slot slot, long arrivalTick)
{
    if (!HasInputCooldown)
    {
        int insertion = slot.ProcessArrivalTicks?.BinarySearch(arrivalTick) ?? -1;
        return insertion < 0 ? ~insertion : -1;
    }
    if (IsTradeStation)
    {
        int insertion = slot.ProcessArrivalTicks?.BinarySearch(arrivalTick) ?? -1;
        return insertion < 0 ? ~insertion : -1;
    }
    int gap = ProcessArrivalGap(in slot, arrivalTick);
    if (gap < 0) return -1;
    int physicalCount = slot.Reserved - (slot.ProcessArrivalTicks?.Count ?? 0);
    if (physicalCount != 0 && (physicalCount != 1 || slot.PhysicalArrivalTick is not long physicalTick ||
        physicalTick < 0 || Math.Abs(arrivalTick - physicalTick) < LogisticsIntervalTicks)) return -1;
    return gap;
}

	private int FindProcessInputGap(ItemDefinition item, long arrivalTick, out int index, int? destinationSlot = null)
	{
		index = destinationSlot ?? ReceivingSlot(item, 1, arrivalTick, process: true);
		if ((uint)index >= _inputs.Length || !AcceptsInputItem(index, item)) return -1;
		ref readonly var slot = ref _inputs[index];
		if (!CanFitInput(index, item, 1)) return -1;
		return ProcessGap(in slot, arrivalTick);
	}


	internal bool CanReserveProcessInput(ItemDefinition item, long arrivalTick) =>
		FindProcessInputGap(item, arrivalTick, out _) >= 0;

	internal void ReserveProcessInput(ItemDefinition item, long arrivalTick, int? destinationSlot = null)
	{
		int gap = FindProcessInputGap(item, arrivalTick, out int index, destinationSlot);
		if (gap < 0) throw new InvalidOperationException("Processing link input reservation no longer fits.");
		ref var slot = ref _inputs[index];
		if (slot.Count == 0 && slot.Reserved == 0) slot.Item = item;
		(slot.ProcessArrivalTicks ??= new(Math.Min(InputLimit(index), 4))).Insert(gap, arrivalTick);
		slot.Reserved++;
	}

	// On demolition the promised stock is kept for undo, without advancing the logistics clock.
	internal void ReleaseProcessInput(ItemDefinition item, bool arrived, long tick, bool settleEarly = false)
	{
		int index = ReservedInputSlot(item, tick);
		if (index < 0) throw new InvalidOperationException("Processing link input slot no longer exists.");
		ref var slot = ref _inputs[index];
		var arrivals = slot.ProcessArrivalTicks;
		int arrival = arrivals?.BinarySearch(tick) ?? -1;
        if (arrival < 0 || !SameItem(slot.Item, item))
            throw new InvalidOperationException("Processing link input reservation is missing.");
        if (arrived && !settleEarly && HasInputCooldown && (arrivals![0] != tick || tick < slot.LogisticsReadyTick))
            throw new InvalidOperationException("Processing link cargo arrived out of order or during its input cooldown.");
		slot.Reserved--;
		if (arrived) ArriveInput(ref slot, item, settleEarly ? null : tick);
		else if (slot.Count == 0 && slot.Reserved == 0) slot.Item = null;
	}

	// A held shipment still owns its slot, but has no delivery deadline until both endpoints restart.
	internal void HoldPhysicalInput(ItemDefinition item)
	{
		if (!IsTradeStation) _inputs[ReservedInputSlot(item, null)].PhysicalArrivalTick = long.MaxValue;
	}

	internal long RebookPhysicalInput(ItemDefinition item, long earliest)
	{
		if (IsTradeStation) return earliest;
		ref var slot = ref _inputs[ReservedInputSlot(item, null)];
		long arrival = Math.Max(earliest, slot.LogisticsReadyTick);
		if (slot.ProcessArrivalTicks is { } reserved)
			foreach (long deadline in reserved)
			{
				if (deadline - arrival >= LogisticsIntervalTicks) break;
				if (arrival - deadline < LogisticsIntervalTicks) arrival = checked(deadline + LogisticsIntervalTicks);
			}
		slot.PhysicalArrivalTick = arrival;
		return arrival;
	}

	internal void ReserveInput(ItemDefinition item, long? arrivalTick = null, int? destinationSlot = null)
	{
		int index = destinationSlot ?? ReceivingSlot(item, 1, arrivalTick);
		ref var slot = ref _inputs[index];
		int processCount = slot.ProcessArrivalTicks?.Count ?? 0;
		if (Definition.Kind != BuildingKind.Packer && !IsTradeStation && processCount != 0 &&
			(arrivalTick is not long tick || !CanSchedulePhysicalInput(in slot, tick)))
			throw new InvalidOperationException("Processing input reservation conflicts with a pending arrival.");
		if (Definition.Kind == BuildingKind.Packer && !IsTradeStation && arrivalTick is long due)
		{
			(slot.ProcessArrivalTicks ??= new(Math.Min(InputLimit(index), 4))).Add(due);
			slot.ProcessArrivalTicks.Sort();
			slot.Reserved++;
		}
		else
		{
			slot.PhysicalArrivalTick = slot.Reserved == processCount ? arrivalTick : null;
			slot.Reserved++;
		}
		slot.Item = ItemManager.Instance.Copy(item);
	}

	internal void ReleaseInput(ItemDefinition item, bool arrived, long? tick = null)
	{
		ref var slot = ref _inputs[ReservedInputSlot(item, processArrival: null)];
		if (Definition.Kind == BuildingKind.Packer && slot.ProcessArrivalTicks is { } arrivals && tick is long arrivalTick)
		{
			int index = arrivals.BinarySearch(arrivalTick);
			if (index < 0) throw new InvalidOperationException("Packer input reservation is missing.");
			arrivals.RemoveAt(index);
			slot.Reserved--;
			if (arrived) ArriveInput(ref slot, ItemManager.Instance.Copy(item), tick);
			else if (slot.Count == 0 && slot.Reserved == 0) slot.Item = null;
			return;
		}
		if (slot.Reserved == (slot.ProcessArrivalTicks?.Count ?? 0))
			throw new InvalidOperationException("Physical processing input reservation is missing.");
		slot.PhysicalArrivalTick = null;
		slot.Reserved--;
		if (arrived) ArriveInput(ref slot, ItemManager.Instance.Copy(item), tick);
	}

	private void ArriveInput(ref Slot slot, ItemDefinition item, long? tick)
	{
		slot.Item = item;
		slot.Count++;
		if (tick is long now && !IsTradeStation && Definition.Kind != BuildingKind.Packer) slot.LogisticsReadyTick = checked(now + LogisticsIntervalTicks);
		InputCount++;
	}
	internal ItemDefinition? DisplayInput()
	{
		if (FirstActive is { ActiveInputCount: > 0 } active) return _inputs[active.ActiveInputs[0].Slot].Item;
		foreach (ref readonly var slot in _inputs.AsSpan())
			if (slot.Count != 0) return slot.Item;
		return null;
	}

	internal void TakeOutput(ItemDefinition item, long? tick = null, int outputIndex = -1)
	{
		int index = Definition.Kind == BuildingKind.Buyer && (uint)outputIndex < _outputs.Length ? outputIndex : OutputSlotFor(item);
		ref var slot = ref _outputs[index];
		if (tick is long now && HasOutputCooldown)
			slot.LogisticsReadyTick = checked(now + LogisticsIntervalTicks);
		slot.Count--;
		slot.Reserved++;
		OutputCount--;
	}

	internal void TakeProcessOutput(ItemDefinition item, long tick, int outputIndex = -1)
	{
		int index = Definition.Kind == BuildingKind.Buyer && (uint)outputIndex < _outputs.Length ? outputIndex : OutputSlotFor(item);
		if ((uint)index >= _outputs.Length || !SameItem(GetDispatchableOutput(index, tick), item))
			throw new InvalidOperationException("Processing link output is not ready for dispatch.");
		ref var slot = ref _outputs[index];
		if (HasOutputCooldown)
			slot.LogisticsReadyTick = checked(tick + LogisticsIntervalTicks);
		slot.Count--;
		OutputCount--;
	}

	internal int ReservedShipmentCount(ItemDefinition item) => ReservedShipmentCount(item, -1);

	internal int ReservedShipmentCount(ItemDefinition item, int outputIndex)
	{
		int index = Definition.Kind == BuildingKind.Buyer && (uint)outputIndex < _outputs.Length ? outputIndex : OutputSlotFor(item);
		return !SameItem(_outputs[index].Item, item) ? 0 : _outputs[index].Reserved;
	}

	internal bool RestoreLegacyShipment(ItemDefinition item, bool nativeSlotSave)
	{
		int index = OutputSlotFor(item);
		if (index < 0) return false;
		ref var slot = ref _outputs[index];
		if ((slot.Count != 0 || slot.Reserved != 0) && !SameItem(slot.Item, item)) return false;
		if (!nativeSlotSave && slot.Count != 0)
		{
			TakeOutput(item);
			return true;
		}
		if (slot.Count + slot.Reserved >= OutputLimit(index)) return false;
		slot.Item = ItemManager.Instance.Copy(item);
		slot.Reserved++;
		return true;
	}

	internal void CompleteOutput(ItemDefinition item, int outputIndex = -1)
	{
		int index = Definition.Kind == BuildingKind.Buyer && (uint)outputIndex < _outputs.Length ? outputIndex : OutputSlotFor(item);
		_outputs[index].Reserved--;
	}

	internal void ReturnOutput(ItemDefinition item, int outputIndex = -1)
	{
		int index = Definition.Kind == BuildingKind.Buyer && (uint)outputIndex < _outputs.Length ? outputIndex : OutputSlotFor(item);
		ref var slot = ref _outputs[index];
		slot.Reserved--;
		slot.Count++;
		OutputCount++;
	}

	internal void ReturnBuyerOutput(int outputIndex)
	{
		ref var slot = ref _outputs[outputIndex];
		if (slot.Reserved != 0) return;
		OutputCount -= slot.Count;
		slot.Count = 0;
		slot.Item = null;
	}

	private bool AllBuyerOutputsFull()
	{
		for (int i = 0; i < _outputs.Length; i++)
			if (_outputs[i].Count + _outputs[i].Reserved + _outputs[i].Occupied < OutputLimit(i) && _device.IsOutputEnabled(i)) return false;
		return true;
	}

	internal bool Start(ref Credits funds, FactoryWorld? world = null)
	{
		if (!PoweredOn) return false;
		_blockedOnStart = false;
		if (StudyPausedForStorage || AccelerationPaused) return false;
		if (Definition.Kind != BuildingKind.Buyer && (_activeJobs == _recipes.Length || Definition.Kind == BuildingKind.ResearchLab && _activeJobs != 0)) return false;
		bool started = false;
		foreach (var option in _recipes)
		{
			while (option.Enabled && !option.Active &&
				(IsPreview || option.FundsCost == 0 || option.FundsCost <= funds) &&
				(Definition.Kind != BuildingKind.Buyer || !AllBuyerOutputsFull()) &&
				InputsReady(option, world: world) && PrepareClaims(option, out int duration) &&
				(Definition.Kind != BuildingKind.Buyer || option.ActiveOutputCount > 0))
			{
				bool needsDestination = Definition.Kind == BuildingKind.Uploader;
				if (option.IsStudy && !CanStudy(option) || !CanClaimOutputs(option, includeBuffered: true) ||
					(needsDestination && !OutputCanSettle(option, world)))
				{
					_blockedOnStart = true;
					break;
				}
				if (!IsPreview) funds -= option.FundsCost;
				Claim(option, 0, duration);
				started = true;
				if (duration != 0 || !needsDestination && Definition.Kind != BuildingKind.Buyer && !OutputCanSettle(option, world)) break;
				Settle(option, world);
			}
			if (started && Definition.Kind == BuildingKind.ResearchLab) break;
		}
		return started;
	}

	private bool InputsReady(ProcessOption option, string? expectedItemId = null, int? expectedLevel = null, bool allowLocked = false,
		FactoryWorld? world = null, int[]? inputAmounts = null)
	{
		int activeInput = 0;
		int level = -1;
		for (int i = 0; i < option.Recipe.Inputs.Count; i++)
		{
			var resource = option.Recipe.Inputs[i];
			if (resource.ResourceId == RecipeManager.FundsId || resource.ResourceId == RecipeManager.ResearchDataId) continue;
			if (inputAmounts != null && activeInput >= inputAmounts.Length) return false;
			int amount = inputAmounts?[activeInput] ?? resource.Amount;
			if (amount <= 0) return false;
			int slotIndex = -1;
			for (int candidateSlot = 0; candidateSlot < _inputs.Length; candidateSlot++)
			{
				ref readonly var slot = ref _inputs[candidateSlot];
				if (slot.Item == null || (!allowLocked && !InputSlotAccepts(candidateSlot, slot.Item.Id)) ||
					(!allowLocked && !option.IsStudy && Definition.Kind != BuildingKind.Uploader && !ItemManager.Instance.IsUnlocked(slot.Item.Id)) ||
					(!string.IsNullOrEmpty(resource.ResourceId) && slot.Item.Id != resource.ResourceId) ||
					(string.IsNullOrEmpty(resource.ResourceId) && expectedItemId != null && slot.Item.Id != expectedItemId)) continue;
				var actual = slot.Item;
				if (option.LooseOnly && actual.PackingLevel != 0 || expectedLevel is int savedLevel && actual.PackingLevel != savedLevel) continue;
				if (!resource.Matches(actual) || !Definition.Accepts(actual) || amount > slot.Count - slot.Occupied ||
					(level >= 0 && actual.PackingLevel != level)) continue;
				if (inputAmounts != null && amount > InputLimit(candidateSlot)) continue;
				if (Definition.Kind == BuildingKind.Uploader && !allowLocked && !UploadFits(world, actual, amount))
				{
					_blockedOnStart = true;
					continue; // A different buffered stack may fit the selected bag slot.
				}
				bool slotAlreadyClaimed = false;
				for (int j = 0; j < activeInput; j++)
					if (option.ActiveInputs[j].Slot == candidateSlot) { slotAlreadyClaimed = true; break; }
				if (slotAlreadyClaimed) continue;
				slotIndex = candidateSlot;
				level = actual.PackingLevel;
				option.ActiveInputs[activeInput++] = new(slotIndex, actual, amount);
				break;
			}
			if (slotIndex < 0) return false;
		}
		if (inputAmounts != null && inputAmounts.Length != activeInput) return false;
		option.ActiveInputCount = activeInput;
		option.PackingLevel = Math.Max(0, level);
		option.ActiveItemId = null;
		for (int i = 0; i < activeInput; i++)
			if (string.IsNullOrEmpty(option.Recipe.Inputs[i].ResourceId)) { option.ActiveItemId = option.ActiveInputs[i].Item.Id; break; }
		if (option.ActiveItemId == null && activeInput > 0) option.ActiveItemId = option.ActiveInputs[0].Item.Id;
		return true;
	}

	private bool PrepareClaims(ProcessOption option, out int duration, int? savedStudyDuration = null)
	{
		if (option.IsStudy)
		{
			if (savedStudyDuration is int saved)
			{
				duration = saved;
				if (saved <= 0) return false;
			}
			else if (!ResearchManager.Instance.TryGetStudyDurationTicks(option.ActiveItemId!, option.PackingLevel,
				option.Recipe.ResearchOutputMultiplier, out duration)) return false;
		}
		else if (!option.Recipe.TryGetDurationTicks(option.PackingLevel, out duration)) return false;
		int outputIndex = 0;
		foreach (var resource in option.Recipe.Outputs)
		{
			if (resource.ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId) continue;
			ItemDefinition basis;
			if (resource.InputIndex >= 0)
			{
				if ((uint)resource.InputIndex >= option.ActiveInputCount) return false;
				basis = option.ActiveInputs[resource.InputIndex].Item;
			}
			else if (option.ActiveInputCount != 0) basis = option.ActiveInputs[0].Item;
			else if (!string.IsNullOrEmpty(resource.ResourceId)) basis = ItemManager.Instance.Create(resource.ResourceId, option.PackingLevel);
			else return false;
			string outputId = string.IsNullOrEmpty(resource.ResourceId) ? basis.Id : resource.ResourceId;
			int outputLevel = basis.PackingLevel + option.Recipe.PackingLevelDelta;
			if (outputLevel < 0 || outputLevel > ItemManager.Instance.Create(outputId).MaxPackingLevel) return false;
			var item = ItemManager.Instance.Create(outputId, outputLevel);
			if (!resource.Matches(item)) return false;
			if (Definition.Kind == BuildingKind.Buyer)
			{
				int remaining = resource.Amount;
				for (int i = 0; i < _outputs.Length && remaining > 0; i++)
				{
					int slotIndex = (_buyerOutputCursor + i) % _outputs.Length;
					ref readonly var candidate = ref _outputs[slotIndex];
					int used = candidate.Count + candidate.Reserved + candidate.Occupied;
					if (!_device.IsOutputEnabled(slotIndex) || used != 0 || outputIndex >= option.ActiveOutputs.Length) continue;
					option.ActiveOutputs[outputIndex++] = new(slotIndex, item, 1);
					remaining--;
				}
				if (remaining != 0) return false;
				_buyerOutputCursor = (option.ActiveOutputs[0].Slot + 1) % _outputs.Length;
			}
			else
			{
				int slot = OutputSlotFor(item.Id);
				if (slot >= 0)
				{
					if (resource.Amount > OutputLimit(slot) || outputIndex >= option.ActiveOutputs.Length) return false;
					option.ActiveOutputs[outputIndex++] = new(slot, item, resource.Amount);
				}
			}
		}
		option.ActiveOutputCount = outputIndex;
		return true;
	}

	private bool CanClaimOutputs(ProcessOption option, bool includeBuffered)
	{
		for (int i = 0; i < option.ActiveOutputCount; i++)
		{
			var claim = option.ActiveOutputs[i];
			ref readonly var slot = ref _outputs[claim.Slot];
			if (claim.Amount > OutputLimit(claim.Slot) - slot.Occupied - (includeBuffered ? slot.Count : 0) ||
				(includeBuffered && slot.Count != 0 && !SameItem(slot.Item, claim.Item)) ||
				(slot.Occupied != 0 && !SameItem(slot.ClaimedItem, claim.Item))) return false;
		}
		return true;
	}

	private void Claim(ProcessOption option, int elapsedTicks, int durationTicks)
	{
		for (int i = 0; i < option.ActiveInputCount; i++)
		{
			var claim = option.ActiveInputs[i];
			_inputs[claim.Slot].Occupied += claim.Amount;
		}
		for (int i = 0; i < option.ActiveOutputCount; i++)
		{
			var claim = option.ActiveOutputs[i];
			_outputs[claim.Slot].ClaimedItem = ItemManager.Instance.Copy(claim.Item);
			_outputs[claim.Slot].Occupied += claim.Amount;
		}
		if (option.ActiveItemId == null && option.ActiveInputCount > 0) option.ActiveItemId = option.ActiveInputs[0].Item.Id;
		option.Active = true;
		option.DurationTicks = durationTicks;
		option.ElapsedTicks = elapsedTicks;
		_activeJobs++;
		if (elapsedTicks < option.DurationTicks) _runningJobs++;
	}

	private bool UploadFits(FactoryWorld? world, ItemDefinition item, int count) =>
		!IsPreview && world is { FreeBuild: false } && UploadTargetSlot is int target && world.Inventory.SpaceInSlot(target, item) >= count;

	private bool OutputCanSettle(ProcessOption option, FactoryWorld? world)
	{
		if (Definition.Kind == BuildingKind.Uploader)
		{
			var cargo = option.ActiveInputs[0];
			if (!UploadFits(world, cargo.Item, cargo.Amount)) return false;
		}
        if (Definition.Kind == BuildingKind.Buyer) return true;
        for (int i = 0; i < option.ActiveOutputCount; i++)
        {
            var claim = option.ActiveOutputs[i];
            ref readonly var slot = ref _outputs[claim.Slot];
            if (claim.Amount > OutputLimit(claim.Slot) - slot.Count - slot.Reserved ||
                (slot.Count + slot.Reserved != 0 && !SameItem(slot.Item, claim.Item))) return false;
        }
        return true;
	}

	private bool CanStudy(ProcessOption study) => study.IsAccelerating ? !AccelerationNeedsProject : IsPreview || !ResearchManager.Instance.IsDataStorageFull;

	private void Settle(ProcessOption option, FactoryWorld? world)
	{
		if (option.IsStudy && !option.IsAccelerating && !IsPreview)
			ResearchManager.Instance.AdjustResearchValue(option.ActiveItemId!, -ResearchManager.ResearchValueStep);
		Complete(option, world);
	}

	private void Complete(ProcessOption option, FactoryWorld? world)
	{
		for (int i = 0; i < option.ActiveInputCount; i++)
		{
			var claim = option.ActiveInputs[i];
			_inputs[claim.Slot].Occupied -= claim.Amount;
			_inputs[claim.Slot].Count -= claim.Amount;
			InputCount -= claim.Amount;
			if (_inputs[claim.Slot].Count == 0 && _inputs[claim.Slot].Reserved == 0) _inputs[claim.Slot].Item = null;
		}
		for (int i = 0; i < option.ActiveOutputCount; i++)
		{
			var claim = option.ActiveOutputs[i];
			ref var slot = ref _outputs[claim.Slot];
			slot.Occupied -= claim.Amount;
			slot.Item = ItemManager.Instance.Copy(claim.Item);
			slot.Count += claim.Amount;
			OutputCount += claim.Amount;
		}
		if (Definition.Kind == BuildingKind.Market && option.FundsYieldAt(option.PackingLevel) > 0 && option.ActiveInputCount > 0)
			LastSoldItem = ItemManager.Instance.Copy(option.ActiveInputs[0].Item);
		_pendingFunds += option.FundsYieldAt(option.PackingLevel);
		if (world != null) LastCompletedTick = world.CurrentTick;
		FinishJob(option);
		if (!IsPreview && Definition.Kind == BuildingKind.Uploader)
		{
			var cargo = option.ActiveInputs[0];
			world!.Inventory.ReceiveUpload(UploadTargetSlot!.Value, cargo.Item, cargo.Amount);
		}
	}

	private void FinishJob(ProcessOption option)
	{
		option.Active = false;
		option.ElapsedTicks = 0;
		_activeJobs--;
	}

	internal bool AdvanceTicks(int ticks, FactoryWorld? world = null)
	{
		if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
		if (!PoweredOn || _activeJobs == 0 || StudyPausedForStorage || AccelerationPaused) return false;
		bool completed = false;
		foreach (var option in _recipes)
		{
			if (!option.Active) continue;
			bool wasRunning = option.ElapsedTicks < option.DurationTicks;
			int advanced = Math.Min(ticks, option.DurationTicks - option.ElapsedTicks);
			if (option.IsStudy && !option.IsAccelerating && !IsPreview)
				advanced = ResearchManager.Instance.ApplyData(advanced);
			option.ElapsedTicks += advanced;
			if (option.ElapsedTicks < option.DurationTicks) continue;
			if (wasRunning) _runningJobs--;
			if (!OutputCanSettle(option, world)) continue;
			Settle(option, world);
			completed = true;
			if (StudyPausedForStorage) break;
		}
		return completed;
	}

	internal Credits DrainFunds()
	{
		if (!PoweredOn) return 0;
		Credits funds = _pendingFunds;
		_pendingFunds = 0;
		return funds;
	}

	internal void ClearItems()
	{
		Array.Clear(_inputs);
		Array.Clear(_outputs);
		InputCount = OutputCount = _activeJobs = _runningJobs = 0;
		_pendingFunds = default;
		_blockedOnStart = false;
		foreach (var option in _recipes)
		{
			option.Active = false;
			option.ElapsedTicks = option.DurationTicks = 0;
			option.ActiveInputCount = option.ActiveOutputCount = 0;
			option.ActiveItemId = null;
		}
	}

	internal ProcessingStageSaveData Serialize()
	{
		var state = new ProcessingStageSaveData { PendingFunds = _pendingFunds };
		SaveSlots(_inputs, state.Inputs, saveReserved: false);
		SaveSlots(_outputs, state.Outputs, saveReserved: true);
		foreach (var option in _recipes)
		{
			if (!option.Active) continue;
			int[]? amounts = null;
			if (option.ActiveInputCount > 0)
			{
				amounts = new int[option.ActiveInputCount];
				for (int i = 0; i < amounts.Length; i++) amounts[i] = option.ActiveInputs[i].Amount;
			}
			state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ItemId = option.ActiveItemId ?? "", PackingLevel = option.PackingLevel,
				InputAmounts = amounts, ElapsedTicks = option.ElapsedTicks, DurationTicks = option.DurationTicks, StreamingStudy = option.IsStudy });
		}
		return state;
	}

	private static void SaveSlots(Slot[] slots, List<ProcessingSlotSaveData> destination, bool saveReserved)
	{
		for (int i = 0; i < slots.Length; i++)
		{
			ref readonly var slot = ref slots[i];
			int reserved = saveReserved ? slot.Reserved : 0;
			if (slot.Count != 0 || reserved != 0 || slot.LogisticsReadyTick != 0)
				destination.Add(new() { SlotIndex = i, ItemId = slot.Count != 0 || reserved != 0 ? slot.Item!.Id : "",
					PackingLevel = slot.Count != 0 || reserved != 0 ? slot.Item!.PackingLevel : 0,
					Count = slot.Count, Reserved = reserved, LogisticsReadyTick = slot.LogisticsReadyTick });
		}
	}

	internal void Restore(ProcessingStageSaveData state)
	{
		if (state.PendingFunds < 0 || state.Jobs == null) throw InvalidState();
		string? activeIngredient = state.Jobs.Count > 0 && state.Jobs[0] is { } first && !string.IsNullOrEmpty(first.ItemId) ? first.ItemId : null;
		int activePacking = state.Jobs.Count > 0 && state.Jobs[0] is { } firstJob ? firstJob.PackingLevel : 0;
		InputCount = RestoreSlots(state.Inputs, _inputs, output: false, activeIngredient, activePacking);
		OutputCount = RestoreSlots(state.Outputs, _outputs, output: true, null, 0);
		_activeJobs = _runningJobs = 0;
		_blockedOnStart = false;
		_pendingFunds = state.PendingFunds;
		foreach (var option in _recipes)
		{
			option.Active = false;
			option.ElapsedTicks = option.DurationTicks = 0;
			option.ActiveInputCount = option.ActiveOutputCount = 0;
			option.ActiveItemId = null;
		}
		foreach (var job in state.Jobs)
		{
			if (job == null || FindRecipe(job.RecipeId) is not { } option || option.Active) throw InvalidState();
			int duration = job.DurationTicks ?? option.Recipe.DurationTicks;
			int elapsed = job.ElapsedTicks;
			if (!job.DurationTicks.HasValue)
			{
				if (job.DurationSeconds is double durationSeconds)
					duration = Math.Max(1, LegacyTicks(durationSeconds));
				if (job.ElapsedSeconds is double elapsedSeconds)
					elapsed = LegacyTicks(elapsedSeconds);
			}
			if (duration < 0 || elapsed < 0 || ((job.DurationTicks.HasValue || job.DurationSeconds.HasValue) && elapsed > duration))
				throw InvalidState();
			bool matchPacking = Definition.Kind == BuildingKind.Uploader || option.IsStudy;
			bool inputsReady = InputsReady(option, string.IsNullOrEmpty(job.ItemId) ? null : job.ItemId,
				matchPacking ? job.PackingLevel : null, allowLocked: true, inputAmounts: job.InputAmounts);
			int batchDuration = 0;
			bool claimsReady = inputsReady && PrepareClaims(option, out batchDuration, option.IsStudy && job.StreamingStudy ? duration : null);
			bool identityMatches = string.IsNullOrEmpty(job.ItemId) || option.ActiveItemId == job.ItemId;
			bool outputsFit = claimsReady && CanClaimOutputs(option, includeBuffered: false);
			// Legacy batches emitted no data. Unprocessable samples remain available for pickup.
			if (inputsReady && identityMatches && option.IsStudy && !job.StreamingStudy && !claimsReady) continue;
			if (!inputsReady || !claimsReady || !identityMatches || !outputsFit)
				throw new ArgumentException($"Invalid saved recipe '{job.RecipeId}': inputs={inputsReady}, claims={claimsReady}, identity={identityMatches}, outputs={outputsFit}.", "state");
			if (IsTradeStation) duration = 0; // Already paid: settle on the next tick without charging again.
			if (option.IsStudy && !job.StreamingStudy)
			{
				duration = batchDuration;
				elapsed = 0;
			}
			Claim(option, Math.Min(elapsed, duration), duration);
		}
		// An old uploader slot can include its ten buffered engines plus the engine held by its retired job.
		for (int i = 0; i < _inputs.Length; i++)
		{
			ref readonly var slot = ref _inputs[i];
			int limit = InputLimit(i);
			if (slot.Count - slot.Occupied > limit &&
				!(Definition.Kind == BuildingKind.Uploader && FoldingEngines.Count(slot.Item) != 0 && slot.Count == limit + 1)) throw InvalidState();
		}
	}


	private static int LegacyTicks(double seconds)
	{
		double ticks = Math.Round(seconds * BuildingManager.TicksPerSecond, MidpointRounding.AwayFromZero);
		if (!double.IsFinite(seconds) || seconds < 0 || ticks > int.MaxValue) throw InvalidState();
		return (int)ticks;
	}

	private int RestoreSlots(List<ProcessingSlotSaveData> saved, Slot[] slots, bool output,
		string? activeIngredient, int activePacking)
	{
		if (saved == null) throw InvalidState();
		Array.Clear(slots);
		int count = 0;
		for (int pass = 0; pass < 2; pass++)
		{
			foreach (var entry in saved)
			{
				if (entry == null) throw InvalidState();
				bool priority = output ? entry.Reserved != 0 : entry.ItemId == activeIngredient && entry.PackingLevel == activePacking;
				if (priority != (pass == 0)) continue;
				if (entry.LogisticsReadyTick < 0) throw InvalidState();
				if (entry.Count == 0 && entry.Reserved == 0 && entry.ItemId == "" && entry.LogisticsReadyTick > 0 &&
					entry.SlotIndex is int empty && (uint)empty < slots.Length &&
					slots[empty].Item == null && slots[empty].LogisticsReadyTick == 0)
				{
					if (!IsTradeStation) slots[empty].LogisticsReadyTick = entry.LogisticsReadyTick;
					continue;
				}
				var item = ItemManager.Instance.Create(entry.ItemId, entry.PackingLevel);
				int index = entry.SlotIndex ?? (output ? OutputSlotFor(item) : InputSlotFor(item));
				if ((uint)index >= slots.Length || output && !_outputDefinitions[index].Accepts(item.Id) ||
					!output && !InputSlotAccepts(index, item.Id)) throw InvalidState();
				int stock = entry.Count;
				int capacity = output ? OutputLimit(index) : InputLimit(index);
				if (stock < 0 || entry.Reserved < 0 || (stock == 0 && entry.Reserved == 0) ||
					(output ? entry.Reserved > capacity || stock > capacity - entry.Reserved :
					entry.Reserved != 0 || stock > (Definition.RequiresRecipeSelection ? capacity : 2L * capacity)))
					throw new ArgumentException($"Invalid saved slot {entry.ItemId} P{entry.PackingLevel} count={stock} reserved={entry.Reserved}; output={output}, capacity={capacity}, index={index}.", "state");
				ref var slot = ref slots[index];
				if (slot.Item != null || slot.LogisticsReadyTick != 0)
				{
					throw InvalidState();
				}
				slot.Item = item;
				slot.Count = stock;
				slot.Reserved = entry.Reserved;
				if (!IsTradeStation) slot.LogisticsReadyTick = entry.LogisticsReadyTick;
				count += stock;
			}
		}
		return count;
	}

	private ProcessOption? FindRecipe(string id)
	{
		foreach (var option in _recipes)
			if (option.Recipe.Id == id) return option;
		return null;
	}

	internal void RestoreLegacy(MachineState legacy)
	{
		if (legacy.Inputs == null || legacy.Outputs == null || legacy.ReservedOutputs == null || legacy.Jobs == null)
			throw InvalidState();
		var state = new ProcessingStageSaveData { PendingFunds = legacy.PendingFunds };
		var inputs = legacy.Inputs;
		foreach (var job in legacy.Jobs)
		{
			if (job == null) continue;
			var option = job.RecipeId != null ? FindRecipe(job.RecipeId)
				: (uint)job.RecipeIndex < _recipes.Length ? _recipes[job.RecipeIndex] : null;
			if (option == null) throw InvalidState();
			// A migrated wildcard study binds its single saved sample, not the first catalog input candidate.
			string expectedItem = !option.IsStudy && option.Inputs.Length > 0 ? option.Inputs[0].Item.Id : "";
			state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ItemId = expectedItem, ElapsedSeconds = job.ElapsedSeconds });
			if (legacy.KeepsActiveInputs || option.Inputs.Length == 0) continue;
			if (ReferenceEquals(inputs, legacy.Inputs)) inputs = new(legacy.Inputs, StringComparer.Ordinal);
			foreach (var claim in option.Inputs)
			{
				string id = claim.Item.Id;
				int saved = inputs.GetValueOrDefault(id);
				if (saved < 0 || saved > InputLimit(claim.Slot)) throw InvalidState();
				inputs[id] = saved + claim.Amount;
			}
		}
		foreach (var (id, count) in inputs) state.Inputs.Add(new() { ItemId = id, Count = count });
		foreach (var (id, count) in legacy.Outputs)
			state.Outputs.Add(new() { ItemId = id, Count = count, Reserved = legacy.ReservedOutputs.GetValueOrDefault(id) });
		foreach (var (id, reserved) in legacy.ReservedOutputs)
			if (!legacy.Outputs.ContainsKey(id)) state.Outputs.Add(new() { ItemId = id, Reserved = reserved });
		Restore(state);
	}

	private static ArgumentException InvalidState() => new("Invalid saved processing slots or jobs.", "state");
}

