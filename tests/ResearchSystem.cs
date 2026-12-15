using System;
using System.Linq;
using Godot;

public partial class ResearchSystem : Node
{
	public override async void _Ready()
	{
		try
		{
			TestCatalog();
			TestLandExpansionResearch();
			TestBulkResourceCrates();
			TestFoldingEngineProduction();
			TestSingularityRefining();
			TestFootprintPortsAndSingleSlotBuffer();
			TestSharedLabSettlement();
			TestPausedStudyAndFloor();
			TestRequiredResearchSamples();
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
	private const int SampleYield = 2100;
	private const int StudyTicks = 80;
	internal static readonly string[] StationTechnologies =
		["K01", "P02", "P03", "M12", "M08", "M15", "M09", "M16", "M17", "M23", "M24", "M25", "K03"];
	internal static readonly string[] AllMachineTechnologies =
		[.. StationTechnologies, "M18", "P04", "K04", "M19", "P06", "K05", "M20", "M22", "M28", "M26", "P05", "K06", "L04", "L05", "L08"];
	private static readonly string[] MainTechnologies = ["K00", "K01", "K03", "K04", "K05", "K06", "K07"];

	private static bool Unlocked(string id) => ResearchManager.Instance.IsUnlocked(ResearchManager.GetNode(id));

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

	private static void TestCatalog()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		var items = ItemManager.Instance;
		var recipes = RecipeManager.Instance;
		const string reservedOre = "transcendence_crystal_ore";
		Require(items.ItemIds.Count == 35 && items.TryGetInfo(reservedOre, out var ore) && !ore!.Unlocked &&
			!recipes.TryGetInfo(RecipeManager.SourceId(reservedOre), out _) && !recipes.TryGetInfo(RecipeManager.PurchaseId(reservedOre), out _),
			"Expected 34 demo items and one registered but unavailable future ore");
		Require(items.ItemIds.Contains(ItemManager.SingularityOreId) && !items.ItemIds.Contains("singularity_ore") &&
			!items.TryGetInfo(RecipeManager.ResearchDataId, out _), "Retired ore ID or non-inventory research data leaked into the item catalog");
		var definitions = recipes.ExportPrototypeSnapshot();
		var manufacturing = new[] { BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler }
			.SelectMany(kind => MachineManager.Instance.GetInfo(kind).Recipes).ToArray();
		var packing = definitions.Where(recipe => recipe.PackingLevelDelta != 0).ToArray();
		Require(manufacturing.Length == 29 && manufacturing.All(recipe => recipe.Outputs.Count == 1 &&
			items.TryGetInfo(recipe.Outputs[0].ResourceId, out _)) && manufacturing.Select(recipe => recipe.Outputs[0].ResourceId).Distinct().Count() == 28 &&
			manufacturing.Count(recipe => recipe.Outputs[0].ResourceId == FoldingEngines.Level1Id) == 2 &&
			packing.Length == 2 && packing.Any(recipe => recipe.Id == RecipeManager.PackId && recipe.PackingLevelDelta == 1) &&
			packing.Any(recipe => recipe.Id == RecipeManager.UnpackId && recipe.PackingLevelDelta == -1),
			"Expected 29 recipes for 28 products, including two ways to assemble the same level-one engine");
		Require(definitions.Count(recipe => recipe.Id.StartsWith("sale:", StringComparison.Ordinal)) == 29 &&
			definitions.Count(recipe => recipe.Id.StartsWith("source:", StringComparison.Ordinal)) == 6 && recipes.PurchaseRecipes.Count == 6,
			"Wrong sale or natural-supply recipe count");
		var studies = MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).Recipes;
		Require(studies.Count == 1 && studies[0].Id == RecipeManager.StudyId(SampleId) && studies[0].StudyItemId == SampleId &&
			studies[0].Inputs.Count == 1 && studies[0].Inputs[0].ResourceId == SampleId &&
			studies[0].Outputs.SequenceEqual(new[] { new ResourceAmount(RecipeManager.ResearchDataId, SampleYield) }),
			"The research station must study only the gravity-wave transceiver and yield data, not cargo");
		foreach (string id in items.ItemIds)
		{
			int expected = id == SampleId ? SampleYield : 0;
			Require(items.GetInfo(id).ResearchValue == expected && research.GetResearchValue(id) == expected, $"Wrong research value for {id}");
		}
		Require(research.AdjustResearchValue(SampleId, -10) == SampleYield - 10, "AdjustResearchValue failed");
		research.SetResearchValue(SampleId, 5000);
		Require(research.GetResearchValue(SampleId) == 5000, "SetResearchValue failed");
		research.Reset();
		Require(research.GetResearchValue(SampleId) == SampleYield, "Reset did not restore the sample yield");
		var nodes = ResearchManager.Nodes;
		string[] initial = ["K00", "M01", "P01", "L01", "L03"];
		string[] data = ["P04", "K04", "P06", "K05", "P05", "K06", "K07", "M18", "M19", "M20", "M22", "M26", "M28", "L04", "L05", "L08", "L09", "L10", "T01", "T02", "T03", "T04"];
		Require(nodes.Count == 41 && nodes.Select(node => node.Id).ToHashSet().SetEquals([.. initial, .. StationTechnologies, "L02", .. data]) &&
			nodes.All(node => initial.Contains(node.Id) ? node.RequiredFunds == 0 && node.RequiredData == 0 :
				data.Contains(node.Id) ? node.RequiredData > 0 && node.RequiredFunds == 0 : node.RequiredFunds >= 100 && node.RequiredData == 0) &&
			nodes.Where(node => research.IsUnlocked(node)).Select(node => node.Id).ToHashSet().SetEquals(initial) &&
			nodes.Sum(node => node.RequiredFunds) == 7850 && nodes.Sum(node => node.RequiredData) == 38250,
			"Wrong Phase I technology catalog, prices or initial unlocks");
		Require(!MachineManager.Instance.IsUnlocked(BuildingKind.Belt, 1) && !MachineManager.Instance.IsUnlocked(BuildingKind.Splitter, 1),
			"Starting logistics admitted high-level variants");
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
		research.ImportUnlocks([.. StationTechnologies, "M18", "P04", "K04", "M19", "P06", "K05", "M20"]);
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

	private static void TestFoldingEngineProduction()
	{
		const string first = FoldingEngines.Level1Id, second = FoldingEngines.Level2Id;
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, "L02", "M18", "P04"]);
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, Inventory = ResearchSystem.EngineBag(9) });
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
		Require(world.Inventory.BagEngines == new EngineStock(10, 0) && world.EngineUsage == 10 && !world.At(b.Cell)!.IsProducing,
			"Uploading after a mid-shipment save did not preserve the occupied slots");
		MachineManager.Instance.SetUnlocked(BuildingKind.Packer, true);
		Require(world.TryPlace(BuildingKind.Packer, new(3, 3), 0) && world.At(new(3, 3)) is { PendingPurchase: false },
			"Building a packer did not consume an engine");
		world.AdvanceTicks(1);
		Require(world.At(b.Cell)!.IsProducing && world.EngineUsage == 10, "Using an engine did not unblock the waiting assembler");

		research.ImportUnlocks([.. StationTechnologies, "L02", "M18", "P04", "K04", "M19", "P06"]);
		world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, Inventory = ResearchSystem.EngineBag(10) });
		var preassembly = Place(world, BuildingKind.Assembler, Vector2I.Zero);
		var finalAssembly = Place(world, BuildingKind.Assembler, Vector2I.Right);
		uploader = Place(world, BuildingKind.Uploader, new Vector2I(2, 0));
		uploader.Machine!.UploadTargetSlot = 0;
		Require(preassembly.TrySelectRecipe("folding_iris") && finalAssembly.TrySelectRecipe("folding_engine_iris"), "Missing P06 assembly route");
		Require(uploader.CanAcceptAt(0, ItemManager.Instance.Create("folding_iris")) &&
			!finalAssembly.CanAcceptAt(0, ItemManager.Instance.Create("copper_heat_sink")), "Uploader rejected the iris or the final assembler admitted an unrelated input");
		Stock(preassembly, "copper_heat_sink", 1);
		Stock(preassembly, "singularity_wafer", 2);
		Stock(finalAssembly, "box_core", 1);
		world.AdvanceTicks(1);
		Require(preassembly.IsProducing && preassembly.ProcessingDurationTicks == 60, "A full engine stock blocked non-engine preassembly");
		world.AdvanceTicks(65);
		Require(finalAssembly.InputCount == 2 && !finalAssembly.IsProducing && world.EngineUsage == 10, "The iris route bypassed the shared engine cap");
		MachineManager.Instance.SetUnlocked(BuildingKind.Packer, true);
		Require(world.TryPlace(BuildingKind.Packer, new(3, 3), 0) && world.At(new(3, 3)) is { PendingPurchase: false },
			"Building a packer did not consume an engine");
		world.AdvanceTicks(1);
		Require(finalAssembly.IsProducing && finalAssembly.ProcessingDurationTicks == 40 && world.EngineUsage == 10, "Iris assembly did not reserve the last slot");
		world = FactoryWorld.Deserialize(world.Serialize());
		world.AdvanceTicks(45);
		Require(world.Inventory.BagEngines == new EngineStock(10, 0), "The restored iris recipe did not upload one ordinary level-one engine");

		research.ImportUnlocks([.. StationTechnologies, "L02", "M18", "P04", "K04", "M19", "P06", "K05", "M20", "M22", "M28", "M26", "P05"]);
		world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 400, Inventory = ResearchSystem.EngineBag(8) });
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
		Require(world.Inventory.BagEngines == new EngineStock(8, 1) && world.EngineUsage == 9,
			"The resumed Mk.II job did not settle at the same uploader without K06");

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
			research.ImportUnlocks(["K01", "P02", "M08"]);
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
		research.ImportUnlocks([.. StationTechnologies, "M18", "P04"]);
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
			Require(!lab.CanAcceptAt(0, copper) && !lab.CanAcceptAt(0, Sample(1)) && !market.CanAcceptAt(0, Sample(1)) &&
				market.CanAcceptAt(0, Sample()), "Study must reject non-samples and both study and sale must reject packed goods");
			Require(lab.InputSlotCount == 1 && lab.OutputSlotCount == 0 && research.TryEnqueue("K04"),
				"Research station did not expose exactly one input and no data output");
			Feed(belt, Sample());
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
		Require(!research.TryEnqueue("K04"), "Enqueue succeeded without a factory session");
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 0 });
		var manager = GameManager.Instance;
		manager.AttachSession(1, "shared research", 0, world);
		try
		{
			Require(!research.TryEnqueue("M18"), "Funding the lab technology counted as building a research station");
			var first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			Require(first.PendingPurchase && !research.TryEnqueue("M18"), "An unpaid station enabled the queue");
			var offsite = new FactoryWorld(freeBuild: true);
			Place(offsite, BuildingKind.ResearchLab, Vector2I.Zero);
			Require(!research.TryEnqueue("M18"), "A workbench station enabled the live queue");
			Require(world.TryRemove(first.Cell), "Could not remove the unfunded station");
			world = new FactoryWorld();
			manager.AttachSession(1, "shared research", 0, world);
			first = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			var second = Place(world, BuildingKind.ResearchLab, Vector2I.Down);
			Require(!first.PendingPurchase && !second.PendingPurchase && world.Money == 10 &&
				!research.TryEnqueue("P04") && research.TryEnqueue("M18") && !research.TryEnqueue("P04") && !research.TryEnqueue("K04") &&
				!research.TryEnqueue("K00") && !research.TryEnqueue("K03") && !research.TryEnqueue("invalid"),
				"A paid station failed to enable research, or the queue admitted paid, duplicate, invalid or dependent research");
			research.ApplyData(3750);
			Require(research.TryEnqueue("P04"), "Could not fund P04 after completing M18");
			Require(research.TryEnqueue("K04"), "Could not spend overflow on K04");
			Require(Unlocked("K04") && !research.TryEnqueue("K05") && !research.TryEnqueue("M20") &&
				research.TryEnqueue("L04") && research.TryEnqueue("L05") && research.TryEnqueue("M19") && !research.TryEnqueue("P06"),
				"K05 or gold became available before the iris process, or an unfinished prerequisite counted");
			Feed(first, Sample());
			Feed(second, Sample());
			AdvanceUntilStudying(world, first);
			Require(second.IsProducing && first.ProcessingDurationTicks == StudyTicks && second.ProcessingDurationTicks == StudyTicks,
				"Both stations did not begin the same study in the same tick");
			world.AdvanceTicks(StudyTicks - 1);
			Require(research.CurrentData == 0 && !Unlocked("L04"), "Studies finished before their deadline");
			world.AdvanceTicks(1);
			Require(Unlocked("L04") && MachineManager.Instance.IsUnlocked(BuildingKind.Warehouse) && Unlocked("L05") &&
				research.Queue.SequenceEqual(new[] { "M19" }) && research.CurrentData == 699 && research.StoredData == 0 &&
				research.GetResearchValue(SampleId) == 2098 && first.InputCount == 0 && second.InputCount == 0,
				"Simultaneous completions must yield 2100 and 2099 globally and spill 699 to the third project");
			research.ApplyData(9901);
			Require(Unlocked("M19") && research.CurrentProject == null && research.CurrentData == 0 && research.StoredData == 9850 &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Buyer), "Emptying the queue did not bank all remaining data");
			research.ApplyData(1000);
			Require(research.StoredData == 9850 && !research.TryEnqueue("K07") && research.StoredData == 9850,
				"An empty queue or a locked project changed the banked data");
			Require(!research.TryEnqueue("K05") && research.TryEnqueue("P06") && research.TryEnqueue("K05") &&
				research.TryEnqueue("M20") && research.TryEnqueue("M22") && research.TryEnqueue("M28") && !research.TryEnqueue("P05") &&
				research.TryEnqueue("M26") && research.TryEnqueue("P05") &&
				research.TryEnqueue("K06") && research.CurrentData == 600 && !Unlocked("K06"),
				"Packing or advanced compression skipped its iris, gold or diamond prerequisite");
			research.ApplyData(6000);
			Require(Unlocked("K06") && research.StoredData == 1100 && research.TryEnqueue("K07") &&
				Unlocked("K07") && research.PhaseOneComplete && !Unlocked("L08") && research.Queue.Count == 0 &&
				research.StoredData == 600, "Banked data did not complete the main chain without completing optional research");
			Require(research.TryEnqueue("L08") && research.CurrentData == 600 && research.StoredData == 0,
				"Completing the Demo blocked optional research or lost the remaining data");
		}
		finally { manager.EndSession(); }
	}

	private static void TestRequiredResearchSamples()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(StationTechnologies);
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 100 });
		var manager = GameManager.Instance;
		manager.AttachSession(1, "mainline samples", 0, world);
		try
		{
			var station = Place(world, BuildingKind.ResearchLab, Vector2I.Zero);
			string[] sequence = ["M18", "P04", "K04", "M19", "P06", "K05", "M20", "M22", "M28", "M26", "P05", "K06", "K07"];
			int next = 0;
			for (int sample = 1; sample <= 10; sample++)
			{
				QueueAvailable();
				Feed(station, Sample());
				AdvanceUntilStudying(world, station);
				world.AdvanceTicks(StudyTicks);
				QueueAvailable();
				Require(Unlocked("K04") == (sample >= 2) && Unlocked("P06") == (sample >= 3) &&
					Unlocked("K05") == (sample >= 4) && Unlocked("K07") == (sample == 10),
					$"Mainline milestone was reached at the wrong sample count ({sample})");
			}
			Require(research.StoredData == 1205 && !Unlocked("L04") && !Unlocked("L05") && !Unlocked("L08"),
				"The required route spent the wrong amount or granted optional technology");

			void QueueAvailable()
			{
				while (next < sequence.Length && research.HasPrerequisites(ResearchManager.GetNode(sequence[next])))
				{
					Require(research.TryEnqueue(sequence[next]), $"Cannot enqueue mainline {sequence[next]}");
					next++;
				}
			}
		}
		finally { manager.EndSession(); research.Reset(); }
	}


	private static void TestPausedStudyAndFloor()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks([.. StationTechnologies, "M18", "P04"]);
		var world = new FactoryWorld();
		var manager = GameManager.Instance;
		manager.AttachSession(1, "paused study", 0, world);
		try
		{
			var lab = Place(world, BuildingKind.ResearchLab, Vector2I.Right);
			Feed(lab, Sample());
			world.AdvanceTicks(StudyTicks + 1);
			Require(!lab.IsProducing && lab.InputCount == 1 && research.GetResearchValue(SampleId) == SampleYield,
				"Empty queue must buffer one item without studying it");
			Require(research.TryEnqueue("K04"), "Could not start buffered study");
			AdvanceUntilStudying(world, lab);
			world.AdvanceTicks(4);
			int elapsed = lab.ProcessingElapsedTicks;
			Require(elapsed == 4, "Pause fixture has no partial study");
			research.ApplyData(1500);
			world.AdvanceTicks(StudyTicks);
			Require(lab.InputCount == 1 && lab.ProcessingElapsedTicks == elapsed && research.GetResearchValue(SampleId) == SampleYield,
				"Active station consumed or advanced without a queue");
			research.SetResearchValue(SampleId, 1);
			Require(research.TryEnqueue("M19"), "Could not resume paused study");
			world.AdvanceTicks(StudyTicks - elapsed);
			Require(research.CurrentData == 1 && research.GetResearchValue(SampleId) == 1, "Paused study did not settle at the floor");
			Feed(lab, Sample());
			AdvanceUntilStudying(world, lab);
			Require(lab.ProcessingDurationTicks == StudyTicks, "Minimum-value study changed the study duration");
			world.AdvanceTicks(StudyTicks);
			Require(research.CurrentData == 2 && research.GetResearchValue(SampleId) == 1 && lab.OutputCount == 0,
				"Minimum-value study must yield one non-storable datum without further decay");
		}
		finally { manager.EndSession(); }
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
			research.ImportUnlocks([.. StationTechnologies, "L02", "M18", "P04", "K04"]);
			var trading = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 300, Inventory = ResearchSystem.EngineBag(1) });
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
				Require(research.TryEnqueue("M19"), "Could not queue heat sink technology");
				research.ApplyData(123);
				Require(saves.SaveWorld(1, loaded, "technology gate", manager.PlayTimeTicks), "SaveWorld failed");
				ResearchManager.Instance.Reset();
				Require(saves.TryLoadGame(1, out var resumed) && resumed!.At(trader.Cell)!.Box != null && resumed.LoadWarnings.Count == 0 &&
					research.CurrentProject?.Id == "M19" && research.CurrentData == 473,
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
			var option = hud.FindChild(optionName, true, false) as Button
				?? throw new InvalidOperationException("The inspector did not offer the saved blueprint");
			Require(option.Disabled && box.Box == null, "The factory offered a blueprint with locked buildings");
			Click(viewport, option);
			Require(box.Box == null, "Clicking a locked blueprint started the box");
			var workbench = workshop.GetNode<WorkshopHud>("BlueprintWorkbench/UI/WorkshopHud");
			CheckCategory(workbench, 0, BuildingKind.IronSource, BuildingKind.CopperSource, BuildingKind.SingularityOreSource,
				BuildingKind.CarbonSource, BuildingKind.GoldSource, BuildingKind.SiliconSource, BuildingKind.Market, BuildingKind.Buyer);
			CheckCategory(workbench, 1, BuildingKind.Furnace, BuildingKind.Processor, BuildingKind.Assembler, BuildingKind.BoxLv1, BuildingKind.BoxLv2);
			CheckCategory(workbench, 2, BuildingKind.Belt, BuildingKind.Crossing, BuildingKind.Splitter, BuildingKind.Warehouse, BuildingKind.Packer, BuildingKind.Unpacker, BuildingKind.Uploader);
			CheckCategory(workbench, 3, BuildingKind.ResearchLab);

			Require(research.TryPurchase("P02"), "Could not buy processor technology");
			workshop.ResumeFromResearch();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			option = hud.FindChild(optionName, true, false) as Button
				?? throw new InvalidOperationException("The inspector lost the saved blueprint after research");
			Require(!option.Disabled,
				"Unlocking the technology did not offer the blueprint");
			Click(viewport, option);
			Require(box.Box != null, "Selecting an unlocked blueprint did not start the box");

			MachineManager.Instance.SetUnlocked(BuildingKind.Uploader, true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(hud.FindChild("DiscardEngine1", true, false) == null && hud.FindChild("DiscardEngine2", true, false) == null &&
				hud.FindChild("EngineUsage", true, false) is Label, "The HUD offered construction stock instead of the production cap");
			var uploader = Place(world, BuildingKind.Uploader, new Vector2I(3, 3));
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(3.5f, 3.5f) * FactoryBoard.CellSize));
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			Require(hud.FindChild("UploadTargetSlot0", true, false) is Control && hud.FindChild("UploadTargetStock", true, false) == null &&
				uploader.Machine!.UploadTargetSlot == null, "A new uploader did not offer backpack-only targeting");
			Click(viewport, (Control)hud.FindChild("UploadTargetSlot0", true, false));
			Require(uploader.Machine!.UploadTargetSlot == 0, "Choosing the first backpack slot did not set the uploader destination");

			research.ImportUnlocks([.. AllMachineTechnologies, "L02"]);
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
			Require(mode.Text == "查看模式" && resources.IsVisibleInTree() && funds.Text == ((Credits)8000).ToString() && data.Text == "0",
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
			for (int variant = 1; variant <= 2; variant++)
			{
				viewport.PushInput(new InputEventKey { Keycode = Key.Tab, Pressed = true }, inLocalCoords: true);
				int count = variant == 1 ? 100 : 1000;
				Credits price = (Credits)ItemManager.Instance.GetInfo(ItemManager.IronOreId).Value * count;
				Require(hud.FindChildren("*", "Label", true, false).OfType<Label>().Any(label =>
					label.IsVisibleInTree() && label.Text.Contains($"（{count} 件）") && label.Text.Contains($"¥{price}")),
					"Tab did not show the bulk crate quantity and purchase price");
			}
			Click(viewport, board.GetGlobalTransformWithCanvas() * (new Vector2(2.5f, 2.5f) * FactoryBoard.CellSize));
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
			var laneIds = new[] { "K00", "P01", "M01", "L01", "L03" };
			var lanes = tree.FindChild("LaneLabels", true, false).GetChildren().OfType<Label>();
			float mainY = Card("K00").GlobalPosition.Y;
			float industryY = Card("P01").GlobalPosition.Y;
			float resourcesY = Card("M01").GlobalPosition.Y;
			var industrialRecipes = MachineManager.Instance.GetInfo(BuildingKind.Processor).Recipes
				.Concat(MachineManager.Instance.GetInfo(BuildingKind.Assembler).Recipes).Select(recipe => recipe.Id).ToHashSet();
			Require(cards.All(card => cards.All(other => card == other || !card.GetGlobalRect().Intersects(other.GetGlobalRect()))) &&
				mainCards.Zip(mainCards.Skip(1), (a, b) => a.GlobalPosition.X < b.GlobalPosition.X &&
					a.GlobalPosition.Y == b.GlobalPosition.Y).All(ordered => ordered) &&
				lanes.Select(label => label.Text).SequenceEqual(new[] { "主线", "工业", "资源", "物流", "贸易" }) &&
				laneIds.Zip(laneIds.Skip(1), (a, b) => Card(a).GlobalPosition.Y < Card(b).GlobalPosition.Y).All(ordered => ordered),
				"Technology cards overlapped or did not preserve progression and category order");
			float tradeY = Card("L03").GlobalPosition.Y;
			foreach (string id in new[] { "T01", "T02", "T03", "T04" })
				Require(ResearchManager.GetNode(id).Category == ResearchCategory.Trade && Card(id).GlobalPosition.Y >= tradeY,
					$"{id} did not appear in the trade band");
			foreach (var node in ResearchManager.Nodes)
			{
				float y = Card(node.Id).GlobalPosition.Y;
				if (node.Category == ResearchCategory.Main)
					Require(y == mainY, $"{node.Id} did not remain on the main track");
				else if (node.Recipes.Any(industrialRecipes.Contains))
					Require(y >= industryY && y < resourcesY, $"{node.Id} did not appear in the industry band");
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

			await Pick("L02");
			var backpackTech = ResearchManager.GetNode("L02");
			Require(backpackTech.Category == ResearchCategory.Logistics && backpackTech.Prerequisites.SequenceEqual(["L01"]) &&
				backpackTech.RequiredFunds == 150 && !enqueue.Disabled, "Backpack was not offered after basic logistics for 150 credits");
			await Pick("P02");
			Require(!enqueue.Disabled && world.Money == 8000 && !Unlocked("P02"), "Selecting a fundable technology purchased it");
			ClickMap(Card("P02"), doubleClick: true);
			Require(world.Money == 8000 && !Unlocked("P02"), "Double-click bypassed explicit funding");
			var processor = (Control)tree.FindChild(nameof(BuildingKind.Processor), true, false);
			var tip = main.GetNode<Control>("UI/info_canvas/HoverInfo");
			viewport.PushInput(new InputEventMouseMotion { Position = processor.GetGlobalRect().GetCenter() }, inLocalCoords: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var body = tip.GetNode<Label>("Body");
			Require(tip.Visible && tip.GetNode<Control>("Divider").IsVisibleInTree(),
				"Building hover did not show in info_canvas");
			Require(body.Size.Y <= body.GetMinimumSize().Y + 1 && body.GetRect().End.Y <= tip.Size.Y,
				"Hover kept the height for a previous width or clipped the wrapped body");
			Click(viewport, enqueue);
			Require(Unlocked("P02") && !Unlocked("P03") && enqueue.Disabled && world.Money == 7890 && research.Queue.Count == 0,
				"P02 did not unlock immediately and debit its funding without touching the queue");
			Require(funds.Text == ((Credits)7890).ToString(), "Research spending did not update the shared funds balance");
			Click(viewport, enqueue);
			Require(world.Money == 7890, "Repeated click charged an already-owned technology");
			var assembly = ResearchManager.GetNode("P03");
			Require(assembly.Prerequisites.ToHashSet().SetEquals(new[] { "P02", "K01" }) && !research.HasPrerequisites(assembly) &&
				!research.TryPurchase("P03"), "P03 did not require both prerequisite technologies");
			var assemblyLock = map.GetNode<Control>("LockP03");
			Require(Frame("P03").IsVisibleInTree() && assemblyLock.IsVisibleInTree() &&
				assemblyLock.GetGlobalRect().GetCenter().IsEqualApprox(Frame("P03").GetGlobalRect().GetCenter()) &&
				!Card("P03").IsVisibleInTree() && Card("P03").Disabled,
				"A card with unmet prerequisites did not show a centered lock on an inactive frame");
			ClickMap(assemblyLock);
			ClickMap(assemblyLock, doubleClick: true);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(tree.FindChild(nameof(BuildingKind.Processor), true, false) is MachineThumbControl && enqueue.Disabled && world.Money == 7890,
				"A card with an unmet prerequisite changed the selected details or charged funds");
			Require(research.TryPurchase("K01"), "Could not fund the second assembly prerequisite");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!assemblyLock.IsVisibleInTree() && Card("P03").IsVisibleInTree(),
				"Completing both prerequisites did not replace the lock with the assembly card");
			await Pick("P03");
			Require(tree.FindChild(nameof(BuildingKind.Assembler), true, false) is MachineThumbControl && requiredLabel.Text.Contains("210") &&
				!enqueue.Disabled, "Assembly did not become selectable and show its price and grant with both prerequisites met");
			Click(viewport, enqueue);
			Require(Unlocked("P03") && world.Money == 7570 && StationTechnologies.Skip(3).All(research.TryPurchase),
				"Could not complete the paid tree after buying assembly");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await Pick("M18");
			Require(enqueue.Disabled && requiredLabel.Text.Contains("750") && Frame("M18").Modulate.R < 1,
				"M18 did not appear dimmed or show its station gate and data requirement");
			ClickMap(Card("M18"), doubleClick: true);
			Require(research.Queue.Count == 0, "Double-click enqueued without a station");
			await Pick("L05");
			Require(Card("L05").GlobalPosition.X == Card("M18").GlobalPosition.X && enqueue.Disabled,
				"Buyer research was not in the first post-station column or was available without a station");
			var station = Place(world, BuildingKind.ResearchLab, new Vector2I(0, 2));
			await Pick("L05");
			Require(!Unlocked("K04") && !enqueue.Disabled && requiredLabel.Text.Contains("1750"),
				"Buyer research could not be started as soon as the station was built");
			await Pick("M18");
			Require(!station.PendingPurchase && !enqueue.Disabled && Frame("M18").Modulate == Colors.White && research.Queue.Count == 0,
				"A paid research station did not brighten and enable the selected technology");
			Click(viewport, enqueue);
			Require(research.CurrentProject?.Id == "M18" && enqueue.Disabled && !Unlocked("M18") && world.Money == 255,
				"Enqueue charged cash or granted the project before study");
			Click(viewport, enqueue);
			ClickMap(map.GetNode<Control>("LockP04"), doubleClick: true);
			Require(research.Queue.SequenceEqual(new[] { "M18" }) && enqueue.Disabled, "Queued prerequisite enabled a dependent project");
			research.ApplyData(5001);
			Require(research.TryEnqueue("P04") && research.TryEnqueue("K04") && research.TryEnqueue("M19") && research.TryEnqueue("P06"),
				"Could not spend overflow on the route to packing");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Require(!overlayQueue.IsVisibleInTree() && chart.OffsetTop == emptyMapTop,
				"Completing the head did not clear the queue strip");
			Require(data.Text == "1", "Banked research data did not appear in the global readout");
			await Pick("K05");
			Require(!enqueue.Disabled, "Completing the head did not make its dependent selectable");
			Click(viewport, enqueue);
			ClickMap(Card("K04"), doubleClick: true);
			Require(enqueue.Disabled && research.Queue.SequenceEqual(new[] { "K05" }), "Double-click on a completed project changed the queue");
			await Pick("L05");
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
			Require(!research.TryEnqueue("M20") && research.TryEnqueue("M26"), "Gold must wait for K05; diamonds can be researched earlier");
			research.ApplyData(15000);
			Require(!research.TryEnqueue("P05") && research.TryEnqueue("M20") && research.TryEnqueue("M22") && research.TryEnqueue("M28") &&
				research.TryEnqueue("P05") && research.TryEnqueue("K06"), "Could not use banked data to begin advanced compression");
			research.ApplyData(1000);
			Require(Unlocked("K06"), "Advanced compression did not complete");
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
			Require(world.Money == moneyBeforeBag - 150 && world.Inventory.SlotCount == 4, "Late backpack purchase was blocked or charged twice");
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
			Require(backpack.IsVisibleInTree() && backpack.FindChild("BagSlot3", true, false) != null, "Purchased backpack did not open with four slots");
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
				"A purchase leaving exactly 65 credits failed, was repeatable or admitted out-of-order research");
			Require(MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && ItemManager.Instance.IsUnlocked("copper_wire") &&
				RecipeManager.Instance.IsUnlocked("copper_wire") && !RecipeManager.Instance.IsUnlocked("gravity_wave_transceiver"),
				"P02 did not grant its own machine, product and recipe independently of later research");
			var funded = world.Serialize();
			funded.Money = 8000;
			world = FactoryWorld.Deserialize(funded);
			manager.AttachSession(1, "research round trip", manager.PlayTimeTicks, world);
			Require(StationTechnologies.Where(id => id != "P02").All(research.TryPurchase) && world.Money == 410 &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Assembler) && MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) &&
				ItemManager.Instance.IsUnlocked(SampleId) && RecipeManager.Instance.IsUnlocked(RecipeManager.StudyId(SampleId)),
				"Paid research did not grant its equipment and sample study at the expected price");
			var lab = Place(world, BuildingKind.ResearchLab, new Vector2I(7, 7));
			Require(world.Money == 365 && research.TryEnqueue("M18"), "Could not build the funded research station and begin M18");
			research.ApplyData(5300);
			Require(research.TryEnqueue("P04") && research.TryEnqueue("K04") && research.TryEnqueue("M19") && research.TryEnqueue("P06"),
				"Could not spend overflow on the route to packing");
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
			Require(saveManager.SaveWorld(1, world, "research round trip", GameManager.Instance.PlayTimeTicks), "SaveWorld failed");

			// Clear the singleton so the assertions below can only succeed from the slot's saved state.
			ResearchManager.Instance.Reset();
			Require(research.GetResearchValue(SampleId) == SampleYield && !Unlocked("P02") && !Unlocked("K04"),
				"Reset did not clear purchased technology and restore prototype yield");

			if (!saveManager.TryLoadGame(1, out var loaded) || loaded == null)
				throw new InvalidOperationException("TryLoadGame failed");
			Require(loaded.Money == 365 && loaded.Earned == 240 && manager.Funds == 365 &&
				Unlocked("P02") && Unlocked("P03") && Unlocked("K03") && Unlocked("K04") && !Unlocked("K05") &&
				MachineManager.Instance.IsUnlocked(BuildingKind.Processor) && MachineManager.Instance.IsUnlocked(BuildingKind.Assembler) &&
				MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) && ItemManager.Instance.IsUnlocked(SampleId) &&
				RecipeManager.Instance.IsUnlocked(RecipeManager.StudyId(SampleId)) && research.CurrentData == 987 &&
				research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.StoredData == 0, "Save did not restore cash, paid unlocks, FIFO order and head progress");
			var loadedLab = loaded.At(lab.Cell);
			Require(loadedLab is { Kind: BuildingKind.ResearchLab, PendingPurchase: false, ProcessingDurationTicks: StudyTicks, ProcessingElapsedTicks: 9 } &&
				research.GetResearchValue(SampleId) == 25, "Save did not preserve the paid station, active duration, elapsed time and current sample yield");
			loaded.AdvanceTicks(StudyTicks - 10);
			Require(research.CurrentData == 987 && loadedLab!.IsProducing, "Restored study finished early");
			loaded.AdvanceTicks(1);
			Require(research.CurrentData == 1012 && research.GetResearchValue(SampleId) == 24,
				"Restored study did not settle exactly once at the current value");

			// The workbench must adopt the loaded session without re-rolling the research table.
			var workshop = GD.Load<PackedScene>("res://scene/workbench.tscn").Instantiate<Workshop>();
			AddChild(workshop);
			Require(research.CurrentData == 1012 && Unlocked("K03") && research.GetResearchValue(SampleId) == 24,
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
				research.GetResearchValue(SampleId) == 24 && System.IO.File.ReadAllText(path) == oldDocument,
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
