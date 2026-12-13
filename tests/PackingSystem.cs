using System;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class PackingSystem : Node
{
    public override void _Ready()
    {
        try
        {
            WildcardConjunction();
            PackingBoundaryAndReload();
            UnpackingBoundaryAndBackpressure();
            InheritedGradeAndDuration();
            WarehouseTransitRoundtrip();
            PortsAndBlueprint();
            GD.Print("Packing: wildcard conjunction, 100:1/1:100 boundaries, 40 ticks, grade inheritance, 80^level duration, backpressure, reservations, warehouse/transit saves and boxed routes passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static ProcessingStage Stage(BuildingKind kind) => new(MachineManager.Instance.Create(kind),
        kind == BuildingKind.Furnace ? RecipeManager.Instance.GetInfo("graphite") : null);
    private static ItemDefinition Ore(int level = 0) => ItemManager.Instance.Create(ItemManager.CopperOreId, level);
    private static void Start(ProcessingStage stage) { int funds = 0; stage.Start(ref funds); }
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
                WildcardIds = [RecipeManager.PackingLevelOneWildcard, RecipeManager.ResearchValueNonzeroWildcard] }],
            Outputs = [new AmountResource { ResourceId = "", Amount = 1,
                WildcardIds = [RecipeManager.AnyItemWildcard], InputIndex = 0 }],
        };
        // The public constructor validates the same serialized resource contracts used by catalog assets.
        var inputs = Recipe.ReadAmounts(recipe.Inputs);
        var woodP1 = Ore(1);
        var plankP1 = ItemManager.Instance.Create(ItemManager.CopperIngotId, 1);
        var woodP0 = Ore(0);
        var manager = RecipeManager.Instance;
        Require(inputs[0].Matches(woodP1) && !inputs[0].Matches(plankP1) && !inputs[0].Matches(woodP0),
            "Explicit item ID and wildcard predicates were not combined with AND");
        var levelZero = new ResourceAmount("", 1, [RecipeManager.PackingLevelZeroWildcard]);
        Require(levelZero.Matches(woodP0) && !levelZero.Matches(woodP1), "Grade-zero wildcard returned the wrong result");
        var researchWildcard = new ResourceAmount("", 1, [RecipeManager.ResearchValueNonzeroWildcard]);
        Require(researchWildcard.Matches(woodP1), "Nonzero research-value wildcard rejected a researched prototype");
        var catalogPack = manager.Create(RecipeManager.PackId);
        var genericOutput = catalogPack.Outputs.Single();
        Require(catalogPack.Inputs.Single().WildcardIds.Contains(RecipeManager.CanPackWildcard) &&
            genericOutput.InputIndex == 0 && genericOutput.Matches(Ore(1)),
            "Generic pack recipe failed wildcard matching or input-bound output selection");
		var research = ResearchManager.Instance;
		var researchWildcardRecipe = Recipe.ReadAmounts(new Godot.Collections.Array<AmountResource>
		{
			new() { ResourceId = ItemManager.CopperOreId, Amount = 1,
				WildcardIds = [RecipeManager.PackingLevelOneWildcard, RecipeManager.ResearchValueNonzeroWildcard] }
		});
		int savedResearchValue = research.GetResearchValue(ItemManager.CopperOreId);
		try
		{
			research.SetResearchValue(ItemManager.CopperOreId, 1);
			Require(researchWildcardRecipe[0].Matches(woodP1), "Research-value wildcard rejected a nonzero-valued item");
			// SetResearchValue keeps values positive; direct predicate coverage includes explicit-ID conjunction above.
		}
		finally { research.SetResearchValue(ItemManager.CopperOreId, savedResearchValue); }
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
        Require(stage.FirstActive?.DurationTicks == 40, "Packing did not use 40 ticks");
        stage.AdvanceTicks(39);
        Require(stage.OutputCount == 0 && stage.InputCount == 100, "Packing completed early or discarded active inputs");
        var restored = Stage(BuildingKind.Packer);
        restored.Restore(stage.Serialize());
        restored.AdvanceTicks(1);
        var product = restored.GetOutputSlot(0);
        Require(product.Count == 1 && product.Item is { PackingLevel: 1, ProcessingDifficulty: 3 } && restored.InputCount == 0,
            "Packing/reload failed to convert exactly 100 wood into one P1 wood");
        Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).PackingLevel == 0,
            "Packing mutated the item prototype");

        var nested = Stage(BuildingKind.Packer);
        Require(nested.Accept(Ore(1), 100), "Packer rejected higher-grade ingredients");
        Start(nested);
        nested.AdvanceTicks(40);
        Require(nested.GetOutputSlot(0).Item?.PackingLevel == 2, "Packing did not support repeated levels");
    }

    private static void UnpackingBoundaryAndBackpressure()
    {
        var stage = Stage(BuildingKind.Unpacker);
        Require(stage.OutputCapacity == 100 && !stage.CanAccept(Ore()), "Unpacker accepted unpacked stock or has wrong capacity");
        Require(stage.Accept(Ore(2)), "Unpacker rejected P2 wood");
        Start(stage);
        stage.AdvanceTicks(39);
        Require(stage.OutputCount == 0, "Unpacker completed early");
        stage.AdvanceTicks(1);
        var product = stage.GetOutputSlot(0).Item!;
        Require(stage.OutputCount == 100 && product.PackingLevel == 1 && product.ProcessingDifficulty == 3,
            "Unpacker did not lower both levels and produce 100");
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
}
