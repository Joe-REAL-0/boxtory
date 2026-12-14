#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

// V8 and earlier included wood and sold raw singularity ore under the crystal ID.
internal static class RetiredMaterials
{
	private const string Sawing = "sawing";
	private const string OldPurchase = "purchase:singularity_crystal", OrePurchase = "purchase:singularity_ore";
	private static bool RemovedItem(string? id) => id is "wood" or "plank";
	private static bool RemovedRecipe(string? id) => id != null && (id == Sawing ||
		RemovedItem(id[(id.IndexOf(':') + 1)..]));
	private static string? Filter(string? id) => RemovedItem(id) ? null : id;
	private static void ClearFilters(string?[]? filters)
	{
		if (filters == null) return;
		for (int i = 0; i < filters.Length; i++) filters[i] = Filter(filters[i]);
	}

	internal static void UpgradePrototypes(PrototypeSnapshot saved)
	{
		if (!saved.Items.Any(i => RemovedItem(i.Id))) return;
		PrototypeCatalog.ResetToResources();
		var defaults = PrototypeCatalog.Capture();
		saved.Items.RemoveAll(i => RemovedItem(i.Id) || i.Id == ItemManager.SingularityCrystalId);
		saved.Recipes.RemoveAll(r => RemovedRecipe(r.Id) || r.Id is OldPurchase or "sale:singularity_crystal");
		var oldItems = saved.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
		var oldRecipes = saved.Recipes.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
		saved.Items.AddRange(defaults.Items.Where(i => !oldItems.Contains(i.Id)));
		saved.Recipes.AddRange(defaults.Recipes.Where(r => !oldRecipes.Contains(r.Id)));
		saved.Machines.RemoveAll(m => m.Kind == BuildingKindJsonConverter.RemovedWoodSource);
		var machines = defaults.Machines.ToDictionary(m => (m.Kind, m.Variant));
		foreach (var m in saved.Machines)
		{
			if (!machines.TryGetValue((m.Kind, m.Variant), out var current)) continue;
			m.AcceptedItemIds.RemoveAll(RemovedItem);
			m.AcceptedItemIds.AddRange(current.AcceptedItemIds.Where(id => !oldItems.Contains(id) && !m.AcceptedItemIds.Contains(id)));
			m.RecipeIds.RemoveAll(id => RemovedRecipe(id) || id == OldPurchase);
			m.RecipeIds.AddRange(current.RecipeIds.Where(id => !oldRecipes.Contains(id) && !m.RecipeIds.Contains(id)));
			if (m.Kind == BuildingKind.CopperSource) m.Unlocked = true;
		}
		foreach (var r in saved.Research)
		{
			r.Items.RemoveAll(RemovedItem);
			r.Recipes.RemoveAll(id => RemovedRecipe(id) || id == OldPurchase);
			if (r.Id == ResearchManager.Smelting) r.Buildings.Remove(BuildingKind.CopperSource);
			if (r.Id == ResearchManager.BasicResources)
			{
				r.Buildings.Remove(BuildingKindJsonConverter.RemovedWoodSource);
				if (!r.Buildings.Contains(BuildingKind.CopperSource)) r.Buildings.Add(BuildingKind.CopperSource);
			}
		}
	}

	internal static void UpgradeBlueprint(BoxBlueprint blueprint)
	{
		blueprint.Buildings.RemoveAll(b => b.Kind == BuildingKindJsonConverter.RemovedWoodSource);
		foreach (var b in blueprint.Buildings)
		{
			if (b.SelectedRecipeId == Sawing) b.SelectedRecipeId = null;
			if (b.Kind == BuildingKind.Buyer && b.BuyerItem == ItemManager.SingularityCrystalId)
				b.InputSlotFilters = [ItemManager.SingularityOreId];
			b.PurchaseItemId = Filter(b.PurchaseItemId);
			ClearFilters(b.InputSlotFilters);
			ClearFilters(b.WarehouseFilters);
			ClearFilters(b.SplitterFilters);
			CleanAllowlists(b.SplitterAllowlists);
		}
		foreach (int port in blueprint.AdmissionOverrides.Keys.ToArray())
			blueprint.AdmissionOverrides[port] = blueprint.AdmissionOverrides[port].Where(id => !RemovedItem(id)).ToArray();
	}

	private static void CleanAllowlists(string[]?[]? lists)
	{
		if (lists == null) return;
		for (int i = 0; i < lists.Length; i++)
			if (lists[i] is { } list && list.Any(RemovedItem)) lists[i] = list.Where(id => !RemovedItem(id)).ToArray();
	}

	internal static void UpgradeWorld(FactoryWorldSaveData world)
	{
		world.Buildings.RemoveAll(b => b.Kind == BuildingKindJsonConverter.RemovedWoodSource);
		foreach (var b in world.Buildings) UpgradeBuilding(b);
		world.InFlightDeliveries.RemoveAll(d => RemovedItem(d.Item.Id));
		var buyers = world.Buildings.Where(b => b.Kind == BuildingKind.Buyer).Select(b => (b.CellX, b.CellY)).ToHashSet();
		foreach (var delivery in world.InFlightDeliveries)
			if (delivery.Item.Id == ItemManager.SingularityCrystalId && buyers.Contains((delivery.SenderX, delivery.SenderY)))
				delivery.Item.Id = ItemManager.SingularityOreId;
		world.WaitingDocks?.RemoveAll(d => RemovedItem(d.ItemId));
	}

	private static void UpgradeBuilding(BuildingSaveData b)
	{
		bool retiredProcessor = b.Kind == BuildingKind.Processor && (b.SelectedRecipeId == Sawing ||
			b.Processing?.Jobs.Any(j => j.RecipeId == Sawing) == true ||
			b.Machine?.Jobs.Any(j => j != null && (j.RecipeId == Sawing || j.RecipeId == null && b.SelectedRecipeId == null)) == true ||
			b.InputBuffer.Any(i => RemovedItem(i?.Id)) || b.OutputBuffer.Any(i => RemovedItem(i?.Id)) ||
			b.InputSlots?.Any(i => RemovedItem(i?.ItemId)) == true || b.OutputSlots?.Any(i => RemovedItem(i?.ItemId)) == true);
		if (retiredProcessor)
		{
			b.SelectedRecipeId = null;
			b.Processing = null;
			b.Machine = null;
			b.IsProducing = false;
			b.InputSlotFilters = null;
		}
		ClearFilters(b.InputSlotFilters);
		ClearFilters(b.OutputFilters);
		CleanAllowlists(b.OutputAllowlists);
		b.PurchaseItemId = Filter(b.PurchaseItemId);
		b.InputBuffer.RemoveAll(i => RemovedItem(i?.Id));
		b.OutputBuffer.RemoveAll(i => RemovedItem(i?.Id));
		CleanSlots(b.InputSlots);
		CleanSlots(b.OutputSlots);
		CleanItems(b.BeltInputs);
		CleanItems(b.BeltOutputs);
		CleanItems(b.CrossingInputs);
		CleanItems(b.CrossingOutputs);
		CleanItems(b.SplitterOutputs);
		if (b.JunctionMotions is { } motions)
			for (int port = 0; port < motions.Length; port++)
				if (RemovedItem(motions[port]?.Item?.Id)) motions[port] = null;
		if (RemovedItem(b.BeltMovingItem?.Id)) b.BeltMovingItem = null;
		if (b.Processing is { } state)
		{
			state.Jobs.RemoveAll(j => RemovedRecipe(j.RecipeId) || RemovedItem(j.ItemId));
			state.Inputs.RemoveAll(s => RemovedItem(s.ItemId));
			state.Outputs.RemoveAll(s => RemovedItem(s.ItemId));
			if (b.Kind == BuildingKind.Buyer)
				foreach (var output in state.Outputs)
					if (output.ItemId == ItemManager.SingularityCrystalId) output.ItemId = ItemManager.SingularityOreId;
			if (b.Kind == BuildingKind.Buyer)
			{
				foreach (var j in state.Jobs.Where(j => j.RecipeId == OldPurchase))
				{
					j.RecipeId = OrePurchase;
					if (j.ItemId == ItemManager.SingularityCrystalId) j.ItemId = ItemManager.SingularityOreId;
				}
			}
		}
		if (b.Kind == BuildingKind.Buyer)
		{
			if (b.InputSlotFilters is [ItemManager.SingularityCrystalId]) b.InputSlotFilters[0] = ItemManager.SingularityOreId;
			if (b.PurchaseItemId == ItemManager.SingularityCrystalId) b.PurchaseItemId = ItemManager.SingularityOreId;
		}
		if (b.Machine is { } legacy)
		{
			legacy.Jobs.RemoveAll(j => j != null && RemovedRecipe(j.RecipeId));
			if (b.Kind == BuildingKind.Buyer)
			{
				foreach (var job in legacy.Jobs)
					if (job?.RecipeId == OldPurchase) job.RecipeId = OrePurchase;
				foreach (var pool in new[] { legacy.Outputs, legacy.ReservedOutputs })
					if (pool.Remove(ItemManager.SingularityCrystalId, out int count)) pool[ItemManager.SingularityOreId] = count;
			}
			CleanPool(legacy.Inputs); CleanPool(legacy.Outputs); CleanPool(legacy.ReservedOutputs);
		}
		CleanPool(b.Inventory);
		if (b.Box is { } box)
			foreach (var child in box.Devices.Values) UpgradeBuilding(child);
		if (b.BoxInputs is { } inputs)
			foreach (var slot in inputs) slot.RemoveAll(i => RemovedItem(i?.Id));
		CleanItems(b.BoxOutputs);
	}

	private static void CleanSlots(BufferSlotSaveData?[]? slots)
	{
		if (slots == null) return;
		for (int i = 0; i < slots.Length; i++) if (RemovedItem(slots[i]?.ItemId)) slots[i] = null;
	}

	private static void CleanItems(ItemSaveData?[]? items)
	{
		if (items == null) return;
		for (int i = 0; i < items.Length; i++) if (RemovedItem(items[i]?.Id)) items[i] = null;
	}

	private static void CleanPool(Dictionary<string, int>? stock)
	{
		stock?.Remove("wood"); stock?.Remove("plank");
	}
}
