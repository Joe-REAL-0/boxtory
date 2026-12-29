using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class SessionPersistence : Node
{
    public override void _Ready()
    {
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        var saves = SaveManager.Instance;
        var directory = Directory.CreateTempSubdirectory("boxtory-session-");
        string originalDirectory = saves.SaveDirectoryPath;
        try
        {
            saves.SaveDirectoryPath = directory.FullName;
            var gm = GameManager.Instance;
            var defaults = JsonSerializer.Deserialize<GameSettingsData>("{}", SaveManager.JsonOptions)!;
            Require(defaults.ShowProductionLights, "Legacy settings without a light preference should enable it");
            gm.ApplySettings(new GameSettingsData { MasterVolume = 0.40, ShowProductionLights = false }, persist: false);
            var preferences = JsonSerializer.Deserialize<GameSettingsData>(JsonSerializer.Serialize(gm.Settings, SaveManager.JsonOptions), SaveManager.JsonOptions)!;
            Require(!preferences.ShowProductionLights, "The disabled light preference did not round-trip");
            foreach (var kind in Enum.GetValues<BuildingKind>())
            {
                var building = new PlacedBuilding(MachineManager.Instance.Create(kind), Vector2I.Zero, 0, false);
                bool production = kind is BuildingKind.Processor or BuildingKind.Furnace or BuildingKind.Assembler or BuildingKind.ResearchLab or BuildingKind.Market or BuildingKind.Buyer or BuildingKind.Packer or BuildingKind.Unpacker or BuildingKind.Uploader;
                Require(defaults.ShowsProductionLight(building) == production && !preferences.ShowsProductionLight(building),
                    $"Incorrect light eligibility for {kind} without a blueprint");
            }
            Require(Engine.PhysicsTicksPerSecond == BuildingManager.TicksPerSecond && Engine.PhysicsTicksPerSecond == 20,
                "Physics and simulation must use the same fixed rate");
            Require(MachineManager.Instance.GetInfo(BuildingKind.Belt).HalfTransferTicks == 10, "Applying player preferences changed the belt timing");
            ResearchManager.Instance.ImportUnlocks(["K01"]);
            CheckExactCredits();
            CheckResourceBoxPersistence();
            ResearchManager.Instance.ImportUnlocks(["K01", ResearchManager.BackpackTechnology]);
            CheckBackpackPersistence();
            CheckSampleValueMigration(saves);

            CheckAutosaveOrdering(saves, gm);
            gm.StartingFunds = 8000;
            Require(saves.TryStartNewSavedSession(1, "Original"), "Could not start saved session");
            var world = gm.ActiveWorld!;
            var fresh = saves.ReadSaveDocument(1)!;
            Require(world.Money == 8000 && fresh.World.Money == 8000 && fresh.World.WorldTick == 0 && fresh.PlayTimeTicks == 0,
                "New save did not use the configured start state");
            var research = ResearchManager.Instance;
            Require(ResearchSystem.StationTechnologies.All(ResearchSystem.CompleteCredit),
                "Could not unlock the research station");
            ResearchSystem.BuildStation(world, FactoryWorld.PlotCenter(0) + new Vector2I(0, -1));
            Require(!research.IsUnlocked(ResearchManager.GetNode(ResearchManager.DataStorageTechnology)) && research.StoredDataCapacity == 1000 &&
                research.TryEnqueue(ResearchManager.DataStorageTechnology), "New session inherited expanded storage or could not research it");
            ResearchSystem.FundAndAdvance(1000);
            Require(research.StoredDataCapacity == 3000, "Completed storage research did not expand the session's bank to tier I");
            foreach (string id in new[] { "M08", "M09", "M15", "M16", "M17", "M18", "P04", "K04" })
            {
                Require(research.TryEnqueue(id), $"Could not enqueue {id}");
                int cost = ResearchManager.GetNode(id).RequiredData;
                Require(research.ApplyData(cost) == cost, $"Could not bank the cost of {id}");
                ResearchSystem.SpendBank(cost);
                Require(research.IsUnlocked(ResearchManager.GetNode(id)), $"Could not fund {id} from stored data");
            }
            Require(research.TryEnqueue("L05"), "Could not queue buyer research");
            ResearchSystem.FundAndAdvance(ResearchManager.GetNode("L05").RequiredData);
            Require(research.TryEnqueue("L02"), "Could not start the pausable credit project");
            Credits beforePause = world.Money;
            world.AdvanceTicks(17);
            Require(research.TryWithdraw("L02") && research.CurrentProgress == 0 && world.Money == beforePause - 17 &&
                saves.SaveCurrentGame(), "Could not save a withdrawn project with an empty queue");
            // Existing M29 slots could save up to 5,000 data without any higher storage technology.
            var oldStorage = saves.ReadSaveDocument(1)!;
            oldStorage.StoredResearchData = 4123;
            File.WriteAllBytes(saves.GetSlotFilePath(1), JsonSerializer.SerializeToUtf8Bytes(oldStorage, SaveManager.JsonOptions));
            Require(saves.TryLoadGame(1, out _) && research.StoredData == 4123 && research.IsDataStorageFull &&
                research.ApplyData(2) == 0 && !research.IsUnlocked(ResearchManager.GetNode("M31")) && !research.IsUnlocked(ResearchManager.GetNode("M32")),
                "Loading an old M29 bank lost data, accepted a deposit or granted a higher tier");
            world = gm.ActiveWorld!;
            Require(research.GetProgress(ResearchManager.GetNode("L02")) == 17 && research.Queue.Count == 0 && world.Money == beforePause - 17,
                "An empty queue lost the saved credit progress or refunded its cost");
            Require(research.TryEnqueue("L04") && research.TryEnqueue("M30"), "Could not queue rollback fixture");
            ResearchSystem.SpendBank(123);
            research.SetResearchValue("gravity_wave_transceiver", 91);
            Require(world.TryPlace(BuildingKind.Buyer, FactoryWorld.PlotCenter(0) + new Vector2I(-1, 1), 0), "Could not place saved buyer");
            gm.AdvancePlayTime(350);
            gm.IsPaused = true;
            gm.AdvancePlayTime(1);
            var oldBytes = File.ReadAllBytes(saves.GetSlotFilePath(1));

            // The destination is a directory: the temporary file can be written but cannot replace the slot.
            string blockedTarget = saves.GetSlotFilePath(2);
            Directory.CreateDirectory(blockedTarget);
            Require(!saves.TrySaveCurrentGameAs(2, "Failed save-as"), "Failed write reported save-as success");
            Require(!saves.TryStartNewSavedSession(2, "Failed restart"), "Failed write reported new session success");
            Require(gm.CurrentSaveSlot == 1 && gm.CurrentSaveName == "Original" && gm.ActiveWorld == world && gm.Funds == world.Money && gm.PlayTimeTicks == 350 && gm.IsPaused, "Write failure changed the active session");
            Require(!MachineManager.Instance.Create(BuildingKind.Buyer).Locked && research.CurrentProject?.Id == "L04" &&
                research.Queue.Count == 2 && research.Queue[1] == "M30" && research.CurrentProgress == 123 && research.GetProgress(ResearchManager.GetNode("L02")) == 17 &&
                research.StoredDataCapacity == 3000 && research.StoredData == 4000 && research.GetResearchValue("gravity_wave_transceiver") == 91,
                "Failed restart lost the active session's research state");
            Require(File.ReadAllBytes(saves.GetSlotFilePath(1)).AsSpan().SequenceEqual(oldBytes), "Write failure changed the original slot");
            Directory.Delete(blockedTarget);
            Require(saves.TrySaveCurrentGameAs(2, "Renamed") && gm.IsPaused && gm.ActiveWorld == world, "Retry did not preserve paused world");
            var committed = saves.ReadSaveDocument(2)!;
            Require(committed.Version == SaveManager.CurrentSaveVersion && committed.Prototypes == null &&
                committed.ResearchValues!["gravity_wave_transceiver"] == 91 && committed.ResearchValues[ItemManager.CopperOreId] == ItemManager.Instance.GetInfo(ItemManager.CopperOreId).ResearchValue,
                "Current save did not isolate session research values from definitions");
            committed.Version = 27;
            const string legacySupply = "source:copper_ore";
            committed.Prototypes = PrototypeCatalog.Capture();
            committed.Prototypes.Recipes.Add(new() { Id = legacySupply, DurationTicks = 13, Outputs = [new() { ResourceId = ItemManager.CopperOreId, Amount = 1 }] });
            foreach (var crate in committed.Prototypes.Machines.Where(machine => machine.Kind == BuildingKind.CopperSource)) crate.RecipeIds.Add(legacySupply);
            // Fixture is a pre-cross-land save: 15×15 grid with the central plot at (5,5).
            var legacyOffset = FactoryWorld.PlotCenter(0) - new Vector2I(7, 7);
            committed.World.Width = FactoryWorld.PlotSize * 3;
            committed.World.Height = FactoryWorld.PlotSize * 3;
            foreach (var building in committed.World.Buildings) { building.CellX -= legacyOffset.X; building.CellY -= legacyOffset.Y; }
            foreach (var shipment in committed.World.InFlightDeliveries)
            {
                shipment.SenderX -= legacyOffset.X; shipment.SenderY -= legacyOffset.Y;
                shipment.ReceiverX -= legacyOffset.X; shipment.ReceiverY -= legacyOffset.Y;
            }
            committed.World.Buildings.Add(new() { Kind = BuildingKind.CopperSource, CellX = 9, CellY = 9, RemainingStock = 3 });
            File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(committed, SaveManager.JsonOptions));
            Require(gm.CurrentSaveSlot == 2 && committed.SaveName == "Renamed" && committed.PlayTimeTicks == 350 && committed.World.Money == world.Money, "Save-as retry wrote the wrong session");
            Require(saves.TryLoadGame(2, out _) && research.TryEnqueue("L02") && research.TryWithdraw("M30") && research.CurrentProgress == 123 &&
                research.TryWithdraw("L04") && research.CurrentProgress == 17 && research.GetProgress(ResearchManager.GetNode("L04")) == 123,
                "Switching heads after save-as transferred or erased another node's progress");
            Require(research.CoreSize == 5 && !RecipeManager.Instance.TryGetInfo(legacySupply, out _) && gm.ActiveWorld!.At(FactoryWorld.PlotCenter(0) + new Vector2I(2, 2)) is { RemainingStock: 3 } crateStock &&
                crateStock.Definition.Recipes.Count == 0, "Loading the old 15×15 workshop lost floor space, crate stock or retired the wrong recipe");
            gm.ActiveWorld!.AdvanceTicks(1);
            Require(research.CurrentProgress == 18 && gm.Funds == world.Money - 1, "Resuming a credit project recharged old work");
            Require(saves.TryLoadGame(2, out _) && research.StoredData == 4000, "Resaving or reloading lost the remaining legacy surplus");
            world = gm.ActiveWorld!;
            gm.IsPaused = true;

            // The in-memory fixture document is still in legacy coordinates; bring it to the station layout.
            committed.World.Width = FactoryWorld.MapWidth;
            committed.World.Height = FactoryWorld.MapHeight;
            foreach (var building in committed.World.Buildings) { building.CellX += legacyOffset.X; building.CellY += legacyOffset.Y; }
            foreach (var shipment in committed.World.InFlightDeliveries)
            {
                shipment.SenderX += legacyOffset.X; shipment.SenderY += legacyOffset.Y;
                shipment.ReceiverX += legacyOffset.X; shipment.ReceiverY += legacyOffset.Y;
            }

            var buyer = committed.World.Buildings.Single(b => b.Kind == BuildingKind.Buyer);
            buyer.InputSlotFilters = [ItemManager.CopperIngotId];
            try
            {
                FactoryWorld.Deserialize(committed.World);
                throw new InvalidOperationException("The ore-only buyer restored an ingot selection");
            }
            catch (ArgumentException)
            {
                Require(world.Money == committed.World.Money, "An invalid purchase changed the active balance");
            }
            buyer.InputSlotFilters = [ItemManager.IronOreId];
            var restored = FactoryWorld.Deserialize(committed.World);
            Require(restored.Money == world.Money, "Loading a selected purchase charged the buyer before the first tick");
            restored.AdvanceTicks(1);
            Require(restored.Money == world.Money - 4 * ItemManager.Instance.GetInfo(ItemManager.IronOreId).Value &&
                restored.At(FactoryWorld.PlotCenter(0) + new Vector2I(-1, 1)) is { OutputCount: 4 } station && station.DisplayOutput()?.Id == ItemManager.IronOreId,
                "Restored buyer did not purchase four items");
            var activeWorld = new FactoryWorld(3, 3, freeBuild: true);
            Require(activeWorld.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0), "Could not place active buyer");
            var activeBuyer = activeWorld.At(Vector2I.Zero)!;
            activeBuyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
            // Restore an order paid under the old 13-tick rule; the new filter must not redirect it.
            var oldOrder = activeWorld.Serialize();
            var oldBuyer = oldOrder.Buildings.Single();
            oldBuyer.Processing!.Jobs.Add(new() { RecipeId = RecipeManager.PurchaseId(ItemManager.CopperOreId), DurationTicks = 13, ElapsedTicks = 4 });
            oldBuyer.Processing.Outputs.Add(new() { SlotIndex = 0, LogisticsReadyTick = 1000 });
            activeWorld = FactoryWorld.Deserialize(oldOrder);
            activeBuyer = activeWorld.At(Vector2I.Zero)!;
            activeBuyer.SetInputSlotFilter(0, ItemManager.IronOreId);
            var activeRestore = FactoryWorld.Deserialize(activeWorld.Serialize());
            activeRestore.AdvanceTicks(1);
            var restoredActiveBuyer = activeRestore.At(Vector2I.Zero)!;
            Require(activeRestore.Money == activeWorld.Money - 3 * ItemManager.Instance.GetInfo(ItemManager.IronOreId).Value &&
                restoredActiveBuyer.GetInputSlotFilter(0) == ItemManager.IronOreId && restoredActiveBuyer.OutputCount == 4 &&
                restoredActiveBuyer.GetOutputSlot(0).Item?.Id == ItemManager.CopperOreId &&
                Enumerable.Range(1, 3).All(port => restoredActiveBuyer.GetOutputSlot(port).Item?.Id == ItemManager.IronOreId),
                "Expected one prepaid copper order and three new iron purchases");
            restoredActiveBuyer.SetInputSlotFilter(0, null);
            var bufferedRestore = FactoryWorld.Deserialize(activeRestore.Serialize());
            bufferedRestore.AdvanceTicks(10);
            Require(bufferedRestore.Money == activeRestore.Money &&
                bufferedRestore.At(Vector2I.Zero)!.DisplayOutput()?.Id == ItemManager.CopperOreId,
                "Clearing buyer selection lost or charged again for its restored buffered purchase");

            string legacyPath = saves.GetSlotFilePath(3);
            File.WriteAllText(legacyPath, """
                {"version":4,"playTimeSeconds":17.5,"tickDurationSeconds":2,"travelDurationSeconds":1,
                 "world":{"worldTime":1.25,"remainingToNextTickSeconds":0.1,"money":90}}
                """);
            byte[] legacyBytes = File.ReadAllBytes(legacyPath);
            Require(!saves.TryLoadGame(3, out var rejected) && rejected == null, "Loaded a v4 session against the Demo catalog");
            Require(gm.ActiveWorld == world && gm.IsPaused && gm.CurrentSaveSlot == 2 && gm.CurrentSaveName == "Renamed" &&
                gm.PlayTimeTicks == 350 && research.CurrentProject?.Id == "L04" && research.CurrentProgress == 123,
                "Rejecting a v4 session changed the active session");
            Require(File.ReadAllBytes(legacyPath).AsSpan().SequenceEqual(legacyBytes), "Rejecting a v4 session rewrote its slot");
            ResearchSystem.SpendBank(1000);
            Require(research.StoredData == 3000 && research.ApplyData(2) == 0, "A tier-I bank accepted new data at its limit");
            ResearchSystem.SpendBank(1);
            Require(research.StoredData == 2999 && research.ApplyData(2) == 1 && research.StoredData == 3000,
                "Spending below the tier-I limit did not release exactly the freed space");
            var inFlightWorld = new FactoryWorld(3, 3, freeBuild: true);
            Require(inFlightWorld.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0), "Could not place in-flight buyer");
            Require(inFlightWorld.TryPlace(BuildingKind.Belt, Vector2I.Right, 0), "Could not place purchase receiver");
            var inFlightBuyer = inFlightWorld.At(Vector2I.Zero)!;
            inFlightBuyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
            inFlightWorld.AdvanceTicks(1);
            inFlightBuyer.SetInputSlotFilter(0, ItemManager.IronOreId);
            var inFlightRestore = FactoryWorld.Deserialize(inFlightWorld.Serialize());
            Require(inFlightRestore.HasMovingItems, "Buyer selection change cancelled an in-flight shipment");
            var deliveredBelt = inFlightRestore.At(Vector2I.Right)!;
            inFlightRestore.AdvanceTicks(deliveredBelt.Definition.HalfTransferTicks + 1);
            Require(deliveredBelt.BeltMovingItem?.Id == ItemManager.CopperOreId && deliveredBelt.GetInputSlot(0).Count == 0,
                "Restored in-flight purchase was rerouted to the newly selected recipe or failed to enter belt motion");

            CheckCrossMapMigration(saves, fresh);
            GD.Print("Session persistence: fixed ticks, legacy rejection, save-as rollback, resource stock and active/buffered/in-flight buyer restoration passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
        finally
        {
            GameManager.Instance.EndSession();
            saves.SaveDirectoryPath = originalDirectory;
            directory.Delete(recursive: true);
        }
    }

    private static void CheckCrossMapMigration(SaveManager saves, GameSaveDocument cross)
    {
        cross.Version = 34;
        cross.UnlockedResearch!.AddRange(["T00", "T01", "T02"]);
        cross.World.Width = cross.World.Height = 43;
        cross.World.PurchasedPlots = (1u << 1) | (1u << 4);
        cross.World.Buildings.Add(new() { Kind = BuildingKind.CopperSource, CellX = 4, CellY = 21, RemainingStock = 3 });
        cross.World.Buildings.Add(new() { Kind = BuildingKind.CorridorPort, CellX = 13, CellY = 21, DisabledOutputMask = 15 });
        File.WriteAllBytes(saves.GetSlotFilePath(1), JsonSerializer.SerializeToUtf8Bytes(cross, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(1, out var migrated) && migrated!.AvailablePlotPurchases == 1 && migrated.CanPurchasePlot(3) &&
            migrated.At(FactoryWorld.PlotCenter(4) + Vector2I.Right * 2)?.RemainingStock == 3,
            "The old west wing lost its crate, ownership or purchase allowance");
        var corridor = FactoryWorld.CorridorAt(0);
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(1, out var restored) &&
            restored!.At(corridor.CapB + Vector2I.Down) is { } exit && !exit.IsOutputConfigured(2) &&
            exit.TransferPartner == restored.At(corridor.CapA + Vector2I.Down),
            "Migrating the west corridor reset the closed face or broke its partner");
    }

    private static void CheckAutosaveOrdering(SaveManager saves, GameManager game)
    {
        Require(saves.TryStartNewSavedSession(1, "Autosave"), "Could not start autosave fixture");
        game.AdvancePlayTime(40);
        saves.AutosaveCurrentGame();
        game.AdvancePlayTime(20);
        Require(saves.TrySaveCurrentGameAs(2, "Second slot") &&
            saves.ReadSaveDocument(1)!.PlayTimeTicks == 40 && saves.ReadSaveDocument(2)!.PlayTimeTicks == 60,
            "An in-flight autosave followed the session into the new slot");

        saves.AutosaveCurrentGame();
        game.AdvancePlayTime(20);
        Require(saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.PlayTimeTicks == 80,
            "An older autosave overwrote the final save");
        saves.AutosaveCurrentGame();
        game.EndSession();
        Require(saves.DeleteSave(2) && saves.ReadSaveDocument(2) == null, "An in-flight autosave recreated a deleted slot");
    }

    private static void CheckSampleValueMigration(SaveManager saves)
    {
        const int slot = 3;
        const string contacts = "gold_contacts", project = ResearchManager.DataStorageTechnology;
        var research = ResearchManager.Instance;
        research.ImportUnlocks(ResearchSystem.StationTechnologies);
        var legacy = new GameSaveDocument
        {
            Version = 28, SlotIndex = slot, SaveName = "Sample values",
            Prototypes = PrototypeCatalog.CaptureFactory(), UnlockedResearch = research.ExportUnlocks(),
            StoredResearchData = 126, ResearchQueue = [project], ResearchProgress = new() { [project] = 37 },
            World = new() { Money = 317, Buildings = [new() { Kind = BuildingKind.ResearchLab, Processing = new()
            {
                Inputs = [new() { SlotIndex = 0, ItemId = contacts, Count = 1 }],
                Jobs = [new() { RecipeId = RecipeManager.StudyRecipeId, ItemId = contacts,
                    StreamingStudy = true, ElapsedTicks = 11, DurationTicks = 120 }]
            } }] }
        };
        var items = legacy.Prototypes.Items.ToDictionary(item => item.Id);
        items[contacts].ResearchValue = 120; // Three completed studies from the old default of 150.
        items["gold_ingot"].ResearchValue = 100;
        items["gold_ore"].ResearchValue = 50;
        items["silicon_ore"].ResearchValue = 0;
        items["silicon_stock"].ResearchValue = 95; // Within the old range, but off the decay grid.
        items["silicon_wafer"].ResearchValue = 160; // On the grid, but above the old default of 150.
        items[ItemManager.CopperOreId].ResearchValue = 40;
        File.WriteAllText(saves.GetSlotFilePath(slot), JsonSerializer.Serialize(legacy, SaveManager.JsonOptions));

        Require(saves.TryLoadGame(slot, out var world), "Could not load the v28 sample snapshot");
        CheckState(world!, 800);
        // A current-version value can eventually fall back into the old range. Do not rebase it again.
        research.SetResearchValue("gold_ore", 40);
        Require(saves.SaveCurrentGame() && saves.ReadSaveDocument(slot)!.Version == SaveManager.CurrentSaveVersion &&
            saves.TryLoadGame(slot, out world), "Could not round-trip migrated sample values");
        CheckState(world!, 40);

        void CheckState(FactoryWorld loaded, int oreValue)
        {
            Require(research.GetResearchValue(contacts) == 4970 && research.GetResearchValue("gold_ingot") == 2000 &&
                research.GetResearchValue("gold_ore") == oreValue, "Migration lost previous sample decay or applied the bonus twice");
            Require(research.GetResearchValue("silicon_ore") == 0 && research.GetResearchValue("silicon_stock") == 95 &&
                research.GetResearchValue("silicon_wafer") == 160 && research.GetResearchValue(ItemManager.CopperOreId) == 40,
                "Migration replenished an exhausted sample or changed a custom or unmodified value");
            Require(loaded.Money == 317 && research.StoredData == 126 && research.CurrentProject?.Id == project &&
                research.CurrentProgress == 37 && loaded.At(Vector2I.Zero) is { ProcessingDurationTicks: 120, ProcessingElapsedTicks: 11 },
                "Sample migration changed the bank, project progress, or an active station's captured job");
        }
    }

    private static void CheckBackpackPersistence()
    {
        const string id = ItemManager.IronOreId;
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Buildings = [new() {
            Kind = BuildingKind.Warehouse, InputSlots = [new() { ItemId = id, Count = 10 }, new() { ItemId = id, PackingLevel = 1, Count = 1 }]
        }], Inventory = new() { Slots = [null, null, new() { ItemId = id, Count = 9 }] } });
        var warehouse = world.At(Vector2I.Zero)!;
        var loose = new StockLocation(warehouse, warehouse, StockArea.Input, 0);
        var packed = loose with { Index = 1 };
        var bag = world.Inventory;
        Require(bag.TakeStock(world, loose, id, 0) && bag.Hand.Count == 1 && bag.PutStock(world, loose),
            "Could not pick up and return one loose item");
        Require(bag.TakeStock(world, loose, id, 0, bulk: true) && bag.Hand.Count == 10, "Bulk pickup did not fill the hand");
        Require(!bag.TakeFromBag(2) && bag.Slot(2).Count == 9, "Full hand consumed the next item");
        Require(bag.StoreInBag(world, 2) && bag.Hand.Count == 9 && bag.Slot(2).Count == 10 && world.Earned == 0,
            "Partial return sold the remainder or overfilled a slot");
        Require(!bag.PutStock(world, packed) && warehouse.GetInputSlot(1).Count == 1 && bag.Hand.Count == 9 && world.Earned == 0,
            "Incompatible stock slot consumed or sold held items");
        var json = JsonSerializer.Serialize(world.Serialize(), SaveManager.JsonOptions);
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(json, SaveManager.JsonOptions)!);
        bag = world.Inventory;
        Require(bag.Hand is { Count: 9, Item.Id: id } && bag.Slot(2) is { Count: 10, Item.Id: id } && bag.Slot(0).Count == 0,
            "Reload lost the hand, slot order, or stack counts");
        Credits money = world.Money, proceeds = (Credits)ItemManager.Instance.GetInfo(id).Value * 9;
        Require(!bag.StoreInBag(world, 2) && bag.Hand.Count == 9 && world.Money == money && world.Earned == 0,
            "Full backpack slot consumed or sold held items");
        Require(bag.Sell(world) && bag.Hand.Item == null && world.Money == money + proceeds && world.Earned == proceeds,
            "Explicit sale did not settle exactly the held stack");
        warehouse = world.At(Vector2I.Zero)!;
        Require(bag.TakeStock(world, new(warehouse, warehouse, StockArea.Input, 1), id, 1) && !bag.StoreInBag(world, 2) &&
            bag.Hand is { Count: 1, Item.PackingLevel: 1 } && world.Earned == proceeds, "Backpack mixed packing grades or sold the remainder");
        Credits packedValue = ItemManager.Instance.Create(id, 1).SaleValue;
        Require(bag.Sell(world) && bag.Hand.Item == null && world.Earned == proceeds + packedValue, "Quick sale ignored the packing grade");
    }

    private static void CheckExactCredits()
    {
        Credits n = 999;
        Require(default(Credits).ToString() == "0" && ((Credits)100).ToString() == "100" && n.ToString() == "999" &&
            (n + 1).ToString() == "1k" && ((Credits)560_000).ToString() == "560k" &&
            ((Credits)(-560_100)).ToString() == "-560.1k" && ((Credits)560_010).ToString() == "560.01k" &&
            ((Credits)560_001).ToString() == "560.001k" && ((Credits)1_234_999).ToString() == "1.234M",
            "Compact amounts must preserve leading fractional zeros and omit trailing zeros");
        Credits power = 1;
        string[] suffixes = ["k", "M", "B", "T", "Q", "aa", "ab", "ac"];
        foreach (var suffix in suffixes)
        {
            power *= 1000;
            Require(power.ToString() == "1" + suffix && power - 1 < power && power - 1 + 1 == power,
                "Credit suffix or base-1000 carry/borrow failed at " + suffix);
        }
        Credits original = power;
        Credits remainder = power - 999;
        Require(original == power && remainder + 999 == original && -remainder + original == 999 &&
            (remainder - power).ToString() == "-999" && -original < -remainder && power * -3 / 3 == -original,
            "An operation mutated another balance or lost its sign");
        Require((Credits)long.MinValue + long.MaxValue == -1 && (Credits)long.MaxValue + 1 == -(Credits)long.MinValue,
            "A long boundary overflowed before becoming credits");
        for (int i = 8; i < 31; i++) power *= 1000;
        Require(power.ToString() == "1az" && (power * 1000).ToString() == "1ba", "Letter suffix rollover failed");
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = power + 7, Earned = power - 1 });
        Require(!world.TrySpend(power + 8) && !world.TrySpend(-1) && world.Money == power + 7,
            "Rejected spending changed the wallet or accepted a visually identical larger price");
        var saved = JsonSerializer.Serialize(world.Serialize(), SaveManager.JsonOptions);
        var restored = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(saved, SaveManager.JsonOptions)!);
        Require(restored.Money == power + 7 && restored.Earned == power - 1 && restored.TrySpend(power) && restored.Money == 7,
            "Saving a balance lost its low-order digits or prevented exact spending");
        var legacy = JsonSerializer.Deserialize<FactoryWorldSaveData>("{\"money\":2147483647,\"earned\":90}", SaveManager.JsonOptions)!;
        Require(legacy.Money == int.MaxValue && legacy.Earned == 90, "Legacy JSON integer credits were not restored");
    }

    private static void CheckResourceBoxPersistence()
    {
        foreach (var kind in new[] { BuildingKind.CopperSource, BuildingKind.IronSource, BuildingKind.SingularityOreSource })
        {
            var definition = MachineManager.Instance.Create(kind);
            string id = definition.SourceItemId!;
            int unitValue = ItemManager.Instance.GetInfo(id).Value;
            var source = new PlacedBuilding(definition, Vector2I.Zero, 0, false);
            Require(definition.Price == 0 && definition.PlacementPrice == 10 * unitValue &&
                source.GetInputSlot(0).Count == 10 && source.GetOutputSlot(0).Count == 0,
                $"{kind} must charge for the ten items placed into its input slot");

            source = PlacedBuilding.Deserialize(new BuildingSaveData { Kind = kind, RemainingStock = 3,
                InputBuffer = [new() { Id = id }, new() { Id = id }], OutputBuffer = [new() { Id = id }] });
            Require(source.GetInputSlot(0).Count == 2 && source.GetOutputSlot(0).Count == 1 &&
                source.RemainingStock == 3 && source.StoredItemValue == 3 * unitValue,
                $"{kind} did not restore its staged item separately from its input stock");

            var receiver = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Market), Vector2I.Right, 0, false);
            while (source.RemainingStock > 0)
            {
                int remaining = source.RemainingStock;
                source.SetOutputConnections(1);
                source.RestockSourceOutput();
                source.RestockSourceOutput(); // A blocked output cannot stage a second item.
                source = PlacedBuilding.Deserialize(source.Serialize());
                Require(source.OutputCount == 1 && source.InputCount == remaining - 1 &&
                    source.RemainingStock == remaining && source.StoredItemValue == remaining * unitValue,
                    $"{kind} did not preserve the input/output split across a save");
                var item = source.BeginDelivery(0, source.GetOutputSlot(0).Item!, tick: 0);
                receiver.ReserveInput(0, item);
                Require(source.StoredItemValue + item.LiquidationValue == remaining * unitValue && receiver.StoredItemValue == 0,
                    $"{kind} lost or double-counted the in-flight item");
                source.CompleteOutputDelivery(0, item);
                receiver.AcceptDelivery(0, item, tick: 1);
                Credits balance = 0;
                var market = receiver.Machine!;
                market.Start(ref balance);
                Require(source.RemainingStock == remaining - 1 && market.DrainFunds() == unitValue,
                    $"{kind} did not transfer exactly one item");
            }
            Require(PlacedBuilding.Deserialize(source.Serialize()).RemainingStock == 0,
                $"Loading an exhausted {kind} replenished its stock");
        }
        foreach (var kind in Enum.GetValues<BuildingKind>())
        {
            if (MachineManager.Instance.GetInfo(kind).SourceItemId == null) continue;
            for (int variant = 0; variant < MachineManager.Instance.VariantCount(kind); variant++)
            {
                Require(MachineManager.Instance.GetInfo(kind, variant).Recipes.Count == 0, $"{kind}:{variant} exposes a supply recipe");
                CheckResourceBoxDispatchEveryTick(kind, variant);
            }
        }
    }

    private static void CheckResourceBoxDispatchEveryTick(BuildingKind kind, int variant)
    {
        var world = new FactoryWorld(2, 1, freeBuild: true);
        Require(world.TryPlace(kind, Vector2I.Zero, 0, variant) && world.TryPlace(BuildingKind.Warehouse, Vector2I.Right, 0),
            $"Could not build the {kind} dispatch fixture");
        var source = world.At(Vector2I.Zero)!;
        world.AdvanceTicks(1);
        Require(world.TryGetDelivery(source, 0, out _, out _), $"{kind} delayed its first shipment");
        var json = JsonSerializer.SerializeToNode(world.Serialize(), SaveManager.JsonOptions)!;
        json["buildings"]![0]!["sourceOutputReadyTick"] = 21;
        world = FactoryWorld.Deserialize(JsonSerializer.Deserialize<FactoryWorldSaveData>(json, SaveManager.JsonOptions)!);
        source = world.At(Vector2I.Zero)!;
        var warehouse = world.At(Vector2I.Right)!;
        for (int received = 1; received <= 3; received++)
        {
            world.AdvanceTicks(1);
            Require(warehouse.InputCount == received && source.OutputCount == 1 && world.TryGetDelivery(source, 0, out _, out _),
                $"{kind} did not deliver and dispatch on consecutive ticks after loading a legacy cooldown");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
