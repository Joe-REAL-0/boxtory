using System;
using System.Linq;
using Godot;

public partial class ResearchSystem : Node
{
	public override async void _Ready()
	{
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
			TestSharedLabSettlement();
			TestStudyExhaustion();
			TestStudyStorageCapacity();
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

	private const string SampleId = "gravity_wave_transceiver";
	internal const int SampleYield = 300; // Transceiver: five manufacturing steps from ore.
	private const int StudyTicks = 80;
	internal static readonly string[] StationTechnologies =
		["K01", "P02", "P03", "M12", "M25", "K03"];
	private static readonly string[] EngineTechnologies = ["M08", "M09", "M15", "M16", "M17", "M18", "P04"];
	private static readonly string[] AdvancedEngineTechnologies = ["M30", "P07", "M23", "M24", "K05", "M20", "M22", "M28", "M26", "P05"];
	internal static readonly string[] AllMachineTechnologies =
		[.. StationTechnologies, .. EngineTechnologies, "K04", .. AdvancedEngineTechnologies, "K06", "M19", "P06", "L02", "L06", "L04", "L05", "L08"];
	private static readonly string[] MainTechnologies = ["K00", "K01", "K03", "K04", "K05", "K06", "K07"];

	private static bool Unlocked(string id) => ResearchManager.Instance.IsUnlocked(ResearchManager.GetNode(id));
	private static int DataCost(string id) => ResearchManager.GetNode(id).RequiredData;
	private static int FundsCost(string id) => ResearchManager.GetNode(id).RequiredFunds;

	private static void CompleteResearch(params string[] projects)
	{
		var research = ResearchManager.Instance;
		foreach (string id in projects)
		{
			Require(research.Queue.Count == 0 && research.TryEnqueue(id), $"Could not start {id}");
			if (!Unlocked(id)) research.ApplyData(DataCost(id) - research.CurrentData);
			Require(Unlocked(id) && research.Queue.Count == 0, $"Could not finish {id}");
		}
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
		var size = ResearchMapLayout.CardSize;
		const float rowStep = ResearchMapLayout.RowStep, columnStep = ResearchMapLayout.ColumnStep;
		bool OnCenterline(float y) => y % rowStep == rowStep / 2;
		foreach (var (id, pos) in layout.Positions)
			Require(pos.X % columnStep == 0 && OnCenterline(pos.Y + size.Y / 2), $"{id} is off the research grid.");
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
			!recipes.TryGetInfo(RecipeManager.SourceId(reservedOre), out _) && !recipes.TryGetInfo(RecipeManager.PurchaseId(reservedOre), out _),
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
		Require(definitions.Count(recipe => recipe.Id.StartsWith("sale:", StringComparison.Ordinal)) == 29 &&
			definitions.Count(recipe => recipe.Id.StartsWith("source:", StringComparison.Ordinal)) == 6 && recipes.PurchaseRecipes.Count == 6,
			"Wrong sale or natural-supply recipe count");
		var studies = MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).Recipes;
		Require(studies.Count == 1 && studies[0].Id == RecipeManager.StudyRecipeId && studies[0].DurationTicks == StudyTicks &&
			studies[0].Inputs.Count == 1 && studies[0].Inputs[0].Amount == 1 && studies[0].Inputs[0].WildcardIds.SequenceEqual([RecipeManager.AnyItemWildcard]) &&
			items.ItemIds.All(id => studies[0].Inputs[0].Matches(items.Create(id))) &&
			studies[0].Outputs.Count == 1 && studies[0].Outputs[0] is { ResourceId: RecipeManager.ResearchDataId, Amount: 1 } &&
			studies[0].ResearchOutputMultiplier == 1,
			"The station must have one wildcard study that produces research data, not cargo");
		foreach (var (id, expected) in new (string, int)[] {
			(ItemManager.CopperOreId, 50), (reservedOre, 50), (ItemManager.CopperIngotId, 100), ("copper_wire", 150),
			("copper_coil", 200), ("electric_motor", 250), (SampleId, SampleYield), (FoldingEngines.Level1Id, 300), (FoldingEngines.Level2Id, 350) })
			Require(items.GetInfo(id).ResearchValue == expected && research.GetResearchValue(id) == expected, $"Wrong initial research value for {id}: expected {expected}");
		Require(research.AdjustResearchValue(SampleId, -10) == SampleYield - 10, "AdjustResearchValue failed");
		research.SetResearchValue(SampleId, 5000);
		Require(research.GetResearchValue(SampleId) == 5000, "SetResearchValue failed");
		research.Reset();
		Require(research.GetResearchValue(SampleId) == SampleYield, "Reset did not restore the sample yield");
		var nodes = ResearchManager.Nodes;
		string[] initial = ["K00", "M01", "P01", "L01", "L03"];
		(string Id, int Price, string[] Parents)[] paid = [
			("K01", 110, ["K00"]), ("P02", 110, ["P01"]), ("P03", 150, ["P01"]), ("M12", 280, ["P03"]),
			("M25", 500, ["M12", "K01"]), ("K03", 500, ["K01", "M25"]), ("L02", 150, ["L01"])];
		(string Id, int Price, string[] Parents)[] data = [
			("M08", 600, ["K03"]), ("M09", 400, ["K03", "M01"]), ("M15", 450, ["M08"]), ("M16", 650, ["M08", "M09"]),
			("M17", 750, ["M16"]), ("M18", 400, ["M15"]), ("P04", 1000, ["M17", "M18"]), ("K04", 1000, ["K03", "P04"]),
			("M30", 400, ["K04"]), ("P07", 600, ["M30"]), ("M23", 600, ["K04"]), ("M24", 900, ["M23"]), ("K05", 1500, ["K04", "P07"]), ("M20", 900, ["K05"]),
			("M22", 600, ["M20"]), ("M28", 1500, ["M22", "M24"]), ("M26", 1000, ["K05"]), ("P05", 2200, ["M26", "M28"]),
			("K06", 1800, ["K05", "P05"]), ("M19", 750, ["K04"]), ("P06", 500, ["M19", "P07"]), ("K07", 500, ["K06"]),
			("L06", 200, ["L02", "K03"]), ("L05", 800, ["K03", "L03"]), ("T01", 750, ["K03"]), ("M29", 1000, ["K03"]), ("L04", 1750, ["K04"]),
			("L08", 1500, ["K04"]), ("L09", 750, ["K04", "L02"]), ("T02", 1500, ["K04", "T01"]),
			("L10", 1500, ["L09", "K05"]), ("T03", 3000, ["K05", "T02"]), ("T04", 5000, ["K06", "T03"])];
		Require(nodes.Count == 45 && nodes.Select(node => node.Id).ToHashSet().SetEquals(
			initial.Concat(paid.Select(entry => entry.Id)).Concat(data.Select(entry => entry.Id))) &&
			nodes.Where(node => research.IsUnlocked(node)).Select(node => node.Id).ToHashSet().SetEquals(initial) &&
			initial.All(id => ResearchManager.GetNode(id) is { IsStartingTechnology: true, Prerequisites.Count: 0 }),
			"Wrong demo catalog or starting technologies");
		foreach (var (id, price, parents) in paid.Concat(data))
		{
			var node = ResearchManager.GetNode(id);
			bool cash = paid.Any(entry => entry.Id == id);
			Require(node.RequiredFunds == (cash ? price : 0) && node.RequiredData == (cash ? 0 : price) &&
				node.Prerequisites.Count == parents.Length && parents.All(node.Prerequisites.Contains), $"Wrong price or direct prerequisites for {id}");
		}
		Require(StationTechnologies.Sum(FundsCost) == 1650 && EngineTechnologies.Sum(DataCost) + DataCost("K04") == 5250 &&
			DataCost("M30") + DataCost("P07") + DataCost("K05") == 2500 &&
			AdvancedEngineTechnologies.Sum(DataCost) + DataCost("K06") == 12000 && DataCost("K07") == 500 &&
			DataCost("M19") + DataCost("P06") == 1250, "Wrong main or optional route budget");
		var storage = ResearchManager.GetNode("M29");
		Require(storage.Name == "科研数据扩容" && storage.Category == ResearchCategory.Resource && storage.RequiredData == 1000 &&
			storage.Prerequisites.SequenceEqual(["K03"]) && !research.HasPrerequisites(storage) && research.StoredDataCapacity == 1000,
			"Research storage must start at 1000 with a 1000-data expansion available after K03");
		foreach (var node in nodes)
		{
			ResearchFeature[] expected = node.Id switch {
				"T01" or "T02" or "T03" or "T04" => [ResearchFeature.PlotPurchases],
				"L02" => [ResearchFeature.Backpack], "L09" => [ResearchFeature.BackpackSlots],
				"L10" => [ResearchFeature.BackpackStack], "M29" => [ResearchFeature.DataStorage], _ => []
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
			var furnace = Place(world, BuildingKind.Furnace, new(7, 7), 2);
			Require(furnace.TrySelectRecipe(RecipeManager.IronSmeltingId) &&
				world.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Market, Rotation = 2 }, new(6, 7)) && world.Money == 55,
				"Could not start the iron ingot line from 100 credits");
			void SellIronCrates(int count)
			{
				for (int i = 0; i < count; i++)
				{
					var crate = Place(world, BuildingKind.IronSource, new(8, 7), 2);
					world.AdvanceTicks(1200);
					Require(world.At(crate.Cell) == null, "Iron crate was not exhausted");
				}
			}
			SellIronCrates(7);
			Require(world.Money == 195 && research.TryPurchase("P02"), "Seven iron crates did not fund metal forming");
			// Move the empty market one cell down the line by undoing its placement at full price.
			Require(world.UndoEdit(), "Could not move the empty market");
			Place(world, BuildingKind.Market, new(5, 7), 2);
			var press = Place(world, BuildingKind.Processor, new(6, 7), 2);
			Require(press.TrySelectRecipe("iron_plate") && world.Money == 55, "Could not afford the plate line");
			SellIronCrates(48);
			Require(world.Money == 1975 && research.TryPurchase("P03") && research.TryPurchase("M12") && !research.TryPurchase("M25") &&
				research.TryPurchase("K01") && research.TryPurchase("M25"), "Iron plates did not fund both independent transceiver branches");

			// Reuse the plate press for rotors and the original furnace for intact crystals.
			Require(world.TryPlace(BuildingKind.Processor, press.Cell, 3) && press.TrySelectRecipe("iron_rotor") &&
				world.TryPlace(BuildingKind.Furnace, furnace.Cell, 3) && furnace.TrySelectRecipe("refined_singularity_crystal"),
				"Could not reconfigure the starter machines");
			Place(world, BuildingKind.IronSource, new(6, 9), 3);
			Require(Place(world, BuildingKind.Furnace, new(6, 8), 3).TrySelectRecipe(RecipeManager.IronSmeltingId), "Cannot smelt iron");
			Place(world, BuildingKind.CopperSource, new(9, 5), 2);
			Place(world, BuildingKind.Furnace, new(8, 5), 2);
			Require(Place(world, BuildingKind.Processor, new(7, 5), 2).TrySelectRecipe("copper_wire"), "Cannot draw copper wire");
			var coiler = Place(world, BuildingKind.Assembler, new(6, 5), 1);
			Require(coiler.TrySelectRecipe("copper_coil") && !coiler.CanAcceptAt(0, ItemManager.Instance.Create(ItemManager.CopperIngotId)),
				"The coil assembler must take wire, not ingots");
			for (int tick = 0; tick < 200 && !coiler.IsProducing; tick++) world.AdvanceTicks(1);
			Require(coiler.GetInputSlot(0) is { Occupied: 2, Item.Id: "copper_wire" } && coiler.ProcessingDurationTicks == 60,
				"Two copper wires must start one 60-tick coil batch");
			world.AdvanceTicks(60);
			Require(coiler.GetOutputSlot(0) is { Count: 1, Item.Id: "copper_coil" }, "The first wire batch did not yield one coil");
			Require(Place(world, BuildingKind.Assembler, new(6, 6)).TrySelectRecipe("electric_motor"), "Could not build the motor line");
			Place(world, BuildingKind.SingularityOreSource, new(7, 8), 3);
			var assembly = Place(world, BuildingKind.Assembler, new(7, 6));
			Require(assembly.TrySelectRecipe(SampleId), "Cannot assemble a transceiver before K03");
			for (int tick = 0; tick < 1200 && assembly.OutputCount == 0; tick++) world.AdvanceTicks(1);
			Require(assembly.GetOutputSlot(0) is { Count: 1, Item.Id: SampleId } && !Unlocked("K03") && !Unlocked("L02") &&
				!Unlocked("M08") && !Unlocked("M09") && !Unlocked("M23") && research.StoredData == 0,
				"Three ores must yield a sample without starting research or unlocking later technologies");
			Require(research.TryPurchase("K03") && world.Money == 160 && !research.TryEnqueue("M08"),
				"Buying the sixth technology did not leave enough to build the station or enabled the queue early");
			var lab = Place(world, BuildingKind.ResearchLab, new(8, 6));
			AdvanceUntilStudying(world, lab);
			world.AdvanceTicks(StudyTicks);
			Require(world.Money == 115 && research.Queue.Count == 0 && research.StoredData == SampleYield && research.GetResearchValue(SampleId) == SampleYield - 10,
				"The first assembled sample did not feed the empty station and bank its full yield");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestLandExpansionResearch()
	{
		var research = ResearchManager.Instance;
		var manager = GameManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		var initial = FactoryWorld.CreateForSession(manager).Serialize();
		initial.Money = 13_421_772_045L; // Eight plots plus the station.
		var world = FactoryWorld.Deserialize(initial);
		manager.AttachSession(1, "land research", 0, world);
		try
		{
			Place(world, BuildingKind.ResearchLab, new(5, 5));
			string[] ids = ["T01", "T02", "T03", "T04"];
			long price = 5_600;
			int[] order = [7, 4, 0, 6, 3, 1, 5, 2];
			Require(!world.TryPurchasePlot(0) && !world.TryPlace(BuildingKind.Belt, new(5, 4), 0), "Unresearched land was available");
			BlueprintBuildingData[] stamp = [new() { Kind = BuildingKind.Belt }, new() { Kind = BuildingKind.Belt, X = 1 }];
			Require(!world.EditPlaceGroup(stamp, new(9, 6)) && world.At(new(9, 6)) == null, "A stamp crossed into an unowned plot");
			for (int i = 0; i < ids.Length; i++)
			{
				var node = ResearchManager.GetNode(ids[i]);
				if (i > 0)
				{
					Require(!research.TryEnqueue(node.Id), $"{node.Id} was available before its main technology");
					if (i == 1) { CompleteResearch(EngineTechnologies); CompleteResearch("K04"); }
					if (i == 2) CompleteResearch("M30", "P07", "K05");
					if (i == 3) CompleteResearch("M23", "M24", "M20", "M22", "M28", "M26", "P05", "K06");
				}
				Require(research.UnlockedLandPairs == i && research.TryEnqueue(node.Id), $"Could not start expansion {node.Id}");
				research.ApplyData(node.RequiredData - 1);
				Require(research.UnlockedLandPairs == i && (i + 1 == ids.Length || !research.TryEnqueue(ids[i + 1])),
					$"Unfinished expansion {node.Id} unlocked land or dependent research");
				research.ApplyData(1);
				if (i == 0)
				{
					Require(world.AvailablePlotPurchases == 2 && Enumerable.Range(0, 8).All(world.CanPurchasePlot),
						"The first research did not offer every plot");
					var poorData = world.Serialize();
					poorData.Money = 5_599;
					var poor = FactoryWorld.Deserialize(poorData);
					Require(!poor.TryPurchasePlot(7) && poor.AvailablePlotPurchases == 2 && poor.Money == 5_599,
						"An unaffordable plot consumed a purchase opportunity");
				}
				if (i == 1) Require(world.AvailablePlotPurchases == 4, "Unused opportunities did not accumulate");
				int start = i == 1 ? 0 : i * 2;
				int end = i == 0 ? 0 : i * 2 + 2;
				for (int purchase = start; purchase < end; purchase++)
				{
					int plot = order[purchase];
					var cell = FactoryWorld.PlotOrigin(plot);
					var before = world.Money;
					int remaining = world.AvailablePlotPurchases;
					Require(world.NextPlotPrice == price && !world.CanPlace(BuildingKind.Belt, cell, 0) && world.TryPurchasePlot(plot) &&
						!world.TryPurchasePlot(plot) && world.Money == before - price && world.AvailablePlotPurchases == remaining - 1 &&
						world.CanPlace(BuildingKind.Belt, cell, 0), $"Incorrect cost, ownership or opportunity buying plot {plot}");
					price *= 8;
					if (purchase == 0)
					{
						var restored = FactoryWorld.Deserialize(world.Serialize());
						Require(restored.OwnsPlot(7) && restored.AvailablePlotPurchases == 3 && restored.CanPurchasePlot(4) &&
							restored.NextPlotPrice == price, "Reload lost ownership, opportunities or the next price");
					}
				}
				if (i > 0) Require(world.AvailablePlotPurchases == 0 && Enumerable.Range(0, 8).All(plot => !world.CanPurchasePlot(plot)),
					"Exhausted opportunities still allowed a purchase");
			}
			Require(research.UnlockedLandPairs == 4 && world.PurchasedPlotCount == 8 && world.Money == 0 &&
				world.CanPlace(BuildingKind.Belt, new(14, 14), 0) && !world.CanPlace(BuildingKind.Belt, new(15, 14), 0),
				"Full expansion did not stop at 15×15");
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
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "M30", "P07", "M23", "K05", "M20"]);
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
					crate.Definition.Variant == variant && crate.RemainingStock == count && crate.OutputCount == 1,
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
			Require(research.TryPurchase("L02") && !research.TryEnqueue("L06") && !MachineManager.Instance.IsUnlocked(BuildingKind.Uploader),
				"Buying the backpack bypassed the research station requirement for uploading");
			research.ImportUnlocks([.. StationTechnologies, "L02"]);
			Place(world, BuildingKind.ResearchLab, new(2, 3));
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
			Require(assembler.TrySelectRecipe(SampleId) && !assembler.CanAcceptAt(0, ItemManager.Instance.Create("box_core")) &&
				world.FeedMachine(assembler, ItemManager.Instance.Create("electric_motor"), 1) == 1 &&
				world.FeedMachine(assembler, ItemManager.Instance.Create("refined_singularity_crystal"), 1) == 1,
				"Transceiver assembly must use a motor and a refined crystal");
			world.AdvanceTicks(120);
			Require(uploader.InputCount == 1 && world.Inventory.Hand.Item == null && world.Earned == 0,
				"A full bag lost, sold or diverted the manufactured sample");
			world = FactoryWorld.Deserialize(world.Serialize());
			Require(world.Inventory.TakeFromBag(0, bulk: true), "Could not free the backpack slot");
			world.AdvanceTicks(1);
			Require(world.Inventory.Slot(0) is { Count: 1, Item.Id: SampleId } &&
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
			Stock(machine, "box_core", 2);
			Stock(machine, "box_housing", 1);
		}
		world.AdvanceTicks(1);
		Require(!a.IsProducing && !b.IsProducing && world.EngineUsage == 9, "Engine assembly started with only one housing");
		Stock(a, "box_housing", 1);
		Stock(b, "box_housing", 1);
		world.AdvanceTicks(1);
		Require(a.IsProducing && a.ProcessingDurationTicks == 120 && !b.IsProducing && world.EngineUsage == 10 && b.InputCount == 4,
			"Two assemblers claimed the last slot or the waiting assembler used materials");
		world = FactoryWorld.Deserialize(world.Serialize());
		Require(world.EngineUsage == 10 && world.At(a.Cell)!.IsProducing, "Restoring a job lost its engine reservation");
		for (int i = 0; i < 200 && !world.TryGetDelivery(world.At(belt.Cell)!, 0, out _, out _); i++) world.AdvanceTicks(1);
		Require(world.TryGetDelivery(world.At(belt.Cell)!, 0, out var engine, out _) && engine.Id == first && world.EngineUsage == 10,
			"The engine was lost, duplicated, or not shipped by the belt");
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(20);
		Require(world.Inventory.Slot(0) is { Count: 1, Item.Id: first } && world.AvailableEngines == new EngineStock(10, 0) &&
			world.EngineUsage == 10 && !world.At(b.Cell)!.IsProducing, "The shipped engine did not reach the backpack exactly once");
		Require(world.TryDiscardEngine(1), "Could not discard from a full stock");
		world.AdvanceTicks(1);
		Require(world.At(b.Cell)!.IsProducing && world.EngineUsage == 10, "Using an engine did not unblock the waiting assembler");

		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04", "M23", "M24", "M30", "P07", "M19", "P06", "L02", "L06"]);
		world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, UploadedEnginesLv1 = 10 });
		var preassembly = Place(world, BuildingKind.Assembler, Vector2I.Zero);
		var finalAssembly = Place(world, BuildingKind.Assembler, Vector2I.Right);
		uploader = Place(world, BuildingKind.Uploader, new Vector2I(2, 0));
		uploader.Machine!.UploadTargetSlot = 0;
		var pairing = Place(world, BuildingKind.Assembler, new(0, 2));
		var drive = Place(world, BuildingKind.Assembler, new(1, 2));
		Require(pairing.TrySelectRecipe("opposed_crystal_core") && drive.TrySelectRecipe("small_folding_engine") &&
			!pairing.CanAcceptAt(0, ItemManager.Instance.Create("singularity_wafer", 1)) &&
			!drive.CanAcceptAt(0, ItemManager.Instance.Create("opposed_crystal_core", 1)), "Cargo assembly must take loose parts before K05");
		Stock(pairing, "singularity_wafer", 1);
		Stock(pairing, "copper_foil", 1);
		Stock(drive, "etched_singularity_circuit", 1);
		world.AdvanceTicks(1);
		Require(!pairing.IsProducing && !drive.IsProducing, "Cargo assembly started without the second wafer or the paired core");
		Stock(pairing, "singularity_wafer", 1);
		world.AdvanceTicks(1);
		Require(pairing.IsProducing && pairing.ProcessingDurationTicks == 60, "Pairing did not start at the shared engine cap");
		for (int tick = 0; !drive.IsProducing && tick < 80; tick++) world.AdvanceTicks(1);
		Require(drive.IsProducing && drive.ProcessingDurationTicks == 80, "The cargo drive did not accept the paired core");
		world.AdvanceTicks(80);
		Require(drive.GetOutputSlot(0) is { Count: 1, Item.Id: "small_folding_engine" } && world.EngineUsage == 10,
			"Cargo drive assembly depended on an available factory-box engine slot");
		Require(preassembly.TrySelectRecipe("folding_iris") && finalAssembly.TrySelectRecipe("folding_engine_iris"), "Missing P06 assembly route");
		Require(uploader.CanAcceptAt(0, ItemManager.Instance.Create("folding_iris")) &&
			!finalAssembly.CanAcceptAt(0, ItemManager.Instance.Create("box_core")) &&
			!finalAssembly.CanAcceptAt(0, ItemManager.Instance.Create("singularity_battery")), "Fast assembly admitted a box core or battery");
		Stock(preassembly, "copper_heat_sink", 1);
		Stock(preassembly, "singularity_wafer", 2);
		Stock(finalAssembly, "electric_motor", 1);
		world.AdvanceTicks(1);
		Require(preassembly.IsProducing && preassembly.ProcessingDurationTicks == 60, "A full engine stock blocked non-engine preassembly");
		world.AdvanceTicks(65);
		Require(finalAssembly.InputCount == 2 && !finalAssembly.IsProducing && world.EngineUsage == 10, "The iris route bypassed the shared engine cap");
		Require(world.TryDiscardEngine(1), "Could not release one engine slot");
		world.AdvanceTicks(1);
		Require(finalAssembly.IsProducing && finalAssembly.ProcessingDurationTicks == 80 && world.EngineUsage == 10, "Iris assembly did not reserve the last slot");
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(85);
		Require(world.Inventory.Slot(0) is { Count: 1, Item.Id: first } && world.AvailableEngines == new EngineStock(10, 0),
			"The restored iris recipe did not deliver one level-one engine to the backpack");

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
		Stock(press, "graphite", 2);
		Stock(tuner, "etched_singularity_circuit", 1);
		Stock(mk2, first, 2);
		Stock(mk2, "basic_control_board", 2);
		world.AdvanceTicks(140);
		Require(!tuner.IsProducing && tuner.InputCount == 2 && !mk2.IsProducing, "Tuner started with only one circuit");
		Stock(tuner, "etched_singularity_circuit", 1);
		world.AdvanceTicks(1);
		Require(tuner.IsProducing && tuner.ProcessingDurationTicks == 400, "Tuner did not use the new batch duration");
		var engineSlot = new StockLocation(mk2, mk2, StockArea.Input, 0);
		var inventory = world.Inventory;
		Require(inventory.TakeStock(world, engineSlot, first, 0) && world.EngineUsage == 10 && !inventory.Sell(world),
			"Taking an engine freed capacity or allowed a hand sale");
		Require(inventory.StoreOrSell(world, 2) && inventory.Slot(2).Count == 1 && world.EngineUsage == 10 &&
			inventory.TakeFromBag(2) && inventory.ReturnOrSell(world, engineSlot) && world.EngineUsage == 10,
			"Storing or returning an engine changed the shared cap");
		Require(!MachineManager.Instance.GetInfo(BuildingKind.Packer).Accepts(ItemManager.Instance.Create(first)), "Engine could be packed");
		for (int i = 0; i < 450 && !mk2.IsProducing; i++) world.AdvanceTicks(1);
		Require(mk2.IsProducing && world.EngineUsage == 9, "A full factory could not convert two engines into one reserved Mk.II");
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(150);
		Require(world.Inventory.Slot(1) is { Count: 1, Item.Id: second } && world.AvailableEngines == new EngineStock(8, 1) && world.EngineUsage == 9,
			"The resumed Mk.II job did not settle at the same uploader without K06");
		research.ImportUnlocks(AllMachineTechnologies);
		Place(world, BuildingKind.BoxLv2, new(0, 2));
		Require(world.Inventory.Slot(1).Item == null && world.EngineUsage == 8, "Deployment did not spend the uploaded Mk.II backpack item");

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
			uploader.InputCount == 1 && uploader.Machine!.IsOutputBlocked && world.Inventory.BagEngines.Total == 3 && world.EngineUsage == 4,
			"A targeted upload overwrote, spilled, or lost stock on reload");
		Require(world.Inventory.TakeFromBag(2, bulk: true), "Could not clear the targeted slot");
		world.AdvanceTicks(2);
		Require(world.Inventory.Slot(2) is { Count: 1, Item.Id: second } && world.Inventory.Hand is { Count: 2, Item.Id: first } &&
			uploader.InputCount == 0 && world.EngineUsage == 4, "Clearing the target did not resume the blocked upload exactly once");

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
		Require(uploader.InputCount == 1 && world.Inventory.Slot(7).Count == 0, "Locked backpack slot consumed an iris");
		uploader.Machine.UploadTargetSlot = 3;
		world.AdvanceTicks(2);
		Require(world.Inventory.Slot(3) is { Count: 1, Item.Id: "folding_iris", Item.PackingLevel: 0 } && uploader.InputCount == 0,
			"Uploader did not preserve the iris as an ordinary physical item");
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
			var lab = Place(world, BuildingKind.ResearchLab, Vector2I.Right);
			var market = Place(world, BuildingKind.Market, Vector2I.Down);
			var copper = ItemManager.Instance.Create(ItemManager.CopperOreId);
			Require(lab.CanAcceptAt(0, copper) && lab.CanAcceptAt(0, Sample(1)) && lab.CanAcceptAt(0, ItemManager.Instance.Create(FoldingEngines.Level1Id)) &&
				!market.CanAcceptAt(0, Sample(1)) && market.CanAcceptAt(0, Sample()), "Study must accept ores, packed items and engines without changing sale eligibility");
			Require(lab.InputSlotCount == 1 && lab.OutputSlotCount == 0,
				"Research station did not expose exactly one input and no data output");
			Feed(belt, copper);
			AdvanceUntilStudying(world, lab);
			Require(lab.InputCount == 1 && !lab.CanAcceptAt(0, Sample()), "Active study did not retain its one sample slot");
			Feed(belt, Sample());
			world.AdvanceTicks(belt.Definition.HalfTransferTicks + 1);
			Feed(belt, Sample());
			Require(lab.InputCount == 1 && belt.InputCount == 1 && belt.OutputCount == 1 && !world.TryGetDelivery(belt, 0, out _, out _),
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
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 0 });
		var manager = GameManager.Instance;
		manager.AttachSession(1, "shared research", 0, world);
		try
		{
			Require(!research.TryEnqueue("M08"), "Funding the lab technology counted as building a research station");
			var first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			Require(first.PendingPurchase && !research.TryEnqueue("M08"), "An unpaid station enabled the queue");
			var offsite = new FactoryWorld(freeBuild: true);
			Place(offsite, BuildingKind.ResearchLab, Vector2I.Zero);
			Require(!research.TryEnqueue("M08"), "A workbench station enabled the live queue");
			Require(world.TryRemove(first.Cell), "Could not remove the unfunded station");
			world = new FactoryWorld();
			manager.AttachSession(1, "shared research", 0, world);
			first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			var second = Place(world, BuildingKind.ResearchLab, Vector2I.Down);
			Require(!first.PendingPurchase && !second.PendingPurchase && world.Money == 10 &&
				!research.TryEnqueue("M16") && research.TryEnqueue("M08") && !research.TryEnqueue("M08") && !research.TryEnqueue("M15") &&
				!research.TryEnqueue("K00") && !research.TryEnqueue("L02") && !research.TryEnqueue("invalid"),
				"A paid station failed to enable research, or the queue admitted paid, duplicate, invalid or dependent research");
			world.AdvanceTicks(StudyTicks);
			Require(research.CurrentData == 0 && !Unlocked("M08"), "An empty station advanced research without samples");
			research.ApplyData(DataCost("M08"));
			Require(!research.TryEnqueue("M16") && !research.TryEnqueue("M23") && !research.TryEnqueue("L04"),
				"Thin wafers alone admitted batteries, silicon or warehousing");
			CompleteResearch("M09", "M16", "M17");
			Require(!Unlocked("M15") && !research.TryEnqueue("P04"), "Box cores required plates or granted the engine without housings");
			CompleteResearch("M15", "M18", "P04", "K04");
			Require(!research.TryEnqueue("M20") && !research.TryEnqueue("M26") && !research.TryEnqueue("L09") &&
				research.TryEnqueue("L04") && research.TryEnqueue("L05") && research.TryEnqueue("M23") && !research.TryEnqueue("M24"),
				"Incorrect post-compression branches or unfinished silicon prerequisite");
			research.ApplyData(DataCost("L04") - 5);
			Feed(first, Sample());
			Feed(second, Sample());
			AdvanceUntilStudying(world, first);
			Require(second.IsProducing && first.ProcessingDurationTicks == StudyTicks && second.ProcessingDurationTicks == StudyTicks,
				"Both stations did not begin the same study in the same tick");
			world.AdvanceTicks(StudyTicks - 1);
			Require(research.CurrentData == DataCost("L04") - 5 && !Unlocked("L04"), "Studies finished before their deadline");
			world.AdvanceTicks(1);
			const int nextProgress = SampleYield + (SampleYield - 10) - 5;
			Require(Unlocked("L04") && MachineManager.Instance.IsUnlocked(BuildingKind.Warehouse) && !Unlocked("L05") &&
				research.Queue.SequenceEqual(new[] { "L05", "M23" }) && research.CurrentData == nextProgress && research.StoredData == 0 &&
				research.GetResearchValue(SampleId) == SampleYield - 20 && first.InputCount == 0 && second.InputCount == 0,
				"Concurrent studies did not settle in order and carry excess data to the next project");
			research.ApplyData(DataCost("L05") - nextProgress + DataCost("M23") + research.StoredDataCapacity);
			Require(Unlocked("L05") && Unlocked("M23") && research.CurrentProject == null && research.CurrentData == 0 && research.StoredData == 1000 &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Buyer), "Emptying the FIFO did not bank its overflow");
			Require(!research.TryEnqueue("K05") && !research.TryEnqueue("P07") && !research.TryEnqueue("P06") && research.StoredData == 1000 &&
				research.HasPrerequisites(ResearchManager.GetNode("M19")), "K04 must open pairing and heat sinks, not packing or iris assembly");
			Require(research.TryEnqueue("M30") && Unlocked("M30") && research.StoredData == 600 && !research.TryEnqueue("K05") &&
				research.TryEnqueue("P07") && Unlocked("P07") && !research.TryEnqueue("P06"), "The packing route skipped a prerequisite or required the optional branch");
			CompleteResearch("K05");
			Require(research.TryEnqueue("M20") && !research.TryEnqueue("M22"), "An unfinished gold project enabled its dependent");
			research.ApplyData(DataCost("M20"));
			CompleteResearch("M22", "M26");
			Require(!research.TryEnqueue("M28") && !research.TryEnqueue("P05"), "Gold and diamonds bypassed silicon control boards");
			CompleteResearch("M24", "M28", "P05");
			Require(research.TryEnqueue("K06") && !research.TryEnqueue("K07"), "Unfinished advanced compression granted the finale");
			research.ApplyData(DataCost("K06"));
			Require(research.TryEnqueue("K07") && !research.PhaseOneComplete, "The finale incorrectly required the optional iris route");
			research.ApplyData(DataCost("K07") + 100);
			Require(research.PhaseOneComplete && !Unlocked("M19") && !Unlocked("P06") && RecipeManager.Instance.IsUnlocked(FoldingEngines.Level1Id) &&
				!RecipeManager.Instance.IsUnlocked("folding_engine_iris") && world.PurchasedPlotCount == 0 && research.Queue.Count == 0 && research.StoredData == 100,
				"Completing the Demo granted or required the optional engine recipe");
			Require(research.TryEnqueue("L08") && research.CurrentData == 100 && research.StoredData == 0,
				"Completing the Demo blocked optional research or lost the remaining data");
		}
		finally { manager.EndSession(); }
	}

	private static void TestStudyExhaustion()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies]);
		var world = new FactoryWorld();
		var manager = GameManager.Instance;
		manager.AttachSession(1, "study exhaustion", 0, world);
		try
		{
			var first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			var second = Place(world, BuildingKind.ResearchLab, Vector2I.Down);
			const string oreId = ItemManager.CopperOreId;
			var ore = ItemManager.Instance.Create(oreId);
			int earned = 0;
			for (int value = 50; value > 10; value -= 10)
			{
				Feed(first, ore);
				AdvanceUntilStudying(world, first);
				Require(first.ProcessingDurationTicks == StudyTicks, "Loose study did not use the recipe's base duration");
				world.AdvanceTicks(StudyTicks);
				earned += value;
				Require(research.Queue.Count == 0 && research.StoredData == earned && first.InputCount == 0 &&
					research.GetResearchValue(oreId) == value - 10, "Study without a project did not bank one yield and decay one step");
			}
			Feed(first, ore);
			Feed(second, ore);
			AdvanceUntilStudying(world, first);
			Require(second.IsProducing, "Both stations must compete for the last positive yield");
			world.AdvanceTicks(StudyTicks + 1);
			Require(research.GetResearchValue(oreId) == 0 && research.StoredData == 150 && first.InputCount + second.InputCount == 1 &&
				!first.IsProducing && !second.IsProducing && !research.TryApplySample(ore, 1), "Two stations settled the last sample or granted data at zero value");
			var blocked = first.InputCount == 1 ? first : second;
			Require(world.TryTakeStock(new(blocked, blocked, StockArea.Input, 0), oreId, 0).Count == 1, "An exhausted sample was lost or left occupied");
			int engineYield = research.GetResearchValue(FoldingEngines.Level1Id);
			Feed(first, ItemManager.Instance.Create(FoldingEngines.Level1Id));
			AdvanceUntilStudying(world, first);
			world.AdvanceTicks(StudyTicks);
			Require(first.InputCount == 0 && first.OutputCount == 0 && research.StoredData == 150 + engineYield && research.GetResearchValue(FoldingEngines.Level1Id) == engineYield - 10 &&
				research.GetResearchValue(ItemManager.IronOreId) == 50 && research.GetResearchValue(oreId) == 0,
				"Studying an engine did not pay its independent yield, or changed another item's value");
			research.SetResearchValue(ItemManager.IronOreId, 7);
			Require(research.TryApplySample(ItemManager.Instance.Create(ItemManager.IronOreId), 1) && research.StoredData == 157 + engineYield && research.GetResearchValue(ItemManager.IronOreId) == 0,
				"A final yield below ten must pay its current value and clamp to zero");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestStudyStorageCapacity()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		var world = new FactoryWorld();
		var manager = GameManager.Instance;
		manager.AttachSession(1, "research storage", 0, world);
		try
		{
			var first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			var second = Place(world, BuildingKind.ResearchLab, Vector2I.Down);
			var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
			Require(research.StoredDataCapacity == 1000 && !research.IsDataStorageFull, "Unexpected initial research storage capacity");
			research.ApplyData(915);
			Feed(first, ore);
			Feed(second, ore);
			AdvanceUntilStudying(world, first);
			Require(second.IsProducing, "Both studies should start while either one can settle");
			world.AdvanceTicks(StudyTicks + 1);
			var waiting = first.InputCount == 1 ? first : second;
			Require(research.StoredData == 965 && !research.IsDataStorageFull && research.GetResearchValue(ore.Id) == 40 && first.InputCount + second.InputCount == 1 &&
				!waiting.IsProducing && !research.CanApplySample(40) && research.CanApplySample(35) && !research.TryApplySample(ore, 1),
				"Insufficient room for a whole yield must preserve the losing sample, its value and the remaining space");
			research.ApplyData(35);
			world.AdvanceTicks(StudyTicks + 1);
			Require(research.IsDataStorageFull && waiting.InputCount == 1 && research.GetResearchValue(ore.Id) == 40 &&
				!research.TryEnqueue("K04") && research.StoredData == 1000, "A full bank or invalid project swallowed data or a waiting sample");
			int remaining = research.StoredData - DataCost("M08");
			Require(research.TryEnqueue("M08") && Unlocked("M08") && research.StoredData == remaining && research.Queue.Count == 0,
				"Enqueue did not immediately spend banked data and release space");
			AdvanceUntilStudying(world, waiting);
			world.AdvanceTicks(StudyTicks);
			Require(waiting.InputCount == 0 && research.StoredData == remaining + 40 && research.GetResearchValue(ore.Id) == 30,
				"The retained sample did not settle exactly once after room became available");

			CompleteResearch("M09", "M16", "M17", "M15", "M18", "P04", "K04");
			Require(research.TryEnqueue("L04") && research.TryEnqueue("L05"), "Could not start the logistics projects");
			research.ApplyData(1290);
			int room = DataCost("L04") - research.CurrentData + DataCost("L05") + research.StoredDataCapacity;
			research.SetResearchValue(ore.Id, room + 1);
			Require(!research.TryApplySample(ore, 1) && research.CurrentData == 1290 && research.Queue.Count == 2 && research.StoredData == 0 &&
				research.GetResearchValue(ore.Id) == room + 1, "A sample exceeding combined FIFO and balance capacity partially settled");
			research.SetResearchValue(ore.Id, room);
			Require(research.TryApplySample(ore, 1) && Unlocked("L04") && Unlocked("L05") && research.Queue.Count == 0 && research.StoredData == 1000 &&
				research.GetResearchValue(ore.Id) == room - 10, "An exact-fit sample did not fill the FIFO before filling the bank");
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
		manager.AttachSession(1, "full bank race", 0, world);
		try
		{
			var first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			var second = Place(world, BuildingKind.ResearchLab, Vector2I.Down);
			var furnace = Place(world, BuildingKind.Furnace, new(4, 3));
			var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
			research.ApplyData(950);
			Feed(first, ore);
			Feed(second, ore);
			AdvanceUntilStudying(world, first);
			world.AdvanceTicks(StudyTicks - 1);
			Require(first.ProcessingElapsedTicks == StudyTicks - 1 && second.ProcessingElapsedTicks == StudyTicks - 1,
				"Both stations must be one tick from settling before they compete for the last 50 data");
			world.AdvanceTicks(1);
			var paused = first.InputCount != 0 ? first : second;
			var idle = paused == first ? second : first;
			Require(research.StoredData == 1000 && research.IsDataStorageFull && research.GetResearchValue(ore) == 40 &&
				paused.GetInputSlot(0) is { Count: 1, Occupied: 1 } && paused.ProcessingElapsedTicks == StudyTicks - 1 && idle.InputCount == 0,
				"The first settlement must freeze the other station before it advances or releases its claim on the same tick");
			Feed(idle, ore);
			Feed(furnace, ore);
			world.AdvanceTicks(StudyTicks * 2);
			Require(paused.Machine!.StudyPausedForStorage && idle.Machine!.StudyPausedForStorage &&
				paused.ProcessingElapsedTicks == StudyTicks - 1 && paused.GetInputSlot(0).Occupied == 1 &&
				idle.GetInputSlot(0) is { Count: 1, Occupied: 0 } && idle.ProcessingDurationTicks == 0 &&
				!furnace.Machine!.StudyPausedForStorage && furnace.OutputCount == 1 && research.StoredData == 1000 &&
				!research.TryApplySample(ore, 1) && research.GetResearchValue(ore) == 40,
				"Full storage must freeze active and new studies, not smelting, without spending or devaluing another sample");
			Require(research.TryEnqueue("M29") && Unlocked("M29") && research.StoredDataCapacity == 5000 && research.StoredData == 0 &&
				!research.IsDataStorageFull && !paused.Machine.StudyPausedForStorage, "Paying for M29 must immediately extend and reopen the bank");
			world.AdvanceTicks(1);
			Require(paused.InputCount == 0 && research.StoredData == 40 && research.GetResearchValue(ore) == 30 && idle.GetInputSlot(0).Occupied == 1,
				"Reopening storage must finish the retained last tick once and allow the buffered new job to start");
			world.AdvanceTicks(StudyTicks);
			Require(idle.InputCount == 0 && research.StoredData == 70 && research.GetResearchValue(ore) == 20,
				"The buffered study did not complete exactly once after storage reopened");
		}
		finally { manager.EndSession(); research.Reset(); }
	}

	private static void TestPackedStudy()
	{
		const string oreId = ItemManager.CopperOreId;
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		var manager = GameManager.Instance;
		try
		{
			var catalog = PrototypeCatalog.Capture();
			catalog.Recipes.Single(r => r.Id == RecipeManager.StudyRecipeId).Outputs.Single().Amount = 2;
			catalog.Research.Single(r => r.Id == "L05").RequiredData = 1_000_000;
			PrototypeCatalog.Restore(catalog);
			var world = new FactoryWorld();
			manager.AttachSession(1, "packed study", 0, world);
			var lab = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			var recipe = lab.Definition.Recipes.Single();
			var ore = ItemManager.Instance.Create(oreId);
			var packed = ItemManager.Instance.Create(oreId, 1);
			Require(recipe.ResearchOutputMultiplier == 2 && research.GetSampleYield(oreId, 1, 2) == 10_000,
				"The study prototype lost its research_data coefficient or package size");
			Feed(lab, packed);
			world.AdvanceTicks(1);
			Require(!lab.IsProducing && lab.GetInputSlot(0) is { Count: 1, Occupied: 0, Item.PackingLevel: 1 } &&
				research.StoredData == 0 && research.GetResearchValue(oreId) == 50, "A package started despite insufficient room for its recipe output");
			research.SetResearchValue(oreId, 5); // At coefficient two, a hundred units exactly fit the initial bank.
			AdvanceUntilStudying(world, lab);
			research.ApplyData(1);
			lab.Machine!.AdvanceTicks(StudyTicks * 80);
			Require(!lab.IsProducing && research.StoredData == 1 && research.GetResearchValue(oreId) == 5 &&
				world.TryTakeStock(new(lab, lab, StockArea.Input, 0), oreId, 1).Count == 1,
				"A package that no longer fits at completion must remain intact and available for pickup");

			research.SetResearchValue(oreId, 50);
			Require(research.TryEnqueue("L05") && research.CurrentData == 1, "Could not stage the level-two study project");
			Feed(lab, ItemManager.Instance.Create(oreId, 2));
			AdvanceUntilStudying(world, lab);
			Require(lab.ProcessingDurationTicks == StudyTicks * 80 * 80 && research.GetSampleYield(oreId, 2, 2) == 1_000_000,
				"Level two must take 80² times the work and pay for 100² units at the recipe coefficient");
			lab.Machine!.AdvanceTicks(lab.ProcessingDurationTicks - 1);
			Require(lab.IsProducing && research.CurrentData == 1 && research.TryApplySample(ore, 2) && research.CurrentData == 101,
				"Packed work paid early, or the concurrent loose sample ignored its recipe coefficient");
			lab.Machine.AdvanceTicks(1);
			Require(!lab.IsProducing && lab.InputCount == 0 && lab.OutputCount == 0 && research.CurrentData == 800_101 &&
				research.StoredData == 0 && research.GetResearchValue(oreId) == 30,
				"Level-two settlement did not use the current unit value (40), multiply by 10,000 and two, and decay once");

			var oversized = ItemManager.Instance.Create(oreId, ore.MaxPackingLevel);
			Require(research.GetSampleYield(oreId, 8, 2) == 600_000_000_000_000_000L && !recipe.TryGetDurationTicks(4, out _) &&
				research.GetSampleYield(oreId, oversized.PackingLevel, 2) is null && !research.CanApplySample(null) &&
				!research.TryApplySample(oversized, 2) && research.GetResearchValue(oreId) == 30 && research.CurrentData == 800_101,
				"Oversized work or research data wrapped, settled a partial yield, or altered the sample value");
			lab.Machine.Restore(new ProcessingStageSaveData {
				Inputs = [new() { ItemId = oreId, PackingLevel = oversized.PackingLevel, Count = 1, SlotIndex = 0 }],
				Jobs = [new() { RecipeId = recipe.Id, ItemId = oreId, PackingLevel = oversized.PackingLevel, DurationTicks = StudyTicks, ElapsedTicks = 7 }]
			});
			world.AdvanceTicks(1);
			Require(!lab.IsProducing && world.TryTakeStock(new(lab, lab, StockArea.Input, 0), oreId, oversized.PackingLevel).Count == 1 &&
				research.CurrentData == 800_101 && research.GetResearchValue(oreId) == 30,
				"Loading an old packed study with an unrepresentable duration must release the original package without settling it");
			research.SetResearchValue(oreId, 0);
			Require(research.GetSampleYield(oreId, oversized.PackingLevel, 2) == 0, "An exhausted package must yield zero even at maximum packing");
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
			string required = ResearchManager.GetNode("P02").Name;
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
			Require(research.TryPurchase("P02") && world.Money == cash - 110 - wire.Compiled.InstallationCost,
				"Buying processor technology did not charge the node and pending blueprint installation");
			Require(box.Box != null && !box.BlueprintLocked,
				"Completing the blueprint's technology did not start the waiting box");
			Place(world, BuildingKind.CopperSource, new Vector2I(0, 2));
			Place(world, BuildingKind.Furnace, new Vector2I(1, 2));
			Place(world, BuildingKind.Market, new Vector2I(3, 2), 0);
			world.AdvanceTicks(1200);
			Require(world.Earned == 120, $"The unlocked box did not sell two copper wires per ingot: {world.Earned}");

			var purchasing = new FactoryWorld(3, 3, freeBuild: true);
			var buyerBuilding = Place(purchasing, BuildingKind.Buyer, new Vector2I(2, 1), 0);
			buyerBuilding.SetInputSlotFilter(0, ItemManager.CopperOreId);
			var selling = new FactoryWorld(3, 3, freeBuild: true);
			Place(selling, BuildingKind.Market, new Vector2I(0, 1), 0);
			string purchase = RecipeManager.PurchaseId(ItemManager.CopperOreId);
			// Enable the recipe for compilation only; the live buyer must remain technology-gated.
			RecipeManager.Instance.SetUnlocked(purchase, true);
			Require(blueprints.SaveFromWorld(null, "gated buyer", 1, purchasing, out var buyer, savePath: null).Ok,
				"Could not save the buyer blueprint");
			buyerId = (buyer ?? throw new InvalidOperationException("The saved buyer blueprint is missing")).Id;
			RecipeManager.Instance.SetUnlocked(purchase, false);
			research.ImportUnlocks([.. StationTechnologies, .. EngineTechnologies, "K04"]);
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
			var lab = Place(loaded, BuildingKind.ResearchLab, new Vector2I(1, 2));
			Require(research.TryEnqueue("L05"), "Could not queue automatic purchasing");
			research.ApplyData(ResearchManager.GetNode("L05").RequiredData - SampleYield);
			Feed(lab, Sample());
			AdvanceUntilStudying(loaded, lab);
			loaded.AdvanceTicks(StudyTicks);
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
				research.ApplyData(123);
				Require(saves.SaveWorld(1, loaded, "technology gate", manager.PlayTimeTicks), "SaveWorld failed");
				ResearchManager.Instance.Reset();
				Require(saves.TryLoadGame(1, out var resumed) && resumed!.At(trader.Cell)!.Box != null && resumed.LoadWarnings.Count == 0 &&
					research.CurrentProject?.Id == "M23" && research.CurrentData == 123,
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
			Require(option.Disabled && box.Box == null, "The factory offered a blueprint with locked buildings");
			Click(viewport, option, doubleClick: true);
			Require(box.Box == null && hud.IsPickerOpen, "Double-clicking a locked blueprint started the box or closed the browser");
			viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
			var workbench = workshop.GetNode<WorkshopHud>("BlueprintWorkbench/UI/WorkshopHud");
			CheckCategory(workbench, 0, BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource,
				BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource, BuildingKind.Market, BuildingKind.Buyer);
			CheckCategory(workbench, 1, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			CheckCategory(workbench, 2, BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Warehouse, BuildingKind.Packer, BuildingKind.Unpacker, BuildingKind.Uploader);
			CheckCategory(workbench, 3, BuildingKind.ResearchLab);

			Require(research.TryPurchase("P02"), "Could not buy processor technology");
			workshop.ResumeFromResearch();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			option = await OpenBoxBrowser();
			Require(!option.Disabled,
				"Unlocking the technology did not offer the blueprint");
			Click(viewport, option);
			Require(box.Box == null && hud.IsPickerOpen && ((LineEdit)hud.FindChild("LibraryBlueprintName", true, false)).Text == blueprint.Name,
				"Single-clicking an unlocked blueprint must preview it without installing");
			Click(viewport, option, doubleClick: true);
			Require(box.Box != null, "Selecting an unlocked blueprint did not start the box");

			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var discard = (Button)hud.FindChild("DiscardEngine1", true, false);
			Require(discard.IsVisibleInTree() && !discard.Disabled && discard.Text.Contains("1"), "Deployable backpack stock is not shown in the workshop");
			Credits funds = world.Money;
			Click(viewport, discard);
			Require(world.Inventory.Slot(0).Item == null && world.Money == funds && discard.Disabled,
				"The inventory button did not discard exactly one engine without a refund");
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
			var irisRecipe = (BlueprintActionButton)hud.FindChild("folding_engine_iris", true, false);
			scroll.EnsureControlVisible(irisRecipe);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(baseRecipe.IsVisibleInTree() && irisRecipe.IsVisibleInTree(), "The recipe picker did not offer both engine assembly routes");
			Click(viewport, irisRecipe);
			Require(assembler.SelectedRecipeId == "folding_engine_iris", "Selecting iris assembly did not configure the machine");
			selector = (BlueprintActionButton)hud.FindChild("MachineRecipeSelector", true, false);
			Require(selector.GetParent().GetChildren().OfType<HBoxContainer>()
				.SelectMany(row => row.GetChildren().OfType<ItemInfo>()).Any(tile => tile.ItemId == FoldingEngines.Level1Id),
				"The selected assembly recipe did not show its product tile");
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
		data.Money = 50_400;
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
			Require(floor.GetUsedCells().Count == 25 && world.AvailablePlotPurchases == 0,
				"Unresearched outer plots appeared on the floor");
			Vector2 hiddenPoint = board.GetGlobalTransformWithCanvas() * (new Vector2(12.5f, 12.5f) * FactoryBoard.CellSize);
			Click(GetViewport(), hiddenPoint);
			Require(workshop.FindChild("LandQuote", true, false) == null, "An undisplayed plot could be selected");
			research.ImportUnlocks([.. StationTechnologies, "T01"]);
			workshop.ResumeFromResearch();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Vector2 point = hiddenPoint;
			Click(GetViewport(), point);
			Control Quote() => (Control)workshop.FindChild("LandQuote", true, false);
			var quote = Quote();
			Require(quote.IsVisibleInTree() && quote.GetNode<Label>("Price").Text.Contains("5.600k"), "Missing SE plot quote");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Click(GetViewport(), (Button)quote.FindChild("Cancel", true, false));
			Require(!quote.IsVisibleInTree() && world.Money == 50_400 && !world.OwnsPlot(3) && world.AvailablePlotPurchases == 2,
				"Cancel changed the wallet or used an opportunity");
			Click(GetViewport(), point);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Click(GetViewport(), (Button)Quote().FindChild("Buy", true, false));
			Require(world.Money == 44_800 && world.CanPlace(BuildingKind.Belt, new(12, 12), 0) && world.OwnsPlot(3) &&
				!world.OwnsPlot(0) && world.AvailablePlotPurchases == 1 && floor.GetUsedCells().Count == 50,
				"Confirmation did not purchase only the selected buildable plot");
			Vector2 secondPoint = board.GetGlobalTransformWithCanvas() * (new Vector2(2.5f, 2.5f) * FactoryBoard.CellSize);
			Click(GetViewport(), secondPoint);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Click(GetViewport(), (Button)Quote().FindChild("Buy", true, false));
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(world.Money == 0 && world.OwnsPlot(7) && world.AvailablePlotPurchases == 0 &&
				floor.GetUsedCells().Count == 75 && world.TryPlace(BuildingKind.Belt, new(12, 12), 0),
				"Exhausting opportunities did not retain both purchased plots");
			Vector2 exhaustedPoint = board.GetGlobalTransformWithCanvas() * (new Vector2(2.5f, 12.5f) * FactoryBoard.CellSize);
			Click(GetViewport(), exhaustedPoint);
			Require(!Quote().IsVisibleInTree(), "An unpurchased plot remained selectable without opportunities");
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
			var mode = overlay.GetNode<Label>("WorkspaceTabs/ModeStatus");
			bool ShowsResearchBalance(Label label, int value) => System.Text.RegularExpressions.Regex.Matches(label.Text, @"\d+")
				.Take(2).Select(match => match.Value).SequenceEqual(new[] { value.ToString(), research.StoredDataCapacity.ToString() });
			Require(mode.Text == "查看模式" && resources.IsVisibleInTree() && funds.Text == ((Credits)8000).ToString() && ShowsResearchBalance(data, 0),
				"The world did not open with the session resources and inspection status");
			workshop.SetMode(1);
			Require(mode.Text == "建筑模式", "The global status did not switch to build mode");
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
				Require(hud.FindChild("PlacementFacing", true, false) is Label { } facing && facing.IsVisibleInTree() &&
					facing.Text.Contains($"{count} 件") && hud.FindChild("PlacementFunds", true, false) is Label { } cost &&
					cost.IsVisibleInTree() && cost.Text.Contains($"¥{price}"), "Tab did not show the bulk crate quantity and purchase price");
			}
			Click(viewport, cratePoint);
			Require(world.At(new(2, 2)) is { } bulkCrate && bulkCrate.RemainingStock == 1000 && world.TryRemove(bulkCrate.Cell) &&
				world.Money == 8000, "Workshop did not place the selected bulk crate at the quoted price");
			Click(viewport, researchTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChildCount() == 1 && host.GetChild(0) is ResearchTree && !workshop.IsInsideTree(),
				"The research tree tab did not switch to a standalone research scene");
			Require(researchTab.Active && !factoryTab.Active && !blueprintTab.Active,
				"Opening the research tree must highlight its workspace tab");
			Require(mode.Text == "查看模式" && resources.IsVisibleInTree() && funds.Text == ((Credits)8000).ToString(),
				"Research did not retain the global resource controls or show inspection mode");
			var tree = (ResearchTree)host.GetChild(0);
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
				lanes.Select(label => label.Text).SequenceEqual(new[] { "主线", "工业", "资源", "物流", "贸易" }),
				"Technology cards overlapped or did not preserve progression and category order");
			float previousBottom = float.NegativeInfinity;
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
				previousBottom = bottom;
			}
			var mapZoom = map.Scale;
			var pointer = mapViewport.GetGlobalRect().GetCenter();
			void Scroll(MouseButton button) => viewport.PushInput(new InputEventMouseButton
				{ Position = pointer, ButtonIndex = button, Pressed = true }, inLocalCoords: true);
			Scroll(MouseButton.WheelUp);
			Require(map.Scale.X > mapZoom.X, "Mouse wheel did not zoom the research map");
			Scroll(MouseButton.WheelDown);
			var overlayQueue = main.GetNode<GlobalResearchQueue>("GlobalUI/SessionOverlay/ResearchQueue");
			var enqueue = (Button)tree.FindChild("Enqueue", true, false);
			var chart = tree.GetNode<Control>("ResearchChart");
			float emptyMapTop = chart.OffsetTop;
			Require(!overlayQueue.IsVisibleInTree(), "Empty queue was visible");
			var requiredLabel = (Label)tree.FindChild("RequiredData", true, false);
			void ClickMap(Control control, bool doubleClick = false)
			{
				var frame = mapViewport.GetGlobalRect();
				if (!frame.HasPoint(control.GetGlobalRect().GetCenter()))
					map.Position += frame.GetCenter() - control.GetGlobalRect().GetCenter();
				Require(frame.HasPoint(control.GetGlobalRect().GetCenter()), "Research target is clipped by the map viewport");
				Click(viewport, control, doubleClick);
			}
			async System.Threading.Tasks.Task Pick(string id)
			{
				ClickMap(Card(id));
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				Require(enqueue.IsVisibleInTree(), $"Clicking {id} did not open research details");
			}
			var features = (Label)tree.FindChild("UnlockedFeatures", true, false);
			const string plots = "地块购买额度 +2 次（可累积，地价另付）";
			const string backpackStack = "背包堆叠：每格 10 → 20 件";
			void RequireFeatures(params string[] expected) => Require(features.IsVisibleInTree() == (expected.Length != 0) &&
				features.Text == string.Join("\n", expected), $"Unexpected visible feature rewards: '{features.Text}'");

			await Pick("L02");
			RequireFeatures("启用背包：4 格，每格 10 件");
			var backpackTech = ResearchManager.GetNode("L02");
			Require(backpackTech.Category == ResearchCategory.Logistics && backpackTech.Prerequisites.SequenceEqual(["L01"]) &&
				backpackTech.RequiredFunds == 150 && !enqueue.Disabled, "Backpack was not offered after basic logistics for 150 credits");
			await Pick("P02");
			RequireFeatures();
			Require(!enqueue.Disabled && world.Money == 8000 && !Unlocked("P02"), "Selecting a fundable technology purchased it");
			ClickMap(Card("P02"), doubleClick: true);
			Require(world.Money == 8000 && !Unlocked("P02"), "Double-click bypassed explicit funding");
			var processor = (Control)tree.FindChild(nameof(BuildingKind.Processor), true, false);
			var tip = main.GetNode<Control>("UI/info_canvas/HoverInfo");
			viewport.PushInput(new InputEventMouseMotion { Position = processor.GetGlobalRect().GetCenter() }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var body = tip.GetNode<RichTextLabel>("Body");
			Require(tip.Visible && tip.GetNode<Control>("Divider").IsVisibleInTree(),
				"Building hover did not show in info_canvas");
			Require(body.Size.Y >= body.GetContentHeight() && body.Size.Y <= body.GetContentHeight() + 1 && body.GetRect().End.Y <= tip.Size.Y,
				"Hover kept the height for a previous width or clipped the wrapped body");
			Click(viewport, enqueue);
			Credits afterP02 = 8000 - FundsCost("P02");
			Require(Unlocked("P02") && !Unlocked("P03") && enqueue.Disabled && world.Money == afterP02 && research.Queue.Count == 0,
				"P02 did not unlock immediately and debit its funding without touching the queue");
			Require(funds.Text == afterP02.ToString(), "Research spending did not update the shared funds balance");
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
			Require(Unlocked("P03") && world.Money == afterP02 - FundsCost("P03") && research.TryPurchase("M12") && !research.TryPurchase("M25"),
				"Motor research did not depend only on assembly or admitted a transceiver without crystals");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(sampleLock.IsVisibleInTree() && research.TryPurchase("K01"), "One prerequisite revealed the transceiver card");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!sampleLock.IsVisibleInTree() && Card("M25").IsVisibleInTree() && research.TryPurchase("M25") && research.TryPurchase("K03"),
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
			var station = Place(world, BuildingKind.ResearchLab, new Vector2I(0, 2));
			await Pick("L05");
			Require(!Unlocked("K04") && !enqueue.Disabled && requiredLabel.Text.Contains(DataCost("L05").ToString()),
				"Buyer research could not be started as soon as the station was built");
			await Pick("T01");
			RequireFeatures(plots);
			await Pick("M29");
			RequireFeatures("科研数据容量：1000 → 5000");
			Click(viewport, enqueue);
			research.ApplyData(999);
			Require(!Unlocked("M29") && research.StoredDataCapacity == 1000 && research.CurrentData == 999,
				"An unfinished storage technology changed capacity");
			research.ApplyData(1);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(Unlocked("M29") && research.StoredDataCapacity == 5000 && ShowsResearchBalance(data, 0),
				"Completing storage research did not update the global capacity while the data balance stayed at zero");
			await Pick("M08");
			Credits stationFunds = world.Money;
			Require(!station.PendingPurchase && !enqueue.Disabled && Frame("M08").Modulate == Colors.White && research.Queue.Count == 0,
				"A paid research station did not brighten and enable the selected technology");
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == "M08" && enqueue.Disabled && !Unlocked("M08") && world.Money == stationFunds,
				"Enqueue charged cash or granted the project before study");
			Click(viewport, enqueue);
			ClickMap(map.GetNode<Control>("LockM15"), doubleClick: true);
			Require(research.Queue.SequenceEqual(new[] { "M08" }) && enqueue.Disabled, "Queued prerequisite enabled a dependent project");
			research.ApplyData(DataCost("M08"));
			CompleteResearch("M09", "M15", "M16", "M17", "M18", "P04");
			Require(research.TryEnqueue("K04"), "Could not begin basic compression");
			research.ApplyData(DataCost("K04") + 1);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!overlayQueue.IsVisibleInTree() && chart.OffsetTop == emptyMapTop,
				"Completing the head did not clear the queue strip");
			Require(ShowsResearchBalance(data, 1), "The global readout did not show the banked research data and its capacity");
			Require(!Card("K05").IsVisibleInTree() && Card("M19").IsVisibleInTree(), "Compression revealed packing early or hid the optional branch");
			CompleteResearch("M19");
			Require(!research.TryEnqueue("P06"), "Heat sinks alone unlocked fast assembly without the cargo drive technology");
			await Pick("M30");
			Click(viewport, enqueue);
			research.ApplyData(DataCost("M30") - research.CurrentData);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("P07");
			Click(viewport, enqueue);
			research.ApplyData(DataCost("P07") + 1);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("P06");
			Require(!enqueue.Disabled && !Unlocked("K05"), "Fast assembly was gated on packing instead of cargo drive research");
			await Pick("K05");
			Require(tree.FindChildren("*", "Label", true, false).OfType<Label>().Any(label => label.IsVisibleInTree() && ShowsResearchBalance(label, 1)),
				"The selected project did not show the same available research balance as the global HUD");
			Require(!enqueue.Disabled, "Completing the head did not make its dependent selectable");
			Click(viewport, enqueue);
			ClickMap(Card("K04"), doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { "K05" }), "Double-click on a completed project changed the queue");
			await Pick("L05");
			var dragFrom = Card("M23").GetGlobalRect().GetCenter();
			var chartRect = mapViewport.GetGlobalRect();
			if (!chartRect.HasPoint(dragFrom))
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
			ClickMap(Card("L05"), doubleClick: true);
			ClickMap(Card("L05"), doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { "K05", "L05" }), "Native double-click did not append exactly one branch project");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(overlayQueue.IsVisibleInTree() && overlayQueue.HasNode("Entry0/Icon") && overlayQueue.HasNode("Entry1/Icon") &&
				overlayQueue.GetNode<Label>("Entry0/Progress").Visible && !overlayQueue.GetNode<Label>("Entry1/Progress").Visible &&
				overlayQueue.Size.Y >= GlobalResearchQueue.TileHeight,
				"Global queue did not show the running and waiting projects in the top-left strip");
			Require(mapViewport.GetGlobalRect().Position.Y >= overlayQueue.GetGlobalRect().End.Y, "Research map overlapped the queue strip");
			Require(!research.TryEnqueue("M20") && !research.TryEnqueue("M26") && research.TryEnqueue("M23"),
				"Gold and diamonds must wait for K05; silicon does not");
			int controlRouteCost = DataCost("M24") + DataCost("M20") + DataCost("M22") + DataCost("M28");
			research.ApplyData(DataCost("K05") - research.CurrentData + DataCost("L05") + DataCost("M23") + controlRouteCost);
			Require(research.StoredData == controlRouteCost && !research.TryEnqueue("P05") && research.TryEnqueue("M24") &&
				research.TryEnqueue("M20") && research.TryEnqueue("M22") && research.TryEnqueue("M28") && Unlocked("M28"),
				"Could not use banked data to unlock the control board route");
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
			await Pick("L02");
			Credits moneyBeforeBag = world.Money;
			Click(viewport, enqueue);
			Click(viewport, enqueue);
			Require(world.Money == moneyBeforeBag - backpackTech.RequiredFunds && world.Inventory.SlotCount == 4, "Late backpack purchase was blocked or charged twice");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("L09");
			RequireFeatures("背包格数：4 → 8 格");
			Click(viewport, enqueue);
			research.ApplyData(ResearchManager.GetNode("L09").RequiredData);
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
			Require(host.GetChild(0) is ResearchTree, "Y did not open research while placing a building");
			long playTime = manager.PlayTimeTicks;
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(manager.PlayTimeTicks == playTime, "The workshop advanced while research was open");
			viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(host.GetChild(0) == workshop && !workshop.IsTimePaused && workshop.GetSelection() == (int)BuildingKind.Belt,
				"Esc did not restore running time and the placement selection from the research tree");
			Require(mode.Text == "建筑模式", "Returning from research did not restore the world mode");

			Click(viewport, blueprintTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(blueprintTab.Active && !factoryTab.Active &&
				((Control)workshop.FindChild("BlueprintPanel", recursive: true, owned: false)).IsVisibleInTree(),
				"The blueprint workspace tab did not reveal the blueprint workbench");
			Require(resources.IsVisibleInTree() && funds.Text == world.Money.ToString() && mode.Text == "查看模式",
				"Blueprint editing lost the session balance or showed the world mode");
			viewport.PushInput(new InputEventKey { Keycode = Key.X, Pressed = true }, inLocalCoords: true);
			Require(mode.Text == "拆除模式", "Blueprint demolition did not update the global status");
			Click(viewport, factoryTab);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(factoryTab.Active && !((Control)workshop.FindChild("BlueprintPanel", recursive: true, owned: false)).IsVisibleInTree(),
				"The factory workspace tab did not restore the factory floor");
			Require(mode.Text == "建筑模式", "Returning from blueprints did not restore the world mode");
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
		Require(tab.Active && cards.Select(card => card.Kind).SequenceEqual(expected), $"Incorrect build cards in {tab.LabelText}");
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
			Require(world.Width == 15 && world.Height == 15 && world.PurchasedPlotCount == 0 && world.Money == 100 && world.Buildings.Count == 0,
				"Fresh session did not start on an empty 5×5 floor with 100 credits");
			Require(Unlocked("K00") && !research.TryPurchase("K00") && !research.TryPurchase("K01") && !research.TryPurchase("K03") && world.Money == 100,
				"Purchasing a starting, unaffordable or out-of-order technology changed the balance");
			var supply = Place(world, BuildingKind.CopperSource, new(5, 5));
			Place(world, BuildingKind.Furnace, new(6, 5));
			Place(world, BuildingKind.Market, new Vector2I(7, 5));
			Require(supply.RemainingStock == 10 && world.Money == 35 && manager.Funds == 35,
				"The first production line did not consume 65 credits and start with ten ore");
			world.AdvanceTicks(1200);
			Require(world.At(supply.Cell) == null && world.Earned == 40 && world.Money == 75 && manager.Funds == 75,
				"The first shipment did not exhaust its crate and credit 40");
			for (int batch = 0; batch < 4; batch++)
			{
				Place(world, BuildingKind.CopperSource, new(5, 5));
				world.AdvanceTicks(1200);
			}
			var processing = ResearchManager.GetNode("P02");
			Require(world.Money == 155 && research.GetPurchaseShortfall(processing) == 20 && !research.TryPurchase("P02") &&
				world.Money == 155 && !MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && !Unlocked("P02"),
				"A purchase priced within the balance bypassed the 65-credit floor or granted a machine on failure");
			Place(world, BuildingKind.CopperSource, new(5, 5));
			world.AdvanceTicks(1200);
			Require(world.Money == 175 && research.GetPurchaseShortfall(processing) == 0 && research.TryPurchase("P02") &&
				world.Money == 65 && !research.TryPurchase("P02") && !research.TryPurchase("P03") && research.Queue.Count == 0,
				"A purchase leaving exactly 65 credits failed, was repeatable or admitted an unaffordable purchase");
			Require(MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && ItemManager.Instance.IsUnlocked("copper_wire") &&
				RecipeManager.Instance.IsUnlocked("copper_wire") && !RecipeManager.Instance.IsUnlocked("gravity_wave_transceiver"),
				"P02 did not grant its own machine, product and recipe independently of later research");
			var funded = world.Serialize();
			var remainingPaid = StationTechnologies.Where(id => id != "P02").ToArray();
			funded.Money = remainingPaid.Sum(FundsCost) + ResearchManager.RequiredWorkingFunds;
			world = FactoryWorld.Deserialize(funded);
			manager.AttachSession(1, "research round trip", manager.PlayTimeTicks, world);
			Require(remainingPaid.All(research.TryPurchase) && world.Money == ResearchManager.RequiredWorkingFunds &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Assembler) && MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) &&
				ItemManager.Instance.IsUnlocked(SampleId) && RecipeManager.Instance.IsUnlocked(RecipeManager.StudyRecipeId),
				"Paid research did not grant its equipment and wildcard study at the expected price");
			var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(7, 7));
			Credits stationBalance = ResearchManager.RequiredWorkingFunds - lab.Definition.Price;
			Require(world.Money == stationBalance && !lab.PendingPurchase && !Unlocked("M08") && !Unlocked("M09") && !Unlocked("M23"),
				"Buying the station before producing a sample charged the wrong price or granted a research project");
			CompleteResearch(EngineTechnologies);
			CompleteResearch("K04", "M30");
			Require(research.TryEnqueue("P07"), "Could not begin cargo drive research");
			research.ApplyData(DataCost("P07") + 300);
			Require(research.StoredData == 300 && saveManager.SaveWorld(1, world, "banked research", manager.PlayTimeTicks),
				"Could not save banked data");
			research.Reset();
			Require(saveManager.TryLoadGame(1, out var banked) && banked != null && research.StoredData == 300 &&
				research.Queue.Count == 0 && research.CurrentData == 0, "Save did not restore banked data independently of queue progress");
			world = banked!;
			lab = world.At(lab.Cell)!;
			Require(research.TryEnqueue("K05") && research.CurrentData == 300 && research.StoredData == 0 && research.TryEnqueue("L05"),
				"Restored banked data was not spent on the next legal project");
			research.ApplyData(687);
			Feed(lab, Sample());
			AdvanceUntilStudying(world, lab);
			world.AdvanceTicks(9);
			research.SetResearchValue(SampleId, 25); // The ongoing study must settle at the current, not its starting, yield.
			research.SetResearchValue(ItemManager.CopperOreId, 0);
			Require(saveManager.SaveWorld(1, world, "research round trip", GameManager.Instance.PlayTimeTicks), "SaveWorld failed");

			// Clear the singleton so the assertions below can only succeed from the slot's saved state.
			ResearchManager.Instance.Reset();
			Require(research.GetResearchValue(SampleId) == SampleYield && !Unlocked("P02") && !Unlocked("K04"),
				"Reset did not clear purchased technology and restore prototype yield");

			if (!saveManager.TryLoadGame(1, out var loaded) || loaded == null)
				throw new InvalidOperationException("TryLoadGame failed");
			Require(loaded.Money == stationBalance && loaded.Earned == 240 && manager.Funds == stationBalance &&
				Unlocked("P02") && Unlocked("P03") && Unlocked("K03") && Unlocked("K04") && !Unlocked("K05") &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && MachineManager.Instance.IsUnlocked(BuildingKind.Assembler) &&
				MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) && ItemManager.Instance.IsUnlocked(SampleId) &&
				RecipeManager.Instance.IsUnlocked(RecipeManager.StudyRecipeId) && research.CurrentData == 987 &&
				research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.StoredData == 0, "Save did not restore cash, paid unlocks, FIFO order and head progress");
			var loadedLab = loaded.At(lab.Cell);
			Require(loadedLab is { Kind: BuildingKind.ResearchLab, PendingPurchase: false, ProcessingDurationTicks: StudyTicks, ProcessingElapsedTicks: 9 } &&
				research.GetResearchValue(SampleId) == 25 && research.GetResearchValue(ItemManager.CopperOreId) == 0 && research.GetResearchValue(ItemManager.IronOreId) == 50,
				"Save did not preserve the active station and each item's independent research value");
			loaded.AdvanceTicks(StudyTicks - 10);
			Require(research.CurrentData == 987 && loadedLab!.IsProducing, "Restored study finished early");
			loaded.AdvanceTicks(1);
			Require(research.CurrentData == 1012 && research.GetResearchValue(SampleId) == 15,
				"Restored study did not settle exactly once at the current value");

			// The workbench must adopt the loaded session without re-rolling the research table.
			var workshop = GD.Load<PackedScene>("res://scene/workbench.tscn").Instantiate<Workshop>();
			AddChild(workshop);
			Require(research.CurrentData == 1012 && Unlocked("K03") && research.GetResearchValue(SampleId) == 15,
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
				research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentData == 1012 && Unlocked("K03") &&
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
