#nullable enable
using System;
using System.Collections.Generic;

public sealed class MachineJobState
{
	public int RecipeIndex { get; set; }
	public string? RecipeId { get; set; }
	public double ElapsedSeconds { get; set; }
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
	// Input counts include ingredients held by active jobs.
	public int Count { get; set; }
	// Only output shipments are saved here; incoming reservations come from world deliveries.
	public int Reserved { get; set; }
}

public sealed class ProcessingJobSaveData
{
	public string RecipeId { get; set; } = "";
	public double ElapsedSeconds { get; set; }
	public double? DurationSeconds { get; set; }
}

public sealed class ProcessingStageSaveData
{
	public List<ProcessingSlotSaveData> Inputs { get; set; } = new();
	public List<ProcessingSlotSaveData> Outputs { get; set; } = new();
	public List<ProcessingJobSaveData> Jobs { get; set; } = new();
	public int PendingFunds { get; set; }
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

	internal double DeadlineRemaining()
	{
		double remaining = double.PositiveInfinity;
		foreach (var (_, stage) in Stages) remaining = Math.Min(remaining, stage.DeadlineRemaining());
		return remaining;
	}

	internal bool Advance(double delta, bool researchWasQueued, ref bool activityChanged)
	{
		bool completed = false;
		foreach (var (_, stage) in Stages)
		{
			bool wasProducing = stage.IsProducing;
			completed |= stage.Advance(delta, researchWasQueued);
			activityChanged |= wasProducing != stage.IsProducing;
		}
		return completed;
	}

	internal int DrainFunds()
	{
		int funds = 0;
		foreach (var (_, stage) in Stages) funds += stage.DrainFunds();
		return funds;
	}

	internal void Start(ref int funds)
	{
		foreach (var (_, stage) in Stages) stage.Start(ref funds);
	}
}

// A preallocated process for one recipe. Active jobs hold stage-local claims until settlement.
internal sealed class ProcessOption
{
	internal readonly record struct Claim(int Slot, ItemDefinition Item, int Amount);

	internal Recipe Recipe { get; }
	internal double Duration { get; set; }
	internal double Elapsed { get; set; }
	internal bool Active { get; set; }
	private readonly ProcessingStage _stage;
	internal bool Enabled => _stage.IsEnabled(this);
	internal readonly Claim[] Inputs;
	internal readonly Claim[] Outputs;
	internal readonly int FundsCost;
	internal readonly int FundsYield;

	internal ProcessOption(ProcessingStage stage, Recipe recipe, Claim[] inputs, Claim[] outputs, int fundsCost, int fundsYield)
	{
		_stage = stage;
		Recipe = recipe;
		Inputs = inputs;
		Outputs = outputs;
		FundsCost = fundsCost;
		FundsYield = fundsYield;
	}
}

internal sealed class ProcessingStage
{
	private struct Slot
	{
		// Buffered/in-flight stock and the next job's output claim can have different types.
		internal ItemDefinition? Item;
		internal ItemDefinition? ClaimedItem;
		internal int Count;
		internal int Reserved;
		internal int Occupied;

		internal readonly BufferSlot ForDisplay => new(Count != 0 || Reserved != 0 ? Item : ClaimedItem, Count, Reserved, Occupied);
	}

	private readonly Slot[] _inputs;
	private readonly Slot[] _outputs;
	private readonly ProcessOption[] _recipes;
	private readonly IReadOnlyList<string>[] _inputAcceptedItemIds;
	private int _activeJobs;
	private int _runningJobs; // Excludes finished jobs whose outputs cannot settle yet.
	private int _jobFunds;
	private int _pendingFunds;
	internal bool IsPreview { get; set; }
	private bool ResearchAvailable => IsPreview || ResearchManager.Instance.Queue.Count != 0;

	internal BuildingDefinition Definition { get; }
	internal IReadOnlyList<ProcessOption> Recipes => _recipes;
	internal int InputCount { get; private set; }
	internal int OutputCount { get; private set; }
	internal int InputSlotCount => _inputs.Length;
	internal int OutputSlotCount => _outputs.Length;
	private int InputStackLimit => Definition.Kind == BuildingKind.ResearchLab ? 1 : PlacedBuilding.MachineInputCapacity;
	internal int InputCapacity => InputSlotCount * InputStackLimit;
	internal int OutputCapacity => OutputSlotCount * PlacedBuilding.MachineOutputCapacity;
	internal bool IsProducing => _runningJobs != 0 &&
		(Definition.Kind != BuildingKind.ResearchLab || ResearchAvailable);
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

	internal ProcessingStage(BuildingDefinition definition)
	{
		Definition = definition;
		_inputs = definition.InputBufferSlots.Count == 0 ? Array.Empty<Slot>() : new Slot[definition.InputBufferSlots.Count];
		_outputs = definition.OutputBufferSlots.Count == 0 ? Array.Empty<Slot>() : new Slot[definition.OutputBufferSlots.Count];
		_inputAcceptedItemIds = new IReadOnlyList<string>[_inputs.Length];
		for (int i = 0; i < _inputs.Length; i++)
			_inputAcceptedItemIds[i] = Array.AsReadOnly(System.Linq.Enumerable.ToArray(definition.InputBufferSlots[i].AcceptedItemIds));
		var recipes = new ProcessOption[definition.Recipes.Count];
		int count = 0;
		foreach (var recipe in definition.Recipes)
		{
			bool accepted = true;
			foreach (var ingredient in recipe.Inputs)
			{
				if (ingredient.ResourceId == RecipeManager.FundsId) continue;
				var item = ItemManager.Instance.GetInfo(ingredient.ResourceId);
				accepted &= definition.Accepts(item);
			}
			if (!accepted) continue;
			bool duplicate = false;
			for (int i = 0; i < count && !duplicate; i++) duplicate = recipes[i].Recipe.Id == recipe.Id;
			if (duplicate) continue;
			var inputs = BindClaims(recipe.Inputs, definition.InputBufferSlots, InputStackLimit, out int fundsCost);
			// Research data bypasses both buffers and compiled box routes. Bind only physical claims.
			int fundsYield = 0;
			var outputs = recipe.StudyItemId != null ? Array.Empty<ProcessOption.Claim>() :
				BindClaims(recipe.Outputs, definition.OutputBufferSlots, PlacedBuilding.MachineOutputCapacity, out fundsYield);
			recipes[count++] = new(this, recipe, inputs, outputs, fundsCost, fundsYield);
		}
		if (count != recipes.Length) Array.Resize(ref recipes, count);
		_recipes = recipes;
	}

	private static ProcessOption.Claim[] BindClaims(IReadOnlyList<ResourceAmount> amounts,
		IReadOnlyList<BufferSlotDefinition> slots, int capacity, out int funds)
	{
		funds = 0;
		int count = 0;
		foreach (var (id, amount) in amounts)
		{
			if (id == RecipeManager.FundsId) funds = amount;
			else if (FindSlot(slots, id) >= 0) count++;
		}
		if (count == 0) return Array.Empty<ProcessOption.Claim>();
		var claims = new ProcessOption.Claim[count];
		int next = 0;
		foreach (var (id, amount) in amounts)
		{
			if (id == RecipeManager.FundsId) continue;
			int slot = FindSlot(slots, id);
			if (slot < 0) continue; // An unadmitted product is discarded on completion.
			if (amount > capacity) throw new ArgumentException($"Recipe resource '{id}' cannot fit in its processing slot.");
			for (int j = 0; j < next; j++)
				if (claims[j].Slot == slot) throw new ArgumentException("Simultaneous recipe resources need separate slots.");
			claims[next++] = new(slot, ItemManager.Instance.GetInfo(id), amount);
		}
		return claims;
	}

	private static int FindSlot(IReadOnlyList<BufferSlotDefinition> slots, string resource)
	{
		for (int i = 0; i < slots.Count; i++)
			if (slots[i].Accepts(resource)) return i;
		return -1;
	}

	internal int InputSlotFor(string resource) => SlotFor(resource, output: false);
	internal int OutputSlotFor(string resource) => SlotFor(resource, output: true);

	private int SlotFor(string resource, bool output)
	{
		foreach (var option in _recipes)
			foreach (var claim in output ? option.Outputs : option.Inputs)
				if (claim.Item.Id == resource) return claim.Slot;
		return -1;
	}

	internal BufferSlot GetInputSlot(int index) => _inputs[index].ForDisplay;
	internal IReadOnlyList<string> GetInputSlotAcceptedItemIds(int index) => _inputAcceptedItemIds[index];

	internal void SetInputSlotAcceptedItemIds(int index, IReadOnlyList<string> itemIds)
	{
		if ((uint)index >= _inputs.Length) throw new ArgumentOutOfRangeException(nameof(index));
		ArgumentNullException.ThrowIfNull(itemIds);
		var copy = new List<string>(itemIds.Count);
		foreach (string id in itemIds)
		{
			bool supported = Definition.Kind == BuildingKind.Buyer
				? RecipeManager.Instance.FindPurchaseForItem(id) != null : Definition.InputBufferSlots[index].Accepts(id);
			if (!supported) throw new ArgumentException($"Item '{id}' is not supported by this input slot.", nameof(itemIds));
			if (!copy.Contains(id)) copy.Add(id);
		}
		_inputAcceptedItemIds[index] = copy.AsReadOnly();
	}

	private bool InputSlotAccepts(int index, string id)
	{
		foreach (string accepted in _inputAcceptedItemIds[index])
			if (accepted == id) return true;
		return false;
	}

	internal bool IsEnabled(ProcessOption option)
	{
		if (Definition.Kind == BuildingKind.Buyer)
			return InputSlotAccepts(0, option.Recipe.Outputs[0].ResourceId);
		foreach (var claim in option.Inputs)
			if (!InputSlotAccepts(claim.Slot, claim.Item.Id)) return false;
		return true;
	}
	internal BufferSlot GetOutputSlot(int index) => _outputs[index].ForDisplay;
	internal ItemDefinition? GetBufferedOutput(int index) => _outputs[index].Count != 0 ? _outputs[index].Item : null;

	internal void RemoveSoldStock(bool input, int index, int quantity)
	{
		ref var slot = ref (input ? ref _inputs[index] : ref _outputs[index]);
		slot.Count -= quantity;
		if (input) InputCount -= quantity;
		else OutputCount -= quantity;
	}

	private bool CanFitInput(in Slot slot, string id, int amount) =>
		(slot.Count == 0 && slot.Reserved == 0 || slot.Item?.Id == id) &&
		amount <= InputStackLimit - slot.Count - slot.Reserved;

	internal bool CanReceive
	{
		get
		{
			foreach (var option in _recipes)
				foreach (var claim in option.Inputs)
					if (InputSlotAccepts(claim.Slot, claim.Item.Id) && CanFitInput(in _inputs[claim.Slot], claim.Item.Id, 1)) return true;
			return false;
		}
	}

	internal bool CanAccept(string resource)
	{
		int index = InputSlotFor(resource);
		return index >= 0 && InputSlotAccepts(index, resource) && CanFitInput(in _inputs[index], resource, 1);
	}

	internal bool Accept(string id, int amount = 1)
	{
		int index = InputSlotFor(id);
		if (amount <= 0 || index < 0 || !InputSlotAccepts(index, id) || !CanFitInput(in _inputs[index], id, amount)) return false;
		_inputs[index].Item = ItemManager.Instance.GetInfo(id);
		_inputs[index].Count += amount;
		InputCount += amount;
		return true;
	}

	internal void ReserveInput(string id)
	{
		ref var slot = ref _inputs[InputSlotFor(id)];
		slot.Item = ItemManager.Instance.GetInfo(id);
		slot.Reserved++;
	}

	internal void ReleaseInput(string id, bool arrived)
	{
		ref var slot = ref _inputs[InputSlotFor(id)];
		slot.Reserved--;
		if (!arrived) return;
		slot.Count++;
		InputCount++;
	}

	internal ItemDefinition? DisplayInput()
	{
		if (FirstActive is { Inputs.Length: > 0 } active) return _inputs[active.Inputs[0].Slot].Item;
		foreach (ref readonly var slot in _inputs.AsSpan())
			if (slot.Count != 0) return slot.Item;
		return null;
	}

	internal void TakeOutput(string resource)
	{
		ref var slot = ref _outputs[OutputSlotFor(resource)];
		slot.Count--;
		slot.Reserved++;
		OutputCount--;
	}

	internal int ReservedShipmentCount(string resource)
	{
		int index = OutputSlotFor(resource);
		return index < 0 || _outputs[index].Item?.Id != resource ? 0 : _outputs[index].Reserved;
	}

	internal bool RestoreLegacyShipment(string resource, bool nativeSlotSave)
	{
		int index = OutputSlotFor(resource);
		if (index < 0) return false;
		ref var slot = ref _outputs[index];
		if ((slot.Count != 0 || slot.Reserved != 0) && slot.Item?.Id != resource) return false;
		// Before native slot saves, a dispatched item also remained in the old output list.
		if (!nativeSlotSave && slot.Count != 0)
		{
			TakeOutput(resource);
			return true;
		}
		if (slot.Count + slot.Reserved >= PlacedBuilding.MachineOutputCapacity) return false;
		slot.Item = ItemManager.Instance.GetInfo(resource);
		slot.Reserved++;
		return true;
	}

	internal void CompleteOutput(string resource) => _outputs[OutputSlotFor(resource)].Reserved--;

	internal void ReturnOutput(string resource)
	{
		ref var slot = ref _outputs[OutputSlotFor(resource)];
		slot.Reserved--;
		slot.Count++;
		OutputCount++;
	}

	internal void Start(ref int funds)
	{
		if (_activeJobs == _recipes.Length) return;
		foreach (var option in _recipes)
		{
			while (option.Enabled && !option.Active && (option.Recipe.StudyItemId == null || ResearchAvailable) &&
				(IsPreview || option.FundsCost == 0 || option.FundsCost <= funds) &&
				InputsReady(option) && CanClaimOutputs(option, includeBuffered: true) &&
				option.FundsYield <= int.MaxValue - _pendingFunds - _jobFunds)
			{
				if (!IsPreview) funds -= option.FundsCost;
				Claim(option, 0, option.Recipe.DurationSeconds);
				if (option.Duration > 0 || !Advance(0, ResearchAvailable)) break;
			}
		}
	}

	private bool InputsReady(ProcessOption option)
	{
		foreach (var (index, item, amount) in option.Inputs)
			if (_inputs[index].Item?.Id != item.Id || amount > _inputs[index].Count - _inputs[index].Occupied) return false;
		return true;
	}

	private bool CanClaimOutputs(ProcessOption option, bool includeBuffered)
	{
		foreach (var (index, _, amount) in option.Outputs)
		{
			ref readonly var slot = ref _outputs[index];
			if (amount > PlacedBuilding.MachineOutputCapacity - slot.Occupied - (includeBuffered ? slot.Count : 0)) return false;
		}
		return true;
	}

	private void Claim(ProcessOption option, double elapsed, double duration)
	{
		foreach (var (index, _, amount) in option.Inputs) _inputs[index].Occupied += amount;
		foreach (var (index, item, amount) in option.Outputs)
		{
			_outputs[index].ClaimedItem = item;
			_outputs[index].Occupied += amount;
		}
		_jobFunds += option.FundsYield;
		option.Active = true;
		option.Duration = duration;
		option.Elapsed = elapsed;
		_activeJobs++;
		if (elapsed < option.Duration) _runningJobs++;
	}

	// An in-flight item frees the processing buffer but not the final output slot.
	private bool OutputCanSettle(ProcessOption option)
	{
		foreach (var (index, _, amount) in option.Outputs)
			if (amount > PlacedBuilding.MachineOutputCapacity - _outputs[index].Count - _outputs[index].Reserved) return false;
		return true;
	}

	internal bool Advance(double delta) => Advance(delta, ResearchAvailable);

	internal bool Advance(double delta, bool researchWasQueued)
	{
		if (!double.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
		if (_activeJobs == 0) return false;
		bool completed = false;
		foreach (var option in _recipes)
		{
			if (!option.Active || (option.Recipe.StudyItemId != null && !IsPreview && !researchWasQueued)) continue;
			bool wasRunning = option.Elapsed < option.Duration;
			option.Elapsed = Math.Min(option.Elapsed + delta, option.Duration);
			// Converting absolute deadlines to a delta may round the final increment.
			if (option.Duration - option.Elapsed > Math.Min(1e-9, option.Duration * 1e-9)) continue;
			option.Elapsed = option.Duration;
			if (wasRunning) _runningJobs--;
			if (!OutputCanSettle(option)) continue;
			if (!IsPreview && option.Recipe.StudyItemId is string studyItem)
			{
				// Other labs may already have completed the last project at this same deadline.
				var research = ResearchManager.Instance;
				if (research.Queue.Count == 0) continue;
				int data = option.Recipe.Outputs[0].Amount;
				research.ApplyData(data);
				research.SetResearchValue(studyItem, Math.Max(1, data - 1));
			}
			foreach (var (index, _, amount) in option.Inputs)
			{
				_inputs[index].Occupied -= amount;
				_inputs[index].Count -= amount;
				InputCount -= amount;
			}
			foreach (var (index, item, amount) in option.Outputs)
			{
				_outputs[index].Occupied -= amount;
				_outputs[index].Item = item;
				_outputs[index].ClaimedItem = null;
				_outputs[index].Count += amount;
				OutputCount += amount;
			}
			_pendingFunds += option.FundsYield;
			_jobFunds -= option.FundsYield;
			option.Active = false;
			option.Elapsed = 0;
			_activeJobs--;
			completed = true;
		}
		return completed;
	}

	internal double DeadlineRemaining()
	{
		double remaining = double.PositiveInfinity;
		if (_activeJobs != 0)
			foreach (var option in _recipes)
			{
				if (!option.Active || (option.Recipe.StudyItemId != null && !ResearchAvailable)) continue;
				double left = option.Duration - option.Elapsed;
				if (left > 0 || OutputCanSettle(option)) remaining = Math.Min(remaining, left);
			}
		return remaining;
	}

	internal int DrainFunds()
	{
		int funds = _pendingFunds;
		_pendingFunds = 0;
		return funds;
	}

	internal void ClearItems()
	{
		Array.Clear(_inputs);
		Array.Clear(_outputs);
		InputCount = OutputCount = _activeJobs = _runningJobs = _jobFunds = _pendingFunds = 0;
		foreach (var option in _recipes)
		{
			option.Active = false;
			option.Elapsed = option.Duration = 0;
		}
	}

	internal ProcessingStageSaveData Serialize()
	{
		var state = new ProcessingStageSaveData { PendingFunds = _pendingFunds };
		SaveSlots(_inputs, state.Inputs, saveReserved: false);
		SaveSlots(_outputs, state.Outputs, saveReserved: true);
		foreach (var option in _recipes)
			if (option.Active)
				state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ElapsedSeconds = option.Elapsed, DurationSeconds = option.Duration });
		return state;
	}

	private static void SaveSlots(Slot[] slots, List<ProcessingSlotSaveData> destination, bool saveReserved)
	{
		foreach (ref readonly var slot in slots.AsSpan())
		{
			int reserved = saveReserved ? slot.Reserved : 0;
			if (slot.Count != 0 || reserved != 0)
				destination.Add(new() { ItemId = slot.Item!.Id, Count = slot.Count, Reserved = reserved });
		}
	}

	internal void Restore(ProcessingStageSaveData state, bool legacyBuffers = false)
	{
		if (state.PendingFunds < 0 || state.Jobs == null) throw InvalidState();
		// Before the furnace used a shared input, both ores (and both jobs) could be present.
		// Keep the active ingredient first; for outputs, an in-flight shipment owns the slot.
		string? activeIngredient = state.Jobs.Count > 0 && state.Jobs[0] is { } first &&
			FindRecipe(first.RecipeId) is { Inputs.Length: > 0 } active ? active.Inputs[0].Item.Id : null;
		InputCount = RestoreSlots(state.Inputs, _inputs, InputStackLimit, output: false, activeIngredient, legacyBuffers);
		OutputCount = RestoreSlots(state.Outputs, _outputs, PlacedBuilding.MachineOutputCapacity, output: true, null, legacyBuffers);
		_activeJobs = _runningJobs = _jobFunds = 0;
		_pendingFunds = state.PendingFunds;
		foreach (var option in _recipes)
		{
			option.Active = false;
			option.Elapsed = 0;
		}
		// A cancelled shipment may have returned to an already claimed slot before saving.
		foreach (var job in state.Jobs)
		{
			if (job == null || FindRecipe(job.RecipeId) is not { } option || option.Active ||
				!double.IsFinite(job.ElapsedSeconds) || job.ElapsedSeconds < 0) throw InvalidState();
			// Old jobs saved only elapsed time. Their level-scaled duration could exceed the
			// current recipe time; keep the job and let it settle at the next eligible deadline.
			double duration = job.DurationSeconds ?? option.Recipe.DurationSeconds;
			if (!double.IsFinite(duration) || duration < 0 || (job.DurationSeconds.HasValue && job.ElapsedSeconds > duration))
				throw InvalidState();
			bool displaced = false;
			foreach (var claim in option.Inputs)
				if (_inputs[claim.Slot].Count > 0 && _inputs[claim.Slot].Item?.Id != claim.Item.Id) displaced = true;
			if (displaced) continue;
			if (!InputsReady(option) || !CanClaimOutputs(option, includeBuffered: false) ||
				option.FundsYield > int.MaxValue - _pendingFunds - _jobFunds) throw InvalidState();
			Claim(option, Math.Min(job.ElapsedSeconds, duration), duration);
		}
		// The oldest saves removed active ingredients from stock; those jobs may be restored
		// with the active batch and a full waiting batch in the same slot.
		foreach (ref readonly var slot in _inputs.AsSpan())
			if (slot.Count - slot.Occupied > InputStackLimit) throw InvalidState();
	}

	private int RestoreSlots(List<ProcessingSlotSaveData> saved, Slot[] slots, int capacity, bool output,
		string? activeIngredient, bool legacyBuffers)
	{
		if (saved == null) throw InvalidState();
		Array.Clear(slots);
		int count = 0;
		for (int pass = 0; pass < 2; pass++)
		{
			foreach (var entry in saved)
			{
				if (entry == null) throw InvalidState();
				bool priority = output ? entry.Reserved != 0 : entry.ItemId == activeIngredient;
				if (priority != (pass == 0)) continue;
				int index = output ? OutputSlotFor(entry.ItemId) : InputSlotFor(entry.ItemId);
				if (index < 0 && legacyBuffers) continue;
				int stock = legacyBuffers ? Math.Min(capacity, entry.Count) : entry.Count;
				if (index < 0 || stock < 0 || entry.Reserved < 0 || (stock == 0 && entry.Reserved == 0) ||
					(output ? entry.Reserved > capacity || stock > capacity - entry.Reserved
						: entry.Reserved != 0 || stock > 2 * capacity)) throw InvalidState();
				ref var slot = ref slots[index];
				if (slot.Item != null)
				{
					if (slot.Item.Id == entry.ItemId) throw InvalidState(); // Duplicate stack, not a legacy alternative.
					continue;
				}
				slot.Item = ItemManager.Instance.GetInfo(entry.ItemId);
				slot.Count = stock;
				slot.Reserved = entry.Reserved;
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
			state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ElapsedSeconds = job.ElapsedSeconds });
			if (legacy.KeepsActiveInputs || option.Inputs.Length == 0) continue;
			if (ReferenceEquals(inputs, legacy.Inputs)) inputs = new(legacy.Inputs, StringComparer.Ordinal);
			foreach (var (_, item, amount) in option.Inputs)
			{
				string id = item.Id;
				int saved = inputs.GetValueOrDefault(id);
				if (saved < 0 || saved > PlacedBuilding.MachineInputCapacity) throw InvalidState();
				inputs[id] = saved + amount;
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
