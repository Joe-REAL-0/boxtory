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
		["f3"] = ["M20", "M22", "M23", "M24", "M25", "K03"],
		["r1"] = ["P04", "K04"], ["r2"] = ["K05", "M28", "M26", "P05", "K06"],
		["K02"] = ["M25"], ["K04"] = ["M18", "P04", "K04"],
		["K06"] = ["M20", "M22", "M28", "M26", "P05", "K06"],
		["r_b1"] = ["L04"], ["r_b2"] = ["L05", "K05"], ["r_b3"] = ["L08"], ["r_b4"] = ["M28"]
	};

	private static void MigrateBackpack(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!.Research;
		var logistics = saved.Single(node => node.Id == "L01");
		if (logistics.Name == "基础运输") logistics.Name = "基础物流";
		foreach (var node in baseline.Research)
		{
			if (node.Id is not (ResearchManager.BackpackTechnology or ResearchManager.BackpackSlotsTechnology or ResearchManager.BackpackStackTechnology) ||
				saved.Any(existing => existing.Id == node.Id)) continue;
			// Before L02 was introduced, inventory or upgrade progress proves the player was using the free backpack.
			node.Unlocked = node.Id == ResearchManager.BackpackTechnology && (doc.World.Inventory != null ||
				saved.Any(existing => existing.Unlocked && existing.Id is ResearchManager.BackpackSlotsTechnology or ResearchManager.BackpackStackTechnology) ||
				doc.ResearchQueue?.Any(id => id is ResearchManager.BackpackSlotsTechnology or ResearchManager.BackpackStackTechnology) == true);
			saved.Add(node);
		}
		AddPrerequisite(saved.Single(node => node.Id == ResearchManager.BackpackSlotsTechnology), ResearchManager.BackpackTechnology);
	}

	internal static void Apply(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		// v13 and v14 were issued independently by the engine and backpack branches.
		bool legacyTree = doc.Version == SaveManager.LegacyResearchSaveVersion;
		bool preEngine = !saved.Research.Any(node => node.Id == "P04");
		bool preIris = !saved.Research.Any(node => node.Id == "P06");
		bool preCrates = !saved.Machines.Any(machine => machine.Variant != 0 && !string.IsNullOrEmpty(machine.SourceItemId));
		if (!legacyTree) MigrateBackpack(doc, baseline);
		if (!preEngine && !preIris && !preCrates) return;
		var completed = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
		var queue = doc.ResearchQueue ?? [];
		if (preCrates && !legacyTree) UpdateBuyer(saved, baseline);
		var itemIds = saved.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		var recipeIds = saved.Recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
		AddContent(saved, baseline, itemIds, recipeIds, preEngine, legacyTree);
		if (!preEngine && !preIris) return;

		if (legacyTree) saved.Research = baseline.Research;
		else UpdateResearch(saved, baseline, preEngine);
		var housing = saved.Recipes.Single(recipe => recipe.Id == "box_housing");
		if (housing.Inputs is [{ ResourceId: "singularity_plate", Amount: 2 } plate] &&
			!doc.World.Buildings.Any(building => HasActiveHousingJob(building, saved))) plate.Amount = 1;
		var nodes = saved.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var unlocked = new HashSet<string>(StringComparer.Ordinal);
		if (legacyTree)
			foreach (var node in saved.Research)
				if (node.RequiredFunds == 0 && node.RequiredData == 0) unlocked.Add(node.Id);
		foreach (string id in completed)
			if (preEngine && Completed.TryGetValue(id, out var targets)) unlocked.UnionWith(targets);
			else if (nodes.ContainsKey(id)) unlocked.Add(id);
		if (completed.Contains("r1") && queue.Contains("r2")) unlocked.Add("K05");
		if (unlocked.Contains("P05") || unlocked.Contains("K06")) unlocked.Add("M26");
		if (unlocked.Contains("K05")) unlocked.UnionWith(["M19", "P06"]);
		// Old saves could legally queue K05 before completing the optional heat-sink branch.
		if (unlocked.Contains("K04") && queue.Any(id => id is "K05" or "r_b2")) unlocked.Add("M19");

		var migratedQueue = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		int progress = Math.Max(0, doc.CurrentResearchData);
		int headProgress = 0;
		long stored = Math.Max(0, doc.StoredResearchData);
		bool Available(string id) => unlocked.Contains(id) || migratedQueue.Contains(id);
		for (int i = 0; i < queue.Count; i++)
		{
			string source = queue[i];
			if (source == "P05" && (!Available("K05") || !Available("M28"))) continue;
			string[] targets = source switch
			{
				"K05" => ["P06", "K05"],
				"r_b2" => ["P06", "K05", "L05"],
				"P05" => ["M26", "P05"],
				"r2" => Available("K05") ? ["M28", "M26", "P05", "K06"] : [],
				"K06" when preEngine && !Available("K05") => [],
				_ => preEngine && Completed.TryGetValue(source, out var mapped) ? mapped : [source]
			};
			foreach (string id in targets)
			{
				if (!nodes.TryGetValue(id, out var node) || node.RequiredData == 0 || unlocked.Contains(id) ||
					!node.Prerequisites.All(Available) || !seen.Add(id)) continue;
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

		var itemsToGrant = new HashSet<string>(StringComparer.Ordinal);
		var recipesToGrant = new HashSet<string>(StringComparer.Ordinal);
		var buildingsToGrant = new HashSet<BuildingKind>();
		foreach (var node in saved.Research)
		{
			node.Unlocked = unlocked.Contains(node.Id);
			if (!node.Unlocked) continue;
			bool grantExisting = legacyTree || !completed.Contains(node.Id);
			itemsToGrant.UnionWith(node.Items.Where(id => grantExisting || !itemIds.Contains(id)));
			recipesToGrant.UnionWith(node.Recipes.Where(id => grantExisting || !recipeIds.Contains(id)));
			if (grantExisting) buildingsToGrant.UnionWith(node.Buildings);
		}
		foreach (var item in saved.Items) item.Unlocked |= itemsToGrant.Contains(item.Id);
		foreach (var recipe in saved.Recipes) recipe.Unlocked |= recipesToGrant.Contains(recipe.Id);
		foreach (var machine in saved.Machines)
			machine.Unlocked |= buildingsToGrant.Contains(machine.Kind) && BuildingDefinition.TransportLevelFor(machine.Kind, machine.Variant) <= 1;

		if (legacyTree)
			foreach (var building in doc.World.Buildings) UpdateWaferInputs(building);
		doc.UnlockedResearch = new(unlocked);
		doc.ResearchQueue = migratedQueue;
		doc.CurrentResearchData = headProgress;
		doc.StoredResearchData = (int)Math.Min(int.MaxValue, stored + progress);
	}

	private static void AddContent(PrototypeSnapshot saved, PrototypeSnapshot baseline, HashSet<string> itemIds,
		HashSet<string> recipeIds, bool preEngine, bool legacyTree)
	{
		saved.Items.AddRange(baseline.Items.Where(item => !itemIds.Contains(item.Id)));
		saved.Recipes.AddRange(baseline.Recipes.Where(recipe => !recipeIds.Contains(recipe.Id)));
		if (legacyTree)
			foreach (var input in saved.Recipes.Single(recipe => recipe.Id == WaferRecipe).Inputs)
				if (input.ResourceId == ItemManager.SingularityOreId) input.ResourceId = RefinedCrystal;
		var machines = baseline.Machines.ToDictionary(machine => (machine.Kind, machine.Variant));
		var machineIds = saved.Machines.Select(machine => (machine.Kind, machine.Variant)).ToHashSet();
		var baseMachines = saved.Machines.Where(machine => machine.Variant == 0).ToDictionary(machine => machine.Kind);
		foreach (var machine in baseline.Machines)
		{
			if (machineIds.Contains((machine.Kind, machine.Variant))) continue;
			if (machine.Variant != 0 && !string.IsNullOrEmpty(machine.SourceItemId) && baseMachines.TryGetValue(machine.Kind, out var source))
				machine.Unlocked = source.Unlocked;
			saved.Machines.Add(machine);
		}
		foreach (var machine in saved.Machines)
		{
			var standard = machines[(machine.Kind, machine.Variant)];
			foreach (string item in standard.AcceptedItemIds)
				if (!itemIds.Contains(item) && !machine.AcceptedItemIds.Contains(item)) machine.AcceptedItemIds.Add(item);
			foreach (string recipe in standard.RecipeIds)
				if (!recipeIds.Contains(recipe) && !machine.RecipeIds.Contains(recipe)) machine.RecipeIds.Add(recipe);
			if (machine.Kind == BuildingKind.Packer && machine.Description == "将 100 件同种、同打包等级物品打包为 1 件高一级物品 · 耗时 40 tick")
				machine.Description = standard.Description;
			if (preEngine && machine.Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2) machine.Price = 0;
			if (!legacyTree) continue;
			if (standard.AcceptedItemIds.Contains(RefinedCrystal) && !machine.AcceptedItemIds.Contains(RefinedCrystal)) machine.AcceptedItemIds.Add(RefinedCrystal);
			if (standard.RecipeIds.Contains(RefinedCrystal) && !machine.RecipeIds.Contains(RefinedCrystal)) machine.RecipeIds.Add(RefinedCrystal);
			string sale = RecipeManager.SaleId(RefinedCrystal);
			if (standard.RecipeIds.Contains(sale) && !machine.RecipeIds.Contains(sale)) machine.RecipeIds.Add(sale);
		}
	}

	private static void UpdateResearch(PrototypeSnapshot saved, PrototypeSnapshot baseline, bool preEngine)
	{
		if (preEngine)
		{
			var transceiver = saved.Research.Single(node => node.Id == "K02");
			transceiver.Id = "M25";
			transceiver.Category = ResearchCategory.Industry;
			transceiver.Prerequisites.Remove("K01");
			foreach (var node in saved.Research.Where(node => node.Prerequisites.Contains("K02")))
				ReplacePrerequisite(node, "K02", "M25");
		}
		var nodes = saved.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		foreach (var node in baseline.Research)
			if (nodes.TryAdd(node.Id, node)) saved.Research.Add(node);
		if (preEngine)
		{
			AddPrerequisite(nodes["K03"], "K01");
			AddPrerequisite(nodes["K04"], "P04");
			AddPrerequisite(nodes["K06"], "P05");
			if (nodes["K04"].RequiredData == 3000) nodes["K04"].RequiredData = 1500;
			if (nodes["K06"].RequiredData == 7500) nodes["K06"].RequiredData = 5500;
			nodes["M28"].Prerequisites.Remove("K06");
		}
		foreach (var (id, previousColumn) in new (string, int)[]
		{
			("M19", 12), ("K05", 13), ("M20", 13), ("M22", 14), ("M28", 15), ("P05", 14), ("K06", 14), ("K07", 16)
		})
		{
			var node = nodes[id];
			if (node.Column == previousColumn) node.Column = baseline.Research.Single(standard => standard.Id == id).Column;
		}
		if (nodes["M19"].Category == ResearchCategory.Resource) nodes["M19"].Category = ResearchCategory.Industry;
		var packer = nodes["K05"];
		if (packer.RequiredData == 2000) packer.RequiredData = 1500;
		if (packer.Description == "是不是已经开始嫌弃机器的生产效率太低了？把物品打包，集中进行加工，可以为你节省20%的生产时间")
			packer.Description = baseline.Research.Single(node => node.Id == packer.Id).Description;
		AddPrerequisite(packer, "P06");
		ReplacePrerequisite(nodes["M19"], "K03", "K04");
		ReplacePrerequisite(nodes["M20"], "K03", "K05");
		var array = nodes["P05"];
		ReplacePrerequisite(array, "K04", "K05");
		AddPrerequisite(array, "M28");
		AddPrerequisite(array, "M26");
		array.Items.Remove("industrial_diamond");
		array.Recipes.Remove("industrial_diamond");
	}

	private static void AddPrerequisite(ResearchPrototypeSnapshot node, string id)
	{
		if (!node.Prerequisites.Contains(id)) node.Prerequisites.Add(id);
	}

	private static void ReplacePrerequisite(ResearchPrototypeSnapshot node, string previous, string replacement)
	{
		int index = node.Prerequisites.IndexOf(previous);
		if (index < 0)
		{
			if (!node.Prerequisites.Contains(replacement)) node.Prerequisites.Add(replacement);
		}
		else if (node.Prerequisites.Contains(replacement)) node.Prerequisites.RemoveAt(index);
		else node.Prerequisites[index] = replacement;
	}

	private static bool HasActiveHousingJob(BuildingSaveData building, PrototypeSnapshot prototypes)
	{
		if (building.Processing?.Jobs.Any(job => job.RecipeId == "box_housing") == true) return true;
		if (building.Machine is { } legacy)
		{
			var machine = prototypes.Machines.Single(model => model.Kind == building.Kind && model.Variant == building.Variant);
			if (legacy.Jobs.Any(job => job != null &&
				(job.RecipeId ?? machine.RecipeIds.ElementAtOrDefault(job.RecipeIndex)) == "box_housing")) return true;
		}
		if (building.IsProducing || building.ProcessingDurationSeconds > 0)
		{
			if (building.SelectedRecipeId == "box_housing") return true;
			if (building.SelectedRecipeId == null && building.Kind == BuildingKind.Processor &&
				(building.InputBuffer.Any(item => item.Id == "singularity_plate") ||
				building.InputSlots?.Any(slot => slot?.ItemId == "singularity_plate") == true)) return true;
		}
		return building.Box?.Devices.Values.Any(device => HasActiveHousingJob(device, prototypes)) == true;
	}

	private static void UpdateBuyer(PrototypeSnapshot saved, PrototypeSnapshot baseline)
	{
		var buyer = saved.Research.Single(node => node.Id == "L05");
		var standard = baseline.Research.Single(node => node.Id == buyer.Id);
		if (buyer.Column == 13) buyer.Column = standard.Column;
		if (buyer.Prerequisites is ["K04", "L03"]) buyer.Prerequisites = standard.Prerequisites;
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
