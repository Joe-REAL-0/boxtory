using System;
using Godot;

internal static class FinanceAssets
{
    internal static void Check()
    {
        var research = ResearchManager.Instance;
        research.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
        try
        {
            CheckStockAndRefunds();
            CheckMovingCargo();
            CheckInstalledBox();
        }
        finally { research.Reset(); }
    }

    private static void CheckStockAndRefunds()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData {
            Money = 28, TicksWithoutReceipts = FactoryWorld.AidObservationTicks,
            Inventory = new() {
                Hand = new() { ItemId = ItemManager.IronIngotId, Count = 1 },
                Slots = [new() { ItemId = ItemManager.IronOreId, Count = 4 }],
            },
            Buildings = [new() { Kind = BuildingKind.Warehouse, InputSlots = [new() { ItemId = ItemManager.IronOreId, Count = 3 }] }],
        });
        // 28 cash + 3 hand + 8 bag + 20 warehouse body + 6 warehouse stock. An unpaid bulk crate adds nothing.
        Require(world.TryPlace(BuildingKind.IronSource, Vector2I.Right, 0, variant: 1) && world.At(Vector2I.Right)!.PendingPurchase,
            "Expected a preloaded but unpaid ore crate");
        Require(!world.ShouldOfferEmergencyLoan && world.TrySpend(1) && world.ShouldOfferEmergencyLoan,
            "Cash, hand, bag, warehouse or unpaid stock gave the wrong liquidation threshold");
        world = FactoryWorld.Deserialize(world.Serialize());
        Require(world.ShouldOfferEmergencyLoan && world.Inventory.Sell(world) && world.Money == 30,
            "Valuation consumed the hand or changed eligibility on reload");
        world.AdvanceTicks(FactoryWorld.AidObservationTicks);
        Require(world.ShouldOfferEmergencyLoan, "Selling an already counted item inflated total assets");
        Require(world.TryPlace(BuildingKind.ResearchLab, new(0, 2), 0) && world.At(new(0, 2))!.PendingPurchase && world.ShouldOfferEmergencyLoan,
            "An empty construction plan was valued as a paid building");
        var plan = world.At(new(0, 2))!;
        Require(world.FeedMachine(plan, ItemManager.Instance.Create(ResearchManager.TransceiverId), 1) == 1 && !world.ShouldOfferEmergencyLoan,
            "A refundable construction deposit was omitted from the factory's assets");
        Require(world.TryRemove(plan.Cell) && world.Inventory.LooseTransceivers == 1 && !world.ShouldOfferEmergencyLoan,
            "Returning the deposit to the backpack changed its recoverable value");
        var sellable = FactoryWorld.Deserialize(new FactoryWorldSaveData {
            Money = 0, TicksWithoutReceipts = FactoryWorld.AidObservationTicks,
            Inventory = new() {
                Slots = [new() { ItemId = FoldingEngines.Level1Id, Count = 1 },
                    new() { ItemId = ItemManager.IronIngotId, Count = 1, PackingLevel = 1 }],
            },
        });
        Require(!sellable.ShouldOfferEmergencyLoan && sellable.Inventory.LiquidationValue == 341,
            "Folding engines and packed cargo must count as sellable assets");
        Require(sellable.Inventory.TakeFromBag(1) && sellable.Inventory.Sell(sellable) && sellable.Money == 300,
            "Packed cargo did not sell for 100× its loose price");
        Require(sellable.Inventory.TakeFromBag(0) && sellable.Inventory.Sell(sellable) && sellable.Money == 341,
            "Folding engine was refused by the backpack sale slot");
    }

    private static void CheckMovingCargo()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 83, TicksWithoutReceipts = FactoryWorld.AidObservationTicks });
        var furnace = new Vector2I(2, 0);
        Require(world.TryPlace(BuildingKind.IronSource, Vector2I.Zero, 0) && world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0) &&
            world.TryPlace(BuildingKind.Furnace, furnace, 0) && world.At(furnace)!.TrySelectRecipe(RecipeManager.IronSmeltingId),
            "Could not place the ore transport line");
        // 28 cash + 20 ore + 2 belt + 15 furnace. Follow one delivery beyond the belt into an active job.
        var snapshot = world.Serialize();
        snapshot.Money -= 1;
        var shortByOne = FactoryWorld.Deserialize(snapshot);
        for (int i = 0; i < 35; i++)
        {
            world.AdvanceTicks(1);
            Require(!world.ShouldOfferEmergencyLoan, "Moving or processing ore disappeared from recoverable assets");
            shortByOne.AdvanceTicks(1);
            Require(shortByOne.ShouldOfferEmergencyLoan, "A shipment, slot reservation or future furnace output was counted twice");
        }
        Require(world.At(furnace)!.IsProducing, "The ore did not reach the furnace during the valuation check");
    }

    private static void CheckInstalledBox()
    {
        var layout = new FactoryWorld(3, 3, freeBuild: true);
        Require(layout.TryPlace(BuildingKind.CopperSource, new(2, 1), 0), "Cannot place the box supply");
        var result = BlueprintCompiler.Compile(layout, 1, _ => null);
        Require(result.Ok, result.Message);
        var plan = new BoxBlueprint { Id = "finance-crate", Level = 1, Compiled = result.Compiled, Buildings = BlueprintManager.ExportWorldBuildings(layout) };
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 65, TicksWithoutReceipts = FactoryWorld.AidObservationTicks, Inventory = ResearchSystem.EngineBag(1) });
        Require(world.TryPlace(BuildingKind.BoxLv1, Vector2I.One, 0) && world.AssignBoxBlueprint(world.At(Vector2I.One)!, plan), "Cannot install the crate box");
        Require(world.Money == 45 && !world.ShouldOfferEmergencyLoan && world.TrySpend(1) && world.ShouldOfferEmergencyLoan,
            "Box contents or its non-refundable installation cost distorted the liquidation threshold");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
