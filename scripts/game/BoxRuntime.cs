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


	internal BoxRuntime(CompiledBoxData definition, BoxInstanceSaveData? state = null)
	{
		Definition = definition;
		if (state != null && (state.Version != definition.Version || state.Devices == null || state.Devices.Count != definition.Devices.Count ||
			state.Revision != definition.Revision ||
			state.Definition is { } installed && installed.Revision != state.Revision ||
			state.Definition == null && definition.RequiresInstallationParts))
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
						var expected = layout.SplitterAllowlists != null && port < layout.SplitterAllowlists.Length ? layout.SplitterAllowlists[port] : null;
						var actual = saved.OutputAllowlists != null && port < saved.OutputAllowlists.Length ? saved.OutputAllowlists[port] : null;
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
