using System;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class PackingSystem : Node
{
    public override void _Ready()
    {
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        try
        {
            ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
            WildcardConjunction();
            PackingBoundaryAndReload();
            UnpackingBoundaryAndBackpressure();
            DemolishActiveRecipes();
            PortsAndBlueprint();
            DeploymentCosts();
            DeploymentGroups();
            BoxedDeploymentCosts();
            BoxedRebindAndReload();
            GD.Print("Packing: conversion boundaries, timing, saves, backpack-funded deployment, rotation, groups, nested installation and rebind passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static ProcessingStage Stage(BuildingKind kind)
    {
        var device = new PlacedBuilding(MachineManager.Instance.Create(kind), Vector2I.Zero, 0, false);
        if (kind == BuildingKind.Furnace) device.RestoreRecipeSelection("graphite");
        return device.Machine!;
    }
    private static ItemDefinition Ore(int level = 0) => ItemManager.Instance.Create(ItemManager.CopperOreId, level);
    private static void Start(ProcessingStage stage) { Credits funds = 0; stage.Start(ref funds); }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void WildcardConjunction()
    {
        var recipe = new RecipeResource
        {
            Id = "wildcard-conjunction-test", DurationTicks = 40,
            Inputs = [new AmountResource { ResourceId = ItemManager.CopperOreId, Amount = 1,
                WildcardIds = [RecipeManager.PackingLevelOneWildcard, RecipeManager.AnyItemWildcard] }],
            Outputs = [new AmountResource { ResourceId = "", Amount = 1,
                WildcardIds = [RecipeManager.AnyItemWildcard], InputIndex = 0 }],
        };
        // The public constructor validates the same serialized resource contracts used by catalog assets.
        var inputs = Recipe.ReadAmounts(recipe.Inputs);
        var oreP1 = Ore(1);
        var ingotP1 = ItemManager.Instance.Create(ItemManager.CopperIngotId, 1);
        var oreP0 = Ore(0);
        var manager = RecipeManager.Instance;
        Require(inputs[0].Matches(oreP1) && !inputs[0].Matches(ingotP1) && !inputs[0].Matches(oreP0),
            "Explicit item ID and wildcard predicates were not combined with AND");
        var levelZero = new ResourceAmount("", 1, [RecipeManager.PackingLevelZeroWildcard]);
        Require(levelZero.Matches(oreP0) && !levelZero.Matches(oreP1), "Grade-zero wildcard returned the wrong result");
        var researchWildcard = new ResourceAmount("", 1, [RecipeManager.ResearchValueNonzeroWildcard]);
        var transceiver = ItemManager.Instance.Create("gravity_wave_transceiver");
        Require(researchWildcard.Matches(transceiver) && researchWildcard.Matches(oreP0),
            "Raw ore and assembled transceivers must both begin with research value");
        var catalogPack = manager.Create(RecipeManager.PackId);
        var genericOutput = catalogPack.Outputs.Single();
        Require(catalogPack.Inputs.Single().WildcardIds.Contains(RecipeManager.CanPackWildcard) &&
            genericOutput.InputIndex == 0 && genericOutput.Matches(Ore(1)),
            "Generic pack recipe failed wildcard matching or input-bound output selection");
        var study = manager.GetInfo(RecipeManager.StudyRecipeId).Inputs.Single();
        var packed = ItemManager.Instance.Create(transceiver.Id, 1);
        Require(study.Matches(transceiver) && study.Matches(packed) && study.Matches(oreP1) &&
            study.Matches(ItemManager.Instance.Create(FoldingEngines.Level1Id)), "Study did not accept every cargo type");
        var sale = manager.GetInfo(RecipeManager.SaleId(transceiver.Id)).Inputs.Single();
        Require(sale.Matches(transceiver) && sale.Matches(packed), "Packed cargo must qualify for sale");
        var engineSale = manager.GetInfo(RecipeManager.SaleId(FoldingEngines.Level1Id)).Inputs.Single();
        Require(engineSale.Matches(ItemManager.Instance.Create(FoldingEngines.Level1Id)), "Folding engine must qualify for sale");
	}

    private static void PackerConcurrentInputReservations()
    {
        var stage = Stage(BuildingKind.Packer);
        var ore = Ore();
        Require(stage.CanAccept(ore, arrivalTick: 20) && stage.CanAccept(ore, arrivalTick: 20),
            "Packer could not reserve two input arrivals on the same tick");
        stage.ReserveInput(ore, arrivalTick: 20);
        stage.ReserveInput(ore, arrivalTick: 20);
        stage.ReleaseInput(ore, arrived: true, tick: 20);
        stage.ReleaseInput(ore, arrived: true, tick: 20);
        Require(stage.InputCount == 2, "Packer did not accept same-tick arrivals from multiple inlets");
    }

    private static void PackingBoundaryAndReload()
    {
        var stage = Stage(BuildingKind.Packer);
        Require(stage.Accept(Ore(), 99), "Packer rejected its first 99 ingredients");
        Start(stage);
        Require(stage.FirstActive == null && stage.InputCount == 99, "Packer started before 100 ingredients");
        Require(!stage.CanAccept(Ore(1)), "Packer mixed grades in a stack");
        stage.ReserveInput(Ore());
        Require(!stage.CanAccept(Ore()), "Packer ignored its incoming reservation");
        stage.ReleaseInput(Ore(), arrived: true);
        Start(stage);
        Require(stage.FirstActive?.DurationTicks == 10, "Packing did not use 10 ticks");
        stage.AdvanceTicks(9);
        Require(stage.OutputCount == 0 && stage.InputCount == 100, "Packing completed early or discarded active inputs");
        var restored = Stage(BuildingKind.Packer);
        restored.Restore(stage.Serialize());
        restored.AdvanceTicks(1);
        var product = restored.GetOutputSlot(0);
        Require(product.Count == 1 && product.Item is { PackingLevel: 1, ProcessingDifficulty: 1 } && restored.InputCount == 0,
            "Packing/reload failed to convert exactly 100 copper ore into one P1 copper ore");
        Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).PackingLevel == 0,
            "Packing mutated the item prototype");

        var nested = Stage(BuildingKind.Packer);
        Require(nested.Accept(Ore(1), 100), "Packer rejected higher-grade ingredients");
        Start(nested);
        nested.AdvanceTicks(10);
        Require(nested.GetOutputSlot(0).Item?.PackingLevel == 2, "Packing did not support repeated levels");
    }

    private static void UnpackingBoundaryAndBackpressure()
    {
        var stage = Stage(BuildingKind.Unpacker);
        Require(stage.OutputCapacity == 100 && !stage.CanAccept(Ore()), "Unpacker accepted unpacked stock or has wrong capacity");
        Require(stage.Accept(Ore(2)), "Unpacker rejected P2 copper ore");
        Start(stage);
        stage.AdvanceTicks(39);
        Require(stage.OutputCount == 0, "Unpacker completed early");
        stage.AdvanceTicks(1);
        var product = stage.GetOutputSlot(0).Item!;
        Require(stage.OutputCount == 100 && product.PackingLevel == 1 && product.ProcessingDifficulty == 1,
            "Unpacker did not lower the packing level or produce 100");
        Require(stage.Accept(Ore(2)), "Unpacker rejected its next input");
        Start(stage);
        Require(stage.FirstActive == null, "Unpacker started with a full output buffer");
        for (int i = 0; i < 100; i++) stage.TakeOutput(product);
        Start(stage);
        stage.AdvanceTicks(40);
        Require(stage.OutputCount == 0 && stage.FirstActive != null, "Unpacker overwrote in-flight output reservations");
        var resumed = Stage(BuildingKind.Unpacker);
        resumed.Restore(stage.Serialize());
        for (int i = 0; i < 100; i++) resumed.CompleteOutput(product);
        resumed.AdvanceTicks(0);
        Require(resumed.OutputCount == 100 && resumed.GetOutputSlot(0).Item?.PackingLevel == 1 && resumed.InputCount == 0,
            "Unpacker failed to settle blocked work after restore");
    }

    private static void InheritedGradeAndDuration()
    {
        foreach (int level in new[] { 0, 1, 2 })
        {
            var saw = Stage(BuildingKind.Furnace);
            Require(saw.Accept(ItemManager.Instance.Create("carbon_ore", level)), "Saw rejected an eligible grade");
            Start(saw);
            int expected = level == 0 ? 40 : level == 1 ? 3200 : 256000;
            Require(saw.FirstActive?.DurationTicks == expected, "Packed recipe duration did not scale by 80 per level");
            saw.AdvanceTicks(expected - 1);
            Require(saw.OutputCount == 0, "Packed recipe completed early");
            var resumed = Stage(BuildingKind.Furnace);
            resumed.Restore(saw.Serialize());
            resumed.AdvanceTicks(1);
            Require(resumed.GetOutputSlot(0) is { Count: 1, Item: { Id: "graphite" } item } && item.PackingLevel == level,
                "Recipe output or saved active work lost its inherited grade");
        }
    }

    private static void DemolishActiveRecipes()
    {
        var world = Funded(60, small: 2, level1: 1);
        var cell = new Vector2I(2, 0);
        Require(world.TryPlace(BuildingKind.Packer, cell, 0) &&
            world.EditPlace(BoxStamp(PackerBlueprint("demolition-packer")), Vector2I.Zero),
            "Cannot set up standalone and boxed packers");
        var packer = world.At(cell)!;
        var box = world.At(Vector2I.Zero)!;
        var stage = box.Box!.Devices.Values.Single().Machine!;
        Require(packer.Machine!.Accept(Ore(), 100) && stage.Accept(Ore(1), 100), "Cannot load both packers");
        world.AdvanceTicks(10);
        Require(packer.IsProducing && box.IsProducing, "Both packers should be one tick from completion");
        Credits sales = (Ore().LiquidationValue + Ore(1).LiquidationValue) * 100;
        Credits proceeds = sales + packer.BodyRefund + box.BodyRefund;
        Credits before = world.Money;
        Require(world.RemovalRefund(packer) + world.RemovalRefund(box) == proceeds &&
            world.EditRemove([packer, box]) && world.Buildings.Count == 0 &&
            world.Money == before + proceeds && world.Earned == sales,
            "Demolition must sell the claimed inputs once, not the unfinished packs");
        world.AdvanceTicks(11);
        Require(world.UndoEdit() && world.Money == before && world.Earned == 0 &&
            packer.Machine.InputCount == 100 && stage.InputCount == 100 &&
            packer.Machine.OutputCount == 0 && stage.OutputCount == 0,
            "Removed jobs advanced off-map or undo failed to reverse their sale");
        Require(world.TryRemove(cell) && world.Earned == Ore().LiquidationValue * 100,
            "Direct removal rejected an unfinished pack or credited its output");
        world.AdvanceTicks(1);
        Require(stage.InputCount == 0 && stage.GetOutputSlot(0) is { Count: 1, Item.PackingLevel: 2 },
            "Undo did not resume the boxed recipe at its original progress");
        Require(!world.TryRemove(box.Cell), "Idle packed stock lost its demolition protection");
    }

    private static void WarehouseTransitRoundtrip()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = BuildingKind.Warehouse, CellX = 0, CellY = 1,
                    InputSlots = [new() { ItemId = ItemManager.CopperOreId, PackingLevel = 1, Count = 2 },
                                  new() { ItemId = ItemManager.CopperOreId, PackingLevel = 0, Count = 3 }] },
                new() { Kind = BuildingKind.Belt, CellX = 1, CellY = 1 },
                new() { Kind = BuildingKind.Warehouse, CellX = 2, CellY = 1 },
            ],
        });
        world.At(new(0, 1))!.SetOutputFilter(1, ItemManager.CopperOreId);
        world.AdvanceTicks(1);
        Require(world.HasMovingItems, "Warehouse did not dispatch stock");
        var json = JsonSerializer.Serialize(world.Serialize(), SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(json, SaveManager.JsonOptions)!);
        world.AdvanceTicks(240);
        var storage = world.At(new(2, 1))!;
        int unpacked = 0, packed = 0;
        foreach (var slot in storage.InputSlots)
        {
            if (slot.Item?.Id != ItemManager.CopperOreId) continue;
            if (slot.Item.PackingLevel == 1) packed += slot.Count;
            else if (slot.Item.PackingLevel == 0) unpacked += slot.Count;
            else throw new InvalidOperationException("Transit invented a packing grade");
        }
        Require(packed == 2 && unpacked == 3, "Warehouse/transit save merged or lost different packing grades");
    }

    private static void PortsAndBlueprint()
    {
        foreach (var kind in new[] { BuildingKind.Packer, BuildingKind.Unpacker })
        {
            var definition = MachineManager.Instance.Create(kind);
            Require(definition.Size == new Vector2I(1, 2), "Packing machine footprint is not 1x2");
            var longPorts = kind == BuildingKind.Packer ? definition.InputPorts : definition.OutputPorts;
            var shortPorts = kind == BuildingKind.Packer ? definition.OutputPorts : definition.InputPorts;
            Require(longPorts.Count == 4 && longPorts.Distinct().Count() == 4 &&
                longPorts.All(p => p.Cell.X == 0 && p.Cell.Y is 0 or 1 && Math.Abs(p.Facing.X) == 1) &&
                shortPorts.Count == 1 && shortPorts[0] == new BuildingPort(new(0, 1), Vector2I.Down),
                "Packing ports are not on the required long/short edges");
            for (int rotation = 0; rotation < 4; rotation++)
                foreach (bool mirrored in new[] { false, true })
                {
                    var world = new FactoryWorld(5, 5, freeBuild: true);
                    Require(world.TryPlace(kind, new(1, 1), rotation, mirrored: mirrored), "Rotated packing machine placement failed");
                    var placed = world.At(new(1, 1))!;
                    Require(placed.Size == definition.RotatedSize(rotation), "Rotated packing footprint changed");
                    Require(placed.InputPorts.Count == definition.InputPorts.Count && placed.OutputPorts.Count == definition.OutputPorts.Count,
                        "Rotating or mirroring lost ports");
                }
        }
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Require(layout.TryPlace(BuildingKind.Unpacker, new(0, 1), 0), "Could not place boxed unpacker");
        var compiled = BlueprintCompiler.Compile(layout, 1, null);
		Require(compiled.Ok && compiled.Compiled.ExitRoutes.Any(), $"Box compiler rejected unpacker output: {compiled.Message}");
        var blueprint = new BoxBlueprint
        {
            Id = "packing-regression", Level = 1,
            Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = compiled.Compiled,
        };
        var worldWithBox = new FactoryWorld(5, 5, freeBuild: true);
        Require(worldWithBox.TryPlace(BuildingKind.BoxLv1, new(2, 2), 0), "Could not place factory box");
        var shell = worldWithBox.At(new(2, 2))!;
        Require(worldWithBox.AssignBoxBlueprint(shell, blueprint), "Could not install unpacker blueprint");
        var stage = shell.Box!.Devices.Values.Single().Machine!;
        Require(stage.Accept(Ore(1)), "Boxed unpacker rejected packed stock");
        worldWithBox.AdvanceTicks(41);
        Require(stage.OutputCount == 100 && stage.GetOutputSlot(0).Item?.PackingLevel == 0,
            "Box scheduling lost unpacked output grade or quantity");
		var savedWorld = worldWithBox.Serialize();
		var restoredWorld = FactoryWorld.Deserialize(savedWorld, blueprintResolver: id => id == blueprint.Id ? blueprint : null);
		Require(restoredWorld.At(new(2, 2))!.Box!.Devices.Values.Single().Machine!.OutputCount == 100,
			"Box reload lost unpacked output stock");
    }

    private static BufferSlotSaveData SmallEngines(int count, int packingLevel = 0) =>
        new() { ItemId = InstallationParts.SmallEngineId, Count = count, PackingLevel = packingLevel };

    private static FactoryWorld Funded(int money, int small = 0, int level1 = 0, int level2 = 0) =>
        FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = money, UploadedEnginesLv1 = level1, UploadedEnginesLv2 = level2,
            Inventory = small == 0 ? null : new() { Slots = [SmallEngines(small)] },
        });

    private static void DeploymentCosts()
    {
        var cell = new Vector2I(1, 1);
        var definition = MachineManager.Instance.GetInfo(BuildingKind.Packer);
        Require(definition.PlacementPrice == 30, "Packer construction price changed");
        var wrongStock = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 30, Inventory = new() { Hand = SmallEngines(1), Slots = [SmallEngines(1, 1)] },
        });
        foreach (var world in new[] { Funded(30), Funded(29, small: 1), Funded(30, level1: 1, level2: 1), wrongStock })
        {
            Credits money = world.Money;
            var engines = world.Inventory.BagEngines;
            int small = world.Inventory.LooseSmallEngines;
            Require(world.CanPlace(BuildingKind.Packer, cell, 0) && world.TryPlace(BuildingKind.Packer, cell, 0) &&
                world.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Packer }, cell),
                "Missing payment prevented planning or reusing a packer");
            Require(world.Buildings.Count == 1 && world.At(cell) is { PendingPurchase: true } &&
                world.Money == money && world.Inventory.BagEngines == engines && world.Inventory.LooseSmallEngines == small, "Unfunded packer consumed partial payment");
        }
        Require(wrongStock.Inventory.Hand.Count == 1 && wrongStock.Inventory.Slot(0) is { Count: 1, Item.PackingLevel: 1 },
            "Failed placement consumed held or packed stock");
        var held = Funded(30, 1);
        Require(held.Inventory.TakeFromBag(0) && held.TryPlace(BuildingKind.Packer, cell, 0), "Could not plan a packer with a held engine");
        held.AdvanceTicks(1);
        var ghost = held.At(cell)!;
        Require(ghost.PendingPurchase && held.Money == 30 && held.Inventory.Hand.Count == 1 && held.Inventory.LooseSmallEngines == 0,
            "Automatic construction spent the hand or took cash without bag materials");
        Require(held.Inventory.Feed(held, ghost) && held.Inventory.Hand.Count == 0, "Manual ghost deposit did not take the held engine");
        held.AdvanceTicks(1);
        Require(!ghost.PendingPurchase && held.Money == 0, "Manual deposit did not commission the packer exactly once");
        var crowded = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 0, Inventory = new() { Hand = new() { ItemId = InstallationParts.SmallEngineId, Count = 1 },
                Slots = Enumerable.Range(0, 4).Select(_ => new BufferSlotSaveData { ItemId = ItemManager.CopperOreId, Count = 10 }).ToArray() },
        });
        Require(crowded.TryPlace(BuildingKind.Packer, cell, 0) && crowded.Inventory.Feed(crowded, crowded.At(cell)!), "Could not deposit into an unpaid plan");
        crowded = FactoryWorld.Deserialize(crowded.Serialize());
        Require(crowded.At(cell)!.DeliveredParts.SmallEngines == 1, "Reload lost the small engine deposited into the unpaid packer");
        Require(!crowded.TryRemove(cell) && crowded.At(cell) is { PendingPurchase: true } && crowded.Inventory.Hand.Count == 0,
            "Removing a ghost discarded its deposited engine or silently used the hand");
        Require(crowded.Inventory.TakeFromBag(2, bulk: true) && crowded.TryRemove(cell) && crowded.Inventory.Slot(2) is { Count: 1, Item.Id: InstallationParts.SmallEngineId } &&
            crowded.Inventory.Hand is { Count: 10, Item.Id: ItemManager.CopperOreId },
            "Cancellation did not return the deposit exactly once after a slot was freed");
        var funded = Funded(30, small: 1);
        Require(!funded.TryPlace(BuildingKind.Packer, new(4, 4), 0) && funded.Money == 30 && funded.Inventory.LooseSmallEngines == 1,
            "Out-of-bounds placement consumed packer payment");
        Require(funded.TryPlace(BuildingKind.Packer, cell, 0), "Exact-balance packer placement failed");
        var packer = funded.At(cell)!;
        Require(!packer.PendingPurchase && funded.Money == 0 && funded.Inventory.LooseSmallEngines == 0,
            "Successful placement did not pay one loose small engine and 30 credits");
        for (int rotation = 1; rotation <= 4; rotation++)
        {
            Require(funded.TryPlace(BuildingKind.Packer, cell, rotation, mirrored: true) && funded.At(cell) == packer,
                "Rotating a paid packer required another part or replaced its instance");
            Require(packer.Size == definition.RotatedSize(rotation) && funded.Money == 0 && funded.Inventory.LooseSmallEngines == 0,
                "Packer rotation changed its price or footprint");
        }
        Require(funded.TryPlace(BuildingKind.Belt, new(2, 1), 0), "Could not place a rotation blocker");
        Require(!funded.TryPlace(BuildingKind.Packer, cell, 1) && packer.Rotation == 0 && funded.At(new(1, 2)) == packer,
            "Blocked rotation changed the packer or its footprint");
        Require(funded.TryRemove(new(2, 1)), "Could not remove the unpaid rotation blocker");
        for (int batch = 0; batch < 2; batch++)
        {
            Require(packer.Machine!.Accept(Ore(), 100), "Paid packer rejected a full batch");
            funded.AdvanceTicks(41);
            var output = packer.Machine.GetOutputSlot(0);
            Require(output.Count == 1 && output.Item?.PackingLevel == 1, "Paid packer failed to finish a batch");
            var item = output.Item!;
            packer.Machine.TakeOutput(item);
            packer.Machine.CompleteOutput(item);
        }
        Require(funded.Money == 0 && funded.Inventory.LooseSmallEngines == 0, "Running the packer consumed more payment");
        var restored = FactoryWorld.Deserialize(funded.Serialize());
        Require(restored.At(cell)?.Kind == BuildingKind.Packer && restored.Money == 0 && restored.Inventory.LooseSmallEngines == 0,
            "Loading a paid packer charged it again");
        Require(funded.TryRemove(cell) && funded.Money == 15 && funded.Inventory.LooseSmallEngines == 0,
            "Packer demolition refunded an installation part");
        var legacy = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 0, Buildings = [new() { Kind = BuildingKind.Packer, CellX = 1, CellY = 1 }]
        });
        Require(legacy.At(cell)?.Kind == BuildingKind.Packer && legacy.Money == 0 && legacy.Inventory.BagEngines.Total == 0,
            "Legacy packer load required a retroactive engine");
        var unpaid = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 30, UploadedEnginesLv1 = 1, Inventory = new() { Slots = [SmallEngines(1)] },
            Buildings = [new() { Kind = BuildingKind.Packer, CellX = 1, CellY = 1, PendingPurchase = true, PendingPurchasePrice = 30 }]
        });
        Require(unpaid.At(cell) is { PendingPurchase: true } && unpaid.Money == 30 && unpaid.Inventory.LooseSmallEngines == 1 &&
            unpaid.AdvanceTicks(1) && !unpaid.At(cell)!.PendingPurchase && unpaid.Money == 0 &&
            unpaid.Inventory.LooseSmallEngines == 0 && unpaid.Inventory.BagEngines.Level1 == 1,
            "Saved unpaid packer charged during load or failed to settle using its own part");
        var unpacker = Funded(30, 0);
        Require(unpacker.TryPlace(BuildingKind.Unpacker, cell, 0) && unpacker.Money == 0,
            "Unpacker started requiring an engine");
        var shared = Funded(30, small: 1, level1: 1);
        Require(shared.TryPlace(BuildingKind.Packer, cell, 0) &&
            shared.Inventory.BagEngines == new EngineStock(1, 0) && shared.TryPlace(BuildingKind.BoxLv1, new(4, 4), 0) &&
            shared.At(new(4, 4)) is { PendingPurchase: false }, "Packer spent a factory-box engine");
        var onlySmall = Funded(30, small: 1);
        Require(onlySmall.TryPlace(BuildingKind.BoxLv1, new(4, 4), 0) && onlySmall.At(new(4, 4)) is { PendingPurchase: true } &&
            onlySmall.TryPlace(BuildingKind.Packer, cell, 0),
            "A small engine deployed a factory box instead of a packer");
        var card = BuildCard.Create(BuildingKind.Packer);
        Require(card.RequiredParts == new InstallationParts(default, 1) && card.PlacementCostText.Contains("30") &&
            card.PlacementCostText.Contains("小型折叠引擎 ×1"), "Packer card omitted an upfront cost");
        card.Free();
    }

    private static void DeploymentGroups()
    {
        BlueprintBuildingData[] group =
        [
            new() { Kind = BuildingKind.Packer },
            new() { Kind = BuildingKind.Packer, X = 2 },
        ];
        foreach (var world in new[] { Funded(60, 1), Funded(59, 2) })
        {
            Credits money = world.Money;
            int small = world.Inventory.LooseSmallEngines;
            Require(world.CanEditPlace(group, Vector2I.Zero) && world.EditPlaceGroup(group, Vector2I.Zero) &&
                world.At(Vector2I.Zero) is { PendingPurchase: false } && world.At(new(2, 0)) is { PendingPurchase: true } &&
                world.Money == money - 30 && world.Inventory.LooseSmallEngines == small - 1,
                "Group did not buy the affordable packer and reserve the remaining footprint");
        }
        var funded = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 60, Inventory = new() { Slots = [SmallEngines(1, 1), SmallEngines(1), SmallEngines(1)] },
        });
        Require(funded.EditPlaceGroup(group, Vector2I.Zero) && funded.Buildings.Count == 2 && funded.Money == 0 &&
            funded.Inventory.LooseSmallEngines == 0 && funded.Inventory.Slot(0).Count == 1, "Group did not pay once per packer from loose stacks");
        Require(funded.EditPlaceGroup(group, Vector2I.Zero) && funded.Money == 0 && funded.Inventory.LooseSmallEngines == 0,
            "Identical group paste charged existing packers");
        Require(funded.EditRemove(funded.Buildings.ToArray()) && funded.Inventory.LooseSmallEngines == 0,
            "Cut returned installation parts");
        Require(funded.EditPlaceGroup(group, Vector2I.Zero) && funded.Buildings.All(b => b.PendingPurchase) &&
            funded.UndoEdit() && funded.Buildings.Count == 0, "Cut/paste bypassed new packer payment");
        Require(funded.UndoEdit() && funded.Buildings.Count == 2 && funded.Inventory.LooseSmallEngines == 0,
            "Undo cut failed to restore paid packers");
        Require(funded.UndoEdit() && funded.Buildings.Count == 0 && funded.Money == 60 && funded.Inventory.LooseSmallEngines == 0,
            "Undo placement refunded installation parts");
        funded = Funded(60, 2);
        Require(funded.TryPlace(BuildingKind.Packer, Vector2I.Zero, 0), "Could not seed overlapping group");
        var original = funded.At(Vector2I.Zero);
        Require(funded.EditPlaceGroup(group, Vector2I.Zero) && funded.At(Vector2I.Zero) == original &&
            funded.Money == 0 && funded.Inventory.LooseSmallEngines == 0, "Partial overlap paid for the existing packer twice");
        BlueprintBuildingData[] mixed = [new() { Kind = BuildingKind.Packer }, new() { Kind = BuildingKind.Processor, X = 2 }];
        var insufficientGroupFunds = Funded(30, 1);
        Require(insufficientGroupFunds.EditPlaceGroup(mixed, Vector2I.Zero) && insufficientGroupFunds.Buildings.Count == 2 &&
            insufficientGroupFunds.At(Vector2I.Zero) is { PendingPurchase: false } &&
            insufficientGroupFunds.At(new(2, 0)) is { PendingPurchase: true } && insufficientGroupFunds.Inventory.LooseSmallEngines == 0,
            "Mixed group failed to plan the unaffordable machine after purchasing its packer");
    }

    private static BoxBlueprint CompilePackerLayout(FactoryWorld layout, string id, int level = 1)
    {
        var result = BlueprintCompiler.Compile(layout, level, null);
        Require(result.Ok, result.Message);
        return new BoxBlueprint { Id = id, Level = level, Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = result.Compiled };
    }

    private static BoxBlueprint PackerBlueprint(string id)
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Require(layout.TryPlace(BuildingKind.Packer, new(0, 1), 0), "Could not preview a packer without an engine");
        Require(layout.Money == FactoryWorld.StartingMoney && layout.Inventory.BagEngines.Total == 0,
            "Packer preview charged payment");
        return CompilePackerLayout(layout, id);
    }

    private static BlueprintBuildingData BoxStamp(BoxBlueprint blueprint)
    {
        var preview = new FactoryWorld(freeBuild: true);
        Require(preview.TryPlace(blueprint.BoxKind, Vector2I.Zero, 0) &&
            preview.AssignBoxBlueprint(preview.At(Vector2I.Zero)!, blueprint), "Could not preview a boxed packer");
        return BlueprintBuildingData.Snapshot(preview.At(Vector2I.Zero)!);
    }

    private static void BoxedDeploymentCosts()
    {
        var child = PackerBlueprint("packer-child");
        Require(child.Compiled.InstallationCost == 30 && child.Compiled.InstallationParts == new InstallationParts(default, 1),
            "Compiled packer omitted its installation payment");
        var parentLayout = new FactoryWorld(5, 5, freeBuild: true);
        Require(parentLayout.TryPlace(BuildingKind.BoxLv1, new(0, 1), 0) &&
            parentLayout.AssignBoxBlueprint(parentLayout.At(new(0, 1))!, child), "Could not preview a nested packer");
        var parent = CompilePackerLayout(parentLayout, "packer-parent", 2);
        Require(parent.Compiled.InstallationCost == 30 && parent.Compiled.ChildLevel1Engines == 1 &&
            parent.Compiled.InstallationParts == new InstallationParts(new EngineStock(1, 0), 1), "Nested compilation omitted or doubled an installation part");
        var nestedQuote = BlueprintCompiler.Compile(parentLayout, 2, null).InstallationQuote;
        Require(nestedQuote == (parent.Compiled.InstallationCost, parent.Compiled.InstallationParts),
            "The nested draft quote disagrees with its actual installation payment");
        var stamp = BoxStamp(parent);
        foreach (var world in new[] { Funded(30, level1: 2, level2: 1), Funded(29, small: 1, level1: 1, level2: 1),
            Funded(30, small: 1, level2: 1), Funded(30, small: 1, level1: 1) })
        {
            Credits money = world.Money;
            var engines = world.Inventory.BagEngines;
            int small = world.Inventory.LooseSmallEngines;
            Require(world.EditPlace(stamp, Vector2I.Zero) && world.At(Vector2I.Zero) is { PendingPurchase: true } && world.Money == money &&
                world.Inventory.BagEngines == engines && world.Inventory.LooseSmallEngines == small, "Nested packer plan partially consumed payment");
        }
        HandFundedPlan(parent, stamp);
        // Mix an old upload with two different loose backpack parts in the same transaction.
        var funded = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 30, UploadedEnginesLv2 = 1, Inventory = new() { Slots =
                [SmallEngines(1), new() { ItemId = FoldingEngines.Level1Id, Count = 1 }] },
        });
        Require(funded.EditPlace(stamp, Vector2I.Zero) && funded.Money == 0 && funded.Inventory.BagEngines.Total == 0 && funded.Inventory.LooseSmallEngines == 0 &&
            funded.At(Vector2I.Zero)!.Box!.Devices.Values.Count(device => device.Kind == BuildingKind.Packer) == 1,
            "Nested packer deployment failed to charge every new device once");
        Require(funded.EditPlace(stamp, Vector2I.Zero) && funded.Inventory.BagEngines.Total == 0,
            "Repeating nested placement consumed another engine");
        var loaded = FactoryWorld.Deserialize(funded.Serialize(), blueprintResolver: _ => parent);
        Require(loaded.LoadWarnings.Count == 0 && loaded.Money == 0 && loaded.Inventory.BagEngines.Total == 0 &&
            loaded.At(Vector2I.Zero)!.Box!.Devices.Count == 1, "Nested reload charged or lost a paid packer");
        var full = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 330, UploadedEnginesLv1 = 10, Inventory = new() { Slots = [SmallEngines(10), SmallEngines(1)] },
        });
        for (int i = 0; i < 10; i++)
            Require(full.TryPlace(BuildingKind.Packer, new(i % 5, i / 5 * 2), 0), "Could not place funded packer");
        Require(full.TryPlace(BuildingKind.Packer, new(0, 4), 1) &&
            full.Inventory.BagEngines.Level1 == 10 && full.Inventory.LooseSmallEngines == 0 && full.Money == 0,
            "The small engines shared stock with factory-box engines");
    }

    private static void HandFundedPlan(BoxBlueprint parent, BlueprintBuildingData stamp)
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 30,
            Inventory = new() { Hand = new() { ItemId = FoldingEngines.Level1Id, Count = 1 },
                Slots = [new() { ItemId = FoldingEngines.Level2Id, Count = 1 }] },
        });
        var anchor = Vector2I.One;
        CheckPlan(world.EditPlaceGroup([stamp, new() { Kind = BuildingKind.Belt, X = 2 }], anchor));
        var plan = world.At(anchor)!;
        var required = new InstallationParts(new(1, 1), 1);
        CheckPlan(plan.PendingPartsDemand == required);
        CheckPlan(world.FeedMachine(plan, Ore(), 1) == 0);
        CheckPlan(world.Inventory.Feed(world, plan) && world.Inventory.Hand.Count == 0 &&
            plan.PendingPartsDemand == new InstallationParts(new(0, 1), 1));
        world.AdvanceTicks(1);
        CheckPlan(plan.PendingPurchase && world.Inventory.BagEngines == new EngineStock(0, 1));

        var saved = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(world.Serialize()))!;
        var loaded = FactoryWorld.Deserialize(saved, blueprintResolver: _ => null);
        var restored = loaded.At(anchor)!;
        CheckPlan(restored.PendingPartsDemand == plan.PendingPartsDemand && restored.BlueprintId == parent.Id &&
            restored.Box?.Definition.Revision == parent.Compiled.Revision);
        CheckPlan(loaded.TryRemove(anchor) && loaded.Inventory.BagEngines == new EngineStock(1, 1));
        CheckPlan(world.EditRemove([plan]) && world.Inventory.BagEngines == new EngineStock(1, 1));
        CheckPlan(world.UndoEdit() && world.At(anchor) == plan && world.Inventory.BagEngines == new EngineStock(0, 1) &&
            plan.PendingPartsDemand == new InstallationParts(new(0, 1), 1));
        CheckPlan(world.UndoEdit() && world.At(anchor) == null && world.Inventory.BagEngines == new EngineStock(1, 1) && world.Money == 30);

        var competing = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Money = 30, Inventory = new() { Hand = new() { ItemId = InstallationParts.SmallEngineId, Count = 1 } },
        });
        CheckPlan(competing.EditPlace(stamp, Vector2I.Zero));
        var deposited = competing.At(Vector2I.Zero)!;
        CheckPlan(competing.Inventory.Feed(competing, deposited));
        var packerCell = new Vector2I(3, 0);
        CheckPlan(competing.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Packer }, packerCell));
        var waiting = competing.At(packerCell)!;
        CheckPlan(waiting.PendingPurchase && competing.EditRemove([deposited]) && !waiting.PendingPurchase);
        CheckPlan(competing.UndoEdit() && competing.At(Vector2I.Zero) == deposited && waiting.PendingPurchase &&
            competing.Money == 30 && competing.Inventory.LooseSmallEngines == 0 &&
            deposited.PendingPartsDemand == new InstallationParts(new(1, 1), 0));

        CheckPlan(competing.UndoEdit() && competing.EditRemove([deposited]) && competing.Inventory.TakeFromBag(0));
        CheckPlan(!competing.UndoEdit() && competing.At(Vector2I.Zero) == null && competing.Inventory.Hand.Count == 1);

        // A new upload pays only the remaining material, and never the cash before it is available.
        loaded = FactoryWorld.Deserialize(saved, blueprintResolver: _ => parent);
        restored = loaded.At(anchor)!;
        loaded.Inventory.ReceiveUpload(1, ItemManager.Instance.Create(InstallationParts.SmallEngineId), 1);
        var tickWorld = FactoryWorld.Deserialize(saved, blueprintResolver: _ => null);
        tickWorld.CreditPlayerSale(5);
        tickWorld.Inventory.ReceiveUpload(1, ItemManager.Instance.Create(InstallationParts.SmallEngineId), 1);
        CheckPlan(tickWorld.At(anchor)!.PendingPurchase && tickWorld.AdvanceTicks(1) && !tickWorld.At(anchor)!.PendingPurchase &&
            tickWorld.Money == 0);
        var commissioned = FactoryWorld.Deserialize(tickWorld.Serialize(), blueprintResolver: _ => null);
        CheckPlan(commissioned.At(anchor)?.Box?.Definition.Revision == parent.Compiled.Revision);
        loaded.AdvanceTicks(1);
        CheckPlan(restored.PendingPurchase && loaded.Inventory.BagEngines == new EngineStock(0, 1) && loaded.Inventory.LooseSmallEngines == 1);
        loaded.CreditPlayerSale(5);
        loaded.AdvanceTicks(2);
        CheckPlan(!restored.PendingPurchase && loaded.Money == 0 && loaded.Inventory.BagEngines.Total == 0);

        static void CheckPlan(bool condition) => Require(condition, "Hand-funded plan lost or duplicated a payment, deposit or revision");
    }

    private static void BoxedRebindAndReload()
    {
        var original = PackerBlueprint("packer-rebind");
        var stamp = BoxStamp(original);
        var world = Funded(90, small: 2, level1: 1);
        Require(world.EditPlace(stamp, Vector2I.Zero), "Could not install original packer");
        var shell = world.At(Vector2I.Zero)!;
        var runtime = shell.Box;
        Credits money = world.Money;
        int small = world.Inventory.LooseSmallEngines;
        Require(world.AssignBoxBlueprint(shell, original) && shell.Box == runtime && world.Money == money &&
            small == 1 && world.Inventory.LooseSmallEngines == small, "Same blueprint selection charged packer construction");
        var updatedLayout = new FactoryWorld(3, 3, freeBuild: true);
        Require(updatedLayout.TryPlace(BuildingKind.Packer, new(0, 1), 0) &&
            updatedLayout.TryPlace(BuildingKind.Belt, new(2, 0), 0), "Could not build changed packer layout");
        var updated = CompilePackerLayout(updatedLayout, original.Id);
        Require(world.AssignBoxBlueprint(shell, updated) && shell.Box != runtime && world.Money == money - 35 &&
            world.Inventory.LooseSmallEngines == small - 1, "Changed blueprint reused a consumed small engine");
        runtime = shell.Box;
        Require(!world.AssignBoxBlueprint(shell, original) && shell.Box == runtime,
            "Packer rebind without another engine replaced the installed runtime");
        var saved = JsonSerializer.Deserialize<FactoryWorldSaveData>(JsonSerializer.Serialize(world.Serialize()))!;
        var loaded = FactoryWorld.Deserialize(saved, blueprintResolver: _ => original);
        Require(loaded.LoadWarnings.Count == 0 && loaded.At(Vector2I.Zero)!.Box!.Definition.Revision == updated.Compiled.Revision &&
            loaded.Money == world.Money && loaded.Inventory.BagEngines.Total == 0,
            "Reload replaced a paid packer graph with an unpurchased library update");
        Require(loaded.AssignBoxBlueprint(loaded.At(Vector2I.Zero)!, null) && loaded.Inventory.LooseSmallEngines == 0 &&
            !loaded.AssignBoxBlueprint(loaded.At(Vector2I.Zero)!, original), "Clearing and rebinding refunded the small engine");
        var empty = Funded(30, level1: 2);
        Require(empty.TryPlace(BuildingKind.BoxLv1, Vector2I.Zero, 0), "Could not buy empty shell");
        Require(!empty.AssignBoxBlueprint(empty.At(Vector2I.Zero)!, original) && empty.At(Vector2I.Zero)!.Box == null && empty.Money == 30,
            "Empty shell installation substituted a spare box engine for the small engine");
        var legacy = Funded(30, small: 1, level1: 1);
        Require(legacy.EditPlace(stamp, Vector2I.Zero), "Could not seed legacy box");
        var legacySave = legacy.Serialize();
        legacySave.Buildings.Single().Box!.Definition = null;
        var compatible = FactoryWorld.Deserialize(legacySave, blueprintResolver: _ => original);
        Require(compatible.LoadWarnings.Count == 0 && compatible.At(Vector2I.Zero)!.Box != null && compatible.Money == 0 &&
            compatible.Inventory.BagEngines.Total == 0, "Compatible old boxed packer incurred retroactive payment");
        var changed = FactoryWorld.Deserialize(legacySave, blueprintResolver: _ => updated);
        Require(changed.LoadWarnings.Count == 1 && changed.At(Vector2I.Zero)!.Box == null && changed.Money == 0 &&
            changed.Inventory.BagEngines.Total == 0, "Old incompatible snapshot installed an unpaid packer on load");
        var transport = new FactoryWorld(3, 3, freeBuild: true);
        Require(transport.TryPlace(BuildingKind.Belt, new(0, 1), 0), "Could not seed unpacked blueprint");
        var beltOnly = CompilePackerLayout(transport, original.Id);
        var previouslyInstalled = Funded(60, level1: 1);
        Require(previouslyInstalled.EditPlace(BoxStamp(beltOnly), Vector2I.Zero), "Could not install original belt-only box");
        Require(!previouslyInstalled.AssignBoxBlueprint(previouslyInstalled.At(Vector2I.Zero)!, original),
            "Unaffordable library revision installed a packer");
        var recovered = FactoryWorld.Deserialize(previouslyInstalled.Serialize(), blueprintResolver: _ => original);
        Require(recovered.LoadWarnings.Count == 0 && recovered.At(Vector2I.Zero)!.Box!.Devices.Values.Single().Kind == BuildingKind.Belt &&
            recovered.Money == previouslyInstalled.Money && recovered.Inventory.BagEngines.Total == 0,
            "Reload lost the running belt graph after refusing an unpurchased packer upgrade");
    }
}
