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
					if (!recipes.Add(recipe.Recipe.Id)) throw new ArgumentException($"Duplicate recipe '{recipe.Recipe.Id}' in core '{id}'.");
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
			for (int slot = 0; slot < stage.InputSlotCount; slot++)
				if (stage.AdmittedInput(slot) is { } item)
					entries.Add(new(port, item.Id, id, id, slot, Array.Empty<CompiledEdge>()));
		var exits = new List<CoreBoundaryRoute>(outputPorts * stage.OutputSlotCount);
		for (int port = 0; port < outputPorts; port++)
			for (int slot = 0; slot < stage.OutputSlotCount; slot++)
				if (stage.AdmittedOutput(slot) is { } item)
					exits.Add(new(port, item.Id, id, id, slot, Array.Empty<CompiledEdge>()));
		return new(id, [(id, stage)], entries, exits);
	}

	internal double DeadlineRemaining()
	{
		double remaining = double.PositiveInfinity;
		foreach (var (_, stage) in Stages) remaining = Math.Min(remaining, stage.DeadlineRemaining());
		return remaining;
	}

	internal bool Advance(double delta)
	{
		bool completed = false;
		foreach (var (_, stage) in Stages) completed |= stage.Advance(delta);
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
	internal readonly record struct Claim(int Slot, int Amount);

	internal Recipe Recipe { get; }
	internal double Duration { get; }
	internal double Elapsed { get; set; }
	internal bool Active { get; set; }
	internal readonly Claim[] Inputs;
	internal readonly Claim[] Outputs;
	internal readonly int FundsCost;
	internal readonly int FundsYield;

	internal ProcessOption(Recipe recipe, double duration, Claim[] inputs, Claim[] outputs, int fundsCost, int fundsYield)
	{
		Recipe = recipe;
		Duration = duration;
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
		internal ItemDefinition Item;
		internal bool Enabled;
		internal int Count;
		internal int Reserved;
		internal int Occupied;

		internal readonly BufferSlot ForDisplay => Count == 0 && Reserved == 0 && Occupied == 0
			? default : new(Item, Count, Reserved, Occupied);
	}

	private readonly Slot[] _inputs;
	private readonly Slot[] _outputs;
	private readonly ProcessOption[] _recipes;
	private int _activeJobs;
	private int _jobFunds;
	private int _pendingFunds;

	internal BuildingDefinition Definition { get; }
	internal IReadOnlyList<ProcessOption> Recipes => _recipes;
	internal int InputCount { get; private set; }
	internal int OutputCount { get; private set; }
	internal int InputSlotCount => _inputs.Length;
	internal int OutputSlotCount => _outputs.Length;
	internal int InputCapacity => InputSlotCount * PlacedBuilding.MachineInputCapacity;
	internal int OutputCapacity => OutputSlotCount * PlacedBuilding.MachineOutputCapacity;
	internal bool IsProducing => _activeJobs != 0;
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

	internal ProcessingStage(BuildingDefinition definition, int level)
	{
		Definition = definition;
		_inputs = CreateSlots(definition.InputSlotIds);
		_outputs = CreateSlots(definition.OutputSlotIds);
		var recipes = new ProcessOption[definition.Recipes.Count];
		int count = 0;
		foreach (var recipe in definition.Recipes)
		{
			int difficulty = 1;
			bool accepted = true;
			foreach (var ingredient in recipe.Inputs)
			{
				if (ingredient.ResourceId == RecipeManager.FundsId) continue;
				var item = ItemManager.Instance.GetInfo(ingredient.ResourceId);
				accepted &= definition.Accepts(item);
				difficulty = Math.Max(difficulty, item.ProcessingDifficulty);
			}
			if (!accepted) continue;
			bool duplicate = false;
			for (int i = 0; i < count && !duplicate; i++) duplicate = recipes[i].Recipe.Id == recipe.Id;
			if (duplicate) continue;
			var inputs = BindClaims(recipe.Inputs, _inputs, PlacedBuilding.MachineInputCapacity, out int fundsCost);
			var outputs = BindClaims(recipe.Outputs, _outputs, PlacedBuilding.MachineOutputCapacity, out int fundsYield);
			recipes[count++] = new(recipe, PlacedBuilding.ProcessingDurationFor(level, difficulty, recipe.DurationSeconds),
				inputs, outputs, fundsCost, fundsYield);
		}
		if (count != recipes.Length) Array.Resize(ref recipes, count);
		_recipes = recipes;
	}

	private static Slot[] CreateSlots(IReadOnlyList<string> ids)
	{
		if (ids.Count == 0) return Array.Empty<Slot>();
		var slots = new Slot[ids.Count];
		for (int i = 0; i < slots.Length; i++) slots[i].Item = ItemManager.Instance.GetInfo(ids[i]);
		return slots;
	}

	private static ProcessOption.Claim[] BindClaims(IReadOnlyList<ResourceAmount> amounts, Slot[] slots, int capacity, out int funds)
	{
		funds = 0;
		for (int i = 0; i < amounts.Count; i++)
			if (amounts[i].ResourceId == RecipeManager.FundsId) funds = amounts[i].Amount;
		int count = amounts.Count - (funds != 0 ? 1 : 0);
		if (count == 0) return Array.Empty<ProcessOption.Claim>();
		var claims = new ProcessOption.Claim[count];
		for (int i = 0, j = 0; i < amounts.Count; i++)
		{
			var (id, amount) = amounts[i];
			if (id == RecipeManager.FundsId) continue;
			int slot = FindSlot(slots, id);
			if (slot < 0 || amount > capacity)
				throw new ArgumentException($"Recipe resource '{id}' cannot fit in its processing slot.");
			slots[slot].Enabled = true;
			claims[j++] = new(slot, amount);
		}
		return claims;
	}

	private static int FindSlot(Slot[] slots, string resource)
	{
		for (int i = 0; i < slots.Length; i++)
			if (slots[i].Item.Id == resource) return i;
		return -1;
	}

	internal ItemDefinition? AdmittedInput(int index) => _inputs[index].Enabled ? _inputs[index].Item : null;
	internal ItemDefinition? AdmittedOutput(int index) => _outputs[index].Enabled ? _outputs[index].Item : null;
	internal BufferSlot GetInputSlot(int index) => _inputs[index].ForDisplay;
	internal BufferSlot GetOutputSlot(int index) => _outputs[index].ForDisplay;
	internal ItemDefinition? GetBufferedOutput(int index) => _outputs[index].Count != 0 ? _outputs[index].Item : null;

	private static bool CanFitInput(in Slot slot, int amount) => slot.Enabled &&
		amount <= PlacedBuilding.MachineInputCapacity - slot.Count - slot.Reserved;

	internal bool CanReceive
	{
		get
		{
			foreach (ref readonly var slot in _inputs.AsSpan())
				if (CanFitInput(in slot, 1)) return true;
			return false;
		}
	}

	internal bool CanAccept(string resource)
	{
		int index = FindSlot(_inputs, resource);
		return index >= 0 && CanFitInput(in _inputs[index], 1);
	}

	internal bool Accept(string id, int amount = 1)
	{
		int index = FindSlot(_inputs, id);
		if (amount <= 0 || index < 0 || !CanFitInput(in _inputs[index], amount)) return false;
		_inputs[index].Count += amount;
		InputCount += amount;
		return true;
	}

	internal void ReserveInput(string id) => _inputs[FindSlot(_inputs, id)].Reserved++;

	internal void ReleaseInput(string id, bool arrived)
	{
		ref var slot = ref _inputs[FindSlot(_inputs, id)];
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
		ref var slot = ref _outputs[FindSlot(_outputs, resource)];
		slot.Count--;
		slot.Reserved++;
		OutputCount--;
	}

	internal int ReservedShipmentCount(string resource)
	{
		int index = FindSlot(_outputs, resource);
		return index < 0 ? 0 : _outputs[index].Reserved;
	}

	internal bool RestoreLegacyShipment(string resource, bool nativeSlotSave)
	{
		int index = FindSlot(_outputs, resource);
		if (index < 0) return false;
		ref var slot = ref _outputs[index];
		if (!slot.Enabled) return false;
		// Before native slot saves, a dispatched item also remained in the old output list.
		if (!nativeSlotSave && slot.Count != 0)
		{
			TakeOutput(resource);
			return true;
		}
		if (slot.Count + slot.Reserved >= PlacedBuilding.MachineOutputCapacity) return false;
		slot.Reserved++;
		return true;
	}

	internal void CompleteOutput(string resource) => _outputs[FindSlot(_outputs, resource)].Reserved--;

	internal void ReturnOutput(string resource)
	{
		ref var slot = ref _outputs[FindSlot(_outputs, resource)];
		slot.Reserved--;
		slot.Count++;
		OutputCount++;
	}

	internal void Start(ref int funds)
	{
		if (_activeJobs == _recipes.Length) return;
		foreach (var option in _recipes)
		{
			if (option.Active || (option.FundsCost != 0 && option.FundsCost > funds) ||
				!InputsReady(option) || !CanClaimOutputs(option, includeBuffered: true) ||
				option.FundsYield > int.MaxValue - _pendingFunds - _jobFunds) continue;
			funds -= option.FundsCost;
			Claim(option, 0);
		}
	}

	private bool InputsReady(ProcessOption option)
	{
		foreach (var (index, amount) in option.Inputs)
			if (amount > _inputs[index].Count - _inputs[index].Occupied) return false;
		return true;
	}

	private bool CanClaimOutputs(ProcessOption option, bool includeBuffered)
	{
		foreach (var (index, amount) in option.Outputs)
		{
			ref readonly var slot = ref _outputs[index];
			if (amount > PlacedBuilding.MachineOutputCapacity - slot.Occupied - (includeBuffered ? slot.Count : 0)) return false;
		}
		return true;
	}

	private void Claim(ProcessOption option, double elapsed)
	{
		foreach (var (index, amount) in option.Inputs) _inputs[index].Occupied += amount;
		foreach (var (index, amount) in option.Outputs) _outputs[index].Occupied += amount;
		_jobFunds += option.FundsYield;
		option.Active = true;
		option.Elapsed = elapsed;
		_activeJobs++;
	}

	// An in-flight item frees the processing buffer but not the final output slot.
	private bool OutputCanSettle(ProcessOption option)
	{
		foreach (var (index, amount) in option.Outputs)
			if (amount > PlacedBuilding.MachineOutputCapacity - _outputs[index].Count - _outputs[index].Reserved) return false;
		return true;
	}

	internal bool Advance(double delta)
	{
		if (!double.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
		if (_activeJobs == 0) return false;
		bool completed = false;
		foreach (var option in _recipes)
		{
			if (!option.Active) continue;
			option.Elapsed = Math.Min(option.Elapsed + delta, option.Duration);
			// Converting absolute deadlines to a delta may round the final increment.
			if (option.Duration - option.Elapsed > Math.Min(1e-9, option.Duration * 1e-9)) continue;
			option.Elapsed = option.Duration;
			if (!OutputCanSettle(option)) continue;
			foreach (var (index, amount) in option.Inputs)
			{
				_inputs[index].Occupied -= amount;
				_inputs[index].Count -= amount;
				InputCount -= amount;
			}
			foreach (var (index, amount) in option.Outputs)
			{
				_outputs[index].Occupied -= amount;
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
				if (!option.Active) continue;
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

	internal ProcessingStageSaveData Serialize()
	{
		var state = new ProcessingStageSaveData { PendingFunds = _pendingFunds };
		SaveSlots(_inputs, state.Inputs, saveReserved: false);
		SaveSlots(_outputs, state.Outputs, saveReserved: true);
		foreach (var option in _recipes)
			if (option.Active)
				state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ElapsedSeconds = option.Elapsed });
		return state;
	}

	private static void SaveSlots(Slot[] slots, List<ProcessingSlotSaveData> destination, bool saveReserved)
	{
		foreach (ref readonly var slot in slots.AsSpan())
		{
			int reserved = saveReserved ? slot.Reserved : 0;
			if (slot.Count != 0 || reserved != 0)
				destination.Add(new() { ItemId = slot.Item.Id, Count = slot.Count, Reserved = reserved });
		}
	}

	internal void Restore(ProcessingStageSaveData state)
	{
		if (state.PendingFunds < 0 || state.Jobs == null) throw InvalidState();
		InputCount = RestoreSlots(state.Inputs, _inputs, PlacedBuilding.MachineInputCapacity, restoreReserved: false);
		OutputCount = RestoreSlots(state.Outputs, _outputs, PlacedBuilding.MachineOutputCapacity, restoreReserved: true);
		_activeJobs = _jobFunds = 0;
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
				!double.IsFinite(job.ElapsedSeconds) || job.ElapsedSeconds < 0 || job.ElapsedSeconds > option.Duration ||
				!InputsReady(option) || !CanClaimOutputs(option, includeBuffered: false) ||
				option.FundsYield > int.MaxValue - _pendingFunds - _jobFunds) throw InvalidState();
			Claim(option, job.ElapsedSeconds);
		}
		// The oldest saves removed active ingredients from stock; those jobs may be restored
		// with the active batch and a full waiting batch in the same slot.
		foreach (ref readonly var slot in _inputs.AsSpan())
			if (slot.Count - slot.Occupied > PlacedBuilding.MachineInputCapacity) throw InvalidState();
	}

	private static int RestoreSlots(List<ProcessingSlotSaveData> saved, Slot[] slots, int capacity, bool restoreReserved)
	{
		if (saved == null) throw InvalidState();
		foreach (ref var slot in slots.AsSpan()) slot.Count = slot.Reserved = slot.Occupied = 0;
		int count = 0;
		foreach (var entry in saved)
		{
			if (entry == null || entry.Count < 0 || entry.Reserved < 0 || (entry.Count == 0 && entry.Reserved == 0) ||
				(restoreReserved ? entry.Reserved > capacity || entry.Count > capacity - entry.Reserved
					: entry.Reserved != 0 || entry.Count > 2 * capacity)) throw InvalidState();
			int index = FindSlot(slots, entry.ItemId);
			if (index < 0) throw InvalidState();
			ref var slot = ref slots[index];
			if (!slot.Enabled || slot.Count != 0 || slot.Reserved != 0) throw InvalidState();
			slot.Count = entry.Count;
			slot.Reserved = entry.Reserved;
			count += entry.Count;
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
			foreach (var (index, amount) in option.Inputs)
			{
				string id = _inputs[index].Item.Id;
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
