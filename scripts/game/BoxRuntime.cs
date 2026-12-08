#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

// The box owns device state, not a clock. Its devices are scheduled by the enclosing world.
internal sealed class BoxRuntime
{
	private readonly Dictionary<string, PlacedBuilding> _devices;
	internal Dictionary<string, PlacedBuilding> Devices => _devices;
	internal ProcessingCore[] Cores { get; }
	internal CompiledBoxData Definition { get; }

	internal BoxRuntime(CompiledBoxData definition, BoxInstanceSaveData? state = null)
	{
		Definition = definition;
		if (state != null && (state.Version != definition.Version || state.Revision != definition.Revision ||
			state.Devices == null || state.Devices.Count != definition.Devices.Count)) throw new ArgumentException("Box blueprint revision changed.");

		_devices = new(definition.Devices.Count, StringComparer.Ordinal);
		foreach (var (id, layout) in definition.Devices)
		{
			PlacedBuilding device;
			if (state == null) device = layout.Instantiate();
			else
			{
				if (!state.Devices.TryGetValue(id, out var saved) || saved.Kind != layout.Kind || saved.Variant != layout.Variant ||
					saved.CellX != layout.X || saved.CellY != layout.Y || saved.Rotation != layout.Rotation || saved.Mirrored != layout.Mirrored ||
					saved.PurchaseItemId != layout.PurchaseItemId || saved.PriorityOutputPort != layout.PriorityOutputPort ||
					(layout.WarehouseFilters != null && !layout.WarehouseFilters.SequenceEqual(saved.OutputFilters)))
					throw new ArgumentException($"Box device binding changed: {id}.");
				if (layout.Kind is BuildingKind.Cutter or BuildingKind.Furnace or BuildingKind.FurnaceMkII && saved.Processing == null)
					throw new ArgumentException($"Missing processing state: {id}.");
				device = PlacedBuilding.Deserialize(saved, blueprintResolver: null, insideBox: true);
			}
			_devices.Add(id, device);
		}
		var entriesByCore = definition.EntryRoutes.ToLookup(route => route.CoreId);
		var exitsByCore = definition.ExitRoutes.ToLookup(route => route.CoreId);
		Cores = new ProcessingCore[definition.Cores.Count];
		for (int i = 0; i < Cores.Length; i++)
		{
			var core = definition.Cores[i];
			var stages = new (string, ProcessingStage)[core.StageIds.Count];
			for (int j = 0; j < stages.Length; j++)
			{
				string id = core.StageIds[j];
				stages[j] = (id, _devices[id].Machine ?? throw new ArgumentException($"Missing processing stage: {id}."));
			}
			Cores[i] = new(core.Id, stages, entriesByCore[core.Id].ToArray(), exitsByCore[core.Id].ToArray(), core.HasInternalSupply);
		}
	}

	// Pooled jobs and stock are recoverable only when they identify one stage.
	// Do not infer legacy transport occupancy, trading progress, or finite source stock.
	internal static BoxRuntime? MigrateLegacy(CompiledBoxData definition, BuildingSaveData saved)
	{
		if (saved.PendingBoxSaleIncome != 0 || saved.Machine is { PendingFunds: not 0 }) return null;
		var legacy = saved.Machine;
		var inputs = legacy?.Inputs ?? CountItems(saved.InputBuffer);
		var outputs = legacy?.Outputs ?? CountItems(saved.OutputBuffer);
		if (legacy == null)
		{
			if (saved.BoxInputs != null)
				foreach (var port in saved.BoxInputs)
					foreach (var item in port) Add(inputs, item.Id);
			if (saved.BoxOutputs != null)
				foreach (var item in saved.BoxOutputs)
					if (item != null) Add(outputs, item.Id);
		}
		var reserved = legacy?.ReservedOutputs;
		bool hasState = inputs.Count != 0 || outputs.Count != 0 || reserved is { Count: > 0 } ||
			legacy?.Jobs.Any(job => job != null) == true || saved.IsProducing;
		var runtime = new BoxRuntime(definition);
		if (runtime.Devices.Values.Any(device => device.Definition.SourceItemId != null)) return null;
		if (!hasState) return runtime;
		if (legacy == null && runtime.Devices.Values.Any(device => device.Machine == null)) return null;
		var stages = runtime.Devices.Values.Where(device => device.Machine != null).Select(device => device.Machine!).ToArray();
		var states = stages.ToDictionary(stage => stage, _ => new ProcessingStageSaveData());
		foreach (var (id, count) in inputs)
		{
			var stage = Unique(stage => stage.Recipes.Any(option => option.Recipe.Inputs.Any(input => input.ResourceId == id)));
			if (stage == null || count <= 0) return null;
			states[stage].Inputs.Add(new() { ItemId = id, Count = count });
		}
		foreach (string id in outputs.Keys.Concat(reserved?.Keys.AsEnumerable() ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal))
		{
			var stage = Unique(stage => stage.Recipes.Any(option => option.Recipe.Outputs.Any(output => output.ResourceId == id)));
			if (stage == null) return null;
			if (reserved?.GetValueOrDefault(id) > 0 && !definition.Outputs.Any(binding =>
				binding.ResourceIds.Contains(id) && runtime.Devices[binding.Endpoint.DeviceId].Machine == stage)) return null;
			states[stage].Outputs.Add(new() { ItemId = id, Count = outputs.GetValueOrDefault(id), Reserved = reserved?.GetValueOrDefault(id) ?? 0 });
		}
		if (legacy != null)
		{
			foreach (var job in legacy.Jobs)
			{
				if (job == null) continue;
				var stage = Unique(stage => stage.Recipes.Any(option => option.Recipe.Id == job.RecipeId));
				if (stage == null) return null;
				states[stage].Jobs.Add(new() { RecipeId = job.RecipeId!, ElapsedSeconds = job.ElapsedSeconds });
				if (legacy.KeepsActiveInputs) continue;
				var inputsForRecipe = RecipeManager.Instance.GetInfo(job.RecipeId!).Inputs;
				foreach (var input in inputsForRecipe)
				{
					if (input.ResourceId == RecipeManager.FundsId) continue;
					var slots = states[stage].Inputs;
					var slot = slots.Find(entry => entry.ItemId == input.ResourceId);
					if (slot == null) slots.Add(slot = new() { ItemId = input.ResourceId });
					if (slot.Count > PlacedBuilding.MachineInputCapacity) return null;
					slot.Count += input.Amount;
				}
			}
		}
		if (saved.IsProducing && !states.Values.Any(state => state.Jobs.Count != 0)) return null;
		foreach (var (stage, state) in states) stage.Restore(state);
		return runtime;

		ProcessingStage? Unique(Func<ProcessingStage, bool> matches)
		{
			ProcessingStage? result = null;
			foreach (var stage in stages)
			{
				if (!matches(stage)) continue;
				if (result != null) return null;
				result = stage;
			}
			return result;
		}

		static Dictionary<string, int> CountItems(List<ItemSaveData> items)
		{
			var stock = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var item in items) Add(stock, item.Id);
			return stock;
		}

		static void Add(Dictionary<string, int> stock, string id) => stock[id] = stock.GetValueOrDefault(id) + 1;
	}

	internal BoxInstanceSaveData Serialize()
	{
		var data = new BoxInstanceSaveData { Version = Definition.Version, Revision = Definition.Revision };
		foreach (var (id, device) in _devices) data.Devices.Add(id, device.Serialize());
		return data;
	}
}
