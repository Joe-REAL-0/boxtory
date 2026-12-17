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
	// A refused library revision may add a packer to an otherwise ordinary graph.
	internal bool PreserveInstalledDefinition { get; set; }
	private static string[]? SplitterAllowlist(string[]?[]? lists, string?[]? legacy, int port) =>
		lists != null && port < lists.Length ? lists[port] :
		legacy != null && port < legacy.Length && legacy[port] is string id ? [id] : null;


	internal BoxRuntime(CompiledBoxData definition, BoxInstanceSaveData? state = null)
	{
		Definition = definition;
		if (state != null && (state.Version != definition.Version || state.Devices == null || state.Devices.Count != definition.Devices.Count ||
			state.Revision != definition.Revision && !BlueprintCompiler.MatchesPreviousRevision(definition, state.Revision)))
			throw new ArgumentException("Box blueprint revision changed.");

		_devices = new(definition.Devices.Count, StringComparer.Ordinal);
		foreach (var (id, layout) in definition.Devices)
		{
			PlacedBuilding device;
			if (state == null) device = layout.Instantiate();
			else
			{
				if (!state.Devices.TryGetValue(id, out var saved) || saved.Kind != layout.Kind || saved.Variant != layout.Variant ||
					saved.CellX != layout.X || saved.CellY != layout.Y || saved.Rotation != layout.Rotation || saved.Mirrored != layout.Mirrored ||
					saved.PriorityOutputPort != layout.PriorityOutputPort || saved.DisabledOutputMask != layout.DisabledOutputMask ||
					saved.SelectedRecipeId != layout.SelectedRecipeId || saved.UploadTargetSlot != layout.UploadTargetSlot ||
					saved.LogisticsInputOnly != layout.LogisticsInputOnly ||
					(layout.WarehouseFilters != null && !layout.WarehouseFilters.SequenceEqual(saved.OutputFilters)))
					throw new ArgumentException($"Box device binding changed: {id}.");
				if (MachineManager.Instance.GetInfo(layout.Kind, layout.Variant).ProcessingLevel.HasValue && saved.Processing == null &&
					layout.Kind is not (BuildingKind.Market or BuildingKind.Buyer))
					throw new ArgumentException($"Missing processing state: {id}.");
				if (layout.Kind == BuildingKind.Splitter)
					for (int port = 0; port < MachineManager.Instance.GetInfo(layout.Kind, layout.Variant).OutputPorts.Count; port++)
					{
						var expected = SplitterAllowlist(layout.SplitterAllowlists, layout.SplitterFilters, port);
						var actual = SplitterAllowlist(saved.OutputAllowlists, saved.OutputFilters, port);
						if (expected == null ? actual != null : actual == null || !expected.SequenceEqual(actual))
							throw new ArgumentException($"Box device output filter changed: {id}.");
					}
				device = PlacedBuilding.Deserialize(saved, blueprintResolver: null, insideBox: true);
				device.SetLayoutPower(layout.PoweredOff);
			}
			_devices.Add(id, device);
		}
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
			Cores[i] = new(core.Id, stages, definition.TransportGraph.RoutesForCore(core.Id, input: true),
				definition.TransportGraph.RoutesForCore(core.Id, input: false), core.HasInternalSupply);
		}
	}

	// Pooled jobs and stock are recoverable only when they identify one stage.
	// Do not infer legacy transport occupancy, trading progress, or finite source stock.
	internal static BoxRuntime? MigrateLegacy(CompiledBoxData definition, BuildingSaveData saved)
	{
		if (saved.PendingBoxSaleIncome != 0 || saved.Machine is { PendingFunds: not 0 }) return null;
		var legacy = saved.Machine;
		var inputs = legacy != null ? LegacyStock(legacy.Inputs) : CountItems(saved.InputBuffer);
		var outputs = legacy != null ? LegacyStock(legacy.Outputs) : CountItems(saved.OutputBuffer);
		if (legacy == null)
		{
			if (saved.BoxInputs != null)
				foreach (var port in saved.BoxInputs)
					foreach (var item in port) Add(inputs, item);
			if (saved.BoxOutputs != null)
				foreach (var item in saved.BoxOutputs)
					if (item != null) Add(outputs, item);
		}
		var reserved = legacy?.ReservedOutputs is { } reservedOutputs ? LegacyStock(reservedOutputs) : new Dictionary<(string Id, int PackingLevel), int>();
		bool hasState = inputs.Count != 0 || outputs.Count != 0 || reserved is { Count: > 0 } ||
			legacy?.Jobs.Any(job => job != null) == true || saved.IsProducing;
		var runtime = new BoxRuntime(definition);
		if (runtime.Devices.Values.Any(device => device.Definition.SourceItemId != null)) return null;
		if (!hasState) return runtime;
		if (legacy == null && runtime.Devices.Values.Any(device => device.Machine == null)) return null;
		var stages = runtime.Devices.Values.Where(device => device.Machine != null).Select(device => device.Machine!).ToArray();
		var states = stages.ToDictionary(stage => stage, _ => new ProcessingStageSaveData());
		foreach (var (item, count) in inputs)
		{
			var stage = Unique(stage => stage.InputSlotFor(item.Id) >= 0);
			if (stage == null || count <= 0) return null;
			states[stage].Inputs.Add(new() { ItemId = item.Id, PackingLevel = item.PackingLevel, Count = count });
		}
		foreach (var item in outputs.Keys.Concat(reserved.Keys).Distinct())
		{
			var stage = Unique(stage => stage.OutputSlotFor(item.Id) >= 0);
			if (stage == null) return null;
			if (reserved.GetValueOrDefault(item) > 0 && !definition.TransportGraph.Outputs.Any(binding =>
				binding.ResourceIds.Contains(item.Id) && runtime.Devices[binding.Endpoint.DeviceId].Machine == stage)) return null;
			states[stage].Outputs.Add(new() { ItemId = item.Id, PackingLevel = item.PackingLevel,
				Count = outputs.GetValueOrDefault(item), Reserved = reserved.GetValueOrDefault(item) });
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
					var slot = slots.Find(entry => entry.ItemId == input.ResourceId && entry.PackingLevel == 0);
					if (slot == null) slots.Add(slot = new() { ItemId = input.ResourceId });
					if (slot.Count > stage.Definition.InputStackLimit) return null;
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

		static Dictionary<(string Id, int PackingLevel), int> CountItems(List<ItemSaveData> items)
		{
			var stock = new Dictionary<(string Id, int PackingLevel), int>();
			foreach (var item in items) Add(stock, item);
			return stock;
		}

		static Dictionary<(string Id, int PackingLevel), int> LegacyStock(Dictionary<string, int> items) =>
			items.ToDictionary(entry => (entry.Key, 0), entry => entry.Value);

		static void Add(Dictionary<(string Id, int PackingLevel), int> stock, ItemSaveData item)
		{
			var key = (item.Id, item.PackingLevel);
			stock[key] = checked(stock.GetValueOrDefault(key) + 1);
		}
	}

	internal BoxInstanceSaveData Serialize()
	{
		var data = new BoxInstanceSaveData
		{
			Version = Definition.Version,
			Revision = Definition.Revision,
			Definition = PreserveInstalledDefinition || Definition.RequiresInstallationParts ? Definition : null,
		};
		foreach (var (id, device) in _devices) data.Devices.Add(id, device.Serialize());
		return data;
	}
}
