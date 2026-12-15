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

	// Machine prototypes are restored even from current-version saves. Replace only the
	// descriptions shipped by earlier catalogs, not players' customized prototype text.
	internal static void RefreshMachineDescriptions(List<MachinePrototypeSnapshot> saved, CatalogResource baseline)
	{
		Dictionary<(BuildingKind, int), MachineResource>? current = null;
		foreach (var machine in saved)
		{
			if (!IsLegacyMachineDescription(machine.Description)) continue;
			current ??= baseline.Machines.ToDictionary(resource => (resource.Kind, resource.Variant));
			machine.Description = current[(machine.Kind, machine.Variant)].Description;
		}
	}

	private static bool IsLegacyMachineDescription(ReadOnlySpan<char> text)
	{
		int suffix = text.IndexOf('（');
		if (suffix >= 0 && text[..suffix] is "供应奇点原矿" or "供应硅矿石" or "供应碳矿石" or "供应金矿石" or "供应铁矿石" or "供应铜矿石")
			return text[suffix..] is "（10 单位）" or "（100 件）" or "（1000 件）";
		if (text.Length >= 9 && text[..9] is "线路 1/3 · " or "线路 2/3 · " or "线路 3/3 · ")
			text = text[9..];
		return text is "两条独立线路交错输送 · Tab 切换线路 · 可免费替换传送带"
			or "两条独立线路交错输送 · Tab 依次切换线路，每三条循环到下一等级 · 可免费替换传送带"
			or "从左、上、下三个入口供料，组装成品后从右侧输出。" or "从左侧三个入口供料，组装成品后从右侧中央输出。"
			or "按所选配方切割或轧制。"
			or "单向输入，向三个出口分流 · Tab 切换等级 · 各出口可开关、筛选物品并设置优先级 · 可直接替换传送带"
			or "单向输入，向三个出口分流 · 各出口可开关、筛选物品并设置优先级 · 可直接替换传送带"
			or "单格定向输送物品 · Tab 切换等级 · 可设为仅接收物流设备输入（默认关闭）"
			or "单格定向输送物品 · 可设为仅接收物流设备输入（默认关闭）"
			or "四向输入，可按出口筛选物品 · 10 个通用槽，每槽 100 件"
			or "将 1 件已打包物品解包为 100 件低一级物品 · 耗时 40 tick · 不接受未打包物品"
			or "将 100 件同种、同打包等级物品打包为 1 件高一级物品 · 耗时 40 tick"
			or "建造消耗 30 信用点和 1 个已上传的一级折叠引擎。每 40 刻将 100 件同种、同打包等级物品打包为 1 件高一级物品。"
			or "接收已解锁的一级或二级折叠引擎散件，按等级计入全局库存。"
			or "接收散装折叠引擎，默认送入建造库存。在详情页可改送到指定的背包格。"
			or "研究未打包的引力波收发器，将数据投入队首研究项目。" or "消耗物品生成科研数据，直接投入队首研究项目；队列为空时暂停"
			or "部署 Lv.1 蓝图，按蓝图端口收发物品" or "部署 Lv.2 蓝图，按蓝图端口收发物品"
			or "只收购未打包的散件。" or "按件采购已开放的原矿。";
	}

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
			while (saved.Exists(existing => existing.Category == node.Category && existing.Column == node.Column)) node.Column++;
			saved.Add(node);
		}
		AddPrerequisite(saved.Single(node => node.Id == ResearchManager.BackpackSlotsTechnology), ResearchManager.BackpackTechnology);
	}

	// Add the four studies to mainline slots. Plot-branch v13 already has them; retain
	// those definitions and progress, moving only obsolete or conflicting positions.
	private static void UpgradeLandResearch(PrototypeSnapshot saved, PrototypeSnapshot baseline)
	{
		var occupied = saved.Research.Where(node => !ResearchManager.LandExpansionTechnologies.Contains(node.Id))
			.Select(node => (node.Category, node.Column)).ToHashSet();
		int previous = -1;
		foreach (string id in ResearchManager.LandExpansionTechnologies)
		{
			var standard = baseline.Research.Single(node => node.Id == id);
			var study = saved.Research.Find(node => node.Id == id);
			if (study == null) saved.Research.Add(study = standard);
			if (study.Description == "开放初始厂区指定方向的两块土地。") study.Description = standard.Description;
			if (study.Category == ResearchCategory.Industry) study.Category = ResearchCategory.Trade;
			study.Column = Math.Max(study.Column, previous + 1);
			while (!occupied.Add((study.Category, study.Column))) study.Column++;
			previous = study.Column;
		}
	}

	private static bool IsEngineUpload(string? id) => id is "upload:folding_engine" or "upload:folding_engine_mk2";

	private static void UpgradeUploader(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		if (!saved.Recipes.Exists(recipe => IsEngineUpload(recipe.Id))) return;
		var recipe = baseline.Recipes.Single(r => r.Id == "upload");
		recipe.Unlocked = saved.Recipes.Exists(r => IsEngineUpload(r.Id) && r.Unlocked) ||
			saved.Research.Exists(node => node.Id == "P04" && node.Unlocked);
		saved.Recipes.RemoveAll(r => IsEngineUpload(r.Id));
		saved.Recipes.Add(recipe);
		foreach (var machine in saved.Machines)
		{
			machine.RecipeIds.RemoveAll(IsEngineUpload);
			if (machine.Kind != BuildingKind.Uploader) continue;
			machine.RecipeIds.Add(recipe.Id);
			machine.InputBufferSlots = [null, null];
		}
		foreach (var node in saved.Research)
		{
			node.Recipes.RemoveAll(IsEngineUpload);
			if (node.Id != "P04") continue;
			node.Recipes.Add(recipe.Id);
			if (node.Description == "上传器是一种用于工厂物资管理的设备，被上传后的重要物品可以被传送到组装大型机密仪器的现场，由于技术尚不成熟，只有部分关键物品适合使用这种传输途径")
				node.Description = baseline.Research.Single(r => r.Id == node.Id).Description;
		}
		foreach (var building in doc.World.Buildings) UpgradeDevice(building);

		static void UpgradeDevice(BuildingSaveData device)
		{
			if (device.Kind == BuildingKind.Uploader)
			{
				device.InputSlotFilters = null; // Keep both slots, their contents and their individual logistics deadlines.
				// An instantaneous transfer has no paid cost or output claims. Its inputs are still buffered.
				device.Processing?.Jobs.RemoveAll(job => IsEngineUpload(job.RecipeId));
				if (device.Machine is { } pooled)
				{
					foreach (var job in pooled.Jobs)
					{
						if (job == null || pooled.KeepsActiveInputs) continue;
						string item = (job.RecipeId, job.RecipeIndex) switch
						{
							("upload:folding_engine", _) or (null, 0) => FoldingEngines.Level1Id,
							("upload:folding_engine_mk2", _) or (null, 1) => FoldingEngines.Level2Id,
							_ => throw new ArgumentException("Unknown legacy uploader job."),
						};
						pooled.Inputs[item] = checked(pooled.Inputs.GetValueOrDefault(item) + 1);
					}
					pooled.Jobs.Clear();
				}
			}
			if (device.Box is { } box)
				foreach (var child in box.Devices.Values) UpgradeDevice(child);
		}
	}

	internal static void Apply(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		MetalFormingMigration.Apply(doc);
		UpgradeUploader(doc, baseline);
		// Independent engine, backpack and plot releases reused version numbers. Inspect their catalog features.
		bool legacyTree = doc.Version == SaveManager.LegacyResearchSaveVersion;
		bool preEngine = !saved.Research.Any(node => node.Id == "P04");
		bool preIris = !saved.Research.Any(node => node.Id == "P06");
		bool preCrates = !saved.Machines.Any(machine => machine.Variant != 0 && !string.IsNullOrEmpty(machine.SourceItemId));
		if (!legacyTree) MigrateBackpack(doc, baseline);
		if (!preEngine && !preIris && !preCrates)
		{
			if (saved.Research.Count(node => ResearchManager.LandExpansionTechnologies.Contains(node.Id)) != ResearchManager.LandExpansionTechnologies.Length)
				UpgradeLandResearch(saved, baseline);
			return;
		}
		var completed = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
		var queue = doc.ResearchQueue ?? [];
		var itemIds = saved.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		var recipeIds = saved.Recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
		AddContent(saved, baseline, itemIds, recipeIds, preEngine);

		if (legacyTree) saved.Research = baseline.Research;
		else UpdateResearch(saved, baseline, preEngine, preCrates, preIris);
		UpgradeLandResearch(saved, baseline);
		if (!preEngine && !preIris) return;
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

		if (preEngine)
			foreach (var building in doc.World.Buildings) UpdateWaferInputs(building);
		doc.UnlockedResearch = new(unlocked);
		doc.ResearchQueue = migratedQueue;
		doc.CurrentResearchData = headProgress;
		doc.StoredResearchData = (int)Math.Min(int.MaxValue, stored + progress);
	}

	private static void AddContent(PrototypeSnapshot saved, PrototypeSnapshot baseline, HashSet<string> itemIds,
		HashSet<string> recipeIds, bool preEngine)
	{
		saved.Items.AddRange(baseline.Items.Where(item => !itemIds.Contains(item.Id)));
		saved.Recipes.AddRange(baseline.Recipes.Where(recipe => !recipeIds.Contains(recipe.Id)));
		if (preEngine)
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
			if (preEngine && machine.Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2) machine.Price = 0;
			if (!preEngine) continue;
			if (standard.AcceptedItemIds.Contains(RefinedCrystal) && !machine.AcceptedItemIds.Contains(RefinedCrystal)) machine.AcceptedItemIds.Add(RefinedCrystal);
			if (standard.RecipeIds.Contains(RefinedCrystal) && !machine.RecipeIds.Contains(RefinedCrystal)) machine.RecipeIds.Add(RefinedCrystal);
			string sale = RecipeManager.SaleId(RefinedCrystal);
			if (standard.RecipeIds.Contains(sale) && !machine.RecipeIds.Contains(sale)) machine.RecipeIds.Add(sale);
		}
	}

	private static void UpdateResearch(PrototypeSnapshot saved, PrototypeSnapshot baseline, bool preEngine, bool preCrates, bool preIris)
	{
		var nodes = saved.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var standards = baseline.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var moved = new List<ResearchPrototypeSnapshot>();
		void Move(ResearchPrototypeSnapshot node)
		{
			node.Column = standards[node.Id].Column;
			node.Category = standards[node.Id].Category;
			moved.Add(node);
		}
		if (preEngine && nodes.Remove("K02", out var transceiver))
		{
			transceiver.Id = "M25";
			transceiver.Prerequisites.Remove("K01");
			nodes.Add(transceiver.Id, transceiver);
			Move(transceiver);
			foreach (var node in saved.Research)
				if (node.Prerequisites.Contains("K02")) ReplacePrerequisite(node, "K02", "M25");
			AddPrerequisite(nodes["K03"], "K01");
			AddPrerequisite(nodes["K04"], "P04");
			AddPrerequisite(nodes["K06"], "P05");
			if (nodes["K04"].RequiredData == 3000) nodes["K04"].RequiredData = standards["K04"].RequiredData;
			if (nodes["K06"].RequiredData == 7500) nodes["K06"].RequiredData = standards["K06"].RequiredData;
			nodes["M28"].Prerequisites.Remove("K06");
		}
		foreach (var (id, oldColumn) in new (string, int)[]
		{
			("M19", 12), ("K05", 13), ("M20", 13), ("M22", 14), ("M28", 15), ("P05", 14), ("K06", 14), ("K07", 16)
		})
			if (preIris && nodes.TryGetValue(id, out var node) && node.Column == oldColumn) Move(node);
		if (preIris && nodes["M19"].Category == ResearchCategory.Resource)
		{
			nodes["M19"].Category = ResearchCategory.Industry;
			moved.Add(nodes["M19"]);
		}
		if (preCrates)
		{
			var buyer = nodes["L05"];
			if (buyer.Column == 13) Move(buyer);
			if (buyer.Prerequisites is ["K04", "L03"]) buyer.Prerequisites = standards[buyer.Id].Prerequisites;
		}
		foreach (var standard in baseline.Research)
			if (!ResearchManager.LandExpansionTechnologies.Contains(standard.Id) && nodes.TryAdd(standard.Id, standard))
			{
				saved.Research.Add(standard);
				moved.Add(standard);
			}
		// A saved custom node keeps its cell. Reserve the intended cells of all noncolliding
		// updates before finding spare columns for new nodes displaced by that custom layout.
		var occupied = saved.Research.Where(node => !moved.Contains(node) && !ResearchManager.LandExpansionTechnologies.Contains(node.Id))
			.Select(node => (node.Category, node.Column)).ToHashSet();
		var conflicts = moved.Where(node => !occupied.Add((node.Category, node.Column))).ToArray();
		foreach (var node in conflicts)
			do { node.Column++; } while (!occupied.Add((node.Category, node.Column)));
		if (!preIris) return;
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
