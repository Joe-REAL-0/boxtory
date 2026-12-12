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
	// Input counts include ingredients held by active jobs.
	public int Count { get; set; }
	// Only output shipments are saved here; incoming reservations come from world deliveries.
	public int Reserved { get; set; }
}

public sealed class ProcessingJobSaveData
{
	public string RecipeId { get; set; } = "";
	public int PackingLevel { get; set; }
	public string ItemId { get; set; } = "";
	public int ElapsedTicks { get; set; }
	public int? DurationTicks { get; set; }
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
}

// A preallocated process for one recipe. Active jobs hold stage-local claims until settlement.
internal sealed class ProcessOption
{
	internal readonly record struct Claim(int Slot, ItemDefinition Item, int Amount);

	internal Recipe Recipe { get; }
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

	internal ProcessOption(ProcessingStage stage, Recipe recipe, Claim[] inputs, Claim[] outputs, int fundsCost, int fundsYield)
	{
		_stage = stage;
		Recipe = recipe;
		Inputs = inputs;
		Outputs = outputs;
		ActiveInputs = new Claim[recipe.Inputs.Count];
		ActiveOutputs = new Claim[recipe.Outputs.Count];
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
	private int InputStackLimit => Definition.InputStackLimit;
	private int OutputStackLimit => Definition.OutputStackLimit;
	internal int InputCapacity => InputSlotCount * InputStackLimit;
	internal int OutputCapacity => OutputSlotCount * OutputStackLimit;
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
			bool duplicate = false;
			for (int i = 0; i < count && !duplicate; i++) duplicate = recipes[i].Recipe.Id == recipe.Id;
			if (duplicate) continue;
			var inputs = BindClaims(recipe.Inputs, definition.InputBufferSlots, InputStackLimit, out int fundsCost);
			int fundsYield = 0;
			var outputs = recipe.StudyItemId != null ? Array.Empty<ProcessOption.Claim>() :
				BindClaims(recipe.Outputs, definition.OutputBufferSlots, definition.OutputStackLimit, out fundsYield);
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
		foreach (var amount in amounts)
		{
			if (amount.ResourceId == RecipeManager.FundsId) { funds = amount.Amount; continue; }
			if (amount.ResourceId == RecipeManager.ResearchDataId) continue;
			if (amount.Amount > capacity) throw new ArgumentException($"Recipe resource '{amount.ResourceId}' cannot fit in its processing slot.");
			foreach (var id in CandidateIds(slots, amount)) count++;
		}
		if (count == 0) return Array.Empty<ProcessOption.Claim>();
		var claims = new ProcessOption.Claim[count];
		int next = 0;
		foreach (var amount in amounts)
		{
			if (amount.ResourceId == RecipeManager.FundsId || amount.ResourceId == RecipeManager.ResearchDataId) continue;
			foreach (var id in CandidateIds(slots, amount))
				claims[next++] = new(FindSlot(slots, id), ItemManager.Instance.Create(id), amount.Amount);
		}
		return claims;
	}

	private static string[] CandidateIds(IReadOnlyList<BufferSlotDefinition> slots, ResourceAmount resource)
	{
		if (!string.IsNullOrEmpty(resource.ResourceId)) return FindSlot(slots, resource.ResourceId) < 0 ? Array.Empty<string>() : new[] { resource.ResourceId };
		var ids = new List<string>();
		foreach (var slot in slots)
			foreach (string id in slot.AcceptedItemIds)
				if (!ids.Contains(id)) ids.Add(id);
		return ids.ToArray();
	}

	private static int FindSlot(IReadOnlyList<BufferSlotDefinition> slots, string resource)
	{
		for (int i = 0; i < slots.Count; i++)
			if (slots[i].Accepts(resource)) return i;
		return -1;
	}
	internal int InputSlotFor(string resource) => SlotFor(resource, output: false);
	internal int InputSlotFor(ItemDefinition item) => SlotFor(item.Id, output: false);
	internal int OutputSlotFor(string resource) => SlotFor(resource, output: true);
	internal int OutputSlotFor(ItemDefinition item) => SlotFor(item.Id, output: true);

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
				? RecipeManager.Instance.FindPurchaseForItem(id) != null
				: Definition.InputBufferSlots[index].Accepts(id);
			if (!supported) throw new ArgumentException($"Item '{id}' is not supported.", nameof(itemIds));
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
	if (RecipeManager.Instance.IsUnlocked(option.Recipe.Id) == false) return false;
	if (Definition.Kind == BuildingKind.Buyer)
		return ItemManager.Instance.IsUnlocked(option.Recipe.Outputs[0].ResourceId) && InputSlotAccepts(0, option.Recipe.Outputs[0].ResourceId);
	foreach (var input in option.Recipe.Inputs)
		if (input.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId) &&
			!string.IsNullOrEmpty(input.ResourceId) && !ItemManager.Instance.IsUnlocked(input.ResourceId)) return false;
	foreach (var output in option.Recipe.Outputs)
		if (output.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId) &&
			!string.IsNullOrEmpty(output.ResourceId) && !ItemManager.Instance.IsUnlocked(output.ResourceId)) return false;
	if (option.Inputs.Length == 0) return true;
	foreach (var claim in option.Inputs)
		if (ItemManager.Instance.IsUnlocked(claim.Item.Id) && InputSlotAccepts(claim.Slot, claim.Item.Id)) return true;
	return false;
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

	private bool CanFitInput(in Slot slot, ItemDefinition item, int amount) =>
		(slot.Count == 0 && slot.Reserved == 0 || SameItem(slot.Item, item)) &&
		amount <= InputStackLimit - slot.Count - slot.Reserved;

	private static bool SameItem(ItemDefinition? left, ItemDefinition? right) =>
		left != null && right != null && left.Id == right.Id && left.PackingLevel == right.PackingLevel;

	internal bool CanReceive
	{
		get
		{
			foreach (var option in _recipes)
				foreach (var claim in option.Inputs)
					if (InputSlotAccepts(claim.Slot, claim.Item.Id) && _inputs[claim.Slot].Count + _inputs[claim.Slot].Reserved < InputStackLimit) return true;
			return false;
		}
	}

	internal bool CanAccept(ItemDefinition item)
	{
		int index = InputSlotFor(item.Id);
		return index >= 0 && InputSlotAccepts(index, item.Id) && Definition.Accepts(item) && CanFitInput(in _inputs[index], item, 1);
	}

	internal bool Accept(ItemDefinition item, int amount = 1)
	{
		int index = InputSlotFor(item.Id);
		if (amount <= 0 || index < 0 || !InputSlotAccepts(index, item.Id) || !Definition.Accepts(item) || !CanFitInput(in _inputs[index], item, amount)) return false;
		_inputs[index].Item = ItemManager.Instance.Copy(item);
		_inputs[index].Count += amount;
		InputCount += amount;
		return true;
	}

	internal void ReserveInput(ItemDefinition item)
	{
		int index = InputSlotFor(item.Id);
		ref var slot = ref _inputs[index];
		if (!Definition.Accepts(item) || !CanFitInput(in slot, item, 1)) throw new InvalidOperationException("Processing input reservation no longer fits.");
		slot.Item = ItemManager.Instance.Copy(item);
		slot.Reserved++;
	}

	internal void ReleaseInput(ItemDefinition item, bool arrived)
	{
		ref var slot = ref _inputs[InputSlotFor(item.Id)];
		slot.Reserved--;
		if (!arrived) return;
		slot.Item = ItemManager.Instance.Copy(item);
		slot.Count++;
		InputCount++;
	}

	internal ItemDefinition? DisplayInput()
	{
		if (FirstActive is { ActiveInputCount: > 0 } active) return _inputs[active.ActiveInputs[0].Slot].Item;
		foreach (ref readonly var slot in _inputs.AsSpan())
			if (slot.Count != 0) return slot.Item;
		return null;
	}

	internal void TakeOutput(ItemDefinition item)
	{
		ref var slot = ref _outputs[OutputSlotFor(item)];
		slot.Count--;
		slot.Reserved++;
		OutputCount--;
	}

	internal int ReservedShipmentCount(ItemDefinition item)
	{
		int index = OutputSlotFor(item);
		return index < 0 || !SameItem(_outputs[index].Item, item) ? 0 : _outputs[index].Reserved;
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
		if (slot.Count + slot.Reserved >= OutputStackLimit) return false;
		slot.Item = ItemManager.Instance.Copy(item);
		slot.Reserved++;
		return true;
	}

	internal void CompleteOutput(ItemDefinition item) => _outputs[OutputSlotFor(item)].Reserved--;

	internal void ReturnOutput(ItemDefinition item)
	{
		ref var slot = ref _outputs[OutputSlotFor(item)];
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
				InputsReady(option) && PrepareClaims(option, out int duration) && CanClaimOutputs(option, includeBuffered: true) &&
				option.FundsYield <= int.MaxValue - _pendingFunds - _jobFunds)
			{
				if (!IsPreview) funds -= option.FundsCost;
				Claim(option, 0, duration);
				if (option.DurationTicks != 0 || !OutputCanSettle(option)) break;
				Complete(option);
			}
		}
	}

private bool InputsReady(ProcessOption option, string? expectedItemId = null, bool allowLocked = false)
	{
		int activeInput = 0;
		int level = -1;
		for (int i = 0; i < option.Recipe.Inputs.Count; i++)
		{
			var resource = option.Recipe.Inputs[i];
			if (resource.ResourceId == RecipeManager.FundsId || resource.ResourceId == RecipeManager.ResearchDataId) continue;
			int slotIndex = -1;
			for (int candidateSlot = 0; candidateSlot < _inputs.Length; candidateSlot++)
			{
				ref readonly var slot = ref _inputs[candidateSlot];
				if (slot.Item == null || (!allowLocked && !InputSlotAccepts(candidateSlot, slot.Item.Id)) ||
					(!allowLocked && !ItemManager.Instance.IsUnlocked(slot.Item.Id)) ||
					(!string.IsNullOrEmpty(resource.ResourceId) && slot.Item.Id != resource.ResourceId) ||
					(string.IsNullOrEmpty(resource.ResourceId) && expectedItemId != null && slot.Item.Id != expectedItemId)) continue;
				var actual = slot.Item;
				if (!resource.Matches(actual) || !Definition.Accepts(actual) || resource.Amount > slot.Count - slot.Occupied ||
					(level >= 0 && actual.PackingLevel != level)) continue;
				bool slotAlreadyClaimed = false;
				for (int j = 0; j < activeInput; j++)
					if (option.ActiveInputs[j].Slot == candidateSlot) { slotAlreadyClaimed = true; break; }
				if (slotAlreadyClaimed) continue;
				slotIndex = candidateSlot;
				level = actual.PackingLevel;
				option.ActiveInputs[activeInput++] = new(slotIndex, actual, resource.Amount);
				break;
			}
			if (slotIndex < 0) return false;
		}
		option.ActiveInputCount = activeInput;
		option.PackingLevel = Math.Max(0, level);
		option.ActiveItemId = null;
		for (int i = 0; i < activeInput; i++)
			if (string.IsNullOrEmpty(option.Recipe.Inputs[i].ResourceId)) { option.ActiveItemId = option.ActiveInputs[i].Item.Id; break; }
		if (option.ActiveItemId == null && activeInput > 0) option.ActiveItemId = option.ActiveInputs[0].Item.Id;
		return true;
	}

	private bool PrepareClaims(ProcessOption option, out int duration)
	{
		duration = option.Recipe.DurationTicks;
		if (duration != 0 && option.Recipe.PackingLevelDelta == 0)
			for (int i = 0; i < option.PackingLevel; i++)
			{
				if (duration > int.MaxValue / 80) return false;
				duration *= 80;
			}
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
			if (!resource.Matches(item) || resource.Amount > OutputStackLimit) return false;
			int slot = OutputSlotFor(item.Id);
			if (slot >= 0)
			{
				if (outputIndex >= option.ActiveOutputs.Length) return false;
				option.ActiveOutputs[outputIndex++] = new(slot, item, resource.Amount);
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
			if (claim.Amount > OutputStackLimit - slot.Occupied - (includeBuffered ? slot.Count : 0) ||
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
		_jobFunds += option.FundsYield;
		option.Active = true;
		option.DurationTicks = durationTicks;
		option.ElapsedTicks = elapsedTicks;
		_activeJobs++;
		if (elapsedTicks < option.DurationTicks) _runningJobs++;
	}

	private bool OutputCanSettle(ProcessOption option)
	{
		for (int i = 0; i < option.ActiveOutputCount; i++)
		{
			var claim = option.ActiveOutputs[i];
			ref readonly var slot = ref _outputs[claim.Slot];
			if (claim.Amount > OutputStackLimit - slot.Count - slot.Reserved ||
				(slot.Count + slot.Reserved != 0 && !SameItem(slot.Item, claim.Item))) return false;
		}
		return true;
	}

	private void Complete(ProcessOption option)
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
			slot.ClaimedItem = null;
			slot.Count += claim.Amount;
			OutputCount += claim.Amount;
		}
		_pendingFunds += option.FundsYield;
		_jobFunds -= option.FundsYield;
		option.Active = false;
		option.ElapsedTicks = 0;
		_activeJobs--;
	}
	internal bool AdvanceTicks(int ticks) => AdvanceTicks(ticks, ResearchManager.Instance.Queue.Count != 0);

	internal bool AdvanceTicks(int ticks, bool researchWasQueued)
	{
		if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
		if (_activeJobs == 0) return false;
		bool completed = false;
		foreach (var option in _recipes)
		{
			if (!option.Active || (option.Recipe.StudyItemId != null && !IsPreview && !researchWasQueued)) continue;
			bool wasRunning = option.ElapsedTicks < option.DurationTicks;
			option.ElapsedTicks += Math.Min(ticks, option.DurationTicks - option.ElapsedTicks);
			if (option.ElapsedTicks < option.DurationTicks) continue;
			if (wasRunning) _runningJobs--;
			if (!OutputCanSettle(option)) continue;
			if (!IsPreview && option.Recipe.StudyItemId is string studyItem)
			{
				var research = ResearchManager.Instance;
				if (research.Queue.Count == 0) continue;
				int data = option.Recipe.Outputs[0].Amount;
				research.ApplyData(data);
				research.SetResearchValue(studyItem, Math.Max(1, data - 1));
			}
			Complete(option);
			completed = true;
		}
		return completed;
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
			if (option.Active)
				state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ItemId = option.ActiveItemId ?? "", PackingLevel = option.PackingLevel, ElapsedTicks = option.ElapsedTicks, DurationTicks = option.DurationTicks });
		return state;
	}

	private static void SaveSlots(Slot[] slots, List<ProcessingSlotSaveData> destination, bool saveReserved)
	{
		foreach (ref readonly var slot in slots.AsSpan())
		{
			int reserved = saveReserved ? slot.Reserved : 0;
			if (slot.Count != 0 || reserved != 0)
				destination.Add(new() { ItemId = slot.Item!.Id, PackingLevel = slot.Item.PackingLevel, Count = slot.Count, Reserved = reserved });
		}
	}

	internal void Restore(ProcessingStageSaveData state, bool legacyBuffers = false)
	{
		if (state.PendingFunds < 0 || state.Jobs == null) throw InvalidState();
		string? activeIngredient = state.Jobs.Count > 0 && state.Jobs[0] is { } first && !string.IsNullOrEmpty(first.ItemId) ? first.ItemId : null;
		int activePacking = state.Jobs.Count > 0 && state.Jobs[0] is { } firstJob ? firstJob.PackingLevel : 0;
		InputCount = RestoreSlots(state.Inputs, _inputs, InputStackLimit, output: false, activeIngredient, activePacking, legacyBuffers);
		OutputCount = RestoreSlots(state.Outputs, _outputs, OutputStackLimit, output: true, null, 0, legacyBuffers);
		_activeJobs = _runningJobs = _jobFunds = 0;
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
			bool inputsReady = InputsReady(option, string.IsNullOrEmpty(job.ItemId) ? null : job.ItemId, allowLocked: true);
			bool claimsReady = inputsReady && PrepareClaims(option, out _);
			bool identityMatches = string.IsNullOrEmpty(job.ItemId) || option.ActiveItemId == job.ItemId;
			bool outputsFit = claimsReady && CanClaimOutputs(option, includeBuffered: false);
			if (!inputsReady || !claimsReady || !identityMatches || !outputsFit ||
				option.FundsYield > int.MaxValue - _pendingFunds - _jobFunds)
				throw new ArgumentException($"Invalid saved recipe '{job.RecipeId}': inputs={inputsReady}, claims={claimsReady}, identity={identityMatches}, outputs={outputsFit}.", "state");
			Claim(option, Math.Min(elapsed, duration), duration);
		}
		foreach (ref readonly var slot in _inputs.AsSpan())
			if (slot.Count - slot.Occupied > InputStackLimit) throw InvalidState();
	}


	private static int LegacyTicks(double seconds)
	{
		double ticks = Math.Round(seconds * BuildingManager.TicksPerSecond, MidpointRounding.AwayFromZero);
		if (!double.IsFinite(seconds) || seconds < 0 || ticks > int.MaxValue) throw InvalidState();
		return (int)ticks;
	}

	private int RestoreSlots(List<ProcessingSlotSaveData> saved, Slot[] slots, int capacity, bool output,
		string? activeIngredient, int activePacking, bool legacyBuffers)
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
				var item = ItemManager.Instance.Create(entry.ItemId, entry.PackingLevel);
				int index = output ? OutputSlotFor(item) : InputSlotFor(item);
				if (index < 0 && legacyBuffers) index = output ? OutputSlotFor(entry.ItemId) : InputSlotFor(entry.ItemId);
				if (index < 0 && legacyBuffers) continue;
				int stock = legacyBuffers ? Math.Min(capacity, entry.Count) : entry.Count;
				if (index < 0 || stock < 0 || entry.Reserved < 0 || (stock == 0 && entry.Reserved == 0) ||
					(output ? entry.Reserved > capacity || stock > capacity - entry.Reserved : entry.Reserved != 0 || stock > 2 * capacity))
					throw new ArgumentException($"Invalid saved slot {entry.ItemId} P{entry.PackingLevel} count={stock} reserved={entry.Reserved}; output={output}, capacity={capacity}, index={index}.", "state");
				ref var slot = ref slots[index];
				if (slot.Item != null)
				{
					if (SameItem(slot.Item, item)) throw InvalidState();
					continue;
				}
				slot.Item = item;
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
			state.Jobs.Add(new() { RecipeId = option.Recipe.Id, ItemId = option.Inputs.Length > 0 ? option.Inputs[0].Item.Id : "", ElapsedSeconds = job.ElapsedSeconds });
			if (legacy.KeepsActiveInputs || option.Inputs.Length == 0) continue;
			if (ReferenceEquals(inputs, legacy.Inputs)) inputs = new(legacy.Inputs, StringComparer.Ordinal);
			foreach (var claim in option.Inputs)
			{
				string id = claim.Item.Id;
				int saved = inputs.GetValueOrDefault(id);
				if (saved < 0 || saved > InputStackLimit) throw InvalidState();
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

