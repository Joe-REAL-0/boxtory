using System;
using Godot;

public partial class MachineBufferSlots : Node
{
    private static readonly Vector2I FurnaceCell = new(2, 2);
    private static readonly Vector2I WarehouseCell = FurnaceCell + Vector2I.Left;
    private static readonly Vector2I BeltCell = FurnaceCell + Vector2I.Right;

    public override void _Ready()
    {
        try
        {
            NativeArrivalDeadline();
            SharedFurnaceSlots(BuildingKind.Furnace);
            SharedFurnaceSlots(BuildingKind.FurnaceMkII);
            RestoreSharedFurnaceSlots(splitSlots: true);
            RestoreSharedFurnaceSlots(splitSlots: false);
            GenerateDefaultAdmissions();
            DiscardUnadmittedProducts();
            BuyerInputSlotSelection();
            GD.Print("Machine buffers: shared furnace slots, recipe switching, backpressure, save migration, and custom slot admissions passed.");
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
        Require(world.TryPlace(BuildingKind.Source, WarehouseCell, 0) && world.TryPlace(BuildingKind.Cutter, FurnaceCell, 0),
            "Could not place the direct saw line");
        var saw = world.At(FurnaceCell)!;
		world.AdvanceTicks(RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks + BuildingManager.TravelTicks - 1);
        Require(saw.GetInputSlot(0) is { Count: 0, Reserved: 1 } && !saw.IsProducing,
            "The saw received wood before its upstream shipment arrived");
        world.AdvanceTicks(1);
        Require(saw.GetInputSlot(0) is { Count: 1, Occupied: 1 } && saw.IsProducing && saw.ProcessingElapsedTicks == 0,
            "The saw did not admit wood and start at the upstream arrival deadline");

        world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = BuildingKind.Furnace, CellX = FurnaceCell.X, CellY = FurnaceCell.Y },
                new()
                {
                    Kind = BuildingKind.Warehouse, CellX = WarehouseCell.X, CellY = WarehouseCell.Y,
                    InputSlots =
                    [
                        new() { ItemId = ItemManager.CopperOreId, Count = 1 },
                        new() { ItemId = ItemManager.IronOreId, Count = 1 },
                        null, null, null, null, null, null, null, null,
                    ],
                },
            ],
        });
        var furnace = world.At(FurnaceCell)!;
        var warehouse = world.At(WarehouseCell)!;
        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.AdvanceTicks(BuildingManager.TravelTicks);
        Require(furnace.GetInputSlot(0) is { Count: 0, Reserved: 1 } && !furnace.IsProducing,
            "The furnace received copper before its upstream shipment arrived");
        world.AdvanceTicks(1);
        Require(furnace.GetInputSlot(0).Occupied == 1 && furnace.ProcessingElapsedTicks == 0,
            "The furnace did not admit copper and start at the upstream arrival deadline");
        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        world.AdvanceTicks(1);
        Require(!world.HasMovingItems && furnace.GetInputSlot(0) is { Count: 1, Occupied: 1, Reserved: 0 },
            "Iron reserved the shared slot while copper was still processing");
    }

    private static void SharedFurnaceSlots(BuildingKind kind)
    {
        var definition = MachineManager.Instance.Create(kind);
        var stack = new ProcessingStage(definition);
        stack.ReserveInput(ItemManager.Instance.Create(ItemManager.CopperOreId));
        Require(stack.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId), 9) && !stack.CanAccept(ItemManager.Instance.Create(ItemManager.IronOreId)) &&
            !stack.CanAccept(ItemManager.Instance.Create(ItemManager.CopperOreId)), $"{kind} did not count incoming copper against its ten-item shared input");
        stack.ReleaseInput(ItemManager.Instance.Create(ItemManager.CopperOreId), arrived: true);
        Require(stack.GetInputSlot(0) is { Count: 10, Reserved: 0 }, $"{kind} lost copper at the capacity boundary");

        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new() { Kind = kind, CellX = FurnaceCell.X, CellY = FurnaceCell.Y },
                new()
                {
                    Kind = BuildingKind.Warehouse, CellX = WarehouseCell.X, CellY = WarehouseCell.Y,
                    InputSlots =
                    [
                        new() { ItemId = ItemManager.WoodId, Count = 1 },
                        new() { ItemId = ItemManager.IronOreId, Count = 1 },
                        new() { ItemId = ItemManager.CopperOreId, Count = 1 },
                        null, null, null, null, null, null, null,
                    ],
                },
            ],
        });
        var furnace = world.At(FurnaceCell)!;
        var warehouse = world.At(WarehouseCell)!;
        warehouse.SetOutputFilter(1, ItemManager.WoodId);
        world.AdvanceTicks(13);
        Require(!world.HasMovingItems && furnace.InputCount == 0, "An unlisted item entered an empty furnace");

        warehouse.SetOutputFilter(1, ItemManager.IronOreId);
        world.AdvanceTicks(1);
        Require(furnace.InputSlotCount == 1 && furnace.OutputSlotCount == 1 &&
            furnace.InputCapacity == 10 && furnace.OutputCapacity == 1 &&
            furnace.GetInputSlot(0).Item?.Id == ItemManager.IronOreId && furnace.GetInputSlot(0).Reserved == 1,
            "The furnace must have one input slot and one output slot; incoming iron owns the input slot");
        world = FactoryWorld.Deserialize(world.Serialize());
        furnace = world.At(FurnaceCell)!;
        warehouse = world.At(WarehouseCell)!;
        Require(furnace.GetInputSlot(0).Item?.Id == ItemManager.IronOreId && furnace.GetInputSlot(0).Reserved == 1,
            "Reload lost the incoming iron reservation");
        int bodyRefund = definition.Price / 2;
        Require(world.RemovalRefund(furnace) == bodyRefund, "Incoming ore was valued before it arrived");

        warehouse.SetOutputFilter(1, ItemManager.CopperOreId);
        world.AdvanceTicks(20);
        Require(!world.HasMovingItems && furnace.InputCount == 1 && furnace.DisplayInput()?.Id == ItemManager.IronOreId,
            "Copper entered the shared input slot before the iron was consumed");
        Require(world.RemovalRefund(furnace) == bodyRefund + 2, "Active ore or unproduced ingot was misvalued");
        world.AdvanceTicks(80);
        Require(furnace.GetInputSlot(0).Item?.Id == ItemManager.CopperOreId &&
            furnace.GetOutputSlot(0).Item?.Id == ItemManager.IronIngotId && !furnace.IsProducing,
            "Copper did not enter after the input slot cleared, or bypassed the occupied output slot");
        Require(world.RemovalRefund(furnace) == bodyRefund + 6, "Furnace refund must include both input ore and buffered ingot");

        Require(world.TryPlace(BuildingKind.Belt, BeltCell, 0), "Could not place a receiver for the iron ingot");
        world.AdvanceTicks(100);
        Require(world.At(BeltCell)!.OutputBuffer[0].Id == ItemManager.IronIngotId && furnace.InputCount == 0 &&
            furnace.GetOutputSlot(0).Item?.Id == ItemManager.CopperIngotId,
            "The furnace did not switch from iron to copper after the shared output slot cleared");
    }

    private static void RestoreSharedFurnaceSlots(bool splitSlots)
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Buildings =
            [
                new()
                {
                    Kind = BuildingKind.FurnaceMkII, CellX = FurnaceCell.X, CellY = FurnaceCell.Y,
					ProcessingSlot = splitSlots ? 1 : 0, ProcessingDurationSeconds = 2, ProcessingElapsedSeconds = 1.25,
                    InputSlots = splitSlots
                        ? [new() { ItemId = ItemManager.CopperOreId, Count = 1 }, new() { ItemId = ItemManager.IronOreId, Count = 2 }]
                        : [new() { ItemId = ItemManager.IronOreId, Count = 2 }],
                    OutputSlots = splitSlots ? [null, new() { ItemId = ItemManager.IronIngotId }] : [new() { ItemId = ItemManager.IronIngotId }],
                },
                new() { Kind = BuildingKind.Belt, CellX = BeltCell.X, CellY = BeltCell.Y },
            ],
            InFlightDeliveries =
            [
                new()
                {
                    SenderX = FurnaceCell.X, SenderY = FurnaceCell.Y, ReceiverX = BeltCell.X, ReceiverY = BeltCell.Y,
                    Item = new() { Id = ItemManager.IronIngotId }, RemainingArrivalSeconds = 0.3,
                },
            ],
        });
        var furnace = world.At(FurnaceCell)!;
        Require(furnace.InputSlotCount == 1 && furnace.GetInputSlot(0).Count == 2 &&
			furnace.DisplayInput()?.Id == ItemManager.IronOreId && furnace.ProcessingElapsedTicks == 25,
            "Restoring the legacy input slots lost the active iron recipe or its progress");
        Require(furnace.OutputSlotCount == 1 && furnace.GetOutputSlot(0).Item?.Id == ItemManager.IronIngotId &&
            furnace.GetOutputSlot(0).Reserved == 1,
            "Restoring the legacy output slots lost the in-flight iron reservation");

        world.TryRemove(BeltCell);
        Require(furnace.GetOutputSlot(0).Count == 1 && furnace.GetOutputSlot(0).Reserved == 0,
            "Cancelled iron did not return to the shared output slot");
    }

    private static void GenerateDefaultAdmissions()
    {
        // Smelting and purchasing copper share one product. With no funds only smelting can start.
        var stage = Stage(4, [RecipeManager.SawingId, RecipeManager.CopperSmeltingId,
            RecipeManager.PurchaseId(ItemManager.CopperIngotId)]);
        Require(!stage.CanAccept(ItemManager.Instance.Create(ItemManager.WoodId)) && stage.InputSlotCount == 1 && stage.OutputSlotCount == 1,
            "Defaults did not exclude the level-ineligible recipe or deduplicate its shared product");
        int funds = 0;
        Require(stage.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId), 2), "The machine refused copper ore");
        stage.Start(ref funds);
		int duration = RecipeManager.Instance.GetInfo(RecipeManager.CopperSmeltingId).DurationTicks;
		Require(!stage.AdvanceTicks(duration - 1), "Recipe finished before its declared tick duration");
		Require(stage.AdvanceTicks(1) && stage.GetOutputSlot(0).Count == 1 && stage.InputCount == 1,
			"The shared product did not enter its default output slot");
        stage.Start(ref funds);
        Require(!stage.IsProducing, "The next recipe started with a full output buffer");
        stage.TakeOutput(ItemManager.Instance.Create(ItemManager.CopperIngotId));
        stage.Start(ref funds);
        Require(stage.IsProducing && !stage.AdvanceTicks(duration) && stage.InputCount == 1 && stage.OutputCount == 0,
            "A completed product did not wait for its in-flight output reservation");
        Require(!stage.IsProducing && stage.FirstActive is { } waiting && waiting.ElapsedTicks == waiting.DurationTicks,
            "A finished job blocked by an output reservation must not signal ongoing production");
        stage.Restore(stage.Serialize());
        Require(!stage.IsProducing && stage.FirstActive != null, "Restoring a blocked product incorrectly signaled production");
        stage.CompleteOutput(ItemManager.Instance.Create(ItemManager.CopperIngotId));
        Require(stage.AdvanceTicks(0) && stage.GetOutputSlot(0).Item?.Id == ItemManager.CopperIngotId && stage.InputCount == 0,
            "The waiting product did not enter the output slot when the reservation cleared");
    }

    private static void DiscardUnadmittedProducts()
    {
        int funds = 0;
        var noOutputs = Stage(2, [RecipeManager.CopperSmeltingId], []);
		Require(noOutputs.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "The machine refused copper ore");
        noOutputs.Start(ref funds);
		Require(noOutputs.AdvanceTicks(40) && noOutputs.InputCount == 0 && noOutputs.OutputCount == 0 && !noOutputs.IsProducing,
            "A machine with no output slots failed to finish and discard the product");
        DiscardProductWithMismatchedSlot();
    }

    private static void DiscardProductWithMismatchedSlot()
    {
        int funds = 0;
        var stage = Stage(2, [RecipeManager.CopperSmeltingId, RecipeManager.IronSmeltingId], [new(ItemManager.IronIngotId)]);
		Require(stage.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "The machine refused copper ore");
        stage.Start(ref funds);
		Require(stage.IsProducing && !stage.AdvanceTicks(20) && stage.InputCount == 1,
			"An unadmitted product must start processing and take the normal time");
		Require(stage.AdvanceTicks(20) && stage.OutputCount == 0 && stage.InputCount == 0,
			"The unadmitted product was not discarded");
		Require(stage.Accept(ItemManager.Instance.Create(ItemManager.IronOreId), 2), "The machine refused iron ore");
		stage.Start(ref funds);
		Require(stage.AdvanceTicks(40) && stage.GetOutputSlot(0).Item?.Id == ItemManager.IronIngotId && stage.InputCount == 1,
			"The admitted product did not enter its output slot after a discard");
		stage.Start(ref funds);
		Require(!stage.AdvanceTicks(40) && stage.InputCount == 1 && stage.OutputCount == 1,
			"A full admissible output slot incorrectly discarded a product");
		Require(stage.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "The machine refused copper behind a blocked iron product");
		stage.Start(ref funds);
		Require(stage.AdvanceTicks(40) && stage.InputCount == 1 && stage.GetOutputSlot(0).Item?.Id == ItemManager.IronIngotId,
			"A full slot for another product prevented an unadmitted product from being discarded");
    }

    private static void BuyerInputSlotSelection()
    {
        var world = new FactoryWorld(4, 2, freeBuild: true);
        Require(world.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0) &&
            world.TryPlace(BuildingKind.Buyer, new Vector2I(2, 0), 0), "Could not place independent buyers");
        var buyer = world.At(Vector2I.Zero)!;
        var other = world.At(new Vector2I(2, 0))!;
        Require(buyer.GetInputSlotAcceptedItemIds(0).Count == 0 && other.GetInputSlotAcceptedItemIds(0).Count == 0,
            "Buyer input selection must start empty");
        var selected = new[] { ItemManager.WoodId, ItemManager.PlankId };
        buyer.SetInputSlotAcceptedItemIds(0, selected);
        selected[0] = ItemManager.CopperIngotId;
        Require(buyer.GetInputSlotAcceptedItemIds(0)[0] == ItemManager.WoodId &&
            other.GetInputSlotAcceptedItemIds(0).Count == 0, "Buyer selection was shared or retained caller-owned storage");
        var restored = FactoryWorld.Deserialize(world.Serialize()).At(Vector2I.Zero)!;
        Require(restored.GetInputSlotAcceptedItemIds(0).Count == 2 &&
            restored.GetInputSlotAcceptedItemIds(0)[1] == ItemManager.PlankId,
            "Saving a buyer lost its multiple accepted items");
        var layout = BlueprintBuildingData.Snapshot(buyer);
        Require(layout.Instantiate().GetInputSlotAcceptedItemIds(0).Count == 2,
            "Blueprint restoration lost the buyer input selection");
        var stage = buyer.Machine!;
        int enabled = 0;
        foreach (var option in stage.Recipes) if (option.Enabled) enabled++;
        Require(enabled == 2, "Current input list did not enable both corresponding purchase recipes");
        int funds = 100;
        stage.Start(ref funds);
        Require(stage.FirstActive != null && funds < 100, "Accepted purchase recipes did not start through the shared stage");
        int paidBalance = funds;
        buyer.SetInputSlotAcceptedItemIds(0, Array.Empty<string>());
        foreach (var option in stage.Recipes) Require(!option.Enabled, "Clearing the list left a purchase recipe enabled");
        Require(stage.FirstActive != null && stage.AdvanceTicks(RecipeManager.Instance.Create(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks) && stage.OutputCount > 0,
            "Clearing input selection cancelled a paid purchase");
        stage.Start(ref funds);
        Require(stage.FirstActive == null && funds == paidBalance, "An empty input list started another purchase");
    }

    private static ProcessingStage Stage(int level, string[] recipeIds, BufferSlotDefinition[]? outputs = null) =>
        new(new BuildingDefinition(BuildingKind.Furnace, "Test furnace", 0, Vector2I.One,
            [new(Vector2I.Zero, Vector2I.Left)], [new(Vector2I.Zero, Vector2I.Right)], processingLevel: level,
            recipes: Array.ConvertAll(recipeIds, RecipeManager.Instance.GetInfo), outputBufferSlots: outputs));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
