#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

internal static class ResearchSaveMigration
{
	private const string RefinedCrystal = "refined_singularity_crystal";
	private const string WaferRecipe = "singularity_wafer";
	private const string Transceiver = ResearchManager.TransceiverId;
	private const string TransceiverStudy = "study:" + Transceiver;
	private const string UploaderTechnology = "L06";
	private const string IrisAssembly = "folding_engine_iris";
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

	internal static void UpgradeSampleValues(List<ItemPrototypeSnapshot> saved, CatalogResource catalog)
	{
		var historicalDefaults = ItemManager.DefaultResearchValues(catalog);
		var snapshots = saved.ToDictionary(item => item.Id, StringComparer.Ordinal);
		foreach (var resource in catalog.Items)
		{
			if (resource.InitialResearchValue <= 0) continue;
			var item = snapshots[resource.Id];
			if (item.ResearchValue <= 0) continue; // An exhausted sample stays exhausted.
			int spent = historicalDefaults[resource.Id] - item.ResearchValue;
			// Outside the old range or decay grid: custom value, or a current default supplied by an earlier migration.
			if (spent >= 0 && spent % ResearchManager.ResearchValueStep == 0)
				item.ResearchValue = Math.Max(0, resource.InitialResearchValue - spent);
		}
	}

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
			or "自动将来料逐件存入玩家背包，保留物品的打包等级。背包未解锁或没有可用空间时，物品留在输入缓存中。"
			or "把同种、同包装规格的货物打成更大的包。" or "研究未打包的引力波收发器，为当前研究项目提供数据。"
			or "接收散装折叠引擎，默认送入建造库存。在详情页可改送到指定的背包格。"
			or "研究未打包的引力波收发器，将数据投入队首研究项目。" or "消耗物品生成科研数据，直接投入队首研究项目；队列为空时暂停"
			or "送入样品，获得科研数据。"
			or "建造需要 1 个散装引力波收发器，可由对接输入口的产线供给。研究样品时每 tick 产出 1 点科研数据；改送收发器，每个使全局研究速度提高 1 点/tick，持续 400 tick。"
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

	internal static void Apply(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		foreach (var lab in saved.Machines)
			if (lab.Kind == BuildingKind.ResearchLab && lab.InputStackLimit == 1)
				lab.InputStackLimit = baseline.Machines.Single(m => m.Kind == lab.Kind && m.Variant == lab.Variant).InputStackLimit;
		if (doc.Version == 23) return; // Only the station changed since this catalog.
		MetalFormingMigration.Apply(doc);
		if (doc.Version >= 21)
		{
			AddUploadRecipe(doc, baseline);
			return;
		}
		if (!saved.Items.Exists(item => item.Id == InstallationParts.SmallEngineId)) RefundSupersededDeposits(doc.World);
		bool hadExcessStoredData = doc.StoredResearchData > ResearchManager.BaseStoredDataCapacity;
		// The target-slot uploader branch shipped the older study and research tree as v17 and v20.
		UpgradeStudy(doc, baseline);
		if (doc.Version < 18 || !saved.Research.Exists(node => node.Id == UploaderTechnology))
		{
			var oldUploader = saved.Machines.Find(machine => machine.Kind == BuildingKind.Uploader);
			bool legacyUpload = !saved.Research.Exists(node => node.Id == UploaderTechnology) || saved.Recipes.Exists(recipe => IsUploadRecipe(recipe.Id));
			bool ownedUploader = oldUploader?.Unlocked == true;
			bool engineSlots = oldUploader?.RecipeIds.Exists(IsUploadRecipe) == true;
			UpgradeResearch(doc, baseline);
			UpgradeBackpackUpload(doc, baseline, legacyUpload, ownedUploader, engineSlots);
		}
		if (doc.Version < 20 || !saved.Research.Exists(node => node.Id == ResearchManager.DataStorageTechnology))
		{
			UpgradeDataStorage(doc, baseline, hadExcessStoredData);
			// Until v20 these effects were implicit in the research IDs.
			foreach (var standard in baseline.Research)
				if (standard.Features.Count != 0) saved.Research.Single(node => node.Id == standard.Id).Features = standard.Features;
		}
		UpgradeCargoDrive(doc, baseline);
		AddUploadRecipe(doc, baseline);
	}

	// A plan from the folding-engine-only branch can retain level-one engines for its shells,
	// but not for its packers. Return only the surplus; leave its price and other deposits intact.
	private static void RefundSupersededDeposits(FactoryWorldSaveData world)
	{
		foreach (var plan in world.Buildings)
		{
			if (!plan.PendingPurchase || plan.DeliveredEnginesLv1 <= 0) continue;
			var compiled = plan.Box?.Definition;
			int packers = plan.Kind == BuildingKind.Packer ? 1 : compiled?.PackerCount ?? 0;
			int shellDemand = (plan.Kind == BuildingKind.BoxLv1 ? 1 : 0) + (compiled?.ChildLevel1Engines ?? 0);
			int excess = plan.DeliveredEnginesLv1 - shellDemand;
			if (excess <= 0 || excess > packers) continue;
			plan.DeliveredEnginesLv1 -= excess;
			world.UploadedEnginesLv1 = checked(world.UploadedEnginesLv1 + excess);
		}
	}

	private static void AddUploadRecipe(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		var uploader = saved.Machines.Single(machine => machine.Kind == BuildingKind.Uploader);
		if (!saved.Recipes.Exists(recipe => recipe.Id == "upload"))
		{
			var recipe = baseline.Recipes.Single(recipe => recipe.Id == "upload");
			recipe.Unlocked = uploader.Unlocked || (doc.UnlockedResearch?.Contains(UploaderTechnology) ??
				saved.Research.Exists(node => node.Id == UploaderTechnology && node.Unlocked));
			saved.Recipes.Add(recipe);
		}
		if (!uploader.RecipeIds.Contains("upload")) uploader.RecipeIds.Add("upload");
	}

	private static void UpgradeCargoDrive(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		var nodes = saved.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var standards = baseline.Research.ToDictionary(node => node.Id, StringComparer.Ordinal);
		var packer = saved.Machines.Single(machine => machine.Kind == BuildingKind.Packer);
		// A paid technology, an explicitly enabled packer or an already admitted project keeps its
		// capability. Do not charge these players for newly inserted prerequisites or move their head data.
		bool grantDrive = packer.Unlocked || nodes["K05"].Unlocked || nodes["P06"].Unlocked;
		var available = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
		foreach (string id in doc.ResearchQueue ?? [])
		{
			if (!nodes.TryGetValue(id, out var node) || node.RequiredData == 0 ||
				!node.Prerequisites.All(p => p == "P07" && id is ("K05" or "P06") || available.Contains(p))) continue;
			available.Add(id);
			grantDrive |= id is "K05" or "P06";
		}
		var iris = nodes["P06"];
		if (iris.Column == 14 && iris.Category == standards[iris.Id].Category &&
			!saved.Research.Exists(other => other.Category == iris.Category && other.Column == standards[iris.Id].Column))
			iris.Column = standards[iris.Id].Column;
		foreach (string id in new[] { "M30", "P07" })
		{
			var study = standards[id];
			if (!nodes.ContainsKey(id))
			{
				while (saved.Research.Exists(other => other.Category == study.Category && other.Column == study.Column)) study.Column++;
				saved.Research.Add(study);
				nodes.Add(id, study);
			}
			nodes[id].Unlocked |= grantDrive;
			foreach (string itemId in study.Items)
			{
				var item = saved.Items.Find(item => item.Id == itemId);
				if (item == null) saved.Items.Add(item = baseline.Items.Single(item => item.Id == itemId));
				item.Unlocked |= grantDrive;
				foreach (var model in baseline.Machines.Where(model => model.AcceptedItemIds.Contains(itemId)))
				{
					var list = saved.Machines.Single(machine => machine.Kind == model.Kind && machine.Variant == model.Variant).AcceptedItemIds;
					if (!list.Contains(itemId)) list.Add(itemId);
				}
			}
			foreach (string recipeId in study.Recipes)
			{
				var recipe = saved.Recipes.Find(recipe => recipe.Id == recipeId);
				if (recipe == null) saved.Recipes.Add(recipe = baseline.Recipes.Single(recipe => recipe.Id == recipeId));
				recipe.Unlocked |= grantDrive;
				var assembler = saved.Machines.Single(machine => machine.Kind == BuildingKind.Assembler);
				if (!assembler.RecipeIds.Contains(recipeId)) assembler.RecipeIds.Add(recipeId);
			}
		}
		// Standard and historical layouts used both gates for packing. Leave modded prerequisites intact.
		if (nodes["K05"].Prerequisites is ["K04"] or ["K04", "P06"]) nodes["K05"].Prerequisites = standards["K05"].Prerequisites;
		if (nodes["M19"].Prerequisites is ["K06"]) nodes["M19"].Prerequisites = standards["M19"].Prerequisites;
		if (nodes["P06"].Prerequisites is ["M19"]) nodes["P06"].Prerequisites = standards["P06"].Prerequisites;
		if (nodes["K07"].Prerequisites is ["K06", "P06"]) nodes["K07"].Prerequisites = standards["K07"].Prerequisites;
		if (nodes["K05"].Description == "折叠引擎能把一段生产线装进盒子，也能把一百件货压成一包。给打包机留一个引擎，试试同一条传送带能运多少货。") nodes["K05"].Description = standards["K05"].Description;
		if (nodes["P06"].Description == "镜头光圈一转，所有叶片就一起合拢。换成奇点薄片做叶片，试试让一个盒芯收拢整个盒口。") nodes["P06"].Description = standards["P06"].Description;
		if (packer.Description == "将 100 件同种、同包装的货物装成一包。每包用时 2 秒。") packer.Description = baseline.Machines.Single(machine => machine.Kind == BuildingKind.Packer).Description;
		doc.UnlockedResearch = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToList();
		UpgradeIrisAssembly(doc, baseline);
	}

	// Each already committed box core pays for one motor input after the cutover. Leave cores
	// elsewhere intact and complete paid jobs on their original deadline.
	private static void UpgradeIrisAssembly(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		var recipe = saved.Recipes.Single(recipe => recipe.Id == IrisAssembly);
		if (recipe.Inputs is not [
			{ ResourceId: "folding_iris", Amount: 1, InputIndex: -1, WildcardIds.Count: 0 },
			{ ResourceId: "box_core", Amount: 1, InputIndex: -1, WildcardIds.Count: 0 }]) return;
		var standard = baseline.Recipes.Single(recipe => recipe.Id == IrisAssembly);
		var assembler = saved.Machines.Single(model => model.Kind == BuildingKind.Assembler);
		foreach (var building in doc.World.Buildings) Upgrade(building);
		if (doc.World.InFlightDeliveries.Any(shipment => shipment.ProcessTransfer))
		{
			var buildings = doc.World.Buildings.ToDictionary(b => (b.CellX, b.CellY));
			// Detached process shipments have no sender reservation to return. Settle the reserved
			// input even when recompilation removed the old box-core route or made the core inactive.
			doc.World.InFlightDeliveries.RemoveAll(shipment =>
			{
				if (!shipment.ProcessTransfer || shipment.ReceiverDevice == null ||
					!buildings.TryGetValue((shipment.ReceiverX, shipment.ReceiverY), out var owner) ||
					owner.Box?.Devices.GetValueOrDefault(shipment.ReceiverDevice) is not { SelectedRecipeId: IrisAssembly, Processing: { } stage }) return false;
				if (shipment.Item.Id is not ("folding_iris" or "box_core")) return false;
				string id = shipment.Item.Id == "box_core" ? "electric_motor" : "folding_iris";
				int index = id == "electric_motor" ? 0 : 1;
				var slot = stage.Inputs.Find(slot => slot.SlotIndex == index);
				if (slot == null) stage.Inputs.Add(slot = new() { SlotIndex = index });
				if (slot.Count > 0 && (slot.ItemId != id || slot.PackingLevel != shipment.Item.PackingLevel))
					throw new ArgumentException("Conflicting legacy iris assembly shipment.");
				slot.ItemId = id;
				slot.PackingLevel = shipment.Item.PackingLevel;
				slot.Count = checked(slot.Count + 1);
				return true;
			});
		}
		recipe.Inputs = standard.Inputs;
		if (recipe.DurationTicks == 40) recipe.DurationTicks = standard.DurationTicks;

		void Upgrade(BuildingSaveData building)
		{
			if (building.Box is { } box)
			{
				if (box.Definition != null)
					foreach (var device in box.Definition.Devices) UpgradeIrisLayout(device.Layout);
				foreach (var device in box.Devices.Values) Upgrade(device);
			}
			if (building.Kind != BuildingKind.Assembler) return;
			var selected = building.SelectedRecipeId ?? building.Processing?.Jobs.FirstOrDefault()?.RecipeId;
			if (selected == null)
			{
				if (building.Machine?.Jobs.FirstOrDefault(job => job != null) is { } job) selected = job.RecipeId ?? assembler.RecipeIds[job.RecipeIndex];
				else if ((building.Processing?.Inputs.FirstOrDefault()?.ItemId ?? building.Machine?.Inputs.Keys.FirstOrDefault() ??
					building.InputSlots?.ElementAtOrDefault(building.ProcessingSlot)?.ItemId ?? building.InputBuffer.FirstOrDefault()?.Id) is { } ingredient)
				{
					selected = assembler.RecipeIds.FirstOrDefault(id => saved.Recipes.Single(r => r.Id == id).Inputs.Exists(input => input.ResourceId == ingredient));
					if (selected != null) building.SelectedRecipeId = selected; // Pin before the motor starts matching a second recipe.
				}
			}
			if (selected != IrisAssembly) return;
			building.SelectedRecipeId = IrisAssembly;
			building.InputSlotFilters = IrisFilters(building.InputSlotFilters);
			if (building.Processing is { } state)
			{
				foreach (var slot in state.Inputs)
				{
					slot.SlotIndex = slot.SlotIndex is int index ? 1 - index : slot.ItemId == "folding_iris" ? 1 : 0;
					if (slot.ItemId == "box_core") slot.ItemId = "electric_motor";
				}
				foreach (var job in state.Jobs) if (job.RecipeId == IrisAssembly) job.ItemId = "electric_motor";
			}
			else if (building.Machine is { } legacy)
			{
				if (legacy.Inputs.Remove("box_core", out int count)) legacy.Inputs.Add("electric_motor", count);
				foreach (var job in legacy.Jobs) if (job != null) job.RecipeId = IrisAssembly;
			}
			else if (building.InputSlots is { } slots)
			{
				foreach (var slot in slots) if (slot?.ItemId == "box_core") slot.ItemId = "electric_motor";
				building.ProcessingSlot = Array.FindIndex(slots, slot => slot?.ItemId == "electric_motor");
			}
			else
			{
				foreach (var item in building.InputBuffer) if (item.Id == "box_core") item.Id = "electric_motor";
				int motor = building.InputBuffer.FindIndex(item => item.Id == "electric_motor");
				if (motor > 0) (building.InputBuffer[0], building.InputBuffer[motor]) = (building.InputBuffer[motor], building.InputBuffer[0]);
			}
		}
	}

	private static string?[]? IrisFilters(string?[]? filters) => filters is [var iris, var core]
		? core == "box_core" && iris == "folding_iris" ? null : [core == "box_core" ? "electric_motor" : core, iris]
		: filters;

	internal static void UpgradeIrisLayout(BlueprintBuildingData layout)
	{
		if (layout.Kind == BuildingKind.Assembler && layout.SelectedRecipeId == IrisAssembly)
			layout.InputSlotFilters = IrisFilters(layout.InputSlotFilters);
	}

	private static void UpgradeDataStorage(GameSaveDocument doc, PrototypeSnapshot baseline, bool hadExcessStoredData)
	{
		var nodes = doc.Prototypes!.Research;
		var storage = nodes.Find(node => node.Id == ResearchManager.DataStorageTechnology);
		if (storage == null)
		{
			storage = baseline.Research.Single(node => node.Id == ResearchManager.DataStorageTechnology);
			storage.Unlocked = false;
			while (nodes.Exists(node => node.Category == storage.Category && node.Column == storage.Column)) storage.Column++;
			nodes.Add(storage);
		}
		// Use only the old unallocated balance, never the progress attached to a project.
		if (hadExcessStoredData && nodes.Exists(node => node.Id == ResearchManager.ResearchStationTechnology && node.Unlocked))
		{
			storage.Unlocked = true;
			if (doc.UnlockedResearch is { } ids && !ids.Contains(storage.Id)) ids.Add(storage.Id);
		}
	}

	private static void UpgradeStudy(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
		var recipe = saved.Recipes.Find(recipe => recipe.Id == TransceiverStudy);
		if (recipe == null) return;

		var initial = baseline.Items.ToDictionary(item => item.Id, item => item.ResearchValue, StringComparer.Ordinal);
		foreach (var item in saved.Items)
		{
			if (item.Id == Transceiver && item.ResearchValue is >= 0 and <= 2100)
				item.ResearchValue = Math.Max(0, initial[item.Id] - (2100 - item.ResearchValue) * ResearchManager.ResearchValueStep);
			else if (item.ResearchValue == 0) item.ResearchValue = initial[item.Id];
		}
		foreach (var building in doc.World.Buildings) UpgradeDevice(building);
		var standard = baseline.Recipes.Single(r => r.Id == RecipeManager.StudyRecipeId);
		recipe.Id = standard.Id;
		recipe.Inputs = standard.Inputs;
		recipe.Outputs = standard.Outputs;
		foreach (var node in saved.Research) RenameStudy(node.Recipes);
		foreach (var machine in saved.Machines)
		{
			RenameStudy(machine.RecipeIds);
			if (machine.Kind != BuildingKind.ResearchLab) continue;
			var model = baseline.Machines.Single(m => m.Kind == machine.Kind && m.Variant == machine.Variant);
			if (machine.AcceptedItemIds is [Transceiver]) machine.AcceptedItemIds = model.AcceptedItemIds;
			if (machine.Description == "研究未打包的引力波收发器，将数据投入队首研究项目。") machine.Description = model.Description;
		}

		static void RenameStudy(List<string> ids)
		{
			int index = ids.IndexOf(TransceiverStudy);
			if (index >= 0) ids[index] = RecipeManager.StudyRecipeId;
		}

		void UpgradeDevice(BuildingSaveData building)
		{
			if (building.SelectedRecipeId == TransceiverStudy) building.SelectedRecipeId = RecipeManager.StudyRecipeId;
			if (building.Processing is { } stage)
				foreach (var job in stage.Jobs)
					if (job.RecipeId == TransceiverStudy) { job.RecipeId = RecipeManager.StudyRecipeId; job.ItemId = Transceiver; }
			if (building.Machine is { } legacy && legacy.Jobs.Exists(job => job != null && (job.RecipeId == TransceiverStudy ||
				building.Kind == BuildingKind.ResearchLab && job.RecipeId == null && job.RecipeIndex == 0)))
			{
				// Pooled jobs could remove their inputs at start. Reconstitute those claims using the old
				// fixed recipes, before the study input no longer identifies the item that was consumed.
				foreach (var job in legacy.Jobs)
				{
					if (job == null) continue;
					string id = job.RecipeId ?? saved.Machines.Single(m => m.Kind == building.Kind && m.Variant == building.Variant).RecipeIds[job.RecipeIndex];
					if (!legacy.KeepsActiveInputs)
						foreach (var input in saved.Recipes.Single(r => r.Id == id).Inputs)
							if (input.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId))
								legacy.Inputs[input.ResourceId] = checked(legacy.Inputs.GetValueOrDefault(input.ResourceId) + input.Amount);
					if (id == TransceiverStudy) job.RecipeId = RecipeManager.StudyRecipeId;
				}
				legacy.KeepsActiveInputs = true;
			}
			if (building.Box is not { } box) return;
			if (box.Definition != null)
				foreach (var device in box.Definition.Devices)
					if (!device.Layout.HasLegacyUploaderSlots) UpgradeLayoutFilters(device.Layout);
			foreach (var device in box.Devices.Values) UpgradeDevice(device);
		}
	}

	private static bool IsUploadRecipe(string id) => id is "upload:folding_engine" or "upload:folding_engine_mk2";

	private static void UpgradeBackpackUpload(GameSaveDocument doc, PrototypeSnapshot baseline, bool legacyUpload, bool ownedUploader, bool engineSlots)
	{
		var saved = doc.Prototypes!;
		var uploader = saved.Machines.Single(machine => machine.Kind == BuildingKind.Uploader);
		var receiver = saved.Recipes.Single(recipe => recipe.Id == Transceiver);
		bool oldIngredients = receiver.Inputs is [{ ResourceId: "box_core", Amount: 1 }, { ResourceId: "etched_singularity_circuit", Amount: 1 }];
		var packer = saved.Machines.Single(machine => machine.Kind == BuildingKind.Packer);
		if (packer.Description == "建造消耗 30 信用点和 1 个已上传的一级折叠引擎。每 40 刻将 100 件同种、同打包等级物品打包为 1 件高一级物品。")
			packer.Description = baseline.Machines.Single(machine => machine.Kind == BuildingKind.Packer).Description;
		if (!legacyUpload && !oldIngredients) return;

		foreach (var building in doc.World.Buildings) UpgradeDevice(building);
		if (doc.World.InFlightDeliveries.Count != 0)
		{
			var owners = doc.World.Buildings.ToDictionary(building => (building.CellX, building.CellY));
			// Detached process cargo owns its item outright. Settle deliveries of replaced ingredients in the
			// reserved receiving stack: a former box-core producer need not have a motor route after recompilation.
			doc.World.InFlightDeliveries.RemoveAll(shipment =>
			{
				if (!owners.TryGetValue((shipment.ReceiverX, shipment.ReceiverY), out var destination)) return false;
				if (shipment.ReceiverDevice is { } id) destination = destination.Box?.Devices.GetValueOrDefault(id);
				if (engineSlots && destination?.Kind == BuildingKind.Uploader && FoldingEngines.LevelOf(shipment.Item.Id) is > 0 and var level)
					shipment.UploaderDestinationSlot ??= level - 1;
				if (!oldIngredients || !shipment.ProcessTransfer || destination?.SelectedRecipeId != Transceiver ||
					shipment.Item.Id is not ("box_core" or "etched_singularity_circuit")) return false;
				int index = shipment.Item.Id == "box_core" ? 0 : 1;
				string item = TransceiverIngredient(shipment.Item.Id);
				var slots = destination.Processing!.Inputs;
				var slot = slots.Find(entry => entry.SlotIndex == index || !entry.SlotIndex.HasValue && entry.ItemId == item);
				if (slot == null) slots.Add(slot = new() { SlotIndex = index });
				if (slot.Count != 0 && (slot.ItemId != item || slot.PackingLevel != shipment.Item.PackingLevel))
					throw new ArgumentException("Conflicting legacy transceiver shipment.");
				slot.ItemId = item;
				slot.PackingLevel = shipment.Item.PackingLevel;
				slot.Count = checked(slot.Count + 1);
				return true;
			});
		}
		if (oldIngredients) receiver.Inputs = baseline.Recipes.Single(recipe => recipe.Id == Transceiver).Inputs;
		if (!legacyUpload) return;

		var backpack = saved.Research.Single(node => node.Id == ResearchManager.BackpackTechnology);
		var study = saved.Research.Find(node => node.Id == UploaderTechnology);
		if (study == null)
		{
			study = baseline.Research.Single(node => node.Id == UploaderTechnology);
			study.Column = Math.Max(study.Column, backpack.Column + 1);
			while (saved.Research.Exists(node => node.Category == study.Category && node.Column == study.Column)) study.Column++;
			saved.Research.Add(study);
		}
		if (ownedUploader) backpack.Unlocked = study.Unlocked = uploader.Unlocked = true;
		if (!study.Recipes.Contains("upload")) study.Recipes.Add("upload");
		saved.Recipes.RemoveAll(recipe => IsUploadRecipe(recipe.Id));
		foreach (var node in saved.Research)
		{
			if (node.Id != UploaderTechnology) { node.Buildings.Remove(BuildingKind.Uploader); node.Recipes.Remove("upload"); }
			node.Recipes.RemoveAll(IsUploadRecipe);
			if (node.Id == "P04" && node.Description == "上传器是一种用于工厂物资管理的设备，被上传后的重要物品可以被传送到组装大型机密仪器的现场，由于技术尚不成熟，只有部分关键物品适合使用这种传输途径")
				node.Description = baseline.Research.Single(standard => standard.Id == node.Id).Description;
		}
		foreach (var machine in saved.Machines) machine.RecipeIds.RemoveAll(IsUploadRecipe);
		var model = baseline.Machines.Single(machine => machine.Kind == BuildingKind.Uploader);
		uploader.RecipeIds = model.RecipeIds;
		uploader.InputBufferSlots = model.InputBufferSlots;
		uploader.AcceptedItemIds = model.AcceptedItemIds;
		if (uploader.Description is "接收已解锁的一级或二级折叠引擎散件，按等级计入全局库存。" or "将散件或打包货物原样送到选中的背包格。未选格、格子已满或货物不匹配时，货物留在上传器中。")
			uploader.Description = model.Description;
		doc.UnlockedResearch = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToList();

		void UpgradeDevice(BuildingSaveData building)
		{
			if (building.Kind == BuildingKind.Uploader && legacyUpload)
			{
				ownedUploader |= !building.PendingPurchase;
				if (engineSlots) UpgradeUploaderInputs(building, uploader);
			}
			if (building.Kind == BuildingKind.Assembler && oldIngredients && IsTransceiverAssembler(building, saved))
				UpgradeTransceiverInputs(building);
			if (building.Box is { } box)
			{
				if (box.Definition != null)
					foreach (var device in box.Definition.Devices)
						if (!device.Layout.HasLegacyUploaderSlots) UpgradeLayoutFilters(device.Layout);
				foreach (var device in box.Devices.Values) UpgradeDevice(device);
			}
		}
	}

	internal static bool UpgradeLayoutFilters(BlueprintBuildingData layout)
	{
		if (layout.SelectedRecipeId == TransceiverStudy)
		{
			layout.SelectedRecipeId = RecipeManager.StudyRecipeId;
			return true;
		}
		if (layout.Kind == BuildingKind.Uploader && layout.InputSlotFilters is [FoldingEngines.Level1Id, FoldingEngines.Level2Id])
		{
			layout.InputSlotFilters = null;
			return true;
		}
		if (layout.Kind != BuildingKind.Assembler || layout.SelectedRecipeId != Transceiver ||
			layout.InputSlotFilters is not ["box_core", "etched_singularity_circuit"]) return false;
		layout.InputSlotFilters = ["electric_motor", RefinedCrystal];
		return true;
	}

	private static void UpgradeUploaderInputs(BuildingSaveData building, MachinePrototypeSnapshot uploader)
	{
		building.InputSlotFilters = null;
		if (building.Processing is { } stage)
		{
			// Processing slot counts already include every claimed ingredient; dropping its old job releases the claim.
			stage.Jobs.Clear();
			foreach (var slot in stage.Inputs)
				if (!slot.SlotIndex.HasValue && FoldingEngines.LevelOf(slot.ItemId) is > 0 and var level) slot.SlotIndex = level - 1;
			return;
		}
		var state = new ProcessingStageSaveData();
		if (building.Machine is { } legacy)
		{
			state.PendingFunds = legacy.PendingFunds;
			foreach (var (id, count) in legacy.Inputs) Add(id, 0, count);
			if (!legacy.KeepsActiveInputs)
				foreach (var job in legacy.Jobs)
				{
					if (job == null) continue;
					string recipe = job.RecipeId ?? uploader.RecipeIds[job.RecipeIndex];
					if (!IsUploadRecipe(recipe)) throw new ArgumentException($"Unknown legacy upload job '{recipe}'.");
					Add(recipe["upload:".Length..], 0, 1);
				}
			building.Machine = null;
		}
		else if (building.InputSlots != null)
		{
			foreach (var slot in building.InputSlots) if (slot is { Count: > 0 }) Add(slot.ItemId, slot.PackingLevel, slot.Count);
		}
		else foreach (var item in building.InputBuffer) Add(item.Id, item.PackingLevel, 1);
		building.Processing = state;

		void Add(string id, int packingLevel, int count)
		{
			var slot = state.Inputs.Find(entry => entry.ItemId == id && entry.PackingLevel == packingLevel);
			if (slot == null) state.Inputs.Add(slot = new() { ItemId = id, PackingLevel = packingLevel, SlotIndex = FoldingEngines.LevelOf(id) - 1 });
			slot.Count = checked(slot.Count + count);
		}
	}

	private static bool IsTransceiverAssembler(BuildingSaveData building, PrototypeSnapshot saved)
	{
		if (building.SelectedRecipeId != null) return building.SelectedRecipeId == Transceiver;
		var model = saved.Machines.Single(machine => machine.Kind == building.Kind && machine.Variant == building.Variant);
		if (building.Processing?.Jobs.FirstOrDefault() is { } job) return job.RecipeId == Transceiver;
		if (building.Machine?.Jobs.FirstOrDefault(entry => entry != null) is { } legacyJob)
			return (legacyJob.RecipeId ?? model.RecipeIds[legacyJob.RecipeIndex]) == Transceiver;
		if (building.Processing?.Outputs.Exists(slot => slot.ItemId == Transceiver) == true ||
			building.Machine?.Outputs.ContainsKey(Transceiver) == true || building.Machine?.ReservedOutputs.ContainsKey(Transceiver) == true ||
			building.OutputSlots?.Any(slot => slot?.ItemId == Transceiver) == true || building.OutputBuffer.Exists(item => item.Id == Transceiver)) return true;
		// Infer unselected legacy assemblers with the old recipe list, before the old ingredient stops matching it.
		string? ingredient = building.Processing?.Inputs.FirstOrDefault()?.ItemId ?? building.Machine?.Inputs.Keys.FirstOrDefault() ??
			building.InputSlots?.ElementAtOrDefault(building.ProcessingSlot)?.ItemId ?? building.InputBuffer.FirstOrDefault()?.Id;
		return ingredient is "box_core" or "etched_singularity_circuit" && model.RecipeIds.FirstOrDefault(id =>
			saved.Recipes.Single(recipe => recipe.Id == id).Inputs.Exists(input => input.ResourceId == ingredient)) == Transceiver;
	}

	private static string TransceiverIngredient(string id) => id switch
	{
		"box_core" => "electric_motor", "etched_singularity_circuit" => RefinedCrystal, _ => id
	};

	private static void UpgradeTransceiverInputs(BuildingSaveData building)
	{
		building.SelectedRecipeId = Transceiver;
		if (building.InputSlotFilters is { } filters)
			for (int i = 0; i < filters.Length; i++) if (filters[i] is { } id) filters[i] = TransceiverIngredient(id);
		if (building.Processing is { } stage)
		{
			foreach (var slot in stage.Inputs) slot.ItemId = TransceiverIngredient(slot.ItemId);
			foreach (var job in stage.Jobs) job.ItemId = TransceiverIngredient(job.ItemId);
		}
		if (building.Machine is { } legacy)
		{
			foreach (var id in new[] { "box_core", "etched_singularity_circuit" })
				if (legacy.Inputs.Remove(id, out int count)) legacy.Inputs.Add(TransceiverIngredient(id), count);
			foreach (var job in legacy.Jobs) if (job != null) job.RecipeId = Transceiver;
		}
		if (building.InputSlots != null)
			foreach (var slot in building.InputSlots) if (slot != null) slot.ItemId = TransceiverIngredient(slot.ItemId);
		foreach (var item in building.InputBuffer) item.Id = TransceiverIngredient(item.Id);
	}

	private static void UpgradeResearch(GameSaveDocument doc, PrototypeSnapshot baseline)
	{
		var saved = doc.Prototypes!;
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
					!node.Prerequisites.All(p => p == "P07" && id is ("K05" or "P06") || Available(p)) || !seen.Add(id)) continue;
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
		// AddUploadRecipe grants the new upload recipe only after legacy upload rights are known.
		saved.Recipes.AddRange(baseline.Recipes.Where(recipe => recipe.Id != "upload" && !recipeIds.Contains(recipe.Id)));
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
			if (standard.Id is not (UploaderTechnology or ResearchManager.DataStorageTechnology) &&
				!ResearchManager.LandExpansionTechnologies.Contains(standard.Id) && nodes.TryAdd(standard.Id, standard))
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
