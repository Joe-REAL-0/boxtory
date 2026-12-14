using System;
using Godot;

public partial class MachineBufferSlots : Node
{
    private static readonly Vector2I FurnaceCell = new(2, 2);
    private static readonly Vector2I WarehouseCell = FurnaceCell + Vector2I.Left;

    public override void _Ready()
    {
        try
        {
            ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
            NativeArrivalDeadline();
            PrimitiveRecipeSelection();
            RestoreLegacyFurnace();
            NullableInputFilter();
            AssemblerRecipeSlots();
            BuyerInputSlotSelection();
            GD.Print("Machine buffers: explicit recipe selection, reservation safety, scalar filters, assembly slots and legacy restoration passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void NativeArrivalDeadline()
    {
        var world = new FactoryWorld(freeBuild: true);
        Require(world.TryPlace(BuildingKind.CopperSource, WarehouseCell, 0) && world.TryPlace(BuildingKind.Furnace, FurnaceCell, 0),
            "Could not place the direct saw line");
        var saw = world.At(FurnaceCell)!;
        Require(saw.Machine == null && !saw.IsProducing && saw.InputSlotCount == 0, "New primitive was already configured");
        world.AdvanceTicks(1);
        Require(saw.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select sawing after topology was built");
        world.AdvanceTicks(RecipeManager.Instance.GetInfo(RecipeManager.SourceId(ItemManager.CopperOreId)).DurationTicks - 1);
        Require(saw.GetInputSlot(0) is { Count: 0, Reserved: 1 } && !saw.IsProducing,
            "The saw received wood before its upstream shipment arrived");
        Require(!saw.TrySelectRecipe(null), "An incoming reservation allowed recipe clearing");
        world.AdvanceTicks(1);
        Require(saw.GetInputSlot(0) is { Count: 1, Occupied: 1 } && saw.IsProducing && saw.ProcessingElapsedTicks == 0,
            "The saw did not start at the upstream arrival deadline");
    }

    private static void PrimitiveRecipeSelection()
    {
        var definition = MachineManager.Instance.Create(BuildingKind.Furnace);
        var furnace = new PlacedBuilding(definition, FurnaceCell, 0, false);
        Require(!furnace.TrySelectRecipe("unknown") && !furnace.TrySelectRecipe("iron_plate") && furnace.SelectedRecipeId == null,
            "An unsupported recipe configured the furnace");
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select copper smelting");
        var stage = furnace.Machine!;
        Require(stage.Recipes.Count == 1 && stage.Recipes[0].Recipe.Id == RecipeManager.CopperSmeltingId &&
            stage.GetInputSlotFilter(0) == ItemManager.CopperOreId && stage.GetOutputSlotFilter(0) == ItemManager.CopperIngotId,
            "Selected recipe did not define the primitive's only process and slots");
        stage.ReserveInput(ItemManager.Instance.Create(ItemManager.CopperOreId));
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "An incoming item allowed a recipe change");
        stage.ReleaseInput(ItemManager.Instance.Create(ItemManager.CopperOreId), arrived: true);
        Require(!furnace.TrySelectRecipe(null), "Buffered ingredients allowed recipe clearing");
        int funds = 0;
        stage.Start(ref funds);
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "Active work allowed a recipe change");
        stage.AdvanceTicks(stage.FirstActive!.DurationTicks);
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "Buffered products allowed a recipe change");
        var product = stage.GetOutputSlot(0).Item!;
        stage.TakeOutput(product);
        Require(!furnace.TrySelectRecipe(RecipeManager.IronSmeltingId), "An outgoing shipment allowed a recipe change");
        stage.CompleteOutput(product);
        Require(furnace.TrySelectRecipe(RecipeManager.IronSmeltingId) && furnace.TrySelectRecipe(null) && furnace.Machine == null,
            "An empty primitive could not switch or clear its recipe");
        var world = new FactoryWorld(freeBuild: true);
        Require(world.TryPlace(BuildingKind.Furnace, FurnaceCell, 0), "Could not place save fixture");
        furnace = world.At(FurnaceCell)!;
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId) && furnace.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)),
            "Could not stage selected stock");
        var restored = FactoryWorld.Deserialize(world.Serialize()).At(FurnaceCell)!;
        Require(restored.SelectedRecipeId == RecipeManager.CopperSmeltingId && restored.GetInputSlot(0).Count == 1,
            "Reload lost the selected recipe or stock");
    }

    private static void RestoreLegacyFurnace()
    {
        var furnace = PlacedBuilding.Deserialize(new BuildingSaveData
        {
            Kind = BuildingKind.Furnace, CellX = FurnaceCell.X, CellY = FurnaceCell.Y,
            Processing = new()
            {
                Inputs = [new() { ItemId = ItemManager.IronOreId, Count = 2 }],
                Jobs = [new() { RecipeId = RecipeManager.IronSmeltingId, ItemId = ItemManager.IronOreId, ElapsedTicks = 25, DurationTicks = 40 }],
            },
        });
        Require(furnace.SelectedRecipeId == RecipeManager.IronSmeltingId && furnace.ProcessingElapsedTicks == 25 &&
            furnace.GetInputSlot(0) is { Count: 2, Occupied: 1 }, "Legacy active work lost its recipe, stock or progress");
        var malformed = furnace.Serialize();
        malformed.Processing!.Inputs.Add(new() { ItemId = ItemManager.CopperOreId, Count = 1 });
        bool rejected = false;
        try { PlacedBuilding.Deserialize(malformed); }
        catch (ArgumentException) { rejected = true; }
        Require(rejected, "Incompatible legacy stock was silently discarded");
    }

    private static void NullableInputFilter()
    {
        var furnace = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Furnace), FurnaceCell, 0, false);
        Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Could not select filter fixture recipe");
        furnace.SetInputSlotFilter(0, null);
        Require(furnace.GetInputSlotFilter(0) == null && furnace.Machine!.CanAccept(ItemManager.Instance.Create(ItemManager.IronOreId)),
            "An unrestricted filter rejected a supported item");
        furnace.SetInputSlotFilter(0, ItemManager.CopperOreId);
        Require(!furnace.Machine!.CanAccept(ItemManager.Instance.Create(ItemManager.IronOreId)), "Scalar filter accepted a different item");
        furnace.SetInputSlotFilter(0, null);
        var restored = PlacedBuilding.Deserialize(furnace.Serialize());
        Require(restored.SelectedRecipeId == RecipeManager.CopperSmeltingId && restored.GetInputSlotFilter(0) == null,
            "Saving reset the unrestricted filter");
        Require(restored.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Unrestricted input refused the ingredient");
        bool rejected = false;
        try { restored.SetInputSlotFilter(0, ItemManager.IronOreId); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && restored.GetInputSlot(0).Count == 1, "Changing a stocked physical filter lost inventory");
    }

    private static void AssemblerRecipeSlots()
    {
        var assembler = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Assembler), FurnaceCell, 0, false);
        Require(assembler.Definition.Size == Vector2I.One, "Demo assembler must occupy a single cell");
        Require(assembler.TrySelectRecipe("singularity_battery"), "Could not select the three-input assembly recipe");
        var stage = assembler.Machine!;
        var recipe = stage.Recipes[0].Recipe;
        Require(stage.InputSlotCount == 3 && stage.OutputSlotCount == 1, "Assembly slots did not follow the selected recipe");
        for (int i = 0; i < recipe.Inputs.Count; i++)
        {
            Require(stage.GetInputSlotFilter(i) == recipe.Inputs[i].ResourceId, "Assembly filter did not match the ingredient");
            assembler.SetInputSlotFilter(i, null);
        }
        for (int i = 0; i < recipe.Inputs.Count; i++)
            Require(stage.Accept(ItemManager.Instance.Create(recipe.Inputs[i].ResourceId), recipe.Inputs[i].Amount),
                "An unrestricted assembly slot refused its ingredient quantity");
        assembler = PlacedBuilding.Deserialize(assembler.Serialize());
        stage = assembler.Machine!;
        for (int i = 0; i < recipe.Inputs.Count; i++)
            Require(stage.GetInputSlotFilter(i) == null && stage.GetInputSlot(i).Item?.Id == recipe.Inputs[i].ResourceId &&
                stage.GetInputSlot(i).Count == recipe.Inputs[i].Amount,
                "Saving unrestricted assembly filters merged or moved its input stock");
        int funds = 0;
        stage.Start(ref funds);
        Require(stage.IsProducing && stage.AdvanceTicks(recipe.DurationTicks) && stage.GetOutputSlot(0).Item?.Id == "singularity_battery",
            "Three-input assembly failed to produce the selected output");
    }

    private static void BuyerInputSlotSelection()
    {
        var world = new FactoryWorld(4, 2, freeBuild: true);
        Require(world.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0) &&
            world.TryPlace(BuildingKind.Buyer, new Vector2I(2, 0), 0), "Could not place independent buyers");
        var buyer = world.At(Vector2I.Zero)!;
        var other = world.At(new Vector2I(2, 0))!;
        Require(buyer.GetInputSlotFilter(0) == null && other.GetInputSlotFilter(0) == null, "Buyer selection must start empty");
        buyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
        Require(other.GetInputSlotFilter(0) == null, "Buyer selection was shared across instances");
        var restored = FactoryWorld.Deserialize(world.Serialize()).At(Vector2I.Zero)!;
        Require(restored.GetInputSlotFilter(0) == ItemManager.CopperOreId, "Saving a buyer lost its scalar filter");
        var layout = BlueprintBuildingData.Snapshot(buyer);
        Require(layout.Instantiate().GetInputSlotFilter(0) == ItemManager.CopperOreId, "Blueprint restoration lost the buyer filter");
        var stage = buyer.Machine!;
        int enabled = 0;
        foreach (var option in stage.Recipes) if (option.Enabled) enabled++;
        Require(enabled == 1, "A scalar purchase filter enabled more than one recipe");
        int funds = 100;
        stage.Start(ref funds);
        Require(stage.FirstActive != null && funds < 100, "Selected purchase did not start");
        int paidBalance = funds;
        buyer.SetInputSlotFilter(0, null);
        foreach (var option in stage.Recipes) Require(!option.Enabled, "Clearing the purchase filter left a recipe enabled");
        Require(stage.FirstActive is { } purchase && stage.AdvanceTicks(purchase.DurationTicks) && stage.OutputCount > 0,
            "Clearing input selection cancelled a paid purchase");
        stage.Start(ref funds);
        Require(stage.FirstActive == null && funds == paidBalance, "An empty input list started another purchase");
    }


    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
