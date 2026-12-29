using System;
using System.Linq;
using Godot;

public partial class ResearchSystem : Node
{
	public override async void _Ready()
	{
		TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
		try
		{
			TestResearchRouteGeometry();
			TestCatalog();
			TestStationStartup();
			TestLandExpansionResearch();
			TestBulkResourceCrates();
			TestBackpackUploader();
			TestFoldingEngineProduction();
			TestSingularityRefining();
			TestFootprintPortsAndSingleSlotBuffer();
			TestSalePricing();
			TestSharedLabSettlement();
			TestStudyExhaustion();
			TestAccelerators();
			TestStudyPauseAndResume();
			TestPackedStudy();
			TestBlueprintTechnologyGate();
			await TestBlueprintGateUi();
			await TestPlotPurchaseUi();
			await TestWorkbenchUiIntegration();
			await TestResearchSaveRoundTrip();
			GD.Print("Phase I Demo: catalog, factory startup, paid technologies, station studies, FIFO, blueprints, research UI and saves passed.");
			GetTree().Quit();
		}
		catch (Exception error)
		{
			GD.PushError(error.ToString());
			GetTree().Quit(1);
		}
	}

	private const string SampleId = ItemManager.CopperIngotId;
	private const int SampleYield = 100;
	internal static readonly string[] StationTechnologies =
		["K01", "P02", "P03", "M12", "M25", "K03"];
	private static readonly string[] EngineTechnologies = ["M08", "M09", "M15", "M16", "M17", "M18", "P04"];
	private static readonly string[] AdvancedEngineTechnologies = ["M30", "M23", "M24", "P07", "K05", "M20", "M22", "M28", "M26", "P05"];
	internal static readonly string[] AllMachineTechnologies =
		[.. StationTechnologies, .. EngineTechnologies, "K04", .. AdvancedEngineTechnologies, "K06", "M19", "P06", "L02", "L06", "L04", "L05", "L08"];
	private static readonly string[] MainTechnologies = ["K00", "K01", "K03", "K04", "K05", "K06", "K07"];

	private static bool Unlocked(string id) => ResearchManager.Instance.IsUnlocked(ResearchManager.GetNode(id));
	private static int DataCost(string id) => ResearchManager.GetNode(id).RequiredData;
	private static int FundsCost(string id) => ResearchManager.GetNode(id).RequiredFunds;

	internal static bool CompleteCredit(string id)
	{
		var research = ResearchManager.Instance;
		if (research.Queue.Count != 0 || !research.TryEnqueue(id)) return false;
		SpendBank(FundsCost(id));
		return Unlocked(id);
	}
	private static void CompleteResearch(params string[] projects)
	{
		var research = ResearchManager.Instance;
		foreach (string id in projects)
		{
			Require(research.Queue.Count == 0 && research.TryEnqueue(id), $"Could not start {id}");
			int remaining = DataCost(id) - research.CurrentProgress;
			int banked = Math.Min(remaining, research.StoredData);
			SpendBank(banked);
			FundAndAdvance(remaining - banked);
			Require(Unlocked(id) && research.Queue.Count == 0, $"Could not finish {id}");
		}
	}

	internal static void SpendBank(int ticks)
	{
		for (int i = 0; i < ticks; i++) ResearchManager.Instance.AdvanceTick(1);
	}

	// Fund research at its normal rate without advancing unrelated factory equipment.
	internal static void FundAndAdvance(int data)
	{
		var research = ResearchManager.Instance;
		for (int i = 0; i < data; i++)
		{
			research.ApplyData(1);
			research.AdvanceTick(1);
		}
	}

	internal static PlacedBuilding BuildStation(FactoryWorld world, Vector2I cell)
	{
		Require(world.TryPlace(BuildingKind.ResearchLab, cell, 0), "Could not place the research station plan");
		var lab = world.At(cell)!;
		Require(lab.PendingPurchase && world.FeedMachine(lab, ItemManager.Instance.Create(ResearchManager.TransceiverId), 1) == 1,
			"Research station plan did not require one loose transceiver");
		world.AdvanceTicks(1);
		Require(!lab.PendingPurchase, "A supplied research station plan did not settle");
		return lab;
	}

	internal static PlayerInventorySaveData EngineBag(int level1, int level2 = 0) => new()
	{
		Slots = [level1 == 0 ? null : new() { ItemId = FoldingEngines.Level1Id, Count = level1 },
			level2 == 0 ? null : new() { ItemId = FoldingEngines.Level2Id, Count = level2 }],
	};
	private static void Require(bool condition, string message)
	{
		if (!condition) throw new InvalidOperationException(message);
	}

	private static PlacedBuilding Place(FactoryWorld world, BuildingKind kind, Vector2I cell, int rotation = 0, bool mirrored = false)
	{
		Require(world.TryPlace(kind, cell, rotation, 0, mirrored), $"Cannot place {kind} at {cell} rot={rotation} mir={mirrored}");
		var building = world.At(cell)!;
		if (kind == BuildingKind.Furnace) Require(building.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Cannot configure furnace");
		return building;
	}

	private static void TestResearchRouteGeometry()
	{
		var categories = new[] { ResearchCategory.Main, ResearchCategory.Industry, ResearchCategory.Resource, ResearchCategory.Logistics, ResearchCategory.Trade };
		var lanes = categories.Select((category, i) => (category, i)).ToDictionary(p => p.category, p => p.i);
		var layout = new ResearchMapLayout(ResearchManager.Nodes, lanes);
		Require(layout.Positions["T04"].X == layout.Positions.Values.Max(pos => pos.X), "Final expansion is not in the last column");
		var size = ResearchMapLayout.CardSize;
		const float rowStep = ResearchMapLayout.RowStep, columnStep = ResearchMapLayout.ColumnStep;
		bool OnCenterline(float y) => layout.Positions.Values.Any(pos => Mathf.IsEqualApprox(pos.Y + size.Y / 2, y));
		foreach (var (id, pos) in layout.Positions)
			Require(pos.X % columnStep == 0 && Mathf.IsEqualApprox(
				(pos.Y - layout.LaneBounds[lanes[ResearchManager.GetNode(id).Category]] - (rowStep - size.Y)) % rowStep, 0),
				$"{id} is off its category research grid.");
		foreach (var (source, target, points, _) in layout.Routes)
		{
			var start = layout.Positions[source] + new Vector2(size.X, size.Y / 2);
			var end = layout.Positions[target] + new Vector2(0, size.Y / 2);
			Require(points[0] == start && points[^1] == end && points.Length == (start.Y == end.Y ? 2 : 4),
				$"Research route {source} → {target} must use the minimum bends between its side ports.");
			for (int i = 1; i < points.Length; i++)
			{
				var a = points[i - 1]; var b = points[i];
				bool horizontal = a.Y == b.Y;
				Require(horizontal ? b.X > a.X && OnCenterline(a.Y) : a.X == b.X && a.X % columnStep > size.X,
					$"Research route {source} → {target} left a cell centerline or turned outside the gutter.");
				if (!horizontal) continue;
				foreach (var (id, pos) in layout.Positions)
					if (id != source && id != target)
						Require(b.X < pos.X || a.X > pos.X + size.X || a.Y < pos.Y || a.Y > pos.Y + size.Y,
							$"Research route {source} → {target} overlaps {id} instead of reserving its cell.");
			}
		}

		ResearchNode Node(string id, int order, params string[] prerequisites) =>
			new(id, id, id, ResearchCategory.Industry, order, 0, 0, [], prerequisites, [], [], []);
		// A → D crosses the column of C. C must drop one cell; A → D must stay straight.
		var branch = new ResearchMapLayout([Node("A", 0), Node("B", 1), Node("C", 2, "B"), Node("D", 3, "A", "C")], lanes);
		var wire = branch.Routes.Single(e => e.Source == "A" && e.Target == "D");
		Require(wire.Points.Length == 2 && branch.Positions["C"].Y == branch.Positions["A"].Y + rowStep &&
			branch.Positions["C"].X > branch.Positions["A"].X && branch.Positions["C"].X < branch.Positions["D"].X,
			"A long dependency must keep its centerline and displace the intervening card by one full cell.");
	}

	private static void TestCatalog()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		var items = ItemManager.Instance;
		var recipes = RecipeManager.Instance;
		const string reservedOre = "transcendence_crystal_ore";
		Require(items.ItemIds.Count == 37 && items.TryGetInfo(reservedOre, out var ore) && !ore!.Unlocked &&
			!MachineManager.Instance.ExportPrototypeSnapshot().Any(machine => machine.SourceItemId == reservedOre) && !recipes.TryGetInfo(RecipeManager.PurchaseId(reservedOre), out _),
			"Expected 36 demo items and one registered but unavailable future ore");
		Require(items.ItemIds.Contains(ItemManager.SingularityOreId) && !items.ItemIds.Contains("singularity_ore") &&
			!items.TryGetInfo(RecipeManager.ResearchDataId, out _), "Retired ore ID or non-inventory research data leaked into the item catalog");
		var definitions = recipes.ExportPrototypeSnapshot();
		var manufacturing = new[] { BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler }
			.SelectMany(kind => MachineManager.Instance.GetInfo(kind).Recipes).ToArray();
		var packing = definitions.Where(recipe => recipe.PackingLevelDelta != 0).ToArray();
		Require(manufacturing.Length == 31 && manufacturing.All(recipe => recipe.Outputs.Count == 1 &&
			items.TryGetInfo(recipe.Outputs[0].ResourceId, out _)) && manufacturing.Select(recipe => recipe.Outputs[0].ResourceId).Distinct().Count() == 30 &&
			manufacturing.Count(recipe => recipe.Outputs[0].ResourceId == FoldingEngines.Level1Id) == 2 &&
			packing.Length == 2 && packing.Any(recipe => recipe.Id == RecipeManager.PackId && recipe.PackingLevelDelta == 1) &&
			packing.Any(recipe => recipe.Id == RecipeManager.UnpackId && recipe.PackingLevelDelta == -1),
			"Expected 31 recipes for 30 products, including two ways to assemble the same level-one engine");
		Require(definitions.Count(recipe => recipe.Id.StartsWith("sale:", StringComparison.Ordinal)) == 31 &&
			recipes.PurchaseRecipes.Count == 6, "Wrong sale or purchase recipe count");
		foreach (var (id, value) in new (string, int)[] {
			(ItemManager.IronOreId, 2), (ItemManager.CopperOreId, 2), ("carbon_ore", 2), ("silicon_ore", 2),
			("gold_ore", 3), (ItemManager.SingularityOreId, 4) })
			Require(items.GetInfo(id).Value == value, $"Wrong raw material price for {id}");
		Require(items.GetInfo("refined_singularity_crystal").Value == 10 && items.GetInfo("singularity_wafer").Value == 6 &&
			items.GetInfo("electric_motor").Value == 20 && items.GetInfo(FoldingEngines.Level1Id).Value == 65 &&
			items.GetInfo(FoldingEngines.Level2Id).Value == 360,
			"Curated stage prices were not applied");
		foreach (var id in items.ItemIds)
		{
			int value = items.GetInfo(id).Value;
			if (recipes.TryGetInfo(RecipeManager.SaleId(id), out var sale))
				Require(sale!.Outputs.Single() is { ResourceId: RecipeManager.FundsId } proceeds && proceeds.Amount == value, $"Sale price differs for {id}");
			if (recipes.TryGetInfo(RecipeManager.PurchaseId(id), out var purchase))
				Require(purchase!.Inputs.Single() is { ResourceId: RecipeManager.FundsId } funds && funds.Amount == value, $"Purchase price differs for {id}");
		}
		var studies = MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).Recipes;
		Require(studies.Count == 1 && studies[0].Id == RecipeManager.StudyRecipeId &&
			studies[0].Inputs.Count == 1 && studies[0].Inputs[0].Amount == 1 && studies[0].Inputs[0].WildcardIds.SequenceEqual([RecipeManager.AnyItemWildcard]) &&
			items.ItemIds.All(id => studies[0].Inputs[0].Matches(items.Create(id))) &&
			studies[0].Outputs.Count == 1 && studies[0].Outputs[0] is { ResourceId: RecipeManager.ResearchDataId, Amount: 1 } &&
			studies[0].ResearchOutputMultiplier == 1,
			"The station must have one wildcard study that produces research data, not cargo");
		foreach (var (id, expected) in new (string, int)[] {
			(ItemManager.CopperOreId, 50), (reservedOre, 50), (ItemManager.CopperIngotId, 100), ("copper_wire", 150),
			("copper_coil", 200), ("electric_motor", 250), (FoldingEngines.Level1Id, 1_500), ("small_folding_engine", 4_000),
			("basic_control_board", 12_000), ("array_tuner", 24_000), (FoldingEngines.Level2Id, 48_000) })
			Require(items.GetInfo(id).ResearchValue == expected && research.GetResearchValue(id) == expected, $"Wrong initial research value for {id}: expected {expected}");
		Require(research.AdjustResearchValue(SampleId, -10) == SampleYield - 10, "AdjustResearchValue failed");
		research.SetResearchValue(SampleId, 5000);
		Require(research.GetResearchValue(SampleId) == 5000, "SetResearchValue failed");
		research.Reset();
		Require(research.GetResearchValue(SampleId) == SampleYield, "Reset did not restore the sample yield");
		var nodes = ResearchManager.Nodes;
		string[] initial = ["K00", "M01", "P01", "L01", "L03"];
		(string Id, int Price, string[] Parents)[] paid = [
			("K01", 240, ["K00"]), ("P02", 220, ["P01"]), ("P03", 220, ["P01"]), ("M12", 420, ["P03"]),
			("M25", 600, ["M12", "K01"]), ("K03", 1200, ["K01", "M25"]), ("L02", 220, ["L01"]), ("T00", 220, ["L03"])];
		(string Id, int Price, string[] Parents)[] data = [
			("M08", 600, ["K03"]), ("M09", 400, ["K03", "M01"]), ("M15", 450, ["M08"]), ("M16", 650, ["M08", "M09"]),
			("M17", 750, ["M16"]), ("M18", 400, ["M15"]), ("P04", 1000, ["M17", "M18"]), ("K04", 1000, ["K03", "P04"]),
			("M30", 400, ["K04"]), ("P07", 600, ["M30", "M24"]), ("M23", 600, ["K04"]), ("M24", 900, ["M23"]), ("K05", 4_000, ["K04", "P07"]), ("M20", 6_000, ["K05"]),
			("M22", 8_000, ["M20"]), ("M28", 10_000, ["M22", "M24"]), ("M26", 6_000, ["K05"]), ("P05", 14_000, ["M26", "M28"]),
			("K06", 20_000, ["K05", "P05"]), ("M19", 750, ["K04"]), ("P06", 500, ["M19", "P07"]), ("K07", 24_000, ["K06"]),
			("L06", 200, ["L02", "K03"]), ("L05", 800, ["K03", "L03"]), ("T01", 750, ["K03", "T00"]), ("M29", 1000, ["K03"]), ("L04", 1750, ["K04"]),
			("M31", 2_400, ["M29", "P07"]), ("M32", 4_800, ["M31", "M22"]),
			("L08", 1500, ["K04"]), ("L09", 750, ["K04", "L02"]), ("T02", 1500, ["K04", "T01"]),
			("L10", 6_000, ["L09", "K05"]), ("T03", 8_000, ["K05", "T02"]), ("T04", 16_000, ["K06", "T03"])];
		Require(nodes.Select(node => node.Id).ToHashSet().SetEquals(
			initial.Concat(paid.Select(entry => entry.Id)).Concat(data.Select(entry => entry.Id))) &&
			nodes.Where(node => research.IsUnlocked(node)).Select(node => node.Id).ToHashSet().SetEquals(initial) &&
			initial.All(id => ResearchManager.GetNode(id) is { IsStartingTechnology: true, Prerequisites.Count: 0 }),
			"Wrong demo catalog or starting technologies");
		Require(nodes.All(node => node.RequiredFunds == 0 || node.RequiredFunds >= 220), "A credit technology costs less than 220 credits");
		foreach (var (id, price, parents) in paid.Concat(data))
		{
			var node = ResearchManager.GetNode(id);
			bool cash = paid.Any(entry => entry.Id == id);
			Require(node.RequiredFunds == (cash ? price : 0) && node.RequiredData == (cash ? 0 : price) &&
				node.Prerequisites.Count == parents.Length && parents.All(node.Prerequisites.Contains), $"Wrong price or direct prerequisites for {id}");
		}
		Require(StationTechnologies.Sum(FundsCost) == 2900 && EngineTechnologies.Sum(DataCost) + DataCost("K04") == 5250 &&
			DataCost("M30") + DataCost("M23") + DataCost("M24") + DataCost("P07") + DataCost("K05") == 6_500 &&
			AdvancedEngineTechnologies.Sum(DataCost) + DataCost("K06") == 70_500 && DataCost("K07") == 24_000 &&
			DataCost("M19") + DataCost("P06") == 1250, "Wrong main or optional route budget");
		var storage = ResearchManager.GetNode("M29");
		Require(storage.Category == ResearchCategory.Resource && storage.RequiredData == 1000 &&
			storage.Prerequisites.SequenceEqual(["K03"]) && !research.HasPrerequisites(storage) && research.StoredDataCapacity == 1000,
			"Research storage must start at 1000 with a 1000-data expansion available after K03");
		foreach (var node in nodes)
		{
			ResearchFeature[] expected = node.Id switch {
				"T00" => [ResearchFeature.CentralPlotExpansion],
				"T01" => [ResearchFeature.CoreSeven],
				"T02" => [ResearchFeature.CoreNine, ResearchFeature.PlotPurchases],
				"T03" => [ResearchFeature.ExtraPlotPurchases],
				"T04" => [ResearchFeature.AllPlots],
				"L02" => [ResearchFeature.Backpack], "L09" => [ResearchFeature.BackpackSlots],
				"L10" => [ResearchFeature.BackpackStack], "M29" => [ResearchFeature.DataStorage],
				"M31" => [ResearchFeature.DataStorageII], "M32" => [ResearchFeature.DataStorageIII], _ => []
			};
			Require(node.Features.SequenceEqual(expected), $"Wrong feature rewards for {node.Id}");
		}
		Require(!MachineManager.Instance.IsUnlocked(BuildingKind.Belt, 1) && !MachineManager.Instance.IsUnlocked(BuildingKind.Splitter, 1),
			"Starting logistics admitted high-level variants");
	}

	private static void TestStationStartup()
	{
		var research = ResearchManager.Instance;
		var manager = GameManager.Instance;
		research.Reset();
		var world = FactoryWorld.CreateForSession(manager);
		manager.AttachSession(1, "iron-funded station", 0, world);
		try
		{
			var furnace = Place(world, BuildingKind.Furnace, FactoryWorld.PlotCenter(0), 2);
			Require(furnace.TrySelectRecipe(RecipeManager.IronSmeltingId) &&
				world.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Market, Rotation = 2 }, FactoryWorld.PlotCenter(0) + new Vector2I(-1, 0)) && world.Money == 155,
				"Could not start the iron ingot line from 200 credits");
			void SellIronCrates(int count)
			{
				for (int i = 0; i < count; i++)
				{
					var crate = Place(world, BuildingKind.IronSource, FactoryWorld.PlotCenter(0) + new Vector2I(1, 0), 2);
					world.AdvanceTicks(1200);
					Require(world.At(crate.Cell) == null, "Iron crate was not exhausted");
				}
			}
			SellIronCrates(FundsCost("T00") / 10);
			Require(!world.CanPlace(BuildingKind.Market, FactoryWorld.PlotCenter(0) + new Vector2I(-2, 0), 2) && CompleteCredit("T00") &&
				world.CanPlace(BuildingKind.Market, FactoryWorld.PlotCenter(0) + new Vector2I(-2, 0), 2), "Starter line could not fund its floor extension");
			SellIronCrates(14);
			Require(world.Money == 295 && ResearchSystem.CompleteCredit("P02"), "Fourteen iron crates did not fund metal forming");
			// Move the empty market one cell down the line by undoing its placement at full price.
			Require(world.UndoEdit(), "Could not move the empty market");
			Place(world, BuildingKind.Market, FactoryWorld.PlotCenter(0) + new Vector2I(-2, 0), 2);
			var press = Place(world, BuildingKind.Processor, FactoryWorld.PlotCenter(0) + new Vector2I(-1, 0), 2);
			Require(press.TrySelectRecipe("iron_plate") && world.Money == 45, "Could not afford the plate line");
			int researchBudget = StationTechnologies.Where(id => id != "P02").Sum(FundsCost);
			BuildingKind[] newEquipment = [BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource,
				BuildingKind.Furnace, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.Assembler, BuildingKind.Assembler];
			Credits budget = newEquipment.Aggregate((Credits)researchBudget, (sum, kind) => sum + MachineManager.Instance.GetInfo(kind).PlacementPrice);
			budget += MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).PlacementPrice;
			int plateMargin = 10 * (ItemManager.Instance.GetInfo("iron_plate").Value - ItemManager.Instance.GetInfo(ItemManager.IronOreId).Value);
			int crates = ((budget - world.Money).ToInt32Checked() + plateMargin - 1) / plateMargin;
			Credits saleBalance = world.Money + crates * plateMargin;
			SellIronCrates(crates);
			Require(world.Money == saleBalance && ResearchSystem.CompleteCredit("P03") && ResearchSystem.CompleteCredit("M12") && !research.TryEnqueue("M25") &&
				ResearchSystem.CompleteCredit("K01") && ResearchSystem.CompleteCredit("M25"), "Iron plates did not fund both independent transceiver branches");

			// Reuse the plate press for rotors and the original furnace for intact crystals.
			Require(world.TryPlace(BuildingKind.Processor, press.Cell, 3) && press.TrySelectRecipe("iron_rotor") &&
				world.TryPlace(BuildingKind.Furnace, furnace.Cell, 3) && furnace.TrySelectRecipe("refined_singularity_crystal"),
				"Could not reconfigure the starter machines");
			Place(world, BuildingKind.IronSource, FactoryWorld.PlotCenter(0) + new Vector2I(-1, 2), 3);
			Require(Place(world, BuildingKind.Furnace, FactoryWorld.PlotCenter(0) + new Vector2I(-1, 1), 3).TrySelectRecipe(RecipeManager.IronSmeltingId), "Cannot smelt iron");
			Place(world, BuildingKind.CopperSource, FactoryWorld.PlotCenter(0) + new Vector2I(2, -2), 2);
			Place(world, BuildingKind.Furnace, FactoryWorld.PlotCenter(0) + new Vector2I(1, -2), 2);
			Require(Place(world, BuildingKind.Processor, FactoryWorld.PlotCenter(0) + new Vector2I(0, -2), 2).TrySelectRecipe("copper_wire"), "Cannot draw copper wire");
			var coiler = Place(world, BuildingKind.Assembler, FactoryWorld.PlotCenter(0) + new Vector2I(-1, -2), 1);
			Require(coiler.TrySelectRecipe("copper_coil") && !coiler.CanAcceptAt(0, ItemManager.Instance.Create(ItemManager.CopperIngotId)),
				"The coil assembler must take wire, not ingots");
			for (int tick = 0; tick < 200 && !coiler.IsProducing; tick++) world.AdvanceTicks(1);
			Require(coiler.GetInputSlot(0) is { Occupied: 2, Item.Id: "copper_wire" } && coiler.ProcessingDurationTicks == 60,
				"Two copper wires must start one 60-tick coil batch");
			world.AdvanceTicks(60);
			Require(coiler.GetOutputSlot(0) is { Count: 1, Item.Id: "copper_coil" }, "The first wire batch did not yield one coil");
			Require(Place(world, BuildingKind.Assembler, FactoryWorld.PlotCenter(0) + new Vector2I(-1, -1)).TrySelectRecipe("electric_motor"), "Could not build the motor line");
			Place(world, BuildingKind.SingularityOreSource, FactoryWorld.PlotCenter(0) + new Vector2I(0, 1), 3);
			var assembly = Place(world, BuildingKind.Assembler, FactoryWorld.PlotCenter(0) + new Vector2I(0, -1));
			Require(assembly.TrySelectRecipe(ResearchManager.TransceiverId), "Cannot assemble a transceiver before K03");
			for (int tick = 0; tick < 1200 && assembly.OutputCount == 0; tick++) world.AdvanceTicks(1);
			Require(assembly.GetOutputSlot(0) is { Count: 1, Item.Id: ResearchManager.TransceiverId } && !Unlocked("K03") && !Unlocked("L02") &&
				!Unlocked("M08") && !Unlocked("M09") && !Unlocked("M23") && research.StoredData == 0,
				"Three ores must yield the construction component before research starts");
			Require(ResearchSystem.CompleteCredit("K03") && world.Money == saleBalance - budget + MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).PlacementPrice && !research.TryEnqueue("M08"),
				"Buying the sixth technology did not leave enough to build the station or enabled the queue early");
			var lab = Place(world, BuildingKind.ResearchLab, FactoryWorld.PlotCenter(0) + new Vector2I(1, -1));
			Require(lab.PendingPurchase && !research.TryEnqueue("M08"), "An unsupplied station plan enabled research");
			for (int tick = 0; tick < 200 && lab.PendingPurchase; tick++) world.AdvanceTicks(1);
			Require(!lab.PendingPurchase && lab.InputCount == 0 && world.Money == saleBalance - budget && research.StoredData == 0 && research.SpeedPerTick == 1,
				"The first assembled transceiver must build the station, not fuel it or generate data");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestLandExpansionResearch()
	{
		var research = ResearchManager.Instance;
		var manager = GameManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, "T00"]);
		var initial = FactoryWorld.CreateForSession(manager).Serialize();
		initial.Money = Credits.ParseExact("14411518807585586445"); // All eighteen plots plus the station.
		var world = FactoryWorld.Deserialize(initial);
		manager.AttachSession(1, "land research", 0, world);
		try
		{
			BuildStation(world, FactoryWorld.PlotCenter(0) + new Vector2I(-1, -1));
			string[] ids = ["T01", "T02", "T03", "T04"];
			Credits price = 5_600;
			int[] limits = [0, 0, 3, 9, 18];
			int[] order = [1, 4, 3, 15, 5, 16, 11, 2, 7, 6, 8, 17, 18, 12, 9, 13, 10, 14];
			Require(!world.TryPurchasePlot(0) && !world.TryPlace(BuildingKind.Belt, new(0, 14), 0), "Unresearched land was available");
			BlueprintBuildingData[] stamp = [new() { Kind = BuildingKind.Belt }, new() { Kind = BuildingKind.Belt, X = 1 }];
			Require(!world.EditPlaceGroup(stamp, FactoryWorld.PlotCenter(0) + new Vector2I(2, -1)) && world.At(FactoryWorld.PlotCenter(0) + new Vector2I(2, -1)) == null, "A stamp crossed into an unowned plot");
			for (int i = 0; i < ids.Length; i++)
			{
				var node = ResearchManager.GetNode(ids[i]);
				if (i > 0)
				{
					Require(!research.TryEnqueue(node.Id), $"{node.Id} was available before its main technology");
					if (i == 1) { CompleteResearch(EngineTechnologies); CompleteResearch("K04"); }
					if (i == 2) CompleteResearch("M30", "M23", "M24", "P07", "K05");
					if (i == 3) CompleteResearch("M20", "M22", "M28", "M26", "P05", "K06");
				}
				Require(research.PlotPurchaseLimit == limits[i] && research.TryEnqueue(node.Id), $"Could not start expansion {node.Id}");
				FundAndAdvance(node.RequiredData - 1);
				Require(research.PlotPurchaseLimit == limits[i] && (i + 1 == ids.Length || !research.TryEnqueue(ids[i + 1])),
					$"Unfinished expansion {node.Id} unlocked land or dependent research");
				FundAndAdvance(1);
				Require(research.CoreSize == (i == 0 ? 7 : 9) && research.PlotPurchaseLimit == limits[i + 1], $"Wrong expansion: {node.Id}");
				if (i == 1)
				{
					Require(Enumerable.Range(1, 18).Where(world.CanPurchasePlot).SequenceEqual([1, 2, 9, 10]) && !world.TryPurchasePlot(4),
						"Only the four adjacent plots should be offered");
					var poorData = world.Serialize();
					poorData.Money = 5_599;
					var poor = FactoryWorld.Deserialize(poorData);
					Require(!poor.TryPurchasePlot(1) && poor.AvailablePlotPurchases == 3 && poor.Money == 5_599,
						"An unaffordable plot consumed a purchase opportunity");
				}
				if (i == 2) Require(world.AvailablePlotPurchases == 7, "Unused opportunities did not accumulate");
				int start = world.PurchasedPlotCount;
				int end = i == 1 ? 2 : limits[i + 1];
				for (int purchase = start; purchase < end; purchase++)
				{
					int plot = order[purchase];
					var cell = FactoryWorld.PlotOrigin(plot);
					var before = world.Money;
					int remaining = world.AvailablePlotPurchases;
					Require(world.NextPlotPrice == price && !world.CanPlace(BuildingKind.Belt, cell, 0) && world.TryPurchasePlot(plot) &&
						!world.TryPurchasePlot(plot) && world.Money == before - price && world.AvailablePlotPurchases == remaining - 1 &&
						world.CanPlace(BuildingKind.Belt, cell, 0), $"Incorrect cost, ownership or opportunity buying plot {plot}");
					int corridors = Enumerable.Range(0, FactoryWorld.CorridorCount).Count(world.CorridorUnlocked);
					Require(world.Buildings.Count(b => b.Kind == BuildingKind.CorridorPort) == 6 * corridors,
						$"Missing or duplicate corridor devices after purchasing plot {plot}");
					price *= 8;
					if (purchase == 0)
					{
						var restored = FactoryWorld.Deserialize(world.Serialize());
						Require(restored.OwnsPlot(1) && restored.AvailablePlotPurchases == 2 && restored.CanPurchasePlot(4) && !restored.CanPurchasePlot(3) &&
							restored.NextPlotPrice == price, "Reload lost ownership, opportunities or the next price");
					}
				}
				if (i != 1) Require(world.AvailablePlotPurchases == 0 && Enumerable.Range(1, 18).All(plot => !world.CanPurchasePlot(plot)),
					"Exhausted opportunities still allowed a purchase");
			}
			Require(world.PurchasedPlotCount == 18 && world.Money == 0 && world.NextPlotPrice == 0 &&
				world.CanPlace(BuildingKind.Belt, FactoryWorld.PlotOrigin(14), 0) && !world.CanPlace(BuildingKind.Belt, Vector2I.Zero, 0),
				"Full expansion did not stop at the map bounds");
		}
		finally { manager.EndSession(); research.Reset(); }
	}
	private static void TestBulkResourceCrates()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100_000 });
		BuildingKind[] sources = [BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource,
			BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource];
		Require(!world.TryPlace(BuildingKind.GoldSource, Vector2I.Zero, 0, variant: 2),
			"A bulk crate bypassed its ore unlock");
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "M30", "M23", "M24", "P07", "K05", "M20"]);
		for (int i = 0; i < sources.Length; i++)
		{
			var kind = sources[i];
			string ore = MachineManager.Instance.Create(kind).SourceItemId!;
			int value = ItemManager.Instance.GetInfo(ore).Value;
			for (int variant = 1; variant <= 2; variant++)
			{
				int count = variant == 1 ? 100 : 1000;
				var cell = new Vector2I(i % 3, i / 3 * 2 + variant - 1);
				Credits funds = world.Money;
				Require(world.TryPlace(kind, cell, rotation: 1, variant: variant) && world.Money == funds - count * value &&
					world.At(cell) is { PendingPurchase: false } crate && crate.RemainingStock == count &&
					crate.GetInputSlot(0).Item?.Id == ore,
					$"{kind} ({count}) did not purchase the correct stock at the unit price");
			}
		}
		world.AdvanceTicks(1);
		world = FactoryWorld.Deserialize(world.Serialize());
		for (int i = 0; i < sources.Length; i++)
			for (int variant = 1; variant <= 2; variant++)
			{
				int count = variant == 1 ? 100 : 1000;
				Require(world.At(new Vector2I(i % 3, i / 3 * 2 + variant - 1)) is { } crate &&
					crate.Definition.Variant == variant && crate.RemainingStock == count && crate.OutputCount == 0,
					$"{sources[i]} ({count}) lost its variant or inventory on reload");
			}
	}

	private static void TestBackpackUploader()
	{
		var research = ResearchManager.Instance;
		var manager = GameManager.Instance;
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
		research.Reset();
		manager.AttachSession(1, "backpack uploader", 0, world);
		try
		{
			Require(ResearchSystem.CompleteCredit("L02") && !research.TryEnqueue("L06") && !MachineManager.Instance.IsUnlocked(BuildingKind.Uploader),
				"Buying the backpack bypassed the research station requirement for uploading");
			research.ImportUnlocks([.. StationTechnologies, "L02"]);
			BuildStation(world, new(2, 3));
			CompleteResearch("L06");
			Require(MachineManager.Instance.IsUnlocked(BuildingKind.Uploader) && !Unlocked("P04"),
				"The logistics research did not unlock uploads independently of folding engines");
			var saved = world.Serialize();
			const string copper = ItemManager.CopperOreId;
			saved.Inventory = new() { Slots = [null, new() { ItemId = copper, PackingLevel = 1, Count = 9 },
				new() { ItemId = copper, Count = 10 }, new() { ItemId = ItemManager.IronOreId, Count = 10 }] };
			world = FactoryWorld.Deserialize(saved);
			var uploader = Place(world, BuildingKind.Uploader, Vector2I.Right);
			uploader.Machine!.UploadTargetSlot = 1;
			var packed = ItemManager.Instance.Create(copper, 1);
			Require(world.FeedMachine(uploader, packed, 2) == 2, "Uploader rejected packed ore");
			world.AdvanceTicks(2);
			Require(world.Inventory.Slot(1) is { Count: 10, Item.PackingLevel: 1 } && uploader.InputCount == 1 &&
				world.Inventory.Slot(0).Count == 0, "Upload spilled into an empty slot instead of waiting at its full target");
			uploader.Machine!.UploadTargetSlot = 0;
			world.AdvanceTicks(1);
			Require(world.Inventory.Slot(0) is { Count: 1, Item.PackingLevel: 1 } && world.Inventory.Hand.Item == null,
				"Retargeting did not deliver the waiting packed ore");
			Require(world.FeedMachine(uploader, packed, 9) == 9, "Could not fill the remaining bag capacity");
			world.AdvanceTicks(9);
			research.ImportUnlocks([.. StationTechnologies, "L02", "L06"]);
			var assembler = Place(world, BuildingKind.Assembler, Vector2I.Zero);
			Require(assembler.TrySelectRecipe(ResearchManager.TransceiverId) && !assembler.CanAcceptAt(0, ItemManager.Instance.Create("box_core")) &&
				world.FeedMachine(assembler, ItemManager.Instance.Create("electric_motor"), 1) == 1 &&
				world.FeedMachine(assembler, ItemManager.Instance.Create("refined_singularity_crystal"), 1) == 1,
				"Transceiver assembly must use a motor and a refined crystal");
			world.AdvanceTicks(120);
			Require(uploader.InputCount == 1 && world.Inventory.Hand.Item == null && world.Earned == 0,
				"A full bag lost, sold or diverted the manufactured sample");
			world = FactoryWorld.Deserialize(world.Serialize());
			Require(world.Inventory.TakeFromBag(0, bulk: true), "Could not free the backpack slot");
			world.AdvanceTicks(1);
			Require(world.Inventory.Slot(0) is { Count: 1, Item.Id: ResearchManager.TransceiverId } &&
				world.Inventory.Hand is { Count: 10, Item.Id: copper, Item.PackingLevel: 1 } && world.At(Vector2I.Right)!.InputCount == 0,
				"Reloading a blocked uploader or freeing a bag slot did not preserve and deliver exactly one sample");

			// A workbench may simulate a layout, but only its installed copy delivers to the player.
			var layout = new FactoryWorld(3, 3, freeBuild: true);
			var previewUploader = Place(layout, BuildingKind.Uploader, Vector2I.Down);
			previewUploader.Machine!.UploadTargetSlot = 0;
			var compiled = BlueprintCompiler.Compile(layout, 1, null);
			Require(compiled.Ok && previewUploader.Machine!.Accept(packed), "Could not configure boxed uploader: " + compiled.Message);
			layout.AdvanceTicks(20);
			Require(layout.Inventory.Slot(0).Item == null && previewUploader.InputCount == 1, "Workbench simulated a real backpack upload");
			var blueprint = new BoxBlueprint { Id = "uploader", Level = 1, Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = compiled.Compiled };
			research.ImportUnlocks(AllMachineTechnologies);
			var factory = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, UploadedEnginesLv1 = 1 });
			var box = Place(factory, BuildingKind.BoxLv1, Vector2I.Right);
			Require(factory.AssignBoxBlueprint(box, blueprint), "Could not deploy the uploader blueprint");
			Place(factory, BuildingKind.CopperSource, Vector2I.Zero);
			factory.AdvanceTicks(400);
			Require(factory.Inventory.Slot(0) is { Count: 10, Item.Id: copper }, "Boxed uploader did not deliver its crate to the factory backpack");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestFoldingEngineProduction()
	{
		const string first = FoldingEngines.Level1Id, second = FoldingEngines.Level2Id;
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies]);
		Require(!MachineManager.Instance.IsUnlocked(BuildingKind.Uploader), "Engine assembly granted the optional logistics uploader");
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "L02", "L06"]);
		// A full legacy backpack cannot spend pending cargo, but freeing a slot must recover it once.
		var fullSlots = Enumerable.Range(0, research.BackpackSlotCount)
			.Select(_ => new BufferSlotSaveData { ItemId = ItemManager.IronOreId, Count = research.BackpackStackCapacity }).ToArray();
		var legacy = FactoryWorld.Deserialize(new FactoryWorldSaveData { UploadedEnginesLv1 = 12, UploadedEnginesLv2 = 2,
			Inventory = new() { Slots = fullSlots } });
		legacy = FactoryWorld.Deserialize(legacy.Serialize());
		Require(legacy.Inventory.HasDeferredEngines && legacy.AvailableParts.Engines == default && legacy.Inventory.TakeFromBag(0, bulk: true),
			"Deferred engines became spendable without backpack space");
		Require(legacy.Inventory.Slot(0) is { Count: 10, Item.Id: first } && legacy.Inventory.HasDeferredEngines,
			"Clearing one backpack slot failed to recover a physical stack of legacy engines");
		legacy = FactoryWorld.Deserialize(legacy.Serialize());
		var deferred = legacy.Serialize().Inventory!.DeferredEngines!;
		Require(deferred.Length == 2 && deferred[0] is { ItemId: first, Count: 2 } && deferred[1] is { ItemId: second, Count: 2 },
			"Reload lost or duplicated the remaining legacy engines");
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, UploadedEnginesLv1 = 9 });
		var a = Place(world, BuildingKind.Assembler, Vector2I.Zero);
		var b = Place(world, BuildingKind.Assembler, new Vector2I(0, 2));
		var belt = Place(world, BuildingKind.Belt, Vector2I.Right);
		var uploader = Place(world, BuildingKind.Uploader, new Vector2I(2, 0));
		uploader.Machine!.UploadTargetSlot = 0;
		Require(!world.CanPlace(BuildingKind.BoxLv1, new Vector2I(3, 0), 0) &&
			uploader.CanAcceptAt(0, ItemManager.Instance.Create(second)), "P04 granted the box or the uploader rejected a physical Mk.II");
		foreach (var machine in new[] { a, b })
		{
			Require(machine.TrySelectRecipe(first), "P04 did not grant the level-one recipe");
			var packedCore = ItemManager.Instance.Create("box_core", 1);
			Require(!machine.CanAcceptAt(0, packedCore) && world.FeedMachine(machine, packedCore, 1) == 0,
				"Engine assembly admitted a packed ingredient from transport or the player");
			Stock(machine, "box_core", 1);
			Stock(machine, "box_housing", 1);
		}
		world.AdvanceTicks(1);
		Require(!a.IsProducing && !b.IsProducing, "Engine assembly started with only one housing");
		Stock(a, "box_housing", 1);
		Stock(b, "box_housing", 1);
		world.AdvanceTicks(1);
		Require(a.IsProducing && a.ProcessingDurationTicks == 120 && b.IsProducing && b.ProcessingDurationTicks == 120,
			"Both fully stocked assemblers must run concurrently");
		world = FactoryWorld.Deserialize(world.Serialize());
		Require(world.At(a.Cell)!.IsProducing && world.At(b.Cell)!.IsProducing, "Reload lost a concurrent assembly job");
		for (int i = 0; i < 200 && !world.TryGetDelivery(world.At(belt.Cell)!, 0, out _, out _); i++) world.AdvanceTicks(1);
		Require(world.TryGetDelivery(world.At(belt.Cell)!, 0, out var engine, out _) && engine.Id == first,
			"The engine was lost, duplicated, or not shipped by the belt");
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(20);
		Require(world.Inventory.Slot(0) is { Count: 10, Item.Id: first } && world.Inventory.BagEngines == new EngineStock(10, 0) &&
			world.At(b.Cell)!.GetOutputSlot(0) is { Count: 1, Item.Id: first }, "The shipped engine did not reach the backpack exactly once");
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "L02", "L06"]);
		Require(!Place(world, BuildingKind.BoxLv1, new(4, 4)).PendingPurchase, "Could not deploy an engine");

		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "M23", "M24", "M30", "P07", "M19", "P06", "L02", "L06"]);
		world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, UploadedEnginesLv1 = 10, UploadedEnginesLv2 = 2 });
		var preassembly = Place(world, BuildingKind.Assembler, Vector2I.Zero);
		var finalAssembly = Place(world, BuildingKind.Assembler, Vector2I.Right);
		uploader = Place(world, BuildingKind.Uploader, new Vector2I(2, 0));
		uploader.Machine!.UploadTargetSlot = 2;
		var pairing = Place(world, BuildingKind.Assembler, new(0, 2));
		var drive = Place(world, BuildingKind.Assembler, new(1, 2));
		Require(pairing.TrySelectRecipe("opposed_crystal_core") && drive.TrySelectRecipe("small_folding_engine") &&
			!pairing.CanAcceptAt(0, ItemManager.Instance.Create("singularity_wafer", 1)) &&
			!drive.CanAcceptAt(0, ItemManager.Instance.Create("opposed_crystal_core", 1)), "Cargo assembly must take loose parts before K05");
		Stock(pairing, "singularity_wafer", 1);
		Stock(pairing, "copper_foil", 1);
		Stock(drive, "etched_singularity_circuit", 1);
		Stock(drive, "iron_plate", 1);
		world.AdvanceTicks(1);
		Require(!pairing.IsProducing && !drive.IsProducing, "Cargo assembly started without the second wafer or the paired core");
		Stock(pairing, "singularity_wafer", 1);
		world.AdvanceTicks(1);
		Require(pairing.IsProducing && pairing.ProcessingDurationTicks == 60, "Pairing did not start");
		for (int tick = 0; !drive.IsProducing && tick < 80; tick++) world.AdvanceTicks(1);
		Require(drive.IsProducing && drive.ProcessingDurationTicks == 80, "The cargo drive did not accept the paired core");
		world.AdvanceTicks(80);
		Require(drive.GetOutputSlot(0) is { Count: 1, Item.Id: "small_folding_engine" },
			"Cargo drive assembly failed to produce one part");
		Require(preassembly.TrySelectRecipe("folding_iris") && finalAssembly.TrySelectRecipe("folding_engine_iris"), "Missing P06 assembly route");
		Require(uploader.CanAcceptAt(0, ItemManager.Instance.Create("folding_iris")) &&
			!preassembly.CanAcceptAt(0, ItemManager.Instance.Create("singularity_wafer")) &&
			!finalAssembly.CanAcceptAt(0, ItemManager.Instance.Create("electric_motor")) &&
			!finalAssembly.CanAcceptAt(0, ItemManager.Instance.Create("box_core")) &&
			!finalAssembly.CanAcceptAt(0, ItemManager.Instance.Create("singularity_battery")), "Coupling admitted an invalid part");
		Stock(finalAssembly, "small_folding_engine", 1);
		Stock(preassembly, "copper_heat_sink", 1);
		Stock(preassembly, "box_housing", 2);
		world.AdvanceTicks(1);
		Require(preassembly.IsProducing && preassembly.ProcessingDurationTicks == 20, "Engine casing assembly did not start");
		world.AdvanceTicks(25);
		Require(finalAssembly.GetInputSlot(0) is { Count: 1, Item.Id: "small_folding_engine" },
			"The coupler recipe should wait for its second small engine");
		Require(!finalAssembly.IsProducing && finalAssembly.GetInputSlot(1) is { Count: 1, Item.Id: "folding_iris" },
			"Coupling must retain the casing until both engines arrive");
		Stock(finalAssembly, "small_folding_engine", 1);
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(85);
		Require(world.Inventory.Slot(2) is { Count: 1, Item.Id: first } && world.Inventory.BagEngines == new EngineStock(11, 2),
			"The restored coupling job did not deliver one level-one engine to the backpack");

		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", .. AdvancedEngineTechnologies, "L02", "L06"]);
		world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, UploadedEnginesLv1 = 8 });
		var press = Place(world, BuildingKind.Processor, Vector2I.Zero);
		var tuner = Place(world, BuildingKind.Assembler, Vector2I.Right);
		var mk2 = Place(world, BuildingKind.Assembler, new Vector2I(2, 0));
		uploader = Place(world, BuildingKind.Uploader, new Vector2I(3, 0));
		uploader.Machine!.UploadTargetSlot = 1;
		Require(press.TrySelectRecipe("industrial_diamond") && tuner.TrySelectRecipe("array_tuner") && mk2.TrySelectRecipe(second),
			"P05 did not grant its recipes");
		Require(!world.CanPlace(BuildingKind.BoxLv2, new Vector2I(0, 2), 0) &&
			!mk2.CanAcceptAt(0, ItemManager.Instance.Create("etched_singularity_circuit")), "P05 granted Lv.2 or bypassed the tuner");
		Stock(press, "graphite", 4);
		Stock(tuner, "etched_singularity_circuit", 1);
		Stock(mk2, first, 2);
		Stock(mk2, "basic_control_board", 2);
		Require(world.RemovalRefund(mk2) == mk2.Definition.Price / 2 + 2 * ItemManager.Instance.GetInfo("basic_control_board").Value +
			2 * ItemManager.Instance.GetInfo(first).LiquidationValue,
			"Demolishing a stocked assembler must refund its boards and stocked folding engines");
		world.AdvanceTicks(180);
		Require(!tuner.IsProducing && tuner.InputCount == 2 && !mk2.IsProducing, "Tuner started with only one circuit");
		Stock(tuner, "etched_singularity_circuit", 1);
		world.AdvanceTicks(1);
		Require(tuner.IsProducing && tuner.ProcessingDurationTicks == 400, "Tuner did not use the new batch duration");
		var engineSlot = new StockLocation(mk2, mk2, StockArea.Input, 0);
		var inventory = world.Inventory;
		Require(inventory.TakeStock(world, engineSlot, first, 0) &&
			inventory.SaleValue == ItemManager.Instance.GetInfo(first).LiquidationValue,
			"Taking an engine misquoted its sale value");
		Require(inventory.StoreInBag(world, 2) && inventory.Slot(2).Count == 1 &&
			inventory.TakeFromBag(2) && inventory.PutStock(world, engineSlot),
			"Could not move the engine through the backpack and return it");
		Require(!MachineManager.Instance.GetInfo(BuildingKind.Packer).Accepts(ItemManager.Instance.Create(first)), "Engine could be packed");
		for (int i = 0; i < 450 && !mk2.IsProducing; i++) world.AdvanceTicks(1);
		Require(mk2.IsProducing, "Mk.II assembly did not start");
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(150);
		Require(world.Inventory.Slot(1) is { Count: 1, Item.Id: second } && world.Inventory.BagEngines == new EngineStock(8, 1),
			"The resumed Mk.II job did not settle at the same uploader without K06");
		research.ImportUnlocks(AllMachineTechnologies);
		Place(world, BuildingKind.BoxLv2, new(0, 2));
		Require(world.Inventory.Slot(1).Item == null, "Deployment did not spend the uploaded Mk.II backpack item");

		// A backpack destination may accept one level and block the other. Reloading or freeing
		// the selected slot must resume exactly those uploads, never overflow to another destination.
		world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400 });
		uploader = Place(world, BuildingKind.Uploader, Vector2I.Zero);
		var other = Place(world, BuildingKind.Uploader, new Vector2I(2, 0));
		uploader.Machine!.UploadTargetSlot = 2;
		other.Machine!.UploadTargetSlot = 0;
		Stock(uploader, first, 2);
		Stock(other, second, 1);
		world.AdvanceTicks(1);
		Stock(uploader, second, 1);
		world.AdvanceTicks(2);
		world = FactoryWorld.Deserialize(world.Serialize());
		uploader = world.At(Vector2I.Zero)!;
		world.AdvanceTicks(1);
		Require(world.Inventory.Slot(2) is { Count: 2, Item.Id: first } && world.Inventory.Slot(0) is { Count: 1, Item.Id: second } &&
			uploader.InputCount == 1 && uploader.Machine!.IsOutputBlocked && world.Inventory.BagEngines.Total == 3,
			"A targeted upload overwrote, spilled, or lost stock on reload");
		Require(world.Inventory.TakeFromBag(2, bulk: true), "Could not clear the targeted slot");
		world.AdvanceTicks(2);
		Require(world.Inventory.Slot(2) is { Count: 1, Item.Id: second } && world.Inventory.Hand is { Count: 2, Item.Id: first } &&
			uploader.InputCount == 0, "Clearing the target did not resume the blocked upload exactly once");

		world = FactoryWorld.Deserialize(new FactoryWorldSaveData
		{
			Money = 400, Inventory = new() { Slots = [new() { ItemId = ItemManager.CopperOreId, PackingLevel = 1, Count = 9 }] },
		});
		uploader = Place(world, BuildingKind.Uploader, Vector2I.Zero);
		var packed = ItemManager.Instance.Create(ItemManager.CopperOreId, 1);
		Require(uploader.Machine!.Accept(packed, 2), "Uploader rejected packed copper ore");
		world.AdvanceTicks(4);
		world = FactoryWorld.Deserialize(world.Serialize());
		uploader = world.At(Vector2I.Zero)!;
		world.AdvanceTicks(4);
		Require(uploader.Machine!.UploadTargetSlot == null && uploader.InputCount == 2 && world.Inventory.Slot(0).Count == 9 &&
			world.Inventory.Slot(1).Count == 0, "Untargeted cargo was consumed or assigned a destination on reload");
		uploader.Machine.UploadTargetSlot = 0;
		world.AdvanceTicks(4);
		Require(world.Inventory.Slot(0) is { Count: 10, Item.Id: ItemManager.CopperOreId, Item.PackingLevel: 1 } &&
			uploader.InputCount == 1 && world.Inventory.Slot(1).Count == 0, "Packed upload overflowed its destination or lost its grade");
		uploader.Machine.UploadTargetSlot = 1;
		world.AdvanceTicks(2);
		Require(world.Inventory.Slot(1) is { Count: 1, Item.Id: ItemManager.CopperOreId, Item.PackingLevel: 1 } &&
			uploader.InputCount == 0, "Retargeting lost or duplicated the waiting package");
		Stock(uploader, "folding_iris", 1);
		uploader.Machine.UploadTargetSlot = 7;
		world.AdvanceTicks(2);
		Require(uploader.InputCount == 1 && world.Inventory.Slot(7).Count == 0, "Locked backpack slot consumed a coupler");
		uploader.Machine.UploadTargetSlot = 3;
		world.AdvanceTicks(2);
		Require(world.Inventory.Slot(3) is { Count: 1, Item.Id: "folding_iris", Item.PackingLevel: 0 } && uploader.InputCount == 0,
			"Uploader did not preserve the coupler as an ordinary physical item");
		research.Reset();

		static void Stock(PlacedBuilding building, string id, int amount) =>
			Require(building.Machine!.Accept(ItemManager.Instance.Create(id), amount), $"Could not load {id} into {building.Kind}");
	}

	private static void TestSingularityRefining()
	{
		const string crystal = "refined_singularity_crystal", wafer = "singularity_wafer";
		var research = ResearchManager.Instance;
		var recipes = RecipeManager.Instance;
		Require(!recipes.IsUnlocked(crystal) && !recipes.IsUnlocked(wafer), "Singularity refining or slicing unlocked at startup");
		try
		{
			research.ImportUnlocks(["K01", "P02"]);
			Require(recipes.IsUnlocked(crystal) && !recipes.IsUnlocked(wafer) &&
				!recipes.TryGetInfo(RecipeManager.PurchaseId(crystal), out _), "K01 must grant refining, not slicing or crystal purchases");
			research.ImportUnlocks([.. StationTechnologies, "M08"]);
			var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 200 });
			var source = Place(world, BuildingKind.SingularityOreSource, Vector2I.Zero);
			var furnace = Place(world, BuildingKind.Furnace, Vector2I.Right);
			Place(world, BuildingKind.Belt, new(2, 0));
			var processor = Place(world, BuildingKind.Processor, new(3, 0));
			Require(furnace.TrySelectRecipe(crystal) && processor.TrySelectRecipe(wafer), "Could not configure the refining line");
			Require(!processor.CanAcceptAt(0, ItemManager.Instance.Create(ItemManager.SingularityOreId)), "Slicing bypassed refining");
			Require(recipes.GetInfo(crystal).Inputs[0].Amount == 2 && recipes.GetInfo(crystal).DurationTicks == 40 &&
				recipes.GetInfo(wafer).DurationTicks == 40, "Refining must use two ores in 40 ticks before slicing");
			var icon = FactoryBoard.GetItemTexture(crystal);
			Require(icon.GetSize() == new Vector2(16, 16) && icon.ResourcePath != FactoryBoard.GetItemTexture(ItemManager.SingularityOreId).ResourcePath,
				"Refined crystal must have its own 16×16 sprite");
			world.AdvanceTicks(400);
			Require(source.RemainingStock < 10 && processor.GetOutputSlot(0) is { Count: 4, Item.Id: wafer },
				"Ore crate, furnace, belt and processor did not fill the four-unit wafer output slot");
			world = FactoryWorld.Deserialize(world.Serialize());
			var market = Place(world, BuildingKind.Market, new(4, 0));
			world.AdvanceTicks(600);
			Require(world.Earned == 10 * ItemManager.Instance.GetInfo(wafer).Value && market.InputCount == 0,
				"Ten ores did not produce ten saleable wafers across a save with a filled four-unit output slot");
		}
		finally { research.Reset(); }
	}

	private static ItemDefinition Sample(int packingLevel = 0) => ItemManager.Instance.Create(SampleId, packingLevel);

	private static void Feed(PlacedBuilding receiver, ItemDefinition item)
	{
		Require(receiver.CanAcceptAt(0, item), $"{receiver.Kind} rejected fixture input {item.Id}");
		receiver.ReserveInput(0, item);
		receiver.AcceptDelivery(0, item, GameManager.Instance.ActiveWorld!.CurrentTick);
	}
	private static void TestSalePricing()
	{
		var research = ResearchManager.Instance;
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", .. AdvancedEngineTechnologies, "L02"]);
		try
		{
			var items = ItemManager.Instance;
			int copperValue = items.GetInfo(ItemManager.CopperIngotId).Value;
			Require(items.Create(ItemManager.CopperIngotId, 1).SaleValue == (Credits)copperValue * 100 &&
				items.Create(ItemManager.CopperIngotId, 2).SaleValue == (Credits)copperValue * 10_000,
				"Packed sale value did not scale by 100 per packing level");
			Require(items.Create(FoldingEngines.Level1Id).SaleValue == 65 && items.Create(FoldingEngines.Level2Id).SaleValue == 360,
				"Folding engine sale value did not match curated prices");

			var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100 });
			var market = Place(world, BuildingKind.Market, new Vector2I(1, 1));
			Require(market.Machine!.Accept(items.Create(ItemManager.CopperIngotId, 1)), "Market rejected packed cargo");
			world.AdvanceTicks(1);
			Require(world.Earned == 300, $"Packed cargo sale credited {world.Earned} instead of 300");
			Require(market.Machine.Accept(items.Create(FoldingEngines.Level2Id)), "Market rejected a folding engine");
			world.AdvanceTicks(1);
			Require(world.Earned == 660, $"Folding engine sale credited {world.Earned} instead of 360 more");
			Require(market.Machine.Accept(items.Create(ItemManager.CopperIngotId, 2)), "Market rejected level-two packed cargo");
			world.AdvanceTicks(1);
			Require(world.Earned == 30_660, "Level-two packed cargo did not sell for 100× per packing level");

			world = FactoryWorld.Deserialize(new FactoryWorldSaveData {
				Money = 0,
				Inventory = new() {
					Slots = [new() { ItemId = ItemManager.CopperIngotId, PackingLevel = 2, Count = 1 },
						new() { ItemId = FoldingEngines.Level1Id, Count = 1 }],
				},
			});
			Require(world.Inventory.TakeFromBag(0) && world.Inventory.Sell(world) && world.Money == 30_000,
				"Backpack sale did not pay 100× per packing level");
			Require(world.Inventory.TakeFromBag(1) && world.Inventory.Sell(world) && world.Money == 30_065,
				"Backpack sale refused a folding engine or credited the wrong price");
		}
		finally { research.Reset(); }
	}

	private static void TestFootprintPortsAndSingleSlotBuffer()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies]);
		var world = new FactoryWorld();
		var manager = GameManager.Instance;
		manager.AttachSession(1, "station ports", 0, world);
		try
		{
			for (int rotation = 0; rotation < 4; rotation++)
			{
				var facing = new[] { Vector2I.Left, Vector2I.Up, Vector2I.Right, Vector2I.Down }[rotation];
				var size = rotation % 2 == 0 ? new Vector2I(2, 1) : new Vector2I(1, 2);
				foreach (bool mirrored in new[] { false, true })
				{
					var layout = new FactoryWorld(freeBuild: true);
					var station = Place(layout, BuildingKind.ResearchLab, new Vector2I(2, 2), rotation, mirrored);
					var inlet = mirrored ? -facing : facing;
					var inputCell = station.Cell + new Vector2I(Math.Max(inlet.X, 0), Math.Max(inlet.Y, 0));
					Require(station.Size == size && layout.At(station.Cell + size - Vector2I.One) == station &&
						station.InputPorts.SequenceEqual(new[] { new BuildingPort(inputCell, inlet) }) && station.OutputPorts.Count == 0,
						$"Wrong research station footprint or short-edge port for rotation={rotation}, mirrored={mirrored}");
				}
			}
			var belt = Place(world, BuildingKind.Belt, Vector2I.Zero);
			var lab = BuildStation(world, Vector2I.Right);
			var market = Place(world, BuildingKind.Market, Vector2I.Down);
			var copper = ItemManager.Instance.Create(ItemManager.CopperOreId);
			Require(lab.CanAcceptAt(0, copper) && lab.CanAcceptAt(0, Sample(1)) && lab.CanAcceptAt(0, ItemManager.Instance.Create(FoldingEngines.Level1Id)) &&
				market.CanAcceptAt(0, Sample(1)) && market.CanAcceptAt(0, Sample()) && market.CanAcceptAt(0, ItemManager.Instance.Create(FoldingEngines.Level1Id)),
				"Study and market must both accept loose, packed and engine cargo");
			Require(lab.InputSlotCount == 1 && lab.OutputSlotCount == 0,
				"Research station did not expose exactly one input and no data output");
			Feed(belt, copper);
			AdvanceUntilStudying(world, lab);
			Require(world.FeedMachine(lab, copper, 4) == 3 && lab.InputCount == 4 && !lab.CanAcceptAt(0, copper) && !lab.CanAcceptAt(0, Sample()),
				"The station must retain at most four samples in one stack, including the active claim");
			Feed(belt, Sample());
			world.AdvanceTicks(belt.Definition.HalfTransferTicks + 1);
			Feed(belt, Sample());
			Require(lab.InputCount == 4 && belt.InputCount == 1 && belt.OutputCount == 1 && !world.TryGetDelivery(belt, 0, out _, out _),
				"The belt did not retain A/B while the research buffer was full");
		}
		finally { manager.EndSession(); }
	}

	private static void TestSharedLabSettlement()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		Require(!research.TryEnqueue("M08"), "Enqueue succeeded without a factory session");
		var world = new FactoryWorld();
		var manager = GameManager.Instance;
		manager.AttachSession(1, "shared research", 0, world);
		try
		{
			Require(!research.TryEnqueue("M08"), "Station technology alone enabled the queue");
			BuildStation(world, Vector2I.Zero);
			research.ApplyData(1000);
			Require(research.TryEnqueue("M08") && research.TryEnqueue("M09") && !research.TryEnqueue("M08") && !research.TryEnqueue("M16") &&
				research.CurrentProgress == 0 && research.StoredData == 1000 && !Unlocked("M08"), "Enqueue spent data or bypassed prerequisites");
			world.AdvanceTicks(599);
			Require(research.CurrentProgress == 599 && research.StoredData == 401 && !Unlocked("M08"), "Base research must consume one data per world tick");
			world.AdvanceTicks(1);
			Require(Unlocked("M08") && research.CurrentProject?.Id == "M09" && research.CurrentProgress == 0 && research.StoredData == 400,
				"Finishing the FIFO head must preserve the next project and balance");
			world.AdvanceTicks(400);
			Require(Unlocked("M09") && research.Queue.Count == 0 && research.StoredData == 0, "FIFO pacing lost research data");
			world.AdvanceTicks(10);
			Require(research.StoredData == 0 && research.CurrentProgress == 0, "An empty bank advanced research");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestStudyExhaustion()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		var world = new FactoryWorld();
		var manager = GameManager.Instance;
		manager.AttachSession(1, "streamed studies", 0, world);
		try
		{
			var first = BuildStation(world, Vector2I.Zero);
			var second = BuildStation(world, Vector2I.Down);
			var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
			for (int value = 50, earned = 0; value > 0; value -= 10)
			{
				Feed(first, ore);
				AdvanceUntilStudying(world, first);
				Require(first.ProcessingDurationTicks == value, "Study duration must equal its starting research value");
				world.AdvanceTicks(value - 1);
				Require(first.IsProducing && research.StoredData == earned + value - 1 && research.GetResearchValue(ore) == value,
					"Research must stream one data per tick and retain value until completion");
				world.AdvanceTicks(1);
				earned += value;
				Require(first.InputCount == 0 && research.StoredData == earned && research.GetResearchValue(ore) == value - 10,
					"Completing a stream must consume one sample and decay once");
			}
			Feed(first, ore);
			world.AdvanceTicks(10);
			Require(!first.IsProducing && first.InputCount == 1 && research.StoredData == 150, "Exhausted samples must remain available");
			Require(world.TryTakeStock(new(first, first, StockArea.Input, 0), ore.Id, 0).Count == 1, "Could not retrieve exhausted sample");
			research.SetResearchValue(ore.Id, 7);
			Feed(first, ore);
			Feed(second, ore);
			AdvanceUntilStudying(world, first);
			Require(second.IsProducing && second.ProcessingDurationTicks == 7, "Concurrent streams must capture the same starting value");
			world.AdvanceTicks(7);
			Require(first.InputCount == 0 && second.InputCount == 0 && research.StoredData == 164 && research.GetResearchValue(ore) == 0,
				"Concurrent studies must each finish their captured work and clamp decay at zero");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private void TestAccelerators()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04"]);
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 500 });
		var manager = GameManager.Instance;
		manager.AttachSession(1, "research acceleration", 0, world);
		try
		{
			var first = BuildStation(world, Vector2I.Zero);
			var second = BuildStation(world, Vector2I.Down);
			var fuel = ItemManager.Instance.Create(ResearchManager.TransceiverId);
			int originalValue = research.GetResearchValue(fuel);
			Feed(first, fuel);
			Feed(second, fuel);
			world.AdvanceTicks(401);
			Require(first.GetInputSlot(0) is { Count: 1, Occupied: 0 } && second.GetInputSlot(0) is { Count: 1, Occupied: 0 } &&
				!first.IsProducing && !second.IsProducing && research.SpeedPerTick == 1, "An empty queue claimed fuel or contributed a boost");
			Require(research.TryEnqueue("L04"), "Could not queue research to start the accelerators");
			AdvanceUntilStudying(world, first);
			research.ApplyData(1000);
			Require(second.IsProducing && first.Machine!.IsAccelerating && second.Machine!.IsAccelerating && research.SpeedPerTick == 3 &&
				first.ProcessingDurationTicks == 400 && research.GetSampleYield(fuel.Id, 0, 1) == 0 && !first.Machine.StudyPausedForStorage,
				"Two fueled stations must each add one temporary research speed even with a full bank");
			world.AdvanceTicks(333);
			Require(research.CurrentProgress == 999 && research.StoredData == 1 && research.SpeedPerTick == 3, "Stacked accelerators must spend three available data per tick");
			research.ApplyData(201); // 202 banked: 198 for ticks 334–399, three for tick 400, one at base speed.
			world.AdvanceTicks(66);
			Require(first.ProcessingElapsedTicks == 399 && second.ProcessingElapsedTicks == 399 && research.CurrentProgress == 1197 && research.StoredData == 4,
				"Accelerator duration must advance once per world tick");
			world.AdvanceTicks(1);
			Require(first.InputCount == 0 && second.InputCount == 0 && research.CurrentProgress == 1200 && research.StoredData == 1 && research.SpeedPerTick == 1 &&
				research.GetResearchValue(fuel) == originalValue, "Tick 400 must use both boosts, consume fuel and preserve its research value");
			world.AdvanceTicks(1);
			Require(research.CurrentProgress == 1201 && research.StoredData == 0 && research.SpeedPerTick == 1, "Expired boosts must stop immediately");
			Require(research.TryEnqueue("L02"), "A commissioned factory could not queue a credit project behind data research");
			research.ApplyData(1);
			world.AdvanceTicks(1);
			Feed(first, fuel);
			Feed(second, fuel);
			AdvanceUntilStudying(world, first);
			Credits balance = world.Money;
			research.ApplyData(600);
			world.AdvanceTicks(182);
			Require(research.CurrentProgress == 1748 && world.Money == balance && research.StoredData == 54, "Data project charged credits before the boundary");
			world.AdvanceTicks(1);
			Require(Unlocked("L04") && research.CurrentProject?.Id == "L02" && research.CurrentProgress == 1 && world.Money == balance - 1 && research.StoredData == 52,
				"The crossing tick must spend two data and one credit from its three-point budget");
			Require(world.ResearchDataPerSecond == 59 && world.ResearchCreditsPerSecond == 1 && world.NetCreditsPerSecond == -1,
				"The 20-tick rate did not attribute the crossing tick to both resources");
			world.AdvanceTicks(49);
			Require(research.CurrentProgress == 148 && !research.TryEnqueue("L09") && !Unlocked("L02") && world.Money == balance - 148 && research.StoredData == 52, "Boosted credit work unlocked early or charged the data bank");
			world.AdvanceTicks(23);
			Require(research.CurrentProgress == 217 && !Unlocked("L02") && world.Money == balance - 217, "Boosted credit work completed before the final payment");
			world.AdvanceTicks(1);
			Require(Unlocked("L02") && research.Queue.Count == 0 && world.Money == balance - 220 && research.StoredData == 52, "Boosted credit completion charged the wrong amount");
			Require(world.ResearchDataPerSecond == 0 && world.ResearchCreditsPerSecond == 60 && world.NetCreditsPerSecond == -60,
				"The final credit payment was not included in the rolling rate");
			int elapsed = first.ProcessingElapsedTicks;
			Require(!first.IsProducing && !second.IsProducing && research.SpeedPerTick == 1, "Completing the last project must immediately pause both accelerators");
			world.AdvanceTicks(401);
			Require(first.ProcessingElapsedTicks == elapsed && second.ProcessingElapsedTicks == elapsed &&
				first.GetInputSlot(0) is { Count: 1, Occupied: 1 } && second.GetInputSlot(0) is { Count: 1, Occupied: 1 } &&
				world.ResearchCreditsPerSecond == 0 && world.NetCreditsPerSecond == 0, "Idle accelerators burned fuel or reported ongoing spending");
			Require(research.TryEnqueue("L09") && research.SpeedPerTick == 3, "A newly queued project did not resume preserved boosts");
			var hud = WorkshopHud.Create();
			AddChild(hud);
			try
			{
				hud.SetInspection(first, 0);
				var status = hud.GetNode<Label>("BuildingInspectorAnchor/BuildingInspector/Margin/InspectorContent/Header/Status");
				hud._Process(0);
				Require(research.TryWithdraw("L09"), "Could not withdraw the last project");
				hud._Process(0);
				Require(status.IsVisibleInTree() && status.Text == L10n.Text("ui.acceleration_queue_empty"),
					"An open accelerator inspector did not show the empty-queue pause without a factory tick");
				Require(research.TryEnqueue("L09"), "Could not resume the inspected accelerator");
				hud._Process(0);
				Require(status.Text == L10n.Text("ui.running"), "The accelerator inspector remained paused after requeueing");
			}
			finally { hud.Free(); }
			world.SetBuildingPower(first, false);
			Require(!first.IsProducing && research.SpeedPerTick == 2, "Stopping one accelerator must remove only its own bonus immediately");
			world.AdvanceTicks(10);
			Require(first.ProcessingElapsedTicks == elapsed && second.ProcessingElapsedTicks == elapsed + 10,
				"A stopped station burned fuel or paused another station");
			world.SetBuildingPower(first, true);
			Require(research.SpeedPerTick == 3, "The resumed station did not restore its remaining boost");
			world.AdvanceTicks(first.ProcessingDurationTicks - elapsed);
			Require(first.InputCount == 0 && research.SpeedPerTick == 1, "Resuming power restarted or duplicated the fuel bonus");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestStudyPauseAndResume()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 500 });
		var manager = GameManager.Instance;
		manager.AttachSession(1, "full bank streams", 0, world);
		try
		{
			var lab = BuildStation(world, Vector2I.Zero);
			var accelerator = BuildStation(world, Vector2I.Down);
			var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
			research.ApplyData(995);
			Feed(lab, ore);
			Feed(accelerator, ItemManager.Instance.Create(ResearchManager.TransceiverId));
			AdvanceUntilStudying(world, lab);
			world.AdvanceTicks(5);
			Require(research.IsDataStorageFull && lab.ProcessingElapsedTicks == 5 && lab.Machine!.StudyPausedForStorage &&
				accelerator.GetInputSlot(0) is { Count: 1, Occupied: 0 } && research.GetResearchValue(ore) == 50,
				"An empty queue must allow sample output up to capacity without claiming acceleration fuel");
			world.AdvanceTicks(20);
			Require(lab.ProcessingElapsedTicks == 5 && !accelerator.IsProducing && lab.GetInputSlot(0).Occupied == 1,
				"Full storage must retain the sample claim and elapsed work");
			Require(research.TryEnqueue("M29") && !Unlocked("M29") && research.StoredData == 1000, "Queueing expansion spent data before a tick");
			world.AdvanceTicks(1000);
			Require(Unlocked("M29") && research.StoredDataCapacity == 3000 && lab.InputCount == 0 && research.StoredData == 45 &&
				research.GetResearchValue(ore) == 40 && research.SpeedPerTick == 1, "Resumed research must emit only its 45 remaining data and decay once");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestPackedStudy()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04"]);
		var manager = GameManager.Instance;
		try
		{
			var catalog = PrototypeCatalog.Capture();
			catalog.Recipes.Single(r => r.Id == RecipeManager.StudyRecipeId).Outputs.Single().Amount = 2;
			PrototypeCatalog.Restore(catalog);
			var world = new FactoryWorld();
			manager.AttachSession(1, "packed stream", 0, world);
			var lab = BuildStation(world, Vector2I.Zero);
			const string oreId = ItemManager.CopperOreId;
			var packed = ItemManager.Instance.Create(oreId, 1);
			Require(packed.ProcessingDifficulty == ItemManager.Instance.GetInfo(oreId).ProcessingDifficulty &&
				packed.Value == ItemManager.Instance.GetInfo(oreId).Value * 100 &&
				packed.ResearchValue == ItemManager.Instance.GetInfo(oreId).ResearchValue * 100,
				"Packing must preserve processing difficulty and multiply item and research values by 100");
			Require(research.GetSampleYield(oreId, 1, 2) == packed.ResearchValue * 2,
				"Packed sample duration must use packed research value and recipe multiplier");
			Feed(lab, packed);
			AdvanceUntilStudying(world, lab);
			Require(lab.ProcessingDurationTicks == packed.ResearchValue * 2,
				"Packed study duration must be computed directly from packed research value");
			world.AdvanceTicks(7);
			research.SetResearchValue(oreId, 30);
			var restored = FactoryWorld.Deserialize(world.Serialize());
			manager.AttachSession(1, "restored packed stream", 0, restored);
			lab = restored.At(lab.Cell)!;
			Require(lab.ProcessingDurationTicks == 10_000 && lab.ProcessingElapsedTicks == 7 && research.StoredData == 7,
				"Reload must retain the captured duration and emitted data");
			restored.AdvanceTicks(993);
			Require(research.StoredData == 1000 && lab.ProcessingElapsedTicks == 1000 && lab.Machine!.StudyPausedForStorage,
				"A package must emit its partial stream until the bank fills");
			Require(research.TryEnqueue("M29"), "Could not queue storage expansion for the packed stream");
			restored.AdvanceTicks(1000);
			Require(Unlocked("M29") && research.StoredDataCapacity == 3000 && lab.IsProducing, "Packed stream did not resume as the queue consumed data");
			Require(research.TryGetStudyDurationTicks(oreId, 2, 2, out int duration) && duration == 600_000 &&
				research.TryGetStudyDurationTicks(ResearchManager.TransceiverId, 1, 2, out int fuelDuration) && fuelDuration == 40_000,
				"Study duration must use packed sample value and packed fuel must use 400 ticks per unit");
			int baseAcceleration = research.SpeedPerTick;
			var accelerator = BuildStation(restored, Vector2I.Down);
			Feed(accelerator, ItemManager.Instance.Create(ResearchManager.TransceiverId, 1));
			Require(research.TryEnqueue("L04"), "Could not queue research for packed acceleration");
			AdvanceUntilStudying(restored, accelerator);
			restored.AdvanceTicks(400);
			Require(accelerator.Machine!.IsAccelerating && accelerator.ProcessingDurationTicks == 40_000 && accelerator.ProcessingElapsedTicks == 400 &&
				restored.ResearchSpeedPerTick == baseAcceleration + 1,
				"Packed fuel must add only the station's fixed acceleration while extending duration");
			var oversized = ItemManager.Instance.Create(oreId, 5);
			Require(!research.TryGetStudyDurationTicks(oreId, oversized.PackingLevel, 2, out _),
				"Unrepresentable work duration must be rejected");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void AdvanceUntilStudying(FactoryWorld world, PlacedBuilding lab)
	{
		for (int step = 0; step < 200 && !lab.IsProducing; step++) world.AdvanceTicks(1);
		Require(lab.IsProducing, "Buffered station did not start studying");
	}

	private static FactoryWorld CopperWireLayout()
	{
		var layout = new FactoryWorld(3, 3, freeBuild: true);
		Place(layout, BuildingKind.Belt, new Vector2I(0, 1));
		Place(layout, BuildingKind.Belt, new Vector2I(1, 1));
		var processor = Place(layout, BuildingKind.Processor, new Vector2I(2, 1));
		Require(processor.TrySelectRecipe("copper_wire"), "Could not configure the blueprint's copper-wire recipe");
		return layout;
	}

	private static void TestBlueprintTechnologyGate()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(["P02"]);
		var wireLayout = CopperWireLayout();
		var blueprints = BlueprintManager.Instance;
		string? processorId = null;
		string? buyerId = null;
		var manager = GameManager.Instance;
		try
		{
			Require(blueprints.SaveFromWorld(null, "gated processor", 1, wireLayout, out var wire, savePath: null).Ok,
				"Could not save the processor blueprint");
			processorId = (wire ?? throw new InvalidOperationException("The saved processor blueprint is missing")).Id;

			var parent = new FactoryWorld(5, 5, freeBuild: true);
			Place(parent, BuildingKind.Belt, new Vector2I(0, 1), 0);
			Place(parent, BuildingKind.Belt, new Vector2I(1, 1), 0);
			parent.AssignBoxBlueprint(Place(parent, BuildingKind.BoxLv1, new Vector2I(2, 1)), wire);
			Place(parent, BuildingKind.Belt, new Vector2I(3, 1), 0);
			Place(parent, BuildingKind.Belt, new Vector2I(4, 1), 0);
			var nested = BlueprintCompiler.Compile(parent, 2, blueprints.Get);
			research.Reset();
			research.ImportUnlocks(["L02"]);
			MachineManager.Instance.SetUnlocked(BuildingKind.BoxLv1, true);
			string required = L10n.Text(ResearchManager.GetNode("P02").Name);
			Require(ResearchManager.Instance.MissingBlueprintResearch(wire) == required, "Processor blueprint did not report its paid prerequisite");
			Require(nested.Ok && research.MissingBlueprintResearch(new BoxBlueprint { Compiled = nested.Compiled }) == required,
				"A nested locked building was not reported: " + nested.Message);

			var sandbox = new FactoryWorld(3, 3, freeBuild: true);
			sandbox.AssignBoxBlueprint(Place(sandbox, BuildingKind.BoxLv1, new Vector2I(1, 1)), wire);
			Require(sandbox.At(new Vector2I(1, 1))!.Box != null, "The workbench could not design with a locked building");

			var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, Inventory = ResearchSystem.EngineBag(1) });
			manager.AttachSession(1, "blueprint technology gate", 0, world);
			var box = Place(world, BuildingKind.BoxLv1, new Vector2I(2, 2));
			world.AssignBoxBlueprint(box, wire);
			Require(box.Box == null && box.Blueprint == wire && box.BlueprintLocked,
				"A factory box ran a blueprint with locked buildings");
			world.AdvanceTicks(100);
			Require(box.Box == null && !world.HasMovingItems && world.Earned == 0, "A locked blueprint processed items");
			Credits cash = world.Money;
			Require(ResearchSystem.CompleteCredit("P02") && world.Money == cash - FundsCost("P02") - wire.Compiled.InstallationCost,
				"Buying processor technology did not charge the node and pending blueprint installation");
			Require(box.Box != null && !box.BlueprintLocked,
				"Completing the blueprint's technology did not start the waiting box");
			Place(world, BuildingKind.CopperSource, new Vector2I(0, 2));
			Place(world, BuildingKind.Furnace, new Vector2I(1, 2));
			Place(world, BuildingKind.Market, new Vector2I(3, 2), 0);
			world.AdvanceTicks(1200);
			Require(world.Earned == 80, $"The unlocked box did not sell two copper wires per ingot: {world.Earned}");

			var purchasing = new FactoryWorld(3, 3, freeBuild: true);
			var buyerBuilding = Place(purchasing, BuildingKind.Buyer, new Vector2I(2, 1), 0);
			buyerBuilding.SetInputSlotFilter(0, ItemManager.CopperOreId);
			var selling = new FactoryWorld(3, 3, freeBuild: true);
			Place(selling, BuildingKind.Market, new Vector2I(0, 1), 0);
			string purchase = RecipeManager.PurchaseId(ItemManager.CopperOreId);
			// Enable the recipe for compilation only; the live buyer must remain technology-gated.
			RecipeManager.Instance.SetUnlocked(purchase, true);
			var gatedSave = blueprints.SaveFromWorld(null, "gated buyer", 1, purchasing, out var buyer, savePath: null);
			Require(gatedSave.Ok, "Could not save the buyer blueprint: " + gatedSave.Message);
			buyerId = (buyer ?? throw new InvalidOperationException("The saved buyer blueprint is missing")).Id;
			RecipeManager.Instance.SetUnlocked(purchase, false);
			research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "L02"]);
			var trading = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 300, UploadedEnginesLv1 = 1 });
			manager.AttachSession(1, "blueprint technology gate", 0, trading);
			var trader = Place(trading, BuildingKind.BoxLv1, new Vector2I(0, 0));
			trading.AssignBoxBlueprint(trader, buyer);
			Require(trader.Box == null && trader.BlueprintLocked, "A factory box ran a blueprint with a locked buyer");
			Require(blueprints.SaveFromWorld(buyer.Id, "gated market", 1, selling, out var market, savePath: null).Ok &&
				trader.Box != null && trader.Blueprint == market && !trader.BlueprintLocked,
				"Editing the bound blueprint did not start its box");
			RecipeManager.Instance.SetUnlocked(purchase, true);
			Require(blueprints.SaveFromWorld(buyer.Id, "gated buyer again", 1, purchasing, out var locked, savePath: null).Ok &&
				trader.Box == null && trader.Blueprint == locked && trader.BlueprintLocked,
				"Editing the bound blueprint did not stop its box");
			RecipeManager.Instance.SetUnlocked(purchase, false);

			var saved = System.Text.Json.JsonSerializer.Deserialize<FactoryWorldSaveData>(System.Text.Json.JsonSerializer.Serialize(trading.Serialize()))!;
			var loaded = FactoryWorld.Deserialize(saved);
			var loadedTrader = loaded.At(trader.Cell)!;
			Require(loadedTrader.Box == null && loadedTrader.BlueprintLocked && loaded.LoadWarnings.Count == 1 &&
				loaded.LoadWarnings[0].Contains("未解锁科技", StringComparison.Ordinal),
				"Loading did not report a box waiting for technology: " + string.Join("; ", loaded.LoadWarnings));
			manager.AttachSession(1, "loaded blueprint technology gate", 0, loaded);
			var lab = BuildStation(loaded, new Vector2I(1, 2));
			Require(research.TryEnqueue("L05"), "Could not queue automatic purchasing");
			FundAndAdvance(ResearchManager.GetNode("L05").RequiredData - SampleYield);
			Feed(lab, Sample());
			AdvanceUntilStudying(loaded, lab);
			loaded.AdvanceTicks(SampleYield);
			bool buyerRuns = false;
			if (loadedTrader.Box is { } resumedTrader)
				foreach (var device in resumedTrader.Devices.Values)
					buyerRuns |= device.Kind == BuildingKind.Buyer;
			Require(buyerRuns, "The loaded box did not start once its technology was unlocked");

			string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-gate-{Guid.NewGuid():N}");
			var saves = SaveManager.Instance;
			string previousDirectory = saves.SaveDirectoryPath;
			try
			{
				saves.SaveDirectoryPath = directory;
				Require(research.TryEnqueue("M23"), "Could not queue silicon refining");
				FundAndAdvance(123);
				Require(saves.SaveWorld(1, loaded, "technology gate", manager.PlayTimeTicks), "SaveWorld failed");
				ResearchManager.Instance.Reset();
				Require(saves.TryLoadGame(1, out var resumed) && resumed!.At(trader.Cell)!.Box != null && resumed.LoadWarnings.Count == 0 &&
					research.CurrentProject?.Id == "M23" && research.CurrentProgress == 123,
					"Loading did not restore technology before its boxes and preserve queued research");
			}
			finally
			{
				saves.SaveDirectoryPath = previousDirectory;
				if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
			}
		}
		finally
		{
			if (buyerId != null) blueprints.Delete(buyerId, savePath: null);
			if (processorId != null) blueprints.Delete(processorId, savePath: null);
			manager.EndSession();
			ResearchManager.Instance.Reset();
		}
	}

	private async System.Threading.Tasks.Task TestBlueprintGateUi()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(["P02"]);
		var layout = CopperWireLayout();
		var blueprints = BlueprintManager.Instance;
		Require(blueprints.SaveFromWorld(null, "locked processor", 1, layout, out var blueprint, savePath: null).Ok,
			"Could not save the processor blueprint");
		research.Reset();
		research.ImportUnlocks(["L02"]);
		ItemManager.Instance.SetUnlocked(FoldingEngines.Level1Id, true);
		MachineManager.Instance.SetUnlocked(BuildingKind.BoxLv1, true);
		var manager = GameManager.Instance;
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000, Inventory = ResearchSystem.EngineBag(2) });
		manager.AttachSession(1, "blueprint gate test", 0, world);
		var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
		main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		var viewport = new SubViewport { Size = new Vector2I(1080, 720) };
		AddChild(viewport);
		try
		{
			viewport.AddChild(main);
			var workshop = (Workshop)main.GetNode<Node>("SceneContent").GetChild(0);
			workshop.SetTimePaused(true);
			var hud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
			var box = Place(world, BuildingKind.BoxLv1, new Vector2I(2, 2));
			var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(2.5f, 2.5f) * FactoryBoard.CellSize));
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			// Hit-test after the inspector's entrance animation and container layout finish.
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			string optionName = "Bp_" + blueprint!.Id;
			async System.Threading.Tasks.Task<Button> OpenBoxBrowser()
			{
				Click(viewport, (Control)hud.FindChild("ChooseBoxBlueprint", true, false));
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				return hud.FindChild(optionName, true, false) is Button option && option.IsVisibleInTree() ? option :
					throw new InvalidOperationException("The blueprint browser did not offer the saved blueprint");
			}
			var option = await OpenBoxBrowser();
			var library = hud.GetNode<BlueprintLibraryWindow>("BrowserLayer/BoxBlueprintBrowser");
			Require(library.GetNode<Button>("%NewBlueprintFolder").IsVisibleInTree() && library.GetNode<Button>("%PasteBlueprint").IsVisibleInTree(),
				"Box selection hid the library's folder and organization tools");
			Require(hud.FindChild("Workbench", true, false) == null, "Box inspector still offered a redundant workbench shortcut");
			Click(viewport, option);
			Require(library.GetNode<LineEdit>("%LibraryBlueprintName").Text == blueprint.Name && !library.GetNode<Button>("%CutBlueprint").Disabled,
				"Locked blueprints cannot be organized from the box library");
			Click(viewport, option, doubleClick: true);
			Require(box.Box == null && hud.IsPickerOpen, "Double-clicking a locked blueprint started the box or closed the browser");
			viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
			var workbench = workshop.GetNode<WorkshopHud>("BlueprintWorkbench/UI/WorkshopHud");
			CheckCategory(workbench, 0, BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource,
				BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource, BuildingKind.Market, BuildingKind.Buyer);
			CheckCategory(workbench, 1, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			CheckCategory(workbench, 2, BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Warehouse, BuildingKind.Packer, BuildingKind.Unpacker, BuildingKind.Uploader);
			CheckCategory(workbench, 3, BuildingKind.ResearchLab);

			Require(ResearchSystem.CompleteCredit("P02"), "Could not buy processor technology");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			option = await OpenBoxBrowser();
			Click(viewport, option);
			Require(box.Box == null && hud.IsPickerOpen && ((LineEdit)hud.FindChild("LibraryBlueprintName", true, false)).Text == blueprint.Name,
				"Single-clicking an unlocked blueprint must preview it without installing");
			Click(viewport, option, doubleClick: true);
			Require(box.Box != null, "Selecting an unlocked blueprint did not start the box");

			research.ImportUnlocks(AllMachineTechnologies);
			var uploader = Place(world, BuildingKind.Uploader, new Vector2I(3, 3));
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(3.5f, 3.5f) * FactoryBoard.CellSize));
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			Require(hud.FindChild("UploadTargetSlot0", true, false) is Control && hud.FindChild("UploadTargetStock", true, false) == null &&
				uploader.Machine!.UploadTargetSlot == null, "A new uploader did not offer backpack-only targeting");
			Click(viewport, (Control)hud.FindChild("UploadTargetSlot0", true, false));
			Require(uploader.Machine!.UploadTargetSlot == 0, "Choosing the first backpack slot did not set the uploader destination");

			var assembler = Place(world, BuildingKind.Assembler, new Vector2I(4, 4));
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(4.5f, 4.5f) * FactoryBoard.CellSize));
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			var selector = (BlueprintActionButton)hud.FindChild("MachineRecipeSelector", true, false);
			Click(viewport, selector);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var scroll = (ScrollContainer)selector.FindChild("Scroll", true, false);
			var baseRecipe = (BlueprintActionButton)hud.FindChild("folding_engine", true, false);
			var couplingRecipe = (BlueprintActionButton)hud.FindChild("folding_engine_iris", true, false);
			scroll.EnsureControlVisible(couplingRecipe);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(baseRecipe.IsVisibleInTree() && couplingRecipe.IsVisibleInTree(), "The recipe picker did not offer both engine assembly routes");
			Click(viewport, couplingRecipe);
			Require(assembler.SelectedRecipeId == "folding_engine_iris", "Selecting engine coupling did not configure the machine");
			selector = (BlueprintActionButton)hud.FindChild("MachineRecipeSelector", true, false);
			Require(selector.GetParent().GetChildren().OfType<HBoxContainer>()
				.SelectMany(row => row.GetChildren().OfType<ItemInfo>()).Any(tile => tile.ItemId == FoldingEngines.Level1Id),
				"The selected assembly recipe did not show its product tile");

			var market = Place(world, BuildingKind.Market, new Vector2I(1, 2));
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(1.5f, 2.5f) * FactoryBoard.CellSize));
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			Require(board.Inspected == market && hud.FindChild("MachineRecipeSelector", true, false) == null &&
				hud.FindChild("ProductionStock", true, false) is Control stock && stock.IsVisibleInTree(),
				"The Sales Station inspector must show stock without offering a recipe selector.");
		}
		finally
		{
			if (blueprint != null) blueprints.Delete(blueprint.Id, savePath: null);
			viewport.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			manager.EndSession();
			ResearchManager.Instance.Reset();
		}
	}


	private async System.Threading.Tasks.Task TestPlotPurchaseUi()
	{
		var manager = GameManager.Instance;
		var research = ResearchManager.Instance;
		var data = FactoryWorld.CreateForSession(manager).Serialize();
		data.Money = 5_599 + FundsCost("T00");
		var world = FactoryWorld.Deserialize(data);
		research.ImportUnlocks(StationTechnologies);
		manager.AttachSession(1, "land purchase UI", 0, world);
		var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
		main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		AddChild(main);
		try
		{
			var workshop = (Workshop)main.GetNode("SceneContent").GetChild(0);
			var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var floor = board.GetNode<TileMapLayer>("Floor");
			// A restored or debug-edited tree can grant outer plots without expanding the central floor.
			research.ImportUnlocks(["T03"], applyGrants: false);
			var rim = FactoryWorld.PlotCenter(0) + new Vector2I(-2, -2);
			var balance = world.Money;
			Click(GetViewport(), floor.GetGlobalTransformWithCanvas() * floor.MapToLocal(rim));
			Require(board.HoverCell != rim && !world.TryPurchasePlot(world.OuterPlotAt(rim)) && !world.OwnsCell(rim) &&
				world.Money == balance && world.AvailablePlotPurchases == 0 && world.PurchasedPlotCount == 0,
				"An unexpanded central rim accepted a purchase or consumed an outer plot allowance");
			research.ImportUnlocks(StationTechnologies);
			Require(floor.GetUsedCells().Count == 9 && world.OwnsCell(FactoryWorld.PlotCenter(0) + new Vector2I(-1, -1)) && !world.OwnsCell(FactoryWorld.PlotCenter(0) + new Vector2I(-2, -2)) &&
				world.AvailablePlotPurchases == 0 && research.TryEnqueue("T00"), "New workshop did not start with a 3×3 floor and a credit extension");
			SpendBank(FundsCost("T00") - 1);
			Require(!world.CanPlace(BuildingKind.Belt, FactoryWorld.PlotCenter(0) + new Vector2I(-2, -2), 0), "Unfinished research extended the floor");
			SpendBank(1);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(floor.GetUsedCells().Count == 25 && world.Money == 5_599 && world.CanPlace(BuildingKind.Belt, FactoryWorld.PlotCenter(0) + new Vector2I(-2, -2), 0) &&
				world.AvailablePlotPurchases == 0, "Extension failed to reveal the 5×5 floor at the research price");
			var camera = workshop.GetNode<Camera2D>("World/Camera2D");
			Vector2 Focus(int plot)
			{
				var target = floor.MapToLocal(FactoryWorld.PlotCenter(plot));
				camera.Position = floor.ToGlobal(target);
				camera.ForceUpdateScroll();
				return floor.GetGlobalTransformWithCanvas() * target;
			}
			Vector2 point = Focus(1);
			Click(GetViewport(), point);
			Require(!world.OwnsPlot(1) && world.Money == 5_599, "Clicking land before expansion research charged the factory");
			research.ImportUnlocks([.. StationTechnologies, "T00", "T01"]);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(floor.GetUsedCells().Count == 49 && world.AvailablePlotPurchases == 0, "7×7 core opened outer plots");
			research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "T00", "T01", "T02"]);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			point = Focus(1);
			Click(GetViewport(), point);
			Require(!world.OwnsPlot(1) && world.Money == 5_599 && world.AvailablePlotPurchases == 3,
				"An unaffordable click charged the factory or consumed a purchase opportunity");
			world.CreditPlayerSale(44_801);
			Click(GetViewport(), point);
			Require(world.Money == 44_800 && world.CanPlace(BuildingKind.Belt, FactoryWorld.PlotOrigin(1), 0) && world.OwnsPlot(1) &&
				!world.OwnsPlot(2) && world.AvailablePlotPurchases == 2 && floor.GetUsedCells().Count == 106,
				$"One click did not purchase exactly the selected plot at its displayed price (point={point}, hover={board.HoverCell}, canBuy={world.CanPurchasePlot(1)}, owns={world.OwnsPlot(1)}, money={world.Money}, avail={world.AvailablePlotPurchases}, floor={floor.GetUsedCells().Count})");
			Click(GetViewport(), point);
			Require(world.Money == 44_800 && world.AvailablePlotPurchases == 2, "Clicking again during the reveal charged twice");
			Vector2 secondPoint = Focus(2);
			Click(GetViewport(), secondPoint);
			Require(world.Money == 0 && world.OwnsPlot(2) && world.AvailablePlotPurchases == 1 &&
				floor.GetUsedCells().Count == 131 && world.TryPlace(BuildingKind.Belt, FactoryWorld.PlotOrigin(1), 0),
				"Second purchase did not retain both purchased plots");
			world.CreditPlayerSale(world.NextPlotPrice + MachineManager.Instance.GetInfo(BuildingKind.Belt).PlacementPrice);
			Click(GetViewport(), Focus(4));
			Require(world.OwnsPlot(4) && world.AvailablePlotPurchases == 0, "Third purchase did not exhaust the grant");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Vector2 exhaustedPoint = Focus(3);
			Click(GetViewport(), exhaustedPoint);
			Require(!world.OwnsPlot(3) && world.PurchasedPlotCount == 3, "A click bought land without a purchase opportunity");
		}
		finally
		{
			main.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			manager.EndSession();
			research.Reset();
		}
	}

	private async System.Threading.Tasks.Task TestWorkbenchUiIntegration()
	{
		var manager = GameManager.Instance;
		ResearchManager.Instance.Reset();
		var research = ResearchManager.Instance;
		// A customized prototype can grant features alongside its ordinary buildings, items and recipes.
		var catalog = PrototypeCatalog.Capture();
		var mixed = catalog.Research.Single(node => node.Id == "L06");
		mixed.Features.AddRange([ResearchFeature.PlotPurchases, ResearchFeature.BackpackStack]);
		mixed.Items.Add("copper_wire");
		mixed.Recipes.Add("sale:copper_wire");
		PrototypeCatalog.Restore(catalog);
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 8000 });
		manager.AttachSession(1, "technology tree test", 0, world);
		var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
		main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		var viewport = new SubViewport { Size = new Vector2I(1080, 720) };
		AddChild(viewport);
		viewport.AddChild(main);
		viewport.NotifyMouseEntered(); // This standalone viewport receives pointer events directly, without a SubViewportContainer.
		var host = main.GetNode<Node>("SceneContent");
		var workshop = (Workshop)host.GetChild(0);
		try
		{
			workshop.SetTimePaused(true);
			var hud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
			var backpack = workshop.GetNode<Control>("UI/Backpack/BackpackPanel");
			void PressE() => viewport.PushInput(new InputEventKey { Keycode = Key.E, Pressed = true }, inLocalCoords: true);
			PressE();
			Require(!backpack.IsVisibleInTree() && world.Inventory.SlotCount == 0, "New factory opened an unpurchased backpack");
			var factoryTab = (TactileTabButton)main.FindChild("FactoryTab", recursive: true, owned: false);
			var blueprintTab = (TactileTabButton)main.FindChild("BlueprintTab", recursive: true, owned: false);
			var researchTab = (TactileTabButton)main.FindChild("ResearchTab", recursive: true, owned: false);
			Require(factoryTab.Active && !blueprintTab.Active && !researchTab.Active,
				"Entering the workshop must highlight the factory workspace tab");
			var overlay = main.GetNode<Control>("GlobalUI/SessionOverlay");
			var resources = overlay.GetNode<Control>("GlobalResources");
			var funds = (Label)resources.GetNode("Funds").FindChild("Value", true, false);
			var data = (Label)resources.GetNode("ResearchData").FindChild("Value", true, false);
			var capacity = (Label)resources.GetNode("ResearchData").FindChild("Capacity", true, false);
			var mode = overlay.GetNode<Label>("WorkspaceTabs/ModeStatus");
			bool ShowsMode(string key) => mode.IsVisibleInTree() && mode.Atr(mode.Text) == L10n.Text(key);
			bool ShowsResearchBalance(Label label, int value) => label.Text == ((Credits)value).ToString() && capacity.Text == $"/{(Credits)research.StoredDataCapacity}";
			Require(ShowsMode("ui.inspect_mode") && resources.IsVisibleInTree() && funds.Text == ((Credits)8000).ToString() && ShowsResearchBalance(data, 0),
				"The world did not open with the session resources and inspection status");
			workshop.SetMode(1);
			Require(ShowsMode("ui.build_mode"), "The global status did not switch to build mode");
			CheckCategory(hud, 0, BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.Market);
			CheckCategory(hud, 1, BuildingKind.Furnace);
			CheckCategory(hud, 2, BuildingKind.Belt, BuildingKind.Splitter);
			var researchCategory = (TactileTabButton)hud.FindChild("Category3", true, false);
			Require(researchCategory.Disabled && !researchCategory.Active, "An empty research category remained selectable");
			Require(!world.TryPlace(BuildingKind.Processor, Vector2I.Zero, 0), "Placement bypassed paid research");
			var cameraPosition = workshop.GetCameraPosition();
			var zoom = workshop.GetZoom();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			workshop.Select((int)BuildingKind.IronSource);
			var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			var cratePoint = board.GetGlobalTransformWithCanvas() * (new Vector2(2.5f, 2.5f) * FactoryBoard.CellSize);
			viewport.PushInput(new InputEventMouseMotion { Position = cratePoint }, inLocalCoords: true);
			for (int variant = 1; variant <= 2; variant++)
			{
				viewport.PushInput(new InputEventKey { Keycode = Key.Tab, Pressed = true }, inLocalCoords: true);
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				int count = variant == 1 ? 100 : 1000;
				Credits price = (Credits)ItemManager.Instance.GetInfo(ItemManager.IronOreId).Value * count;
				string quote = L10n.Format("ui.items", count, L10n.Format("ui.not_mirrored", L10n.Text("ui.right")));
				Require(hud.FindChild("PlacementFacing", true, false) is Label { } facing && facing.IsVisibleInTree() &&
					facing.Text == quote && hud.FindChild("PlacementFunds", true, false) is Label { } cost &&
					cost.IsVisibleInTree() && cost.Text == $"¥{price}", "Tab did not show the bulk crate quantity and purchase price");
			}
			Click(viewport, cratePoint);
			Require(world.At(new(2, 2)) is { } bulkCrate && bulkCrate.RemainingStock == 1000 && world.TryRemove(bulkCrate.Cell) &&
				world.Money == 8000, "Workshop did not place the selected bulk crate at the quoted price");
			Click(viewport, researchTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var tree = workshop.GetNode<ResearchTree>("ResearchLayer/ResearchTree");
			Require(host.GetChild(0) == workshop && tree.IsVisibleInTree() && !board.IsVisibleInTree(),
				"Research must display its own workspace without unloading the factory");
			Require(researchTab.Active && !factoryTab.Active && !blueprintTab.Active,
				"Opening the research tree must highlight its workspace tab");
			Require(ShowsMode("ui.inspect_mode") && resources.IsVisibleInTree() && funds.Text == ((Credits)8000).ToString(),
				"Research did not retain the global resource controls or show inspection mode");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var mapViewport = (Control)tree.FindChild("MapViewport", true, false);
			var map = mapViewport.GetNode<Control>("ResearchMap");
			Button Card(string id) => (Button)map.FindChild(id, true, false);
			var cards = ResearchManager.Nodes.Select(node => Card(node.Id)).ToArray();
			Control Frame(string id) => (Control)Card(id).GetParent();
			var mainCards = MainTechnologies.Select(Card).ToArray();
			var lanes = tree.FindChild("LaneLabels", true, false).GetChildren().OfType<Label>();
			Require(cards.All(card => cards.All(other => card == other || !card.GetGlobalRect().Intersects(other.GetGlobalRect()))) &&
				mainCards.Zip(mainCards.Skip(1), (a, b) => a.GlobalPosition.X < b.GlobalPosition.X &&
					a.GlobalPosition.Y == b.GlobalPosition.Y).All(ordered => ordered) &&
				lanes.Select(label => label.Atr(label.Text)).SequenceEqual(new[] { "ui.main", "ui.industry", "ui.resources", "ui.logistics", "ui.trade" }.Select(L10n.Text)),
				"Technology cards overlapped or did not preserve progression and category order");
			float previousBottom = float.NegativeInfinity;
			float nodeGap = ResearchManager.Nodes.GroupBy(node => node.Category)
				.Select(group => group.Select(node => Frame(node.Id).GetGlobalRect())
					.GroupBy(rect => rect.Position.Y).OrderBy(row => row.Key).Select(row => row.First()).ToArray())
				.Where(rows => rows.Length > 1).Select(rows => rows[1].Position.Y - rows[0].End.Y).First();
			foreach (var label in lanes)
			{
				var category = Enum.Parse<ResearchCategory>(label.Name.ToString());
				var frames = ResearchManager.Nodes.Where(node => node.Category == category)
					.Select(node => Frame(node.Id).GetGlobalRect()).ToArray();
				if (frames.Length == 0) continue;
				float top = frames.Min(rect => rect.Position.Y), bottom = frames.Max(rect => rect.End.Y);
				float labelY = label.GetGlobalRect().GetCenter().Y;
				Require(top >= previousBottom && labelY >= top && labelY <= bottom,
					$"Technology cards configured as {category} did not occupy their labeled band");
				if (category != ResearchCategory.Main)
				{
					var divider = tree.GetNode<Control>($"%{category}Divider").GetGlobalRect();
					float above = divider.GetCenter().Y - previousBottom, below = top - divider.GetCenter().Y;
					Require(Mathf.Abs(above - nodeGap) <= 1 && Mathf.Abs(below - nodeGap) <= 1,
						$"{category} divider clearance differs from node spacing {nodeGap}px: {above}px above, {below}px below");
				}
				previousBottom = bottom;
			}
			var mapZoom = map.Scale;
			Require(mapZoom.IsEqualApprox(Vector2.One * 0.65f) && tree.GetNode<Label>("%ZoomReadout").Text == "65%",
				"Research did not open at 65% zoom");
			var pointer = mapViewport.GetGlobalRect().GetCenter();
			void Scroll(MouseButton button) => viewport.PushInput(new InputEventMouseButton
				{ Position = pointer, ButtonIndex = button, Pressed = true }, inLocalCoords: true);
			Scroll(MouseButton.WheelUp);
			Require(map.Scale.X > mapZoom.X, "Mouse wheel did not zoom the research map");
			Scroll(MouseButton.WheelDown);
			var detail = tree.GetNode<Control>("%ResearchDetail");
			Require(!detail.IsVisibleInTree(), "Research opened an inspector before a node was selected");
			var beforeGesture = map.Scale.X;
			viewport.PushInput(new InputEventPanGesture { Position = pointer, Delta = new Vector2(0, -0.25f) }, true);
			Require(map.Scale.X > beforeGesture, "Two-finger scroll did not zoom the research map");
			viewport.PushInput(new InputEventMagnifyGesture { Position = pointer, Factor = beforeGesture / map.Scale.X }, true);
			Require(Mathf.IsEqualApprox(beforeGesture, map.Scale.X), "Trackpad pinch did not restore the previous zoom");
			var overlayQueue = main.GetNode<GlobalResearchQueue>("GlobalUI/SessionOverlay/ResearchQueue");
			var enqueue = (Button)tree.FindChild("Enqueue", true, false);
			var withdraw = tree.GetNode<Button>("%Withdraw");
			var chart = tree.GetNode<Control>("ResearchChart");
			float emptyMapTop = chart.OffsetTop;
			Require(!overlayQueue.IsVisibleInTree(), "Empty queue was visible");
			var requiredLabel = (Label)tree.FindChild("RequiredData", true, false);
			var detailTitle = tree.GetNode<Label>("%DetailTitle");
			void ClickMap(Control control, bool doubleClick = false)
			{
				var frame = mapViewport.GetGlobalRect();
				var target = control.GetGlobalRect().GetCenter();
				if (!frame.HasPoint(target) || (detail.IsVisibleInTree() && detail.GetGlobalRect().HasPoint(target)))
					map.Position += frame.GetCenter() - target;
				Require(frame.HasPoint(control.GetGlobalRect().GetCenter()), "Research target is clipped by the map viewport");
				Click(viewport, control, doubleClick);
			}
			void RequireHighlight(string id)
			{
				var selected = ResearchManager.GetNode(id);
				string state = research.IsUnlocked(selected) ? "Unlocked" : research.CurrentProject?.Id == id ? "Running" :
					research.Queue.Contains(id) ? "Queued" : research.IsRevealed(selected) &&
					(selected.RequiredData == 0 || research.HasResearchStation) ? "Ready" : "Locked";
				Color selectedColor = tree.GetNode<Label>($"ResearchChart/Inset/Body/Legend/{state}/Caption").GetThemeColor("font_color");
				foreach (var node in ResearchManager.Nodes)
				{
					var panel = (ChamferPanelContainer)Frame(node.Id);
					Color? solid = node.Id == id ? selectedColor : null;
					Color gradient = node.Id == id ? selectedColor.Lightened(0.2f)
						: selected.Prerequisites.Contains(node.Id) ? selectedColor : StyleManager.Instance.BevelLight;
					Require(panel.HighlightBorder.HasValue == solid.HasValue &&
						(!solid.HasValue || panel.HighlightBorder.GetValueOrDefault().IsEqualApprox(solid.Value)) &&
						panel.GradientBorder.HasValue && panel.GradientBorder.Value.IsEqualApprox(gradient),
						$"Selecting {id} gave {node.Id} incorrect solid or gradient border colors");
				}
			}
			async System.Threading.Tasks.Task Pick(string id)
			{
				ClickMap(Card(id));
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(detailTitle.IsVisibleInTree() && detailTitle.Text == L10n.Text(ResearchManager.GetNode(id).Name) &&
					(enqueue.IsVisibleInTree() || withdraw.IsVisibleInTree()), $"Clicking {id} did not open its research details");
				RequireHighlight(id);
			}
			var features = (Label)tree.FindChild("UnlockedFeatures", true, false);
			string plots = L10n.Format("ui.buy_more_plots_allowances_stack_land_costs_extra", 3);
			string backpackStack = L10n.Format("ui.items_per_slot", 10, 20);
			void RequireFeatures(params string[] expected) => Require(features.IsVisibleInTree() == (expected.Length != 0) &&
				features.Text == string.Join("\n", expected), $"Unexpected visible feature rewards: '{features.Text}'");

			var initialMapRect = mapViewport.GetGlobalRect();
			await Pick("L02");
			Require(detail.IsVisibleInTree() && initialMapRect.Encloses(detail.GetGlobalRect()) && mapViewport.GetGlobalRect() == initialMapRect,
				"The floating inspector must stay inside the map viewport without resizing it");
			RequireFeatures(L10n.Format("ui.unlock_backpack_slots_items_per_slot", 4, 10));
			var backpackTech = ResearchManager.GetNode("L02");
			Require(backpackTech.Category == ResearchCategory.Logistics && backpackTech.Prerequisites.SequenceEqual(["L01"]) &&
				backpackTech.RequiredFunds == 220 && !enqueue.Disabled, "Backpack was not offered after basic logistics for 220 credits");
			await Pick("P02");
			RequireFeatures();
			Require(!enqueue.Disabled && world.Money == 8000 && !Unlocked("P02"), "Selecting a fundable technology purchased it");
			ClickMap(Card("P02"), doubleClick: true);
			Require(world.Money == 8000 && !Unlocked("P02"), "Double-click bypassed explicit funding");
			var processor = (Control)tree.FindChild(nameof(BuildingKind.Processor), true, false);
			tree.GetNode<ScrollContainer>("%DetailScroll").EnsureControlVisible(processor);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var tip = main.GetNode<Control>("UI/info_canvas/HoverInfo");
			viewport.PushInput(new InputEventMouseMotion { Position = processor.GetGlobalRect().GetCenter() }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var body = tip.GetNode<RichTextLabel>("Body");
			Require(tip.Visible && tip.GetNode<Control>("Divider").IsVisibleInTree(),
				"Building hover did not show in info_canvas");
			Require(body.Size.Y >= body.GetContentHeight() && body.Size.Y <= body.GetContentHeight() + 1 && body.GetRect().End.Y <= tip.Size.Y,
				"Hover kept the height for a previous width or clipped the wrapped body");
			var progressBar = Frame("P02").GetNode<ProgressBar>("%Progress");
			Require(!progressBar.IsVisibleInTree(), "An idle, unstarted technology showed a progress bar");
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == "P02" && !Unlocked("P02") && world.Money == 8000, "Funding must enqueue without debiting credits");
			Require(progressBar.IsVisibleInTree() && progressBar.Ratio == 0, "Enqueue did not immediately show an empty progress track");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			RequireHighlight("P02");
			int firstPayment = FundsCost("P02") / 2;
			SpendBank(firstPayment);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(progressBar.IsVisibleInTree() && Mathf.IsEqualApprox(progressBar.Ratio, (double)firstPayment / FundsCost("P02")),
				"Card progress did not advance while the same project stayed at the head");
			SpendBank(FundsCost("P02") - firstPayment);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Credits afterP02 = 8000 - FundsCost("P02");
			Require(Unlocked("P02") && !Unlocked("P03") && enqueue.Disabled && world.Money == afterP02 && research.Queue.Count == 0,
				"P02 did not finish and debit its exact funding over research ticks");
			Require(!progressBar.IsVisibleInTree(), "Completed technology retained a progress bar");
			Require(funds.Text == afterP02.ToString(), "Research spending did not update the shared funds balance");
			RequireHighlight("P02");
			Click(viewport, enqueue);
			Require(world.Money == afterP02, "Repeated click charged an already-owned technology");
			var sampleLock = map.GetNode<Control>("LockM25");
			Require(Frame("M25").IsVisibleInTree() && sampleLock.IsVisibleInTree() &&
				sampleLock.GetGlobalRect().GetCenter().IsEqualApprox(Frame("M25").GetGlobalRect().GetCenter()) &&
				!Card("M25").IsVisibleInTree() && Card("M25").Disabled,
				"A card with unmet prerequisites did not show a centered lock on an inactive frame");
			ClickMap(sampleLock);
			ClickMap(sampleLock, doubleClick: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(tree.FindChild(nameof(BuildingKind.Processor), true, false) is MachineThumbControl && enqueue.Disabled && world.Money == afterP02,
				"A card with an unmet prerequisite changed the selected details or charged funds");
			await Pick("P03");
			Require(!Unlocked("K01") && tree.FindChild(nameof(BuildingKind.Assembler), true, false) is MachineThumbControl &&
				requiredLabel.Text.Contains(FundsCost("P03").ToString()) && !enqueue.Disabled, "Assembly was not offered after P02 alone");
			Click(viewport, enqueue);
			SpendBank(FundsCost("P03"));
			Require(Unlocked("P03") && world.Money == afterP02 - FundsCost("P03") && ResearchSystem.CompleteCredit("M12") && !research.TryEnqueue("M25"),
				"Motor research did not depend only on assembly or admitted a transceiver without crystals");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(sampleLock.IsVisibleInTree() && ResearchSystem.CompleteCredit("K01"), "One prerequisite revealed the transceiver card");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!sampleLock.IsVisibleInTree() && Card("M25").IsVisibleInTree() && ResearchSystem.CompleteCredit("M25") && ResearchSystem.CompleteCredit("K03"),
				"Completing both prerequisites did not reveal the transceiver and let an empty factory buy the station");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("M08");
			Require(enqueue.Disabled && requiredLabel.Text.Contains(DataCost("M08").ToString()) && Frame("M08").Modulate.R < 1,
				"M08 did not appear dimmed or show its station gate and data requirement");
			ClickMap(Card("M08"), doubleClick: true);
			Require(research.Queue.Count == 0, "Double-click enqueued without a station");
			await Pick("L05");
			Require(Card("L05").GlobalPosition.X == Card("M08").GlobalPosition.X && enqueue.Disabled,
				"Buyer research was not in the first post-station column or was available without a station");
			var station = BuildStation(world, new Vector2I(0, 2));
			await Pick("L05");
			Require(!Unlocked("K04") && !enqueue.Disabled && requiredLabel.Text.Contains(DataCost("L05").ToString()),
				"Buyer research could not be started as soon as the station was built");
			await Pick("T00");
			RequireFeatures(L10n.Format("ui.central_plot_expansion", 3, 5));
			Click(viewport, enqueue);
			SpendBank(FundsCost("T00"));
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("T01");
			RequireFeatures(L10n.Format("ui.central_plot_expansion", 5, 7));
			await Pick("M29");
			RequireFeatures(L10n.Format("ui.data_capacity", (Credits)1000, (Credits)3000));
			Click(viewport, enqueue);
			FundAndAdvance(999);
			Require(!Unlocked("M29") && research.StoredDataCapacity == 1000 && research.CurrentProgress == 999,
				"An unfinished storage technology changed capacity");
			FundAndAdvance(1);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(Unlocked("M29") && research.StoredDataCapacity == 3000 && ShowsResearchBalance(data, 0),
				"Completing storage research did not update the global capacity while the data balance stayed at zero");
			await Pick("M08");
			Credits stationFunds = world.Money;
			Require(!station.PendingPurchase && !enqueue.Disabled && Frame("M08").Modulate == Colors.White && research.Queue.Count == 0,
				"A paid research station did not brighten and enable the selected technology");
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == "M08" && withdraw.IsVisibleInTree() && !Unlocked("M08") && world.Money == stationFunds,
				"Enqueue charged cash or granted the project before study");
			FundAndAdvance(13);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Click(viewport, withdraw);
			Require(research.Queue.Count == 0 && research.StoredData == 0 && enqueue.IsVisibleInTree() &&
				tree.GetNode<Label>("%NodeProgress").Text == L10n.Format("ui.progress", (Credits)13, (Credits)DataCost("M08")) &&
				Frame("M08").GetNode<Label>("%Data").Text == $"13/{DataCost("M08")}", "Withdrawing must retain progress on the card and in its details");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Click(viewport, enqueue);
			ClickMap(map.GetNode<Control>("LockM15"), doubleClick: true);
			Require(research.Queue.SequenceEqual(new[] { "M08" }) && research.CurrentProgress == 13, "Resuming lost progress or unlocked a dependent");
			FundAndAdvance(DataCost("M08") - 13);
			CompleteResearch("M09", "M15", "M16", "M17", "M18", "P04");
			Require(research.TryEnqueue("K04"), "Could not begin basic compression");
			FundAndAdvance(DataCost("K04") + 1);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!overlayQueue.IsVisibleInTree() && chart.OffsetTop == emptyMapTop,
				"Completing the head did not clear the queue strip");
			Require(ShowsResearchBalance(data, 1), "The global readout did not show the banked research data and its capacity");
			Require(!Card("K05").IsVisibleInTree() && Card("M19").IsVisibleInTree(), "Compression revealed packing early or hid the optional branch");
			CompleteResearch("M19");
			Require(!research.TryEnqueue("P06"), "Heat sinks alone unlocked fast assembly without the cargo drive technology");
			CompleteResearch("M23", "M24");
			await Pick("M30");
			Click(viewport, enqueue);
			SpendBank(research.StoredData);
			FundAndAdvance(DataCost("M30") - research.CurrentProgress);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("P07");
			Click(viewport, enqueue);
			FundAndAdvance(DataCost("P07"));
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("P06");
			Require(!enqueue.Disabled && !Unlocked("K05"), "Fast assembly was gated on packing instead of cargo drive research");
			await Pick("K05");
			Require(requiredLabel.Text == ((Credits)DataCost("K05")).ToString(), "Project cost included banked data instead of the research requirement");
			Require(!enqueue.Disabled, "Completing the head did not make its dependent selectable");
			Click(viewport, enqueue);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(research.CurrentProgress == 0 && requiredLabel.Text == ((Credits)DataCost("K05")).ToString(),
				"Starting research must preserve the project cost and wait for a world tick");
			ClickMap(Card("K04"), doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { "K05" }), "Double-click on a completed project changed the queue");
			await Pick("L05");
			var dragFrom = Card("M23").GetGlobalRect().GetCenter();
			var chartRect = mapViewport.GetGlobalRect();
			if (!chartRect.HasPoint(dragFrom) || detail.GetGlobalRect().HasPoint(dragFrom))
			{
				map.Position += chartRect.GetCenter() - dragFrom;
				dragFrom = chartRect.GetCenter();
			}
			var dragTo = dragFrom + new Vector2(-48, 0);
			var mapBeforeDrag = map.GlobalPosition;
			var detailBeforeDrag = requiredLabel.GetGlobalRect();
			viewport.PushInput(new InputEventMouseMotion { Position = dragFrom }, inLocalCoords: true);
			viewport.PushInput(new InputEventMouseButton { Position = dragFrom, ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = true }, inLocalCoords: true);
			viewport.PushInput(new InputEventMouseMotion { Position = dragTo, Relative = dragTo - dragFrom, ButtonMask = MouseButtonMask.Left }, inLocalCoords: true);
			viewport.PushInput(new InputEventMouseButton { Position = dragTo, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
			Require(map.GlobalPosition != mapBeforeDrag && requiredLabel.GetGlobalRect() == detailBeforeDrag &&
				requiredLabel.Text.Contains(DataCost("L05").ToString()) && research.Queue.SequenceEqual(new[] { "K05" }),
				"Dragging a research card should move only the map, without selecting or enqueuing the card");
			Require(research.Queue.Count == 1 && !enqueue.Disabled, "Selecting an available branch changed the queue");
			var activeRect = overlayQueue.GetNode<Control>("Entry0").GetGlobalRect();
			ClickMap(Card("L05"), doubleClick: true);
			Require(Frame("L05").GetNode<ProgressBar>("%Progress").IsVisibleInTree(), "Double-click did not show the waiting project's progress track");
			ClickMap(Card("L05"), doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { "K05", "L05" }), "Native double-click did not append exactly one branch project");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			RequireHighlight("L05");
			var waitingRect = overlayQueue.GetNode<Control>("Entry1").GetGlobalRect();
			Require(overlayQueue.IsVisibleInTree() && overlayQueue.GetNode<Control>("Entry0").GetGlobalRect() == activeRect &&
				Mathf.IsEqualApprox(activeRect.End.X, overlay.GetGlobalRect().End.X - 16f) && waitingRect.End.X < activeRect.Position.X &&
				overlayQueue.GetNode<Label>("Entry0/Progress").Visible && !overlayQueue.GetNode<Label>("Entry1/Progress").Visible,
				"Adding a waiting project did not keep the active research pinned at the right edge");
			Require(mapViewport.GetGlobalRect().Position.Y >= overlayQueue.GetGlobalRect().End.Y, "Research map overlapped the queue strip");
			Require(!research.TryEnqueue("M20") && !research.TryEnqueue("M26") && Unlocked("M23") && Unlocked("M24"),
				"Gold and diamonds must wait for K05 after silicon research");
			FundAndAdvance(DataCost("K05") - research.CurrentProgress + DataCost("L05"));
			Require(!research.TryEnqueue("P05"), "Advanced assembly bypassed the control board route");
			CompleteResearch("M20", "M22", "M28");
			CompleteResearch("M26", "P05", "K06");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			// Reapply the real camera after ClickMap temporarily positioned distant cards for input fixtures.
			Scroll(MouseButton.WheelUp);
			var mapPosition = map.Position;
			var detailPosition = enqueue.GetGlobalRect().Position;
			Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.D, Pressed = true });
			try
			{
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(map.Position.X < mapPosition.X && enqueue.GetGlobalRect().Position == detailPosition,
					"WASD must move the map without moving the detail panel");
			}
			finally
			{
				Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.D, Pressed = false });
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!Input.IsPhysicalKeyPressed(Key.D), "Pan input was still pressed before switching workspaces");
			CompleteResearch("T01");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("T02");
			RequireFeatures(L10n.Format("ui.central_plot_expansion", 7, 9), plots);
			CompleteResearch("T02");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("T03");
			RequireFeatures(L10n.Format("ui.buy_more_plots_allowances_stack_land_costs_extra", 6));
			CompleteResearch("T03");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("T04");
			RequireFeatures(L10n.Text("ui.all_plot_purchases"));
			await Pick("L02");
			Credits moneyBeforeBag = world.Money;
			Click(viewport, enqueue);
			Click(viewport, enqueue);
			Require(research.Queue.SequenceEqual(new[] { "L02" }) && world.Money == moneyBeforeBag, "Repeated clicks duplicated the credit project or charged upfront");
			SpendBank(backpackTech.RequiredFunds);
			Require(world.Money == moneyBeforeBag - backpackTech.RequiredFunds && world.Inventory.SlotCount == 4, "Late backpack purchase was blocked or charged twice");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("L09");
			RequireFeatures(L10n.Format("ui.backpack_slots", 4, 8));
			Click(viewport, enqueue);
			FundAndAdvance(ResearchManager.GetNode("L09").RequiredData);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("L10");
			RequireFeatures(backpackStack);
			await Pick("L06");
			RequireFeatures(plots, backpackStack);
			var itemRewards = (Control)tree.FindChild("UnlockedItems", true, false);
			var recipeRewards = (Control)tree.FindChild("UnlockedRecipes", true, false);
			Require(itemRewards.IsVisibleInTree() && itemRewards.GetChildCount() == 1 && itemRewards.GetChild(0) is ItemInfo &&
				recipeRewards.IsVisibleInTree() && recipeRewards.GetChildCount() == 2 && recipeRewards.GetChildren().All(child => child is RecipeInfo),
				"A mixed feature grant hid its item or recipe rewards");
			Require(tree.FindChild(nameof(BuildingKind.Uploader), true, false) is MachineThumbControl && requiredLabel.Text.Contains("200") &&
				!MachineManager.Instance.IsUnlocked(BuildingKind.Uploader), "The logistics node did not show the independently priced uploader");
			// Drag to the horizontal limit with the inspector open. At both zoom extremes the last column
			// must fit on the map to the left of the inspector, not behind it or beyond the clip edge.
			foreach (float factor in new[] { 0.01f, 100f })
			{
				var from = mapViewport.GetGlobalRect().GetCenter();
				viewport.PushInput(new InputEventMagnifyGesture { Position = from, Factor = factor }, true);
				Require(Mathf.IsEqualApprox(map.Scale.X, factor < 1 ? 0.25f : 1.8f),
					$"Research zoom did not reach its limit: {map.Scale.X}");
				foreach (var category in new[] { "Industry", "Resource", "Logistics", "Trade" })
				{
					var divider = tree.GetNode<Control>($"%{category}Divider");
					var transform = viewport.GetFinalTransform() * divider.GetGlobalTransformWithCanvas();
					Require(Mathf.Abs(divider.Size.Y * transform.Y.Length() - 2f) < 0.001f &&
						Mathf.Abs(transform.Origin.Y - Mathf.Round(transform.Origin.Y)) < 0.001f,
						$"{category} divider changed pixel thickness or lost pixel alignment at {map.Scale.X:P0}");
				}
				var to = from - Vector2.Right * (map.Size.X * map.Scale.X + mapViewport.Size.X);
				viewport.PushInput(new InputEventMouseButton { Position = from, ButtonIndex = MouseButton.Left, Pressed = true }, true);
				viewport.PushInput(new InputEventMouseMotion { Position = to, Relative = to - from, ButtonMask = MouseButtonMask.Left }, true);
				viewport.PushInput(new InputEventMouseButton { Position = to, ButtonIndex = MouseButton.Left }, true);
				var last = cards.MaxBy(card => card.GlobalPosition.X)!.GetParent<Control>().GetGlobalRect();
				Require(last.End.X < detail.GetGlobalRect().Position.X && last.Position.X >= mapViewport.GlobalPosition.X,
					$"Rightmost technology is hidden at {map.Scale.X:P0} zoom: card={last}, inspector={detail.GetGlobalRect()}");
			}
			Click(viewport, factoryTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) == workshop && workshop.IsTimePaused && workshop.GetCameraPosition() == cameraPosition &&
				workshop.GetZoom() == zoom && factoryTab.Active && !researchTab.Active,
				$"Returning did not restore the workshop state: scene={host.GetChild(0).Name}, pause={workshop.IsTimePaused}, " +
				$"camera={workshop.GetCameraPosition()} expected {cameraPosition}, zoom={workshop.GetZoom()} expected {zoom}, tabs={factoryTab.Active}/{researchTab.Active}");
			CheckCategory(hud, 0, BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource,
				BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource, BuildingKind.Market, BuildingKind.Buyer);
			CheckCategory(hud, 1, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			PressE();
			Require(backpack.IsVisibleInTree() && backpack.FindChild("BagSlot7", true, false) != null && world.Inventory.SlotCount == 8,
				"Purchasing L09 did not expand the backpack view to eight slots");
			PressE();
			CheckCategory(hud, 3, BuildingKind.ResearchLab);
			Require(world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0), "Unlocked furnace cannot be placed");
			workshop.Select((int)BuildingKind.Assembler);
			workshop.Place((int)BuildingKind.Assembler, Vector2I.Right);
			Require(world.At(Vector2I.Right)?.Kind == BuildingKind.Assembler,
				"Newly unlocked assembler could not be placed");

			workshop.SetTimePaused(false);
			workshop.Select((int)BuildingKind.Belt);
			viewport.PushInput(new InputEventKey { Keycode = Key.Y, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(tree.IsVisibleInTree(), "Y did not open research while placing a building");
			Require(map.Scale.IsEqualApprox(Vector2.One * 0.65f) && tree.GetNode<Label>("%ZoomReadout").Text == "65%",
				"Reopening research retained the previous zoom instead of restoring 65%");
			long playTime = manager.PlayTimeTicks, worldTick = world.CurrentTick;
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			Require(world.CurrentTick > worldTick && world.CurrentTick - worldTick == manager.PlayTimeTicks - playTime,
				"Running research must advance the same factory and session clock together");
			viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!tree.IsVisibleInTree() && board.IsVisibleInTree() && !workshop.IsTimePaused && workshop.GetSelection() == (int)BuildingKind.Belt,
				"Esc did not restore running time and the placement selection from the research tree");
			Require(ShowsMode("ui.build_mode"), "Returning from research did not restore the world mode");

			Click(viewport, blueprintTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(blueprintTab.Active && !factoryTab.Active &&
				((Control)workshop.FindChild("BlueprintPanel", recursive: true, owned: false)).IsVisibleInTree(),
				"The blueprint workspace tab did not reveal the blueprint workbench");
			Require(resources.IsVisibleInTree() && funds.Text == world.Money.ToString() && ShowsMode("ui.inspect_mode"),
				"Blueprint editing lost the session balance or showed the world mode");
			viewport.PushInput(new InputEventKey { Keycode = Key.X, Pressed = true }, inLocalCoords: true);
			Require(ShowsMode("ui.demolish_mode"), "Blueprint demolition did not update the global status");
			Click(viewport, factoryTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(factoryTab.Active && !((Control)workshop.FindChild("BlueprintPanel", recursive: true, owned: false)).IsVisibleInTree(),
				"The factory workspace tab did not restore the factory floor");
			Require(ShowsMode("ui.build_mode"), "Returning from blueprints did not restore the world mode");
		}
		finally
		{
			viewport.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			manager.EndSession();
			research.Reset();
		}
	}

	private static void CheckCategory(WorkshopHud hud, int index, params BuildingKind[] expected)
	{
		var tab = (TactileTabButton)hud.FindChild($"Category{index}", true, false);
		tab.EmitSignal(BaseButton.SignalName.Pressed);
		var cards = hud.FindChild("BuildCards", true, false).GetChildren().Cast<BuildCard>();
		Require(tab.Active && cards.Select(card => card.Kind).SequenceEqual(expected), $"Incorrect build cards in {tab.Text}");
	}

	private static void Click(Viewport viewport, Control control, bool doubleClick = false) =>
		Click(viewport, control.GetGlobalRect().GetCenter(), doubleClick);

	private static void Click(Viewport viewport, Vector2 point, bool doubleClick = false)
	{
		viewport.PushInput(new InputEventMouseMotion { Position = point }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = doubleClick }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
	}

	private async System.Threading.Tasks.Task TestResearchSaveRoundTrip()
	{
		var research = ResearchManager.Instance;
		var manager = GameManager.Instance;

		string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"boxtory-research-{Guid.NewGuid():N}");
		var saveManager = SaveManager.Instance;
		string previousDirectory = saveManager.SaveDirectoryPath;
		try
		{
			saveManager.SaveDirectoryPath = directory;
			Require(saveManager.TryStartNewSavedSession(1, "research round trip"), "Could not start a new saved session");
			var world = manager.ActiveWorld!;
			Require(world.Width == FactoryWorld.MapWidth && world.Height == FactoryWorld.MapHeight && world.PurchasedPlotCount == 0 && world.Money == 200 && world.Buildings.Count == 0,
				"Fresh session did not start on an empty land map with 200 credits");
			Require(Unlocked("K00") && !research.TryEnqueue("K00") && !research.TryEnqueue("K03") && world.Money == 200,
				"A starting or out-of-order technology changed the queue or balance");
			Require(world.Money < FundsCost("P03") && research.TryEnqueue("P03") && world.Money == 200,
				"A fresh factory must be able to start a credit project below its full price");
			research.Reset();
			var supply = Place(world, BuildingKind.CopperSource, FactoryWorld.PlotCenter(0) + new Vector2I(-1, -1));
			Place(world, BuildingKind.Furnace, FactoryWorld.PlotCenter(0) + new Vector2I(0, -1));
			Place(world, BuildingKind.Market, FactoryWorld.PlotCenter(0) + new Vector2I(1, -1));
			Require(supply.RemainingStock == 10 && world.Money == 135 && manager.Funds == 135,
				"The first production line did not consume 65 credits and start with ten ore");
			world.AdvanceTicks(1200);
			Require(world.At(supply.Cell) == null && world.Earned == 30 && world.Money == 165 && manager.Funds == 165,
				"The first shipment did not exhaust its crate and credit 30");
			for (int batch = 0; batch < 9; batch++)
			{
				Place(world, BuildingKind.CopperSource, supply.Cell);
				world.AdvanceTicks(1200);
			}
			Require(research.SpeedPerTick == 1 && world.Money == 255 && research.TryEnqueue("P02") && world.Money == 255, "Credit research must start without upfront payment before station commissioning");
			world.AdvanceTicks(1);
			Require(research.CurrentProgress == 1 && world.Money == 254 && saveManager.SaveCurrentGame() && saveManager.TryLoadGame(1, out var resumed) && resumed != null,
				"Partial credit project could not be saved");
			world = manager.ActiveWorld!;
			Require(research.CurrentProject?.Id == "P02" && research.CurrentProgress == 1 && world.Money == 254 && world.ResearchCreditsPerSecond == 1 && world.NetCreditsPerSecond == -1,
				"Reload lost progress, rolling credit consumption or charged credits again");
			world.AdvanceTicks(190);
			Require(research.CurrentProgress == 191 && world.Money == 64 && !Unlocked("P02"), "Research did not continue below the price of a starter line");
			Place(world, BuildingKind.CopperSource, supply.Cell);
			world.AdvanceTicks(1200);
			Require(Unlocked("P02") && world.Money == 45 && !research.TryEnqueue("P02") && research.Queue.Count == 0,
				"Finishing the credit project or selling the final crate settled the wrong balance");

			Require(MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && ItemManager.Instance.IsUnlocked("copper_wire") &&
				RecipeManager.Instance.IsUnlocked("copper_wire") && !RecipeManager.Instance.IsUnlocked("gravity_wave_transceiver"),
				"P02 did not grant its own machine, product and recipe independently of later research");
			var funded = world.Serialize();
			var remainingPaid = StationTechnologies.Where(id => id != "P02").ToArray();
			int stationPrice = MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).Price;
			funded.Money = remainingPaid.Sum(FundsCost) + stationPrice;
			world = FactoryWorld.Deserialize(funded);
			manager.AttachSession(1, "research round trip", manager.PlayTimeTicks, world);
			Require(remainingPaid.All(ResearchSystem.CompleteCredit) && world.Money == stationPrice &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Assembler) && MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) &&
				ItemManager.Instance.IsUnlocked(ResearchManager.TransceiverId) && RecipeManager.Instance.IsUnlocked(RecipeManager.StudyRecipeId),
				"Paid research did not grant its equipment and wildcard study at the expected price");
			var lab = BuildStation(world, FactoryWorld.PlotCenter(0));
			Require(world.Money == 0 && !lab.PendingPurchase && !Unlocked("M08") && !Unlocked("M09") && !Unlocked("M23"),
				"Commissioning the station with its transceiver charged the wrong price or granted research");
			CompleteResearch(EngineTechnologies);
			CompleteResearch("K04", "M30", "M23", "M24");
			Require(research.TryEnqueue("P07"), "Could not begin cargo drive research");
			FundAndAdvance(DataCost("P07") + 300);
			long studySpend = world.ResearchDataPerSecond;
			Require(research.StoredData == 300 && saveManager.SaveWorld(1, world, "banked research", manager.PlayTimeTicks),
				"Could not save banked data");
			research.Reset();
			Require(saveManager.TryLoadGame(1, out var banked) && banked != null && banked.ResearchDataPerSecond == studySpend && studySpend > 0 && research.StoredData == 300 &&
				research.Queue.Count == 0 && research.CurrentProgress == 0, "Save did not restore banked data independently of queue progress");
			world = banked!;
			lab = world.At(lab.Cell)!;
			Require(research.TryEnqueue("K05") && research.CurrentProgress == 0 && research.StoredData == 300 && research.TryEnqueue("L05"),
				"Restored banked data must remain available until a research tick");
			SpendBank(300);
			FundAndAdvance(687);
			Feed(lab, Sample());
			AdvanceUntilStudying(world, lab);
			world.AdvanceTicks(9);
			research.SetResearchValue(SampleId, 25); // Captured work keeps its duration and per-tick output.
			research.SetResearchValue(ItemManager.CopperOreId, 0);
			Require(saveManager.SaveWorld(1, world, "research round trip", GameManager.Instance.PlayTimeTicks), "SaveWorld failed");

			// Clear the singleton so the assertions below can only succeed from the slot's saved state.
			ResearchManager.Instance.Reset();
			Require(research.GetResearchValue(SampleId) == SampleYield && !Unlocked("P02") && !Unlocked("K04"),
				"Reset did not clear purchased technology and restore prototype yield");

			if (!saveManager.TryLoadGame(1, out var loaded) || loaded == null)
				throw new InvalidOperationException("TryLoadGame failed");
			Require(loaded.Money == 0 && loaded.Earned == 330 && manager.Funds == 0 &&
				Unlocked("P02") && Unlocked("P03") && Unlocked("K03") && Unlocked("K04") && !Unlocked("K05") &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && MachineManager.Instance.IsUnlocked(BuildingKind.Assembler) &&
				MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) && ItemManager.Instance.IsUnlocked(SampleId) &&
				RecipeManager.Instance.IsUnlocked(RecipeManager.StudyRecipeId) && research.CurrentProgress == 996 &&
				research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.StoredData == 0, "Save did not restore cash, paid unlocks, FIFO order and head progress");
			var loadedLab = loaded.At(lab.Cell);
			Require(loadedLab is { Kind: BuildingKind.ResearchLab, PendingPurchase: false, ProcessingDurationTicks: SampleYield, ProcessingElapsedTicks: 9 } &&
				research.GetResearchValue(SampleId) == 25 && research.GetResearchValue(ItemManager.CopperOreId) == 0 && research.GetResearchValue(ItemManager.IronOreId) == 50,
				"Save did not preserve the active station and each item's independent research value");
			loaded.AdvanceTicks(SampleYield - 10);
			Require(research.CurrentProgress == 1086 && loadedLab!.IsProducing, "Restored stream lost or duplicated elapsed output");
			loaded.AdvanceTicks(1);
			Require(research.CurrentProgress == 1087 && research.GetResearchValue(SampleId) == 15,
				"Restored stream must emit one final data and decay exactly once");

			// The workbench must adopt the loaded session without re-rolling the research table.
			var workshop = GD.Load<PackedScene>("res://scene/workbench.tscn").Instantiate<Workshop>();
			AddChild(workshop);
			Require(research.CurrentProgress == 1087 && Unlocked("K03") && research.GetResearchValue(SampleId) == 15,
				"Entering the workshop reset restored research state");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			workshop.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

			string path = saveManager.GetSlotFilePath(1);
			var legacy = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path))!.AsObject();
			Require(legacy["version"]!.GetValue<int>() == SaveManager.CurrentSaveVersion, "New saves must identify the current catalog version");
			legacy["version"] = 10;
			string oldDocument = legacy.ToJsonString();
			System.IO.File.WriteAllText(path, oldDocument);
			Require(!saveManager.TryLoadGame(1, out var legacyWorld) && legacyWorld == null && manager.ActiveWorld == loaded &&
				research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentProgress == 1087 && Unlocked("K03") &&
				research.GetResearchValue(SampleId) == 15 && System.IO.File.ReadAllText(path) == oldDocument,
				"An incompatible catalog was loaded, altered the active session or rewrote the save");
		}
		finally
		{
			saveManager.SaveDirectoryPath = previousDirectory;
			GameManager.Instance.EndSession();
			ResearchManager.Instance.Reset();
			if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
		}
	}
}
