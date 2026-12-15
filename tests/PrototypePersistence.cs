using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class PrototypePersistence : Node
{
    public override async void _Ready()
    {
        var saves = SaveManager.Instance;
        string previousDirectory = saves.SaveDirectoryPath;
        var directory = Directory.CreateTempSubdirectory("boxtory-prototypes-");
        MainScene? main = null;
        try
        {
            saves.SaveDirectoryPath = directory.FullName;
#if BOXTORY_DEBUG
            if (DebugMode.Enabled)
            {
                CheckDebugResearch(saves);
                GD.Print("Debug research: new game and locked save load grant all technologies and backpack capacity without spending credits.");
                GetTree().Quit();
                return;
            }
#endif
            PrototypeCatalog.ResetToResources();
            var baseline = PrototypeCatalog.Capture();
            var gm = GameManager.Instance;
            gm.StartingFunds = 8000;
            Require(saves.TryStartNewSavedSession(1, "snapshot A"), "New session failed");
            var originalWorld = gm.ActiveWorld!;
            var research = ResearchManager.Instance;
            Require(ResearchSystem.StationTechnologies.All(research.TryPurchase),
                "Could not unlock the research station");
            Require(originalWorld.TryPlace(BuildingKind.ResearchLab, new(8, 6), 0) &&
                originalWorld.At(new(8, 6)) is { PendingPurchase: false }, "Could not build a paid research station");
            Require(originalWorld.TryPlace(BuildingKind.Furnace, new(6, 6), 0), "Cannot create saved machine");
            Require(originalWorld.At(new(6, 6))!.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Cannot configure saved machine");
            Require(originalWorld.At(new(6, 6))!.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Cannot stage saved inventory");

            var changed = PrototypeCatalog.Capture();
            changed.Items.Single(i => i.Id == ItemManager.CopperOreId).Value = 17;
            changed.Items.Single(i => i.Id == ItemManager.CopperIngotId).Unlocked = false;
            changed.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks = 75;
            changed.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).Unlocked = false;
            changed.Machines.Single(m => m.Kind == BuildingKind.Furnace && m.Variant == 0).Price = 77;
            changed.Machines.Single(m => m.Kind == BuildingKind.Buyer && m.Variant == 0).Unlocked = true;
            var grant = changed.Research.Single(n => n.Id == "K04");
            grant.Description = "Saved prototype description";
            grant.Items.Add(ItemManager.CopperIngotId);
            grant.Recipes.Add(RecipeManager.CopperSmeltingId);
            PrototypeCatalog.Restore(changed);
            research.SetResearchValue("gravity_wave_transceiver", 42);
            Require(saves.SaveCurrentGame(), "Cannot save prototype changes");
            var savedDocument = saves.ReadSaveDocument(1)!;
            Require(savedDocument.Prototypes != null && savedDocument.Prototypes.Items.Single(i => i.Id == ItemManager.CopperOreId).Value == 17,
                "Save omitted current prototype values");
            string json = File.ReadAllText(saves.GetSlotFilePath(1));
            Require(!json.Contains("nativeInstance") && !json.Contains("resourcePath"), "Save serialized Godot object internals");

            PrototypeCatalog.ResetToResources();
            Require(saves.TryLoadGame(1, out var loaded) && loaded != null, "Cannot load prototype snapshot");
            Require(ResearchManager.Nodes.Count(node => node.Id is "L02" or "L09" or "L10") == 3, "Current snapshot is missing backpack research");
            Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 17 && research.GetResearchValue("gravity_wave_transceiver") == 42,
                "Load lost prototype item values");
            Require(!ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) && !RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId) &&
                MachineManager.Instance.Create(BuildingKind.Furnace).Price == 77 && !MachineManager.Instance.Create(BuildingKind.Buyer).Locked,
                "Load lost item/recipe/building prototype unlocks or price");
            Require(loaded!.At(new(6, 6))!.Definition.Price == 77 && loaded.At(new(6, 6))!.GetInputSlot(0).Item?.Value == 17,
                "World reconstructed before saved prototypes were applied");
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, true);
			Credits itemLockFunds = 0;
			loaded.At(new(6, 6))!.Machine!.Start(ref itemLockFunds);
			Require(!loaded.At(new(6, 6))!.IsProducing, "Unlocked recipe produced a locked item");
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
            Credits funds = 0;
            loaded.At(new(6, 6))!.Machine!.Start(ref funds);
            Require(!loaded.At(new(6, 6))!.IsProducing, "Locked recipe started production");
            var restoredGrant = ResearchManager.GetNode("K04");
            Require(restoredGrant.Description == grant.Description && restoredGrant.Category == grant.Category && restoredGrant.Column == grant.Column,
                "Load lost research prototype metadata");
            Require(research.TryEnqueue("M18"), "Could not queue the prerequisite for the unlock fixture");
            research.ApplyData(2250);
            Require(research.TryEnqueue("P04"), "Could not spend overflow on the engine prerequisite");
            Require(research.TryEnqueue("K04"), "Could not enqueue unlock fixture");
            ResearchManager.Instance.ApplyData(grant.RequiredData);
            Require(ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) && RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId),
                "Research did not unlock both item and recipe");
            loaded.At(new(6, 6))!.Machine!.Start(ref funds);
            Require(loaded.At(new(6, 6))!.ProcessingDurationTicks == 75, "Unlocked process ignored saved recipe prototype");
            Require(saves.SaveCurrentGame(), "Cannot save newly unlocked active process");
			ItemManager.Instance.SetUnlocked(ItemManager.CopperOreId, false);
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
			Require(saves.SaveCurrentGame() && saves.TryLoadGame(1, out loaded) && loaded!.At(new(6, 6))!.IsProducing,
				"A newly locked recipe or input discarded already active work on reload");
			ItemManager.Instance.SetUnlocked(ItemManager.CopperOreId, true);
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, true);

            var heldWorld = gm.ActiveWorld;
            gm.IsPaused = true;
            var bad = saves.ReadSaveDocument(1)!;
            bad.Prototypes!.Items.Single(i => i.Id == ItemManager.CopperOreId).Value = 999;
            bad.World.Buildings[0].Kind = (BuildingKind)999;
            File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(bad, SaveManager.JsonOptions));
            Require(!saves.TryLoadGame(2, out _) && ReferenceEquals(gm.ActiveWorld, heldWorld) && gm.IsPaused &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 17 && RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId),
                "Failed world load polluted active session prototypes");

            string blockedTarget = saves.GetSlotFilePath(2);
            File.Delete(blockedTarget);
            Directory.CreateDirectory(blockedTarget);
            Require(!saves.TryStartNewSavedSession(2, "blocked new game") && ReferenceEquals(gm.ActiveWorld, heldWorld) &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 17 && RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId),
                "Failed new-game save reset active prototypes");
            Directory.Delete(blockedTarget);

            main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
            main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
            AddChild(main);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            gm.ApplySettings(new GameSettingsData { AutoSaveOnExit = false }, persist: false);
            ItemManager.Instance.SetValue(ItemManager.CopperOreId, 23);
            string originalSlot = saves.GetSlotFilePath(1);
            File.Move(originalSlot, originalSlot + ".backup");
            Directory.CreateDirectory(originalSlot);
            Require(!gm.OpenMainMenu() && gm.ActiveWorld != null && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 23 &&
                main.GetNode<Node>("SceneContent").GetChild(0) is Workshop,
                "Failed menu save discarded session or switched scenes");
            Directory.Delete(originalSlot);
            File.Move(originalSlot + ".backup", originalSlot);
            Require(gm.OpenMainMenu(), "Return to main menu failed");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Require(gm.ActiveWorld == null && main.GetNode<Node>("SceneContent").GetChild(0) is MainMenu,
                "Return did not detach world and display main menu");
            var menuSave = saves.ReadSaveDocument(1)!;
            Require(menuSave.Prototypes!.Items.Single(i => i.Id == ItemManager.CopperOreId).Value == 23,
                "Returning to menu skipped autosave when AutoSaveOnExit was disabled");
            Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value &&
                RecipeManager.Instance.Create(RecipeManager.CopperSmeltingId).DurationTicks == baseline.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks &&
                MachineManager.Instance.Create(BuildingKind.Buyer).Locked,
                "Menu retained prototypes from previous session");
            Require(saves.TryLoadGame(1, out _) && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 23,
                "Menu reset changed the persisted prototype snapshot");
            Require(saves.TryStartNewSavedSession(3, "fresh B") && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "New game inherited another session's prototypes");
            Require(saves.TryLoadGame(1, out _) && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 23,
                "Switching save slots lost prototype isolation");
            RejectLegacyPrototypeSnapshots(saves);
            MigrateCopperWire(saves, 18);
            MigrateCopperWire(saves, 19);
            RoundTripTransportSnapshot(saves);
            MigrateEngineUploader(saves);
            MigratePreBackpackSave(saves);
            MigrateExistingBackpack(saves);
            MigratePreExpansionResearch(saves);
            MigrateMainlineFloor(saves);
            MigratePreCrateVariantsSave(saves);
            MigrateMainWithoutBackpack(saves);
            MigrateOverlappingV16(saves);
            MigrateLegacyResearch(saves);
            MigratePreEngineSave(saves);
            MigrateIrisCutover(saves);
            MigrateLegacyResearchEdges(saves);
            GD.Print("Prototype persistence: full snapshots, research grants, rollback, legacy rejection, menu autosave, resource reset and slot isolation passed.");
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
            PrototypeCatalog.ResetToResources();
            saves.SaveDirectoryPath = previousDirectory;
            main?.QueueFree();
            directory.Delete(recursive: true);
        }
    }

#if BOXTORY_DEBUG
    private static void CheckDebugResearch(SaveManager saves)
    {
        var research = ResearchManager.Instance;
        Require(saves.TryStartNewSavedSession(1, "debug unlocks") && ResearchManager.Nodes.All(research.IsUnlocked) &&
            research.BackpackSlotCount == 8 && research.BackpackStackCapacity == 20, "New debug game did not grant full backpack capacity");

        var saved = saves.ReadSaveDocument(1)!;
        foreach (var node in saved.Prototypes!.Research) node.Unlocked = false;
        saved.Prototypes.Machines.Single(m => m.Kind == BuildingKind.ResearchLab && m.Variant == 0).Unlocked = false;
        saved.ResearchQueue = [ResearchManager.BackpackSlotsTechnology];
        saved.CurrentResearchData = 120;
        saved.World.Money = 17;
        File.WriteAllBytes(saves.GetSlotFilePath(1), JsonSerializer.SerializeToUtf8Bytes(saved, SaveManager.JsonOptions));

        Require(saves.TryLoadGame(1, out var world) && world!.Money == 17 && ResearchManager.Nodes.All(research.IsUnlocked) &&
            world.Inventory.SlotCount == 8 && world.Inventory.StackCapacity == 20 && research.Queue.Count == 0 &&
            MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab), "Debug load restored locks or charged for automatic research grants");
    }
#endif

    private static void MigratePreBackpackSave(SaveManager saves)
    {
        var old = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        old.World.Money = 215;
        old.ResearchQueue = ["K05"];
        old.CurrentResearchData = 623; // The first 500 fund the iris portion split out of K05.
        old.StoredResearchData = 0;
        string path = saves.GetSlotFilePath(2);
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions);
        File.WriteAllBytes(path, original);

        var research = ResearchManager.Instance;
        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out _) &&
            File.ReadAllBytes(path).AsSpan().SequenceEqual(original) &&
            research.CurrentProject?.Id == "K05" && research.CurrentData == 123 &&
            ResearchManager.GetNode("K04").Description == "Saved prototype description" &&
            Unlocked("P06") && research.BackpackSlotCount == 0 && research.BackpackStackCapacity == 10,
            "Loading a pre-backpack save changed its queue, prototypes, starting capacity or source file");
        Require(!research.TryEnqueue("L09") && research.TryPurchase("L02") && GameManager.Instance.Funds == 65 &&
            research.TryEnqueue("L09") && !research.TryEnqueue("L10"), "Migrated backpack research has incorrect price or availability");
        research.ApplyData(ResearchManager.GetNode("K05").RequiredData - 123 + 749);
        Require(research.CurrentProject?.Id == "L09" && research.BackpackSlotCount == 4 && !research.TryEnqueue("L10"),
            "An unfinished expansion increased capacity or admitted its dependent");
        research.ApplyData(1);
        Require(research.BackpackSlotCount == 8 && research.BackpackStackCapacity == 10 && research.TryEnqueue("L10"),
            "Completing expansion did not unlock the extra slots and stack project independently");
        research.ApplyData(1500);
        Require(research.BackpackStackCapacity == 20 && saves.SaveCurrentGame(), "Could not save the completed backpack upgrades");
        research.Reset();
        Require(research.BackpackSlotCount == 0 && research.BackpackStackCapacity == 10 && saves.TryLoadGame(2, out _) &&
            research.BackpackSlotCount == 8 && research.BackpackStackCapacity == 20,
            "Reset or reload lost the backpack capacity associated with its research state");
    }

    private static void MigrateExistingBackpack(SaveManager saves)
    {
        var old = PreEngineDocument(saves, 13, withBackpack: true);
        old.Prototypes!.Research.RemoveAll(node => node.Id == "L02");
        old.Prototypes.Research.Single(node => node.Id == "L09").Prerequisites.Remove("L02");
        old.World.Inventory = new() { Slots = [new() { ItemId = ItemManager.IronOreId, Count = 4 }] };
        string path = saves.GetSlotFilePath(2);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.Slot(0) is { Count: 4, Item.Id: ItemManager.IronOreId } &&
            world.Inventory.SlotCount == 4 && world.Money == old.World.Money && Unlocked("P04") &&
            MachineManager.Instance.IsUnlocked(BuildingKind.Uploader), "Migration charged for or lost an existing backpack or missed its engine grant");
        old.World.Inventory = null;
        old.ResearchQueue = ["L09"];
        old.CurrentResearchData = 271;
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out _) && research.BackpackSlotCount == 4 && research.CurrentProject?.Id == "L09" &&
            research.CurrentData == 271, "Migration lost the in-progress expansion of an empty backpack");

        var paid = PreEngineDocument(saves, 14, withBackpack: true);
        var expansion = paid.Prototypes!.Research.Single(node => node.Id == "L09");
        expansion.RequiredData = 800;
        SetCompleted(paid.Prototypes, [.. paid.Prototypes.Research.Where(node => node.Unlocked).Select(node => node.Id), "L02", "L09", "K05"]);
        paid.ResearchQueue = ["L10"];
        paid.CurrentResearchData = 321;
        paid.StoredResearchData = 27;
        paid.World.Inventory = new() { Hand = new() { ItemId = ItemManager.CopperOreId, Count = 2 },
            Slots = [null, null, null, null, null, null, null, new() { ItemId = ItemManager.IronOreId, Count = 9 }] };
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(paid, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out world) && world!.Money == paid.World.Money && world.Inventory.SlotCount == 8 &&
            world.Inventory.Hand is { Count: 2, Item.Id: ItemManager.CopperOreId } && world.Inventory.Slot(7) is { Count: 9, Item.Id: ItemManager.IronOreId } &&
            research.CurrentProject?.Id == "L10" && research.CurrentData == 321 && research.StoredData == 27 &&
            ResearchManager.GetNode("L09").RequiredData == 800 && Unlocked("P04") && Unlocked("P06"),
            "Backpack v14 lost purchased capacity, queue, stock, prototype customization or legacy engine prerequisites");

        var combined = PreIrisDocument(saves, 13, withBackpack: true);
        SetCompleted(combined.Prototypes!, [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04", "L02", "L09"]);
        combined.ResearchQueue = ["K05"];
        combined.CurrentResearchData = 623;
        combined.World.Inventory = new() { Slots = [null, null, null, null, new() { ItemId = ItemManager.IronOreId, Count = 6 }] };
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(combined, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out world) && world!.Inventory.Slot(4) is { Count: 6, Item.Id: ItemManager.IronOreId } &&
            world.Inventory.SlotCount == 8 && ResearchManager.GetNode("L09").Prerequisites.Count(id => id == "L02") == 1 &&
            Unlocked("P06") && research.CurrentProject?.Id == "K05" && research.CurrentData == 123 &&
            MachineManager.Instance.IsUnlocked(BuildingKind.CopperSource, 2), "Combined v13 duplicated backpack research or skipped the iris/crate cutover");
    }

    private static void MigratePreExpansionResearch(SaveManager saves)
    {
        var old = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        var nodes = old.Prototypes!.Research;
        string[] expansion = ["T01", "T02", "T03", "T04"];
        var custom = nodes.Single(node => node.Id == "P03");
        custom.Column = 12;
        custom.Description = "Saved industry layout";
        nodes.Single(node => node.Id == "K04").Unlocked = false;
        nodes.Single(node => node.Id == "M18").Unlocked = false;
        old.ResearchQueue = ["M18"];
        old.CurrentResearchData = 25;
        string path = saves.GetSlotFilePath(2);
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions);
        File.WriteAllBytes(path, original);
        var research = ResearchManager.Instance;
        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out var migrated) &&
            migrated!.PurchasedPlotCount == 0 && migrated.At(new(6, 6))?.Kind == BuildingKind.Furnace &&
            !migrated.CanPlace(BuildingKind.Belt, Vector2I.Zero, 0), "A v12 factory did not migrate into its central plot");
        Require(ResearchManager.GetNode("P03").Column == 12 && ResearchManager.GetNode("P03").Description == custom.Description &&
            research.CurrentProject?.Id == "M18" && research.CurrentData == 25 && research.UnlockedLandPairs == 0,
            "Adding expansion studies changed a saved layout, queue or unlock");
        Require(expansion.Select(ResearchManager.GetNode).All(node => !research.IsUnlocked(node)) && research.TryEnqueue("T01"),
            "A migrated slot cannot begin the new research chain");
        research.ApplyData(ResearchManager.GetNode("M18").RequiredData - 25 + ResearchManager.GetNode("T01").RequiredData);
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(original) && saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) &&
            research.UnlockedLandPairs == 1 && research.TryEnqueue("T02"), "Expansion progress did not survive the next save");

        research.ApplyData(123);
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) && research.CurrentData == 123 &&
            research.CurrentProject?.Id == "T02", "Could not restore in-progress expansion research");
        var industrial = PreEngineDocument(saves, SaveManager.PreCrateVariantsSaveVersion, withPlots: true);
        industrial.ResearchQueue = ["T02"];
        industrial.CurrentResearchData = 123;
        industrial.World.Money = (Credits)long.MaxValue + 456;
        industrial.Prototypes!.Research.Single(node => node.Id == "T01").Unlocked = true;
        industrial.Prototypes.Research.Single(node => node.Id == "P03").Column = 12;
        industrial.World.PurchasedPlots = 128;
        for (int i = 0; i < expansion.Length; i++)
        {
            var study = industrial.Prototypes!.Research.Single(node => node.Id == expansion[i]);
            study.Description = "开放初始厂区指定方向的两块土地。";
            study.Category = ResearchCategory.Industry;
            study.Column = 13 + i; // P03 already occupies industrial column 12 in this slot.
        }
        industrial.Prototypes.Research.Single(node => node.Id == "T01").Category = ResearchCategory.Trade;
        industrial.Prototypes.Research.Single(node => node.Id == "T01").Column = 12;
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(industrial, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var upgraded) && expansion.Select(ResearchManager.GetNode).All(node =>
                node.Category == ResearchCategory.Trade && node.Description.Contains("购买机会")) &&
            research.UnlockedLandPairs == 1 && research.CurrentProject?.Id == "T02" && research.CurrentData == 123 &&
            upgraded!.OwnsPlot(7) && upgraded.AvailablePlotPurchases == 1 && upgraded.CanPurchasePlot(3) &&
            upgraded.Money == industrial.World.Money && ResearchManager.GetNode("L05").Column == 12 &&
            ResearchManager.GetNode("P03").Column == 12 && MachineManager.Instance.IsUnlocked(BuildingKind.Uploader),
            "Loading a plot-branch v13 lost expansion, custom layout, exact funds or the engine upgrade");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out upgraded) && upgraded!.OwnsPlot(7) &&
            upgraded.Money == industrial.World.Money && research.CurrentData == 123, "Resaving repeated the v13 migration");
    }

    private static void MigrateMainlineFloor(SaveManager saves)
    {
        var old = saves.ReadSaveDocument(1)!;
        old.Version = SaveManager.PrePlotSaveVersion;
        RemovePlots(old);
        RemoveBackpack(old);
        old.World.UploadedEnginesLv2 = 2;
        var buyer = old.Prototypes!.Research.Single(node => node.Id == "L05");
        buyer.Column = 13; // Custom position in a mainline slot; T01 must not displace it.
        old.ResearchQueue = ["L05"];
        old.CurrentResearchData = 987;
        old.StoredResearchData = 456;
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && world!.At(new(6, 6))?.Kind == BuildingKind.Furnace &&
            world.PurchasedPlotCount == 0 && world.EngineUsage == 2 && world.Inventory.BagEngines.Total == 0 && research.UnlockedLandPairs == 0 &&
            ResearchManager.GetNode("L05").Column == 13 && ResearchManager.GetNode("T01").Column > 13 &&
            research.CurrentProject?.Id == "L05" && research.CurrentData == 987 && research.StoredData == 456,
            "A mainline v15 slot lost its floor, engines, custom layout or iris-era research progress");
    }

    private static void MigratePreCrateVariantsSave(SaveManager saves)
    {
        var old = PreIrisDocument(saves, SaveManager.PreCrateVariantsSaveVersion);
        var prototypes = old.Prototypes!;
        var buyer = prototypes.Research.Single(node => node.Id == "L05");
        buyer.RequiredData = 1800;
        buyer.Unlocked = false;
        prototypes.Machines.Single(m => m.Kind == BuildingKind.Buyer).Unlocked = false;
        old.ResearchQueue = ["L05"];
        old.CurrentResearchData = 987;
        old.World.Buildings.Add(new() { Kind = BuildingKind.CopperSource, CellX = 0, CellY = 0, RemainingStock = 7 });
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));

        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out var world) && world!.Money == old.World.Money &&
            world.At(new(5, 5))?.RemainingStock == 7 && !MachineManager.Instance.IsUnlocked(BuildingKind.GoldSource, 2),
            "Crate migration rejected a v13 slot, changed its stock, or granted a locked ore");
        var bulk = MachineManager.Instance.Create(BuildingKind.CopperSource, 2);
        Require(!bulk.Locked && bulk.PlacementPrice == 23_000, "Bulk crates ignored the saved ore unlock or unit price");
        var research = ResearchManager.Instance;
        var project = research.CurrentProject;
        Require(project is { Id: "L05", RequiredData: 1800 } && project.Prerequisites.SequenceEqual(new[] { "K03" }) &&
            research.CurrentData == 987, "Moving L05 discarded the saved cost or in-flight research");
        research.ApplyData(813);
        Require(MachineManager.Instance.IsUnlocked(BuildingKind.Buyer), "Migrated research did not unlock the procurement station");
    }

    private static void MigrateMainWithoutBackpack(SaveManager saves)
    {
        var old = saves.ReadSaveDocument(1)!;
        old.Version = 15;
        RemoveBackpack(old);
        RemovePlots(old);
        var saved = old.Prototypes!;
        SetCompleted(saved, [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04", "M19", "P06"]);
        var housing = saved.Recipes.Single(recipe => recipe.Id == "box_housing");
        housing.Inputs.Single().Amount = 2; // Valid v15 customization; this isn't a pre-iris recipe.
        saved.Machines.Single(machine => machine.Kind == BuildingKind.CopperSource && machine.Variant == 2).Unlocked = false;
        old.ResearchQueue = ["K05"];
        old.CurrentResearchData = 623;
        old.StoredResearchData = 18;
        old.World.UploadedEnginesLv1 = 3;
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));

        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.SlotCount == 0 && world.Money == old.World.Money &&
            world.EngineUsage == 3 && world.Inventory.BagEngines.Total == 0 && new[] { "L02", "L09", "L10" }.All(id => !Unlocked(id)) &&
            ResearchManager.GetNode("L09").Prerequisites.Count(id => id == "L02") == 1 &&
            research.CurrentProject?.Id == "K05" && research.CurrentData == 623 && research.StoredData == 18 &&
            RecipeManager.Instance.GetInfo("box_housing").Inputs.Single().Amount == 2 && !MachineManager.Instance.IsUnlocked(BuildingKind.CopperSource, 2),
            "Main v15 failed to add a locked backpack or replayed an already applied engine/iris/crate migration");
        Require(saves.SaveCurrentGame() && !File.ReadAllText(saves.GetSlotFilePath(2)).Contains("uploadedEngines", StringComparison.OrdinalIgnoreCase) &&
            saves.TryLoadGame(2, out world) && world!.EngineUsage == 3 && world.Inventory.BagEngines.Total == 0,
            "Resaving a locked backpack lost its unclaimed legacy engines");
        research.ImportUnlocks(["L02"]);
        world!.AdvanceTicks(1);
        Require(world.Inventory.BagEngines == new EngineStock(3, 0) && world.EngineUsage == 3,
            "Unlocking the backpack did not recover the legacy engines exactly once");
    }

    private static void MigrateOverlappingV16(SaveManager saves)
    {
        var research = ResearchManager.Instance;
        string path = saves.GetSlotFilePath(2);
        var plots = saves.ReadSaveDocument(1)!;
        plots.Version = 16;
        RemoveBackpack(plots);
        var saved = plots.Prototypes!;
        saved.Research.Single(node => node.Id == "T01").Unlocked = true;
        var study = saved.Research.Single(node => node.Id == "T02");
        study.Description = "Saved plot notes";
        study.RequiredData = 1625;
        saved.Research.Single(node => node.Id == "L04").Column = 12; // Occupies the new backpack expansion's default cell.
        plots.ResearchQueue = ["T02"];
        plots.CurrentResearchData = 319;
        plots.StoredResearchData = 41;
        plots.World.Money = (Credits)long.MaxValue + 123;
        plots.World.Earned = plots.World.Money + 456;
        plots.World.PurchasedPlots = 128;
        plots.World.Buildings.Add(new() { Kind = BuildingKind.CopperSource, CellX = 1, CellY = 1, RemainingStock = 7 });
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(plots, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var world) && world!.PurchasedPlotCount == 1 && world.OwnsPlot(7) &&
            world.At(new(1, 1))?.RemainingStock == 7 && world.At(new(6, 6))?.Kind == BuildingKind.Furnace &&
            world.Money == plots.World.Money && world.Earned == plots.World.Earned && world.Inventory.SlotCount == 0 &&
            ResearchManager.GetNode("L04").Column == 12 && ResearchManager.GetNode("L09").Column != 12 &&
            research.UnlockedLandPairs == 1 && research.CurrentProject is { Id: "T02", Description: "Saved plot notes", RequiredData: 1625 } &&
            research.CurrentData == 319 && research.StoredData == 41, "Plot v16 changed its floor, exact credits, custom layout or plot research");

        var backpack = saves.ReadSaveDocument(1)!;
        backpack.Version = 16;
        RemovePlots(backpack);
        backpack.Prototypes!.Research.Single(node => node.Id == "L02").Unlocked = true;
        backpack.World.Inventory = new() { Slots = [new() { ItemId = ItemManager.IronOreId, Count = 5 }] };
        backpack.World.UploadedEnginesLv1 = 2;
        backpack.ResearchQueue = ["L09"];
        backpack.CurrentResearchData = 271;
        backpack.StoredResearchData = 33;
        // The backpack lineage wrote JSON numbers, not the exact decimal strings of the plot lineage.
        var json = JsonSerializer.SerializeToNode(backpack, SaveManager.JsonOptions)!;
        json["world"]!["money"] = 1250;
        json["world"]!["earned"] = 827;
        File.WriteAllText(path, json.ToJsonString());
        Require(saves.TryLoadGame(2, out world) && world!.HasLandPlots && world.PurchasedPlotCount == 0 &&
            world.At(new(6, 6))?.Kind == BuildingKind.Furnace && world.Money == 1250 && world.Earned == 827 &&
            world.Inventory.BagEngines.Level1 == 2 && world.Inventory.SlotCount == 4 && world.Inventory.Slot(0) is { Count: 5, Item.Id: ItemManager.IronOreId } &&
            research.UnlockedLandPairs == 0 && research.CurrentProject?.Id == "L09" && research.CurrentData == 271 && research.StoredData == 33 &&
            saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && saves.TryLoadGame(2, out world) &&
            world!.At(new(6, 6))?.Kind == BuildingKind.Furnace && world.Inventory.Slot(0).Count == 5 &&
            world.Inventory.BagEngines == new EngineStock(2, 0) && research.TryEnqueue("T01"),
            "Backpack v16 lost inventory, engines, numeric credits or queue; or its floor was recentered twice");
    }

    private static void MigrateCopperWire(SaveManager saves, int version)
    {
        var document = saves.ReadSaveDocument(3)!;
        document.Version = version;
        var saved = document.Prototypes!;
        SetCompleted(saved, ["L02", "P02"]);
        document.UnlockedResearch = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToList();
        if (version == 18)
        {
            foreach (string id in new[] { "iron_plate", "copper_foil" })
                saved.Recipes.Single(recipe => recipe.Id == id).Outputs.Single().Amount = 2;
            saved.Recipes.Single(recipe => recipe.Id == "copper_foil").DurationTicks = 30;
            saved.Machines.Single(machine => machine.Kind == BuildingKind.Processor).OutputStackLimit = 2;
        }
        else
        {
            saved.Items.Single(item => item.Id == "copper_wire").Name = "铜板";
            saved.Recipes.Single(recipe => recipe.Id == "copper_wire").Outputs.Single().Amount = 1;
        }
        document.World.Inventory = new() { Slots = [new() { ItemId = "copper_wire", Count = 7 }] };
        document.World.Buildings.Add(new() { Kind = BuildingKind.Processor, CellX = 8, CellY = 6, SelectedRecipeId = "copper_wire" });
        string legacy = JsonSerializer.Serialize(document, SaveManager.JsonOptions);
        if (version == 19) legacy = legacy.Replace("copper_wire", "copper_plate", StringComparison.Ordinal);
        File.WriteAllText(saves.GetSlotFilePath(2), legacy);

        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.Slot(0) is { Count: 7, Item.Id: "copper_wire" } &&
            world.At(new(8, 6))?.SelectedRecipeId == "copper_wire", $"Loading v{version} lost inventory or the selected processor recipe");
        foreach (var (id, ingot, amount, ticks) in new[] { ("iron_plate", "iron_ingot", 1, 20), ("copper_wire", "copper_ingot", 2, 20), ("copper_foil", "copper_ingot", 4, 120) })
        {
            var recipe = RecipeManager.Instance.GetInfo(id);
            Require(recipe.Inputs.Single().ResourceId == ingot && recipe.Inputs.Single().Amount == 1 &&
                recipe.Outputs.Single().ResourceId == id && recipe.Outputs.Single().Amount == amount && recipe.DurationTicks == ticks,
                $"Loading v{version} did not restore the standard {id} batch");
        }
        Require(world!.At(new(8, 6))!.Definition.OutputStackLimit == 4 && ItemManager.Instance.GetInfo("copper_wire") is { Name: "铜线", Value: 6 } &&
            saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == 20 && !File.ReadAllText(saves.GetSlotFilePath(2)).Contains("copper_plate", StringComparison.Ordinal),
            "Migrated save kept the wrong processor capacity, wire name, sale price, version or plate IDs");
    }

    private static void MigrateLegacyResearch(SaveManager saves)
    {
        var old = LegacyResearchDocument(saves, ["f0", "f1", "f2", "f3", "r1"]);
        old.ResearchQueue = ["r2", "r_b2"];
        old.CurrentResearchData = 987;
        const string crystal = "refined_singularity_crystal";
        old.World.Buildings.Add(new()
        {
            Kind = BuildingKind.Processor, CellX = 0, CellY = 4, SelectedRecipeId = "singularity_wafer",
            Processing = new()
            {
                Inputs = [new() { ItemId = ItemManager.SingularityOreId, SlotIndex = 0, Count = 2 }],
                Jobs = [new() { RecipeId = "singularity_wafer", ItemId = ItemManager.SingularityOreId, ElapsedTicks = 7, DurationTicks = 40 }]
            }
        });
        string path = saves.GetSlotFilePath(2);
        byte[] legacy = JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions);
        File.WriteAllBytes(path, legacy);

        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var loaded) && loaded!.Money == old.World.Money &&
            ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 23 &&
            research.GetResearchValue("gravity_wave_transceiver") == 42,
            "Migration did not preserve world funds and saved prototype values");
        Require(research.IsUnlocked(ResearchManager.GetNode("K04")) && research.IsUnlocked(ResearchManager.GetNode("K05")) &&
            research.IsUnlocked(ResearchManager.GetNode("P06")) &&
            research.Queue.SequenceEqual(new[] { "M28", "M26", "P05", "K06", "L05" }) && research.CurrentData == 987 && research.StoredData == 0,
            "Migration lost legacy box technology, queue order or in-progress research");
        Require(ItemManager.Instance.IsUnlocked(crystal) && RecipeManager.Instance.GetInfo("singularity_wafer").Inputs
            .Any(input => input.ResourceId == crystal), "Migration did not add the refined crystal or update wafer manufacturing");
        Require(loaded!.At(new(5, 9)) is { IsProducing: true, ProcessingElapsedTicks: 7, InputCount: 2 } wafer &&
            wafer.GetInputSlot(0).Item?.Id == crystal, "Wafer cutover discarded the old processor's active job or stock");
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(legacy) && saves.SaveCurrentGame() &&
            saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && research.UnlockedLandPairs == 0 && research.TryEnqueue("T01"),
            "Migration rewrote the source before saving or did not preserve access to expansion research");
    }

    private static void MigratePreEngineSave(SaveManager saves)
    {
        var old = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        var prototypes = old.Prototypes!;
        foreach (string id in new[] { "K04", "K05", "K06" }) prototypes.Research.Single(n => n.Id == id).Unlocked = true;
        old.ResearchQueue = [];
        old.World = new FactoryWorldSaveData { Money = 200, Buildings = [new() { Kind = BuildingKind.BoxLv2 }] };
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));

        Require(saves.TryLoadGame(2, out var world) && world!.At(new(5, 5))?.Kind == BuildingKind.BoxLv2 &&
            world.Money == 200 && world.Inventory.BagEngines.Total == 0 && world.RemovalRefund(world.At(new(5, 5))!) == 0,
            "Loading a pre-engine world charged or refunded its existing box shell");
        var research = ResearchManager.Instance;
        Require(research.IsUnlocked(ResearchManager.GetNode("P04")) && research.IsUnlocked(ResearchManager.GetNode("P05")) &&
            !research.IsUnlocked(ResearchManager.GetNode("K07")) && MachineManager.Instance.IsUnlocked(BuildingKind.Uploader) &&
            MachineManager.Instance.GetInfo(BuildingKind.Assembler).CanSelectRecipe(RecipeManager.Instance.Create("folding_engine_mk2")),
            "The existing box tier did not receive its engine technology and manufacturing path");

        var pending = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        SetCompleted(pending.Prototypes!, ResearchSystem.StationTechnologies.Select(id => id == "M25" ? "K02" : id).ToArray());
        pending.ResearchQueue = ["K04"];
        pending.CurrentResearchData = 987;
        ApplyMigration(pending);
        Require(pending.ResearchQueue!.SequenceEqual(new[] { "P04", "K04" }) && pending.CurrentResearchData == 237 && Unlocked("M18") && !Unlocked("K04"),
            "A pre-engine box project did not fund its new prerequisites in order");
    }

    private static void MigrateIrisCutover(SaveManager saves)
    {
        foreach (int version in new[] { SaveManager.PreCrateVariantsSaveVersion, SaveManager.PreIrisSaveVersion })
        {
            var old = PreIrisDocument(saves, version);
            var prototypes = old.Prototypes!;
            SetCompleted(prototypes, [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04", "M20", "M22", "M28"]);
            old.ResearchQueue = ["K05", "K05", "L05"];
            old.CurrentResearchData = 623;
            old.StoredResearchData = 77;
            var customNode = prototypes.Research.Single(node => node.Id == "M12");
            customNode.Description = "Saved industrial notes";
            customNode.RequiredFunds = 300;
            prototypes.Research.Single(node => node.Id == "L05").RequiredData = 1800;
            prototypes.Items.Single(item => item.Id == ItemManager.CopperIngotId).Unlocked = false;
            prototypes.Recipes.Single(recipe => recipe.Id == RecipeManager.CopperSmeltingId).Unlocked = false;
            prototypes.Recipes.Single(recipe => recipe.Id == RecipeManager.CopperSmeltingId).DurationTicks = 75;
            prototypes.Machines.Single(machine => machine.Kind == BuildingKind.Packer).Price = 47;
            old.World = new()
            {
                Money = 211, UploadedEnginesLv1 = 1, WorldTick = 9,
                Buildings =
                [
                    new() { Kind = BuildingKind.ResearchLab, CellX = 3, CellY = 4 },
                    new()
                    {
                        Kind = BuildingKind.Furnace, CellX = 2, CellY = 0, SelectedRecipeId = RecipeManager.CopperSmeltingId,
                        Processing = new()
                        {
                            Inputs = [new() { ItemId = ItemManager.CopperOreId, Count = 1, SlotIndex = 0 }],
                            Jobs = [new() { RecipeId = RecipeManager.CopperSmeltingId, ItemId = ItemManager.CopperOreId, ElapsedTicks = 9, DurationTicks = 75 }]
                        }
                    },
                    new()
                    {
                        Kind = BuildingKind.Packer,
                        Processing = new()
                        {
                            Inputs = [new() { ItemId = ItemManager.CopperOreId, Count = 100, SlotIndex = 0 }],
                            Jobs = [new() { RecipeId = "pack", ItemId = ItemManager.CopperOreId, ElapsedTicks = 9, DurationTicks = 40 }]
                        }
                    }
                ]
            };
            string path = saves.GetSlotFilePath(2);
            byte[] source = JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions);
            File.WriteAllBytes(path, source);
            Require(saves.TryLoadGame(2, out var world) && !saves.GetSlotSummary(2).IsIncompatible, $"Could not migrate v{version}");
            var research = ResearchManager.Instance;
            Require(research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentData == 123 && research.StoredData == 77 &&
                Unlocked("M19") && Unlocked("P06") && !Unlocked("K05") && Unlocked("M20") && Unlocked("M22"),
                "Iris split lost queue progress or existing early gold access");
            Require(ItemManager.Instance.IsUnlocked("folding_iris") && RecipeManager.Instance.IsUnlocked("folding_engine_iris") &&
                !ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) && !RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId) &&
                research.GetResearchValue("gravity_wave_transceiver") == 42 &&
                ResearchManager.GetNode("M12") is { Description: "Saved industrial notes", RequiredFunds: 300 } &&
                ResearchManager.GetNode("L05").RequiredData == 1800,
                "Iris migration overwrote unrelated saved research, metadata or unlock customizations");
            Require(world!.Money == 211 && world.EngineUsage == 1 && world.Inventory.BagEngines.Total == 0 &&
                world.At(new(7, 5)) is { IsProducing: true, ProcessingElapsedTicks: 9, ProcessingDurationTicks: 75 } &&
                world.At(new(5, 5)) is { IsProducing: true, ProcessingElapsedTicks: 9, InputCount: 100 } &&
                MachineManager.Instance.Create(BuildingKind.Packer).Price == 47 &&
                RecipeManager.Instance.GetInfo("box_housing").Inputs.Single().Amount == 1,
                "Migration changed existing machine work, deployment balance or inactive housing quantity");
            Require(MachineManager.Instance.GetInfo(BuildingKind.Assembler).CanSelectRecipe(RecipeManager.Instance.Create("folding_engine_iris")) &&
                MachineManager.Instance.GetInfo(BuildingKind.Warehouse).AcceptedItemIds.Contains("folding_iris") &&
                MachineManager.Instance.GetInfo(BuildingKind.Uploader).Accepts(ItemManager.Instance.Create("folding_iris")),
                "Migration did not integrate the iris manufacturing and transport models");
            Require(!research.TryEnqueue("P05") && ItemManager.Instance.IsUnlocked("gold_ingot") &&
                MachineManager.Instance.IsUnlocked(BuildingKind.GoldSource, 2), "Early gold access lost its unlocks or bypassed the P05 gate");
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(source), "Loading the cutover rewrote the source save");
            Require(saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && saves.TryLoadGame(2, out world) &&
                research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentData == 123 && world!.EngineUsage == 1 && world.Inventory.BagEngines.Total == 0,
                "Resaving repeated the iris split or retrocharged the installed packer");
            world!.AdvanceTicks(31);
            Require(world.At(new(5, 5))!.DisplayOutput()?.PackingLevel == 1 && world.EngineUsage == 1 && world.Inventory.BagEngines.Total == 0 && world.Money == 211,
                "Restored legacy packer lost its in-flight work or consumed an engine at runtime");
        }

        var pending = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        SetCompleted(pending.Prototypes!, [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04"]);
        pending.ResearchQueue = ["K05", "K05", "L05"];
        pending.CurrentResearchData = 123;
        ApplyMigration(pending);
        Require(pending.ResearchQueue!.SequenceEqual(new[] { "P06", "K05", "L05" }) && pending.CurrentResearchData == 123 &&
            pending.Prototypes!.Research.Single(node => node.Id == "M19").Unlocked,
            "Pending K05 did not split into iris assembly before packing");

        var completed = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        SetCompleted(completed.Prototypes!, [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04", "K05", "M20", "M22", "M28", "P05", "K06"]);
        completed.ResearchQueue = ["K05", "L05"];
        completed.CurrentResearchData = 333;
        completed.StoredResearchData = 12;
        ApplyMigration(completed);
        Require(completed.Prototypes!.Research.Where(node => node.Id is "M19" or "P06" or "M26").All(node => node.Unlocked) &&
            completed.Prototypes.Items.Single(item => item.Id == "folding_iris").Unlocked &&
            completed.ResearchQueue!.SequenceEqual(new[] { "L05" }) && completed.CurrentResearchData == 0 && completed.StoredResearchData == 345 &&
            !completed.Prototypes.Research.Single(node => node.Id == "K07").Unlocked,
            "Completed K05/P05 did not retain their split technologies or bank completed-head progress");

        var array = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        SetCompleted(array.Prototypes!, [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04", "K05", "M20", "M22", "M28"]);
        array.ResearchQueue = ["P05", "K06"];
        array.CurrentResearchData = 987;
        ApplyMigration(array);
        Require(array.Prototypes!.Research.Single(node => node.Id == "M26").Unlocked &&
            array.ResearchQueue!.SequenceEqual(new[] { "P05", "K06" }) && array.CurrentResearchData == 237,
            "Pending P05 did not fund its independent diamond research before array tuning");

        foreach (string head in new[] { "M19", "M20", "P05" })
        {
            var early = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
            string[] unlocked = head == "P05" ? [.. ResearchSystem.StationTechnologies, "M18", "P04", "K04", "M20", "M22", "M28"] : ResearchSystem.StationTechnologies;
            SetCompleted(early.Prototypes!, unlocked);
            early.ResearchQueue = [head, "L05"];
            early.CurrentResearchData = 311;
            ApplyMigration(early);
            Require(early.ResearchQueue!.SequenceEqual(new[] { "L05" }) && early.CurrentResearchData == 0 && early.StoredResearchData == 311 &&
                !early.Prototypes!.Research.Single(node => node.Id == "K05").Unlocked,
                $"Early {head} spent data on an unrelated project or granted a milestone");
        }

        var activeHousing = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        activeHousing.World = new()
        {
            Money = 200,
            Buildings = [new()
            {
                Kind = BuildingKind.Processor, SelectedRecipeId = "box_housing",
                Processing = new()
                {
                    Inputs = [new() { ItemId = "singularity_plate", Count = 12, SlotIndex = 0 }],
                    Jobs = [new() { RecipeId = "box_housing", ItemId = "singularity_plate", ElapsedTicks = 9, DurationTicks = 40 }]
                }
            }]
        };
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(activeHousing, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var housingWorld) && housingWorld!.At(new(5, 5)) is { IsProducing: true, InputCount: 12 } &&
            RecipeManager.Instance.GetInfo("box_housing").Inputs.Single().Amount == 2,
            "Housing cutover invalidated an active job's committed ingredients or full input stack");
        housingWorld!.AdvanceTicks(31);
        Require(housingWorld.At(new(5, 5)) is { InputCount: 10, OutputCount: 1 }, "Restored housing job consumed the wrong saved quantity");

        var customHousing = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        customHousing.Prototypes!.Recipes.Single(recipe => recipe.Id == "box_housing").Inputs.Single().Amount = 3;
        ApplyMigration(customHousing);
        Require(customHousing.Prototypes.Recipes.Single(recipe => recipe.Id == "box_housing").Inputs.Single().Amount == 3,
            "Housing cutover replaced a custom recipe quantity");
    }

    private static void MigrateLegacyResearchEdges(SaveManager saves)
    {
        var shell = LegacyResearchDocument(saves, ["f0", "f2"]);
        ApplyMigration(shell);
        Require(shell.Prototypes!.Research.Single(node => node.Id == "M18").Unlocked && shell.Prototypes.Research.Single(node => node.Id == "M19").Unlocked &&
            !shell.Prototypes.Research.Single(node => node.Id == "K03").Unlocked && !shell.Prototypes.Research.Single(node => node.Id == "K04").Unlocked &&
            shell.Prototypes.Items.Single(item => item.Id == "copper_heat_sink").Unlocked,
            "Legacy f2 lost its material processes or received unearned station/box milestones");

        var gold = LegacyResearchDocument(saves, ["f3"]);
        ApplyMigration(gold);
        Require(gold.Prototypes!.Research.Single(node => node.Id == "M20").Unlocked && gold.Prototypes.Research.Single(node => node.Id == "M22").Unlocked &&
            !gold.Prototypes.Research.Single(node => node.Id == "K05").Unlocked,
            "Legacy f3 received packing while preserving its early gold line");

        var completed = LegacyResearchDocument(saves, ["f0", "f1", "f2", "f3", "r1", "r2"]);
        completed.ResearchQueue = ["r2", "r_b1"];
        completed.CurrentResearchData = 321;
        completed.StoredResearchData = 9;
        ApplyMigration(completed);
        Require(completed.Prototypes!.Research.Where(node => node.Id is "P06" or "M26" or "P05" or "K06").All(node => node.Unlocked) &&
            completed.Prototypes.Items.Where(item => item.Id is "industrial_diamond" or "basic_control_board" or "folding_engine_mk2").All(item => item.Unlocked) &&
            completed.ResearchQueue!.SequenceEqual(new[] { "L04" }) && completed.CurrentResearchData == 0 && completed.StoredResearchData == 330 &&
            !completed.Prototypes.Research.Single(node => node.Id == "K07").Unlocked,
            "Legacy r2 lost advanced manufacturing, head overflow or the unpaid finale");

        var packer = LegacyResearchDocument(saves, ["f0", "f1", "f2", "f3", "r1"]);
        packer.ResearchQueue = ["r_b2", "r_b2", "r_b1"];
        packer.CurrentResearchData = 1750;
        ApplyMigration(packer);
        Require(packer.Prototypes!.Research.Single(node => node.Id == "P06").Unlocked && !packer.Prototypes.Research.Single(node => node.Id == "K05").Unlocked &&
            packer.ResearchQueue!.SequenceEqual(new[] { "K05", "L05", "L04" }) && packer.CurrentResearchData == 1250,
            "Legacy packing queue did not split in order or applied duplicate progress");
    }

    private static void MigrateEngineUploader(SaveManager saves)
    {
        var old = saves.ReadSaveDocument(1)!;
        old.Version = 17;
        var catalog = old.Prototypes!;
        var machine = catalog.Machines.Single(m => m.Kind == BuildingKind.Uploader);
        string[] engines = [FoldingEngines.Level1Id, FoldingEngines.Level2Id];
        string[] recipes = engines.Select(id => "upload:" + id).ToArray();
        catalog.Recipes.RemoveAll(recipe => recipe.Id == "upload");
        foreach (var node in catalog.Research) node.Recipes.Remove("upload");
        for (int i = 0; i < engines.Length; i++)
        {
            catalog.Recipes.Add(new() { Id = recipes[i], Inputs = [new() { ResourceId = engines[i], Amount = 1 }] });
            catalog.Research.Single(node => node.Id == (i == 0 ? "P04" : "P05")).Recipes.Add(recipes[i]);
        }
        machine.InputBufferSlots = [.. engines];
        machine.RecipeIds = [.. recipes];
        machine.Price = 73;
        SetCompleted(catalog, [.. ResearchSystem.AllMachineTechnologies, "L02"]);
        old.ResearchQueue = [];
        old.CurrentResearchData = 0;
        old.World = new() { Money = 123, Buildings = [new() { Kind = BuildingKind.Uploader, Processing = new()
        {
            Inputs = [new() { ItemId = engines[0], SlotIndex = 0, Count = 2 }, new() { ItemId = engines[1], SlotIndex = 1, Count = 1 }],
            Jobs = [new() { RecipeId = recipes[1], ItemId = engines[1], DurationTicks = 0 }],
        } }] };
        string path = saves.GetSlotFilePath(2);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var world), "Could not migrate a v17 uploader with a blocked job");
        var uploader = world!.At(Vector2I.Zero)!;
        world.AdvanceTicks(4);
        Require(uploader.Machine!.UploadTargetSlot == null && uploader.InputCount == 3 && world.EngineUsage == 3 &&
            world.Inventory.BagEngines.Total == 0 && MachineManager.Instance.Create(BuildingKind.Uploader).Price == 73 &&
            RecipeManager.Instance.IsUnlocked("upload") && recipes.All(id => !RecipeManager.Instance.TryGetInfo(id, out _)),
            "Migrating an engine-only uploader lost cargo, chose a target or reset unrelated pricing");
        uploader.Machine.UploadTargetSlot = 1;
        world.AdvanceTicks(5);
        Require(world.Inventory.Slot(1).Count + uploader.InputCount == 3 && world.Inventory.Slot(1).Count > 0,
            "Migrated uploader could not settle its retained inputs");
        uploader.Machine.UploadTargetSlot = 2;
        world.AdvanceTicks(5);
        Require(uploader.InputCount == 0 && world.Inventory.BagEngines == new EngineStock(2, 1) && world.EngineUsage == 3 && world.Money == 123,
            "Retargeting the migrated uploader changed the retained engine levels or counts");
    }

    private static void RemoveBackpack(GameSaveDocument document)
    {
        var nodes = document.Prototypes!.Research;
        nodes.RemoveAll(node => node.Id is "L02" or "L09" or "L10");
        nodes.Single(node => node.Id == "L01").Name = "基础运输";
        document.World.Inventory = null;
    }

    private static GameSaveDocument LegacyResearchDocument(SaveManager saves, string[] completed)
    {
        var document = PreEngineDocument(saves, SaveManager.LegacyResearchSaveVersion);
        var saved = document.Prototypes!;
        string[] ids = ["f0", "f1", "f2", "f3", "r1", "r2", "r_b1", "r_b2", "r_b3", "r_b4"];
        saved.Research = ids.Select(id => new ResearchPrototypeSnapshot { Id = id, Unlocked = completed.Contains(id) }).ToList();
        document.UnlockedResearch = [.. completed];
        const string crystal = "refined_singularity_crystal";
        var wafer = saved.Recipes.Single(recipe => recipe.Id == "singularity_wafer");
        wafer.Inputs.Single().ResourceId = ItemManager.SingularityOreId;
        wafer.Outputs.Single().Amount = 1;
        RemoveContent(document, [crystal], [crystal, RecipeManager.SaleId(crystal)]);
        return document;
    }

    private static GameSaveDocument PreEngineDocument(SaveManager saves, int version, bool withBackpack = false, bool withPlots = false)
    {
        // Both backpack versions branched from the same pre-engine, pre-bulk-crate catalog as v12.
        var document = PreIrisDocument(saves, SaveManager.PreEngineSaveVersion, withBackpack, withPlots);
        document.Version = version;
        var saved = document.Prototypes!;
        string[] items = ["folding_engine", "folding_engine_mk2", "industrial_diamond", "array_tuner"];
        saved.Machines.RemoveAll(machine => machine.Kind == BuildingKind.Uploader);
        RemoveContent(document, items, [.. items, "upload"]);
        saved.Recipes.Single(recipe => recipe.Id == "box_housing").Inputs = [new() { ResourceId = "iron_plate", Amount = 2 }];
        saved.Machines.Single(machine => machine.Kind == BuildingKind.BoxLv1).Price = 60;
        saved.Machines.Single(machine => machine.Kind == BuildingKind.BoxLv2).Price = 140;
        saved.Research.RemoveAll(node => node.Id is "P04" or "P05");
        var transceiver = saved.Research.Single(node => node.Id == "M25");
        transceiver.Id = "K02";
        transceiver.Category = ResearchCategory.Main;
        transceiver.Prerequisites = ["K01", "M17", "M24"];
        saved.Research.Single(node => node.Id == "K03").Prerequisites = ["K02"];
        var firstBox = saved.Research.Single(node => node.Id == "K04");
        firstBox.Prerequisites = ["K03"];
        firstBox.RequiredData = 3000;
        var secondBox = saved.Research.Single(node => node.Id == "K06");
        secondBox.Prerequisites = ["K05"];
        secondBox.RequiredData = 7500;
        saved.Research.Single(node => node.Id == "M28").Prerequisites = ["K06", "M22"];
        document.UnlockedResearch = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToList();
        return document;
    }

    private static void RemoveContent(GameSaveDocument document, string[] items, string[] recipes)
    {
        var saved = document.Prototypes!;
        saved.Items.RemoveAll(item => items.Contains(item.Id));
        saved.Recipes.RemoveAll(recipe => recipes.Contains(recipe.Id));
        foreach (string item in items) document.ResearchValues.Remove(item);
        foreach (var machine in saved.Machines)
        {
            machine.AcceptedItemIds.RemoveAll(id => items.Contains(id));
            machine.RecipeIds.RemoveAll(id => recipes.Contains(id));
        }
        foreach (var node in saved.Research)
        {
            node.Items.RemoveAll(id => items.Contains(id));
            node.Recipes.RemoveAll(id => recipes.Contains(id));
        }
    }

    private static void RemovePlots(GameSaveDocument document)
    {
        document.Prototypes!.Research.RemoveAll(node => ResearchManager.LandExpansionTechnologies.Contains(node.Id));
        var world = document.World;
        const int offset = FactoryWorld.PlotSize;
        world.Width = world.Height = offset;
        world.PurchasedPlots = null;
        foreach (var building in world.Buildings) { building.CellX -= offset; building.CellY -= offset; }
        foreach (var shipment in world.InFlightDeliveries)
        {
            shipment.SenderX -= offset; shipment.SenderY -= offset;
            shipment.ReceiverX -= offset; shipment.ReceiverY -= offset;
        }
        if (world.WaitingDocks != null)
            foreach (var dock in world.WaitingDocks) { dock.SenderX -= offset; dock.SenderY -= offset; }
    }

    private static GameSaveDocument PreIrisDocument(SaveManager saves, int version, bool withBackpack = false, bool withPlots = false)
    {
        var document = saves.ReadSaveDocument(1)!;
        document.Version = version;
        if (!withPlots) RemovePlots(document);
        document.ResearchQueue = [];
        document.CurrentResearchData = document.StoredResearchData = 0;
        var saved = document.Prototypes!;
        if (!withBackpack) RemoveBackpack(document);
        RemoveContent(document, ["folding_iris"], ["folding_iris", "folding_engine_iris"]);
        saved.Research.RemoveAll(node => node.Id is "P06" or "M26");
        if (version <= SaveManager.PreCrateVariantsSaveVersion)
        {
            saved.Machines.RemoveAll(machine => machine.Variant != 0 && !string.IsNullOrEmpty(machine.SourceItemId));
            var buyer = saved.Research.Single(node => node.Id == "L05");
            buyer.Column = 13;
            buyer.Prerequisites = ["K04", "L03"];
        }
        saved.Recipes.Single(recipe => recipe.Id == "box_housing").Inputs = [new() { ResourceId = "singularity_plate", Amount = 2 }];
        foreach (var (id, column) in new (string, int)[]
        {
            ("M19", 12), ("K05", 13), ("M20", 13), ("M22", 14), ("M28", 15), ("P05", 14), ("K06", 14), ("K07", 16)
        }) saved.Research.Single(node => node.Id == id).Column = column;
        saved.Research.Single(node => node.Id == "M19").Category = ResearchCategory.Resource;
        saved.Research.Single(node => node.Id == "M19").Prerequisites = ["K03"];
        saved.Research.Single(node => node.Id == "M20").Prerequisites = ["K03"];
        var packer = saved.Research.Single(node => node.Id == "K05");
        packer.RequiredData = 2000;
        packer.Prerequisites = ["K04"];
        var array = saved.Research.Single(node => node.Id == "P05");
        array.Prerequisites = ["K04", "M28"];
        if (!array.Items.Contains("industrial_diamond")) array.Items.Insert(0, "industrial_diamond");
        if (!array.Recipes.Contains("industrial_diamond")) array.Recipes.Insert(0, "industrial_diamond");
        return document;
    }

    private static void SetCompleted(PrototypeSnapshot saved, string[] ids)
    {
        foreach (var node in saved.Research)
        {
            node.Unlocked = node.RequiredData == 0 && node.RequiredFunds == 0 || ids.Contains(node.Id);
            if (!node.Unlocked) continue;
            foreach (var item in saved.Items.Where(item => node.Items.Contains(item.Id))) item.Unlocked = true;
            foreach (var recipe in saved.Recipes.Where(recipe => node.Recipes.Contains(recipe.Id))) recipe.Unlocked = true;
            foreach (var machine in saved.Machines.Where(machine => node.Buildings.Contains(machine.Kind) &&
                BuildingDefinition.TransportLevelFor(machine.Kind, machine.Variant) <= 1)) machine.Unlocked = true;
        }
    }

    private static void ApplyMigration(GameSaveDocument document)
    {
        PrototypeCatalog.ResetToResources();
        ResearchSaveMigration.Apply(document, PrototypeCatalog.Capture());
        PrototypeCatalog.Restore(document.Prototypes!);
    }

    private static bool Unlocked(string id) => ResearchManager.Instance.IsUnlocked(ResearchManager.GetNode(id));

    private static void RejectLegacyPrototypeSnapshots(SaveManager saves)
    {
        var gm = GameManager.Instance;
        var heldWorld = gm.ActiveWorld;
        gm.IsPaused = true;
        foreach (int version in new[] { 6, 9, 10 })
        {
            var document = saves.ReadSaveDocument(1)!;
            document.Version = version;
            document.Prototypes!.Items.Single(i => i.Id == ItemManager.CopperOreId).Value = 999;
            if (version < 10)
                document.Prototypes.Items.Single(i => i.Id == ItemManager.SingularityOreId).Id = "singularity_ore";
            string path = saves.GetSlotFilePath(2);
            File.WriteAllText(path, JsonSerializer.Serialize(document, SaveManager.JsonOptions));
            byte[] original = File.ReadAllBytes(path);
            Require(!saves.TryLoadGame(2, out var rejected) && rejected == null, $"Loaded an incompatible v{version} prototype snapshot");
            Require(ReferenceEquals(gm.ActiveWorld, heldWorld) && gm.CurrentSaveSlot == 1 && gm.IsPaused &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 23,
                $"Rejecting a v{version} snapshot changed the active session");
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(original), $"Rejecting a v{version} snapshot rewrote its slot");
        }
    }

    private static void RoundTripTransportSnapshot(SaveManager saves)
    {
        var document = saves.ReadSaveDocument(1)!;
        foreach (var machine in document.Prototypes!.Machines.Where(m => BuildingDefinition.IsTransportKind(m.Kind)))
        {
            machine.Name = $"Saved {machine.Kind} variant {machine.Variant}";
            machine.Price = 30 + machine.Variant;
            machine.Unlocked = machine.Kind != BuildingKind.Splitter && machine.Variant == 0;
        }
        File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(document, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out _), "Could not load the current transport snapshot");
        var manager = MachineManager.Instance;
        foreach (var kind in new[] { BuildingKind.Belt, BuildingKind.Splitter, BuildingKind.Crossing })
        {
            int routes = kind == BuildingKind.Crossing ? 3 : 1;
            Require(manager.VariantCount(kind) == 3 * routes, $"Snapshot lost a {kind} tier");
            for (int variant = 0; variant < 3 * routes; variant++)
            {
                int level = variant / routes + 1;
                var definition = manager.Create(kind, variant);
                Require(definition.Price == 30 + variant && definition.TransportLevel == level &&
                    manager.IsUnlocked(kind, variant) == (kind != BuildingKind.Splitter && variant == 0) &&
                    definition.Copy().Name == $"Saved {kind} variant {variant} Lv.{level}",
                    $"Snapshot or copying lost the saved prototype for {kind}:{variant}");
            }
        }
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) &&
            manager.Create(BuildingKind.Crossing, 8).Name == "Saved Crossing variant 8 Lv.3",
            "Resaving a transport prototype duplicated its level suffix");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
