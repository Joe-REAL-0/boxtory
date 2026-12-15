#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

internal static class ResearchSaveMigration
{
	private const string RefinedCrystal = "refined_singularity_crystal";
	private const string WaferRecipe = "singularity_wafer";
	private static readonly Dictionary<string, string[]> Completed = new(StringComparer.Ordinal)
	{
		["f0"] = ["K00", "M01", "P01", "L01", "L03", "K01"],
		["f1"] = ["P02", "M08"],
		["f2"] = ["P03", "M12", "M15", "M09", "M16", "M17", "M18", "M19"],
		["f3"] = ["M20", "M22", "M23", "M24", "K02", "K03"],
		["r1"] = ["K04"], ["r2"] = ["K05", "K06"],
		["r_b1"] = ["L04"], ["r_b2"] = ["K05", "L05"], ["r_b3"] = ["L08"], ["r_b4"] = ["M28"]
	};

	// v12 snapshots own their research definitions; append only the four new studies.
	internal static void AddLandExpansion(PrototypeSnapshot snapshot)
	{
		var catalog = CatalogLoader.Load().Research;
		var occupied = snapshot.Research.Select(node => (node.Category, node.Column)).ToHashSet();
		int previousColumn = -1;
		foreach (string id in ResearchManager.LandExpansionTechnologies)
		{
			var resource = catalog.Single(node => node.Id == id);
			int column = Math.Max(resource.Column, previousColumn + 1);
			while (!occupied.Add((resource.Category, column))) column++;
			snapshot.Research.Add(new() { Id = id, Name = resource.DisplayName, Description = resource.Description,
				Category = resource.Category, Column = column, RequiredData = resource.RequiredData,
				Prerequisites = new(resource.Prerequisites) });
			previousColumn = column;
		}
	}

	// Early v13 snapshots placed the expansion chain in Industry.
	internal static void MoveLandExpansionToTrade(PrototypeSnapshot snapshot)
	{
		var catalog = CatalogLoader.Load().Research;
		foreach (string id in ResearchManager.LandExpansionTechnologies)
		{
			var study = snapshot.Research.Find(node => node.Id == id);
			if (study == null) continue;
			var resource = catalog.Single(node => node.Id == id);
			study.Description = resource.Description;
			if (study.Category != ResearchCategory.Industry) continue;
			int column = study.Column;
			while (snapshot.Research.Exists(node => node.Category == ResearchCategory.Trade && node.Column == column))
				column = checked(column + 1);
			study.Column = column;
			study.Category = ResearchCategory.Trade;
		}
	}

	internal static void Apply(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var old = doc.Prototypes!;
		var completed = old.Research.Where(node => node.Unlocked).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
		var queue = doc.ResearchQueue ?? [];
		var unlocked = new HashSet<string>(StringComparer.Ordinal);
		var nodes = baseline.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		foreach (var node in baseline.Research)
			if (node.RequiredFunds == 0 && node.RequiredData == 0) unlocked.Add(node.Id);
		foreach (var id in completed)
			if (Completed.TryGetValue(id, out var targets)) unlocked.UnionWith(targets);
		if (completed.Contains("r1") && queue.Contains("r2")) unlocked.Add("K05");

		var migratedQueue = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		int progress = Math.Max(0, doc.CurrentResearchData);
		int headProgress = 0;
		for (int i = 0; i < queue.Count; i++)
		{
			if (!Completed.TryGetValue(queue[i], out var targets)) continue;
			foreach (string id in targets)
			{
				var node = nodes[id];
				if (node.RequiredData == 0 || unlocked.Contains(id) || !node.Prerequisites.All(unlocked.Contains) || !seen.Add(id)) continue;
				if (i == 0 && progress >= node.RequiredData)
				{
					unlocked.Add(id);
					progress -= node.RequiredData;
					continue;
				}
				if (i == 0 && migratedQueue.Count == 0)
				{
					headProgress = progress;
					progress = 0;
				}
				migratedQueue.Add(id);
			}
		}

		var itemIds = old.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		old.Items.AddRange(baseline.Items.Where(item => !itemIds.Contains(item.Id)));
		var recipeIds = old.Recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
		old.Recipes.AddRange(baseline.Recipes.Where(recipe => !recipeIds.Contains(recipe.Id)));
		var wafer = old.Recipes.Single(recipe => recipe.Id == WaferRecipe);
		foreach (var input in wafer.Inputs)
			if (input.ResourceId == ItemManager.SingularityOreId) input.ResourceId = RefinedCrystal;
		var machines = baseline.Machines.ToDictionary(machine => (machine.Kind, machine.Variant));
		foreach (var machine in old.Machines)
		{
			var standard = machines[(machine.Kind, machine.Variant)];
			if (standard.AcceptedItemIds.Contains(RefinedCrystal) && !machine.AcceptedItemIds.Contains(RefinedCrystal)) machine.AcceptedItemIds.Add(RefinedCrystal);
			if (standard.RecipeIds.Contains(RefinedCrystal) && !machine.RecipeIds.Contains(RefinedCrystal)) machine.RecipeIds.Add(RefinedCrystal);
			string sale = RecipeManager.SaleId(RefinedCrystal);
			if (standard.RecipeIds.Contains(sale) && !machine.RecipeIds.Contains(sale)) machine.RecipeIds.Add(sale);
		}
		old.Research = baseline.Research;
		var itemsToGrant = new HashSet<string>(StringComparer.Ordinal);
		var recipesToGrant = new HashSet<string>(StringComparer.Ordinal);
		var buildingsToGrant = new HashSet<BuildingKind>();
		foreach (var node in old.Research)
		{
			node.Unlocked = unlocked.Contains(node.Id);
			if (!node.Unlocked) continue;
			itemsToGrant.UnionWith(node.Items);
			recipesToGrant.UnionWith(node.Recipes);
			buildingsToGrant.UnionWith(node.Buildings);
		}
		foreach (var item in old.Items) item.Unlocked |= itemsToGrant.Contains(item.Id);
		foreach (var recipe in old.Recipes) recipe.Unlocked |= recipesToGrant.Contains(recipe.Id);
		foreach (var machine in old.Machines)
			machine.Unlocked |= buildingsToGrant.Contains(machine.Kind) && BuildingDefinition.TransportLevelFor(machine.Kind, machine.Variant) <= 1;

		foreach (var building in doc.World.Buildings) UpdateWaferInputs(building);
		doc.UnlockedResearch = new(unlocked);
		doc.ResearchQueue = migratedQueue;
		doc.CurrentResearchData = headProgress;
		doc.StoredResearchData = progress;
	}

	// Stock already loaded into a wafer processor remains usable. Ore elsewhere stays ore.
	private static void UpdateWaferInputs(BuildingSaveData building)
	{
		if (building.SelectedRecipeId == WaferRecipe && building.Processing is { } stage)
		{
			foreach (var slot in stage.Inputs)
				if (slot.ItemId == ItemManager.SingularityOreId) slot.ItemId = RefinedCrystal;
			foreach (var job in stage.Jobs)
				if (job.ItemId == ItemManager.SingularityOreId) job.ItemId = RefinedCrystal;
		}
		if (building.Box is { } box)
			foreach (var device in box.Devices.Values) UpdateWaferInputs(device);
	}
}
