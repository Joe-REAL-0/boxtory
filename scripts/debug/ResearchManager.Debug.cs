#nullable enable
using System;
using System.Collections.Generic;

public partial class ResearchManager
{
	internal bool TrySetDebugResearchColumn(string id, bool unlock, out string error)
	{
		var world = GameManager.Instance.ActiveWorld!;
		var columns = new Dictionary<string, int>(_nodes.Count, StringComparer.Ordinal);
		Func<string, int> depth = null!;
		depth = key => columns.TryGetValue(key, out int cached) ? cached : columns[key] = NodesById[key].MapColumn(depth);
		int lastCompleteColumn = depth(id) - (unlock ? 0 : 1);
		Span<int> grants = stackalloc int[_featureGrants.Length];
		grants.Clear();
		foreach (var node in _nodes)
			if (depth(node.Id) <= lastCompleteColumn)
				foreach (var feature in node.Features) grants[(int)feature]++;

		int slots = BackpackSlotsFor(grants), capacity = BackpackStackFor(grants);
		var bag = world.Inventory;
		for (int i = 0; i < bag.SlotCount; i++)
		{
			var stack = bag.Slot(i);
			if (stack.Count == 0 || i < slots && stack.Count <= capacity) continue;
			error = i >= slots ? L10n.Format("ui.this_research_jump_would_lock_backpack_slot_empty_that_slot_first", i + 1) :
				L10n.Format("ui.this_research_jump_would_lower_the_stack_limit_reduce_backpack_slot_to_i", i + 1, capacity);
			return false;
		}

		// On load, a newly locked blueprint would discard its installed runtime and in-flight cargo.
		// Check both revisions: the library can have changed since this box was installed.
		bool WouldLock(CompiledBoxData compiled)
		{
			foreach (var device in compiled.Devices)
			{
				var layout = device.Layout;
				bool unlocked = BuildingDefinition.TransportLevelFor(layout.Kind, layout.Variant) <= 1 && NodeByBuilding.TryGetValue(layout.Kind, out var owner)
					? columns[owner.Id] <= lastCompleteColumn : MachineManager.Instance.IsUnlocked(layout.Kind, layout.Variant);
				if (!unlocked) return true;
			}
			return false;
		}
		int coreSize = CoreSizeFor(grants);
		foreach (var building in world.Buildings)
		{
			if (building.Kind == BuildingKind.CorridorPort) continue;
			if (!world.OwnsFootprint(building.Cell, building.Size, coreSize))
			{
				error = L10n.Format("ui.clear_central_plot_before_relocking", world.MapCoordinate(building.Cell));
				return false;
			}
			if (building.BlueprintLocked || building.Blueprint is not { } blueprint) continue;
			var installed = building.Box?.Definition;
			if (!WouldLock(blueprint.Compiled) && (installed == null || installed == blueprint.Compiled || !WouldLock(installed))) continue;
			error = L10n.Format("ui.this_research_jump_would_lock_the_blueprint_in_box_remove_the_blueprint", world.MapCoordinate(building.Cell));
			return false;
		}

		PrototypeCatalog.BeginChange();
		try
		{
			_queue.Clear();
			_progress.Clear();
			_currentProject = null;
			ClearUnlocked();
			foreach (var node in _nodes)
			{
				if (columns[node.Id] <= lastCompleteColumn) Unlock(node);
				else SetGrants(node, false);
			}
			// Grant after revocation: an item or recipe may have multiple research providers.
			foreach (var node in _nodes) if (IsUnlocked(node)) SetGrants(node, true);
			StoredData = Math.Min(StoredData, StoredDataCapacity);
			bag.TrimEmptyDebugSlots(slots);
			world.DebugResearchOverride = true;
			world.RefreshUnlockedTopology();
		}
		finally { PrototypeCatalog.EndChange(); }
		error = string.Empty;
		return true;
	}
}
