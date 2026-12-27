#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

// Only the persistence boundary knows the retired item and sale IDs.
internal static class MetalFormingMigration
{
	[return: NotNullIfNotNull(nameof(id))]
	private static string? Rename(string? id) => id switch
	{
		"copper_plate" => "copper_wire", "sale:copper_plate" => "sale:copper_wire",
		"folding_iris" => "engine_housing", "sale:folding_iris" => "sale:engine_housing", _ => id,
	};

	private static void RenameIds(IList<string>? ids)
	{
		if (ids == null) return;
		for (int i = 0; i < ids.Count; i++)
			if (Rename(ids[i]) is { } renamed && renamed != ids[i]) ids[i] = renamed;
	}

	private static void RenameFilters(IList<string?>? filters)
	{
		if (filters == null) return;
		for (int i = 0; i < filters.Count; i++) filters[i] = Rename(filters[i]);
	}

	private static void RenameKeys(Dictionary<string, int>? stock)
	{
		if (stock != null && stock.Remove("copper_plate", out int count)) stock.Add("copper_wire", count);
	}

	internal static void Apply(GameSaveDocument doc)
	{
		var catalog = doc.Prototypes!;
		// Mainline v18–22 still shipped the old metal batches; the plan-building branch changed them earlier.
		bool beforeMetalRebalance = doc.Version < 19 || !catalog.Recipes.Exists(recipe => recipe.Id == "upload");
		var plate = catalog.Items.Find(item => item.Id == "copper_plate");
		if (plate != null)
		{
			plate.Id = "copper_wire";
			if (plate.Name == "铜板") plate.Name = "铜线";
		}
		bool slowFoil = false;
		foreach (var recipe in catalog.Recipes)
		{
			recipe.Id = Rename(recipe.Id);
			foreach (var amount in recipe.Inputs) amount.ResourceId = Rename(amount.ResourceId);
			foreach (var amount in recipe.Outputs) amount.ResourceId = Rename(amount.ResourceId);
			// Update the shipped batches, not a player's custom recipe prototype.
			if (recipe.Inputs is not [{ Amount: 1 } input] || recipe.Outputs is not [var output] || output.ResourceId != recipe.Id) continue;
			if (plate != null && (input.ResourceId, recipe.Id, output.Amount) == ("copper_ingot", "copper_wire", 1)) output.Amount = 2;
			if (!beforeMetalRebalance || output.Amount != 2) continue;
			if (input.ResourceId == "iron_ingot" && recipe.Id == "iron_plate") output.Amount = 1;
			else if (input.ResourceId == "copper_ingot" && recipe.Id == "copper_foil" && recipe.DurationTicks == 30)
			{
				output.Amount = 4;
				recipe.DurationTicks = 120;
				slowFoil = true;
			}
		}
		foreach (var machine in catalog.Machines)
		{
			RenameIds(machine.AcceptedItemIds); RenameIds(machine.RecipeIds);
			RenameFilters(machine.InputBufferSlots); RenameFilters(machine.OutputBufferSlots);
			machine.SourceItemId = Rename(machine.SourceItemId);
			foreach (var item in machine.InitialItems) item.ResourceId = Rename(item.ResourceId);
			if (beforeMetalRebalance && machine.Kind == BuildingKind.Processor && machine.OutputStackLimit == 2) machine.OutputStackLimit = 4;
		}
		foreach (var node in catalog.Research) { RenameIds(node.Items); RenameIds(node.Recipes); }
		ApplyWorld(doc.World, slowFoil);
	}

	internal static void ApplyWorld(FactoryWorldSaveData world, bool slowFoil = false)
	{
		if (world.Inventory is { } inventory)
		{
			RenameSlot(inventory.Hand); RenameSlots(inventory.Slots); RenameSlots(inventory.DeferredEngines);
		}
		foreach (var shipment in world.InFlightDeliveries) RenameItem(shipment.Item);
		if (world.WaitingDocks != null) foreach (var dock in world.WaitingDocks) dock.ItemId = Rename(dock.ItemId);
		foreach (var building in world.Buildings) UpgradeDevice(building, slowFoil);
	}

	internal static void RenameUnlocks(Dictionary<string, bool>? unlocks)
	{
		if (unlocks == null) return;
		if (unlocks.Remove("folding_iris", out bool item)) unlocks["engine_housing"] = item;
		if (unlocks.Remove("sale:folding_iris", out bool sale)) unlocks["sale:engine_housing"] = sale;
	}
	private static void RenameSlot(BufferSlotSaveData? slot) { if (slot != null) slot.ItemId = Rename(slot.ItemId); }
	private static void RenameSlots(BufferSlotSaveData?[]? slots) { if (slots != null) foreach (var slot in slots) RenameSlot(slot); }
	private static void RenameItem(ItemSaveData? item) { if (item != null) item.Id = Rename(item.Id); }
	private static void RenameItems(IEnumerable<ItemSaveData?>? items) { if (items != null) foreach (var item in items) RenameItem(item); }

	private static void UpgradeDevice(BuildingSaveData b, bool slowFoil)
	{
		b.SelectedRecipeId = Rename(b.SelectedRecipeId); b.PurchaseItemId = Rename(b.PurchaseItemId);
		RenameFilters(b.InputSlotFilters); RenameFilters(b.OutputFilters);
		if (b.OutputAllowlists != null) foreach (var list in b.OutputAllowlists) RenameIds(list);
		RenameSlots(b.InputSlots); RenameSlots(b.OutputSlots); RenameItems(b.InputBuffer); RenameItems(b.OutputBuffer);
		RenameItems(b.BeltInputs); RenameItems(b.BeltOutputs); RenameItem(b.BeltMovingItem);
		RenameItems(b.CrossingInputs); RenameItems(b.CrossingOutputs); RenameItems(b.SplitterOutputs);
		if (b.JunctionMotions != null) foreach (var motion in b.JunctionMotions) RenameItem(motion?.Item);
		if (b.BoxInputs != null) foreach (var items in b.BoxInputs) RenameItems(items);
		RenameItems(b.BoxOutputs);
		if (b.Machine is { } pooled)
		{
			RenameKeys(pooled.Inputs); RenameKeys(pooled.Outputs); RenameKeys(pooled.ReservedOutputs);
			foreach (var job in pooled.Jobs) if (job != null) job.RecipeId = Rename(job.RecipeId);
		}
		if (b.Processing is { } stage)
		{
			foreach (var slot in stage.Inputs) slot.ItemId = Rename(slot.ItemId);
			foreach (var slot in stage.Outputs) slot.ItemId = Rename(slot.ItemId);
			foreach (var job in stage.Jobs)
			{
				job.RecipeId = Rename(job.RecipeId); job.ItemId = Rename(job.ItemId);
				if (slowFoil && job.RecipeId == "copper_foil")
				{
					job.DurationTicks = checked(job.DurationTicks * 4);
					job.DurationSeconds *= 4;
				}
			}
		}
		if (slowFoil && b.SelectedRecipeId == "copper_foil") b.ProcessingDurationSeconds *= 4;
		if (b.Box is not { } box) return;
		foreach (var device in box.Devices.Values) UpgradeDevice(device, slowFoil);
		if (box.Definition != null) UpgradeCompiled(box.Definition);
	}

	private static void UpgradeLayout(BlueprintBuildingData layout)
	{
		layout.SelectedRecipeId = Rename(layout.SelectedRecipeId); layout.PurchaseItemId = Rename(layout.PurchaseItemId);
		RenameFilters(layout.InputSlotFilters); RenameFilters(layout.WarehouseFilters); RenameFilters(layout.SplitterFilters);
		if (layout.SplitterAllowlists != null) foreach (var list in layout.SplitterAllowlists) RenameIds(list);
	}

	internal static void UpgradeBlueprint(BoxBlueprint blueprint)
	{
		foreach (var layout in blueprint.Buildings) UpgradeLayout(layout);
		if (blueprint.AdmissionOverrides != null) foreach (var ids in blueprint.AdmissionOverrides.Values) RenameIds(ids);
		// The regular graph is recompiled from the layout. Only historical uploader graphs are reused.
		if (blueprint.LegacyUploaderDefinition != null) UpgradeCompiled(blueprint.LegacyUploaderDefinition);
	}

	private static void UpgradeCompiled(CompiledBoxData data)
	{
		foreach (var device in data.Devices) UpgradeLayout(device.Layout);
		foreach (var port in data.Inputs) RenameIds(port.ResourceIds);
		foreach (var port in data.Outputs) RenameIds(port.ResourceIds);
		RenameEdges(data.Edges); RenameRoutes(data.EntryRoutes); RenameRoutes(data.ExitRoutes);
		for (int i = 0; i < data.CoreLinks.Count; i++)
			if (data.CoreLinks[i] is { ResourceId: "copper_plate" } link) data.CoreLinks[i] = link with { ResourceId = "copper_wire" };

		static void RenameRoutes(List<CoreBoundaryRoute> routes)
		{
			for (int i = 0; i < routes.Count; i++)
			{
				var route = routes[i];
				if (route.ResourceId == "copper_plate") routes[i] = route with { ResourceId = "copper_wire" };
				RenameEdges(route.Edges);
			}
		}
		static void RenameEdges(IReadOnlyList<CompiledEdge> edges)
		{
			foreach (var edge in edges) if (edge.ResourceIds is IList<string> items) RenameIds(items);
		}
	}
}
