using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class PrototypePersistence : Node
{
    private const string Transceiver = "gravity_wave_transceiver", LegacyStudy = "study:" + Transceiver;
    private static readonly string[] HistoricalStationTechnologies =
        ["K01", "P02", "P03", "M12", "M08", "M15", "M09", "M16", "M17", "M23", "M24", "M25", "K03"];

    public override async void _Ready()
    {
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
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
            Require(ResearchSystem.CompleteCredit("T00") && ResearchSystem.StationTechnologies.All(ResearchSystem.CompleteCredit),
                "Could not extend the floor and unlock the research station");
            var centerCell = FactoryWorld.PlotCenter(0) - Vector2I.One * 2;
            var labCell = centerCell + new Vector2I(3, 1);
            var furnaceCell = centerCell + new Vector2I(1, 1);
            ResearchSystem.BuildStation(originalWorld, labCell);
            Require(originalWorld.TryPlace(BuildingKind.Furnace, furnaceCell, 0), "Cannot create saved machine");
            Require(originalWorld.At(furnaceCell)!.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Cannot configure saved machine");
            Require(originalWorld.At(furnaceCell)!.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Cannot stage saved inventory");

            var changed = PrototypeCatalog.Capture();
            changed.Items.Single(i => i.Id == ItemManager.CopperOreId).Value = 17;
            changed.Items.Single(i => i.Id == ItemManager.CopperIngotId).Unlocked = false;
            changed.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks = 75;
            changed.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).Unlocked = false;
            changed.Machines.Single(m => m.Kind == BuildingKind.Furnace && m.Variant == 0).Price = 77;
            changed.Machines.Single(m => m.Kind == BuildingKind.Buyer && m.Variant == 0).Unlocked = true;
            PrototypeCatalog.Restore(changed);
            research.SetResearchValue("gravity_wave_transceiver", 42);
            Require(saves.SaveCurrentGame(), "Cannot save session progress");
            var savedDocument = saves.ReadSaveDocument(1)!;
            Require(savedDocument.Prototypes == null && savedDocument.ResearchValues != null &&
                savedDocument.ResearchValues[ItemManager.CopperOreId] == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).ResearchValue &&
                savedDocument.ResearchValues["gravity_wave_transceiver"] == 42,
                "Save did not separate session item research values from resource definitions");
            string json = File.ReadAllText(saves.GetSlotFilePath(1));
            Require(!json.Contains("nativeInstance") && !json.Contains("resourcePath") && !json.Contains("prototypes"),
                "Save serialized Godot object internals or prototype definitions");
            using (var parsed = JsonDocument.Parse(json))
                Require(parsed.RootElement.GetProperty("version").GetInt32() == SaveManager.CurrentSaveVersion &&
                    research.ExportUnlocks().ToHashSet().SetEquals(parsed.RootElement.GetProperty("unlockedResearch").EnumerateArray().Select(id => id.GetString()!)),
                    "New save did not store current version and research unlock IDs");

            Require(saves.TryLoadGame(1, out var loaded) && loaded != null, "Cannot load current save");
            Require(ResearchManager.Nodes.Count(node => node.Id is "L02" or "L09" or "L10") == 3, "Current resource catalog is missing backpack research");
            Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value &&
                research.GetResearchValue("gravity_wave_transceiver") == 42,
                "Load did not restore current resource definitions and saved research value");
            Require(!ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) && !RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId) &&
                MachineManager.Instance.IsUnlocked(BuildingKind.Buyer) &&
                MachineManager.Instance.Create(BuildingKind.Furnace).Price == baseline.Machines.Single(m => m.Kind == BuildingKind.Furnace).Price,
                "Current save lost independent locks or replaced the resource price");
            Require(loaded!.At(furnaceCell)!.Definition.Price == baseline.Machines.Single(m => m.Kind == BuildingKind.Furnace).Price &&
                loaded.At(furnaceCell)!.GetInputSlot(0).Item?.Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "World was reconstructed without current resource definitions");
            RequireResourceDefinitions(baseline);
            Require(research.ExportUnlocks().ToHashSet().SetEquals(savedDocument.UnlockedResearch!), "Load lost completed research");

            var v32 = saves.ReadSaveDocument(1)!;
            v32.Version = 32;
            v32.ItemUnlocks = v32.RecipeUnlocks = null;
            v32.MachineUnlocks = null;
            File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(v32, SaveManager.JsonOptions));
            Require(saves.TryLoadGame(2, out _) && MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab) &&
                !MachineManager.Instance.IsUnlocked(BuildingKind.Buyer) && research.GetResearchValue(Transceiver) == 42,
                "v32 failed to reconstruct grants from completed research or lost sample values");

            var legacy = savedDocument;
            legacy.Version = 31;
            legacy.Prototypes = changed;
            File.WriteAllText(saves.GetSlotFilePath(1), JsonSerializer.Serialize(legacy, SaveManager.JsonOptions));
            Require(saves.TryLoadGame(1, out loaded) && loaded != null &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value &&
                MachineManager.Instance.Create(BuildingKind.Furnace).Price == baseline.Machines.Single(m => m.Kind == BuildingKind.Furnace).Price &&
                MachineManager.Instance.IsUnlocked(BuildingKind.Buyer) && !ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) &&
                !RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId), "Legacy definitions overrode resources or lost independent locks");
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, true);
			Credits itemLockFunds = 0;
			loaded!.At(furnaceCell)!.Machine!.Start(ref itemLockFunds);
			Require(!loaded.At(furnaceCell)!.IsProducing, "Unlocked recipe produced a locked item");
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
            Credits funds = 0;
            loaded.At(furnaceCell)!.Machine!.Start(ref funds);
            Require(!loaded.At(furnaceCell)!.IsProducing, "Locked recipe started production");
            RequireResourceDefinitions(baseline);
            Require(research.ExportUnlocks().ToHashSet().SetEquals(savedDocument.UnlockedResearch!), "Load lost completed research");
            foreach (string id in new[] { "M08", "M09", "M15", "M16", "M17", "M18", "P04" })
            {
                Require(research.TryEnqueue(id), $"Could not queue {id} for the unlock fixture");
                ResearchSystem.FundAndAdvance(ResearchManager.GetNode(id).RequiredData);
            }
            Require(research.TryEnqueue("K04"), "Could not enqueue unlock fixture");
            ResearchSystem.FundAndAdvance(ResearchManager.GetNode("K04").RequiredData);
            Require(MachineManager.Instance.IsUnlocked(BuildingKind.BoxLv1) && !ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) &&
                !RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId), "K04 did not use its resource-defined grants");
            ItemManager.Instance.SetUnlocked(ItemManager.CopperIngotId, true);
            RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, true);
            loaded.At(furnaceCell)!.Machine!.Start(ref funds);
            Require(loaded.At(furnaceCell)!.ProcessingDurationTicks == baseline.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks,
                "New batch used the legacy recipe duration");
            Require(saves.SaveCurrentGame(), "Cannot save newly unlocked active process");
			ItemManager.Instance.SetUnlocked(ItemManager.CopperOreId, false);
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
			Require(saves.SaveCurrentGame() && saves.TryLoadGame(1, out loaded) && loaded!.At(furnaceCell)!.IsProducing,
				"A newly locked recipe or input discarded already active work on reload");
			ItemManager.Instance.SetUnlocked(ItemManager.CopperOreId, true);
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, true);

            var beforeRollback = PrototypeCatalog.Capture();
            var active = PrototypeCatalog.Capture();
            active.Research.Single(node => node.Id == "K04").Description = "Unsaved session notes";
            PrototypeCatalog.Restore(active);
            Require(research.TryEnqueue("M19"), "Could not prepare active research for rollback");
            ResearchSystem.FundAndAdvance(237);
            var heldWorld = gm.ActiveWorld;
            gm.IsPaused = true;
            var bad = saves.ReadSaveDocument(1)!;
            bad.World.Buildings[0].Kind = (BuildingKind)999;
            File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(bad, SaveManager.JsonOptions));
            Require(!saves.TryLoadGame(2, out _) && ReferenceEquals(gm.ActiveWorld, heldWorld) && gm.IsPaused &&
                ResearchManager.GetNode("K04").Description == "Unsaved session notes" && Unlocked("K04") &&
                research.CurrentProject?.Id == "M19" && research.CurrentProgress == 237 &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).ResearchValue == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).ResearchValue &&
                RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId),
                "Failed world load polluted active session state");

            string blockedTarget = saves.GetSlotFilePath(2);
            File.Delete(blockedTarget);
            Directory.CreateDirectory(blockedTarget);
            Require(!saves.TryStartNewSavedSession(2, "blocked new game") && ReferenceEquals(gm.ActiveWorld, heldWorld) &&
                ResearchManager.GetNode("K04").Description == "Unsaved session notes" && Unlocked("K04") &&
                research.CurrentProject?.Id == "M19" && research.CurrentProgress == 237 &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).ResearchValue == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).ResearchValue &&
                RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId),
                "Failed new-game save reset active session state");
            Directory.Delete(blockedTarget);
            PrototypeCatalog.Restore(beforeRollback);

            main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
            main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
            AddChild(main);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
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
            Require(menuSave.Prototypes == null && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value &&
                RecipeManager.Instance.Create(RecipeManager.CopperSmeltingId).DurationTicks == baseline.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks &&
                MachineManager.Instance.Create(BuildingKind.Buyer).Locked,
                "Menu retained session research state or definitions");
            Require(saves.TryLoadGame(1, out _) && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "Menu reset changed the current resource definitions");
            Require(saves.TryStartNewSavedSession(3, "fresh B") && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "New game inherited another session's prototypes");
            Require(saves.TryLoadGame(1, out _) && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "Switching save slots changed the active resource catalog");
            RejectLegacyPrototypeSnapshots(saves);
			MigrateFourWayLogistics(saves);
            MigrateCopperWire(saves, 18);
            MigrateCopperWire(saves, 19);
            RoundTripTransportSnapshot(saves);
            MigrateEngineUploader(saves);
            IgnoreLegacyResearchFeatures(saves, baseline);
            RoundTripHistoricalProgression(saves, baseline);
            MigrateCargoDrive(saves);
            MigrateDataStorage(saves, baseline);
            MigrateWildcardStudy(saves);
            MigrateBoxedStudy(saves);
            MigrateBackpackUploader(saves);
            MigrateTargetSlotUploader(saves);
            MigrateMainV22(saves);
            MigratePlanBranch(saves);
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
            GD.Print("Persistence: resource-defined prototypes, session research values, legacy progression, rollback and slot isolation passed.");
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
        saved.UnlockedResearch = [];
        int lab = saved.MachineUnlocks!.FindIndex(m => m.Kind == BuildingKind.ResearchLab && m.Variant == 0);
        saved.MachineUnlocks[lab] = saved.MachineUnlocks[lab] with { Unlocked = false };
        saved.ResearchQueue = [ResearchManager.BackpackSlotsTechnology];
        saved.CurrentResearchData = 120;
        saved.World.Money = 17;
        File.WriteAllBytes(saves.GetSlotFilePath(1), JsonSerializer.SerializeToUtf8Bytes(saved, SaveManager.JsonOptions));

        Require(saves.TryLoadGame(1, out var world) && world!.Money == 17 && ResearchManager.Nodes.All(research.IsUnlocked) &&
            world.Inventory.SlotCount == 8 && world.Inventory.StackCapacity == 20 && research.Queue.Count == 0 &&
            MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab), "Debug load restored locks or charged for automatic research grants");
    }
#endif

    private static void SetLegacyStudy(PrototypeSnapshot saved, int remaining)
    {
        var study = saved.Recipes.Single(r => r.Id == RecipeManager.StudyRecipeId);
        study.Id = LegacyStudy;
        study.Inputs = [new() { ResourceId = Transceiver, Amount = 1, WildcardIds = ["packing_level_0", "research_value_nonzero"] }];
        study.Outputs = [new() { ResourceId = RecipeManager.ResearchDataId, Amount = 2100 }];
        var station = saved.Machines.Single(m => m.Kind == BuildingKind.ResearchLab);
        station.RecipeIds = [LegacyStudy];
        station.AcceptedItemIds = [Transceiver];
        station.Description = "研究未打包的引力波收发器，将数据投入队首研究项目。";
        saved.Research.Single(r => r.Id == ResearchManager.ResearchStationTechnology).Recipes = [LegacyStudy];
        foreach (var item in saved.Items) item.ResearchValue = item.Id == Transceiver ? remaining : 0;
    }

    private static void RequireResourceDefinitions(PrototypeSnapshot baseline)
    {
        Require(ResearchManager.Nodes.Count == baseline.Research.Count, "Loaded research IDs do not match the resource catalog");
        foreach (var expected in baseline.Research)
        {
            var node = ResearchManager.GetNode(expected.Id);
            Require(node.Name == expected.Name && node.Description == expected.Description && node.Category == expected.Category &&
                node.Column == expected.Column && node.RequiredFunds == expected.RequiredFunds && node.RequiredData == expected.RequiredData &&
                node.Prerequisites.SequenceEqual(expected.Prerequisites) && node.Buildings.SequenceEqual(expected.Buildings) &&
                node.Items.SequenceEqual(expected.Items) && node.Recipes.SequenceEqual(expected.Recipes) && node.Features.SequenceEqual(expected.Features),
                $"Loaded definition for {node.Id} differs from the research resource");
        }
    }

    private static GameSaveDocument LegacyFactory(SaveManager saves, int slot, int version)
    {
        var doc = saves.ReadSaveDocument(slot)!;
        doc.Version = version;
        FlattenToLegacyLand(doc.World);
        var factory = doc.Prototypes = PrototypeCatalog.CaptureFactory();
        foreach (var item in factory.Items)
        {
            item.Unlocked = doc.ItemUnlocks![item.Id];
            item.ResearchValue = doc.ResearchValues![item.Id];
        }
        foreach (var recipe in factory.Recipes) recipe.Unlocked = doc.RecipeUnlocks![recipe.Id];
        foreach (var machine in factory.Machines)
            machine.Unlocked = doc.MachineUnlocks!.Single(m => m.Kind == machine.Kind && m.Variant == machine.Variant).Unlocked;
        doc.ItemUnlocks = doc.RecipeUnlocks = null;
        doc.MachineUnlocks = null;
        doc.ResearchValues = null;
        return doc;
    }

    // Fixtures represent pre-cross saves, so the captured cross-layout world is
    // rewritten back to the old 3×3 grid before the version is downgraded.
    private static void FlattenToLegacyLand(FactoryWorldSaveData world)
    {
        if (world.Width != FactoryWorld.MapWidth || world.Height != FactoryWorld.MapHeight || !world.PurchasedPlots.HasValue) return;
        Vector2I[] ring = [new(1, 0), new(2, 0), new(2, 1), new(2, 2), new(1, 2), new(0, 2), new(0, 1), new(0, 0)];
        int[] newIndexByOld = [9, 6, 7, 8, 10, 5, 4, 3];
        Vector2I Delta(int plot)
        {
            if (plot == 0) return new Vector2I(7, 7) - FactoryWorld.PlotCenter(0);
            for (int old = 0; old < 8; old++)
                if (newIndexByOld[old] == plot)
                    return ring[old] * FactoryWorld.PlotSize - FactoryWorld.PlotOrigin(plot);
            return Vector2I.Zero;
        }
        Vector2I Cell(Vector2I cell) => cell + Delta(FactoryWorld.PlotAt(cell));
        uint flags = world.PurchasedPlots.Value;
        uint legacyFlags = 0;
        for (int old = 0; old < 8; old++)
            if ((flags & (1u << newIndexByOld[old])) != 0) legacyFlags |= 1u << old;
        world.PurchasedPlots = legacyFlags;
        world.Width = world.Height = FactoryWorld.PlotSize * 3;
        foreach (var building in world.Buildings)
        {
            var p = Cell(new Vector2I(building.CellX, building.CellY));
            building.CellX = p.X; building.CellY = p.Y;
        }
        foreach (var shipment in world.InFlightDeliveries)
        {
            var p = Cell(new Vector2I(shipment.SenderX, shipment.SenderY));
            shipment.SenderX = p.X; shipment.SenderY = p.Y;
            p = Cell(new Vector2I(shipment.ReceiverX, shipment.ReceiverY));
            shipment.ReceiverX = p.X; shipment.ReceiverY = p.Y;
        }
    }

    // Expected cross-layout position of a cell written in an old 15×15 fixture.
    private static Vector2I LegacyCell(int x, int y)
    {
        var cell = new Vector2I(x, y);
        int px = cell.X / FactoryWorld.PlotSize, py = cell.Y / FactoryWorld.PlotSize;
        if (px == 1 && py == 1)
            return cell + FactoryWorld.PlotCenter(0) - new Vector2I(7, 7);
        int[] oldIndexByLocation = [7, 0, 1, 6, -1, 2, 5, 4, 3];
        int[] newIndexByOld = [9, 6, 7, 8, 10, 5, 4, 3];
        int old = oldIndexByLocation[py * 3 + px];
        if (old < 0) return cell;
        Vector2I[] ring = [new(1, 0), new(2, 0), new(2, 1), new(2, 2), new(1, 2), new(0, 2), new(0, 1), new(0, 0)];
        return cell + FactoryWorld.PlotOrigin(newIndexByOld[old]) - ring[old] * FactoryWorld.PlotSize;
    }

    private static GameSaveDocument ReadLegacyBase(SaveManager saves, int slot = 1)
    {
        var doc = LegacyFactory(saves, slot, 21);
        var unlocked = doc.UnlockedResearch!.ToHashSet();
        doc.Prototypes!.Research = ResearchManager.Instance.ExportPrototypeSnapshot();
        doc.Prototypes.Research.RemoveAll(node => node.Id is ResearchManager.CentralPlotTechnology or "M31" or "M32");
        doc.Prototypes.Research.Single(node => node.Id == "T01").Prerequisites.Remove(ResearchManager.CentralPlotTechnology);
        doc.UnlockedResearch!.Remove(ResearchManager.CentralPlotTechnology); // The old central plot was owned, not researched.
        foreach (var node in doc.Prototypes.Research) node.Unlocked = unlocked.Contains(node.Id);
        return doc;
    }

    private static void IgnoreLegacyResearchFeatures(SaveManager saves, PrototypeSnapshot baseline)
    {
        var doc = ReadLegacyBase(saves);
        var nodes = doc.Prototypes!.Research;
        var storage = nodes.Single(node => node.Id == ResearchManager.DataStorageTechnology);
        var land = nodes.Single(node => node.Id == "T01");
        var owner = nodes.Single(node => node.Id == "M18");
        owner.Features = [storage.Features.Single(), land.Features.Single()];
        storage.Features.Clear();
        land.Features.Clear();
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(doc, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out _), "Could not load a v21 slot with custom feature grants");
        CheckFeatures();
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _), "Could not round-trip v21 feature state");
        CheckFeatures();

        void CheckFeatures()
        {
            RequireResourceDefinitions(baseline);
            var research = ResearchManager.Instance;
            Require(Unlocked(owner.Id) && !Unlocked(storage.Id) && !Unlocked(land.Id) &&
                research.StoredDataCapacity == ResearchManager.BaseStoredDataCapacity && research.PlotPurchaseLimit == 0,
                "Obsolete v21 feature grants changed storage capacity or land purchases");
        }
    }

    private static void MigrateDataStorage(SaveManager saves, PrototypeSnapshot baseline)
    {
        const string storageId = ResearchManager.DataStorageTechnology;
        var research = ResearchManager.Instance;
        string path = saves.GetSlotFilePath(2);
        foreach (var (stationUnlocked, oldBalance, expectedBalance, expanded) in new[]
        {
            (true, 1000, 1000, false), (true, 1001, 1001, true), (true, 9000, 5000, true), (false, 2500, 1000, false)
        })
        {
            var old = HistoricalProgressionDocument(saves, stationUnlocked ? 1 : 3);
            old.Version = 19;
            var nodes = old.Prototypes!.Research;
            var storage = nodes.Single(node => node.Id == storageId);
            nodes.Remove(storage); // v19 has no M29 definition, not merely a locked M29.
            var custom = nodes.Single(node => node.Id == "M18");
            custom.Column = storage.Column;
            custom.Description = "Saved housing study";
            nodes.Single(node => node.Id == "L05").RequiredData = 1800; // Its 1,200 saved points fit the old cost.
            SetCompleted(old.Prototypes, stationUnlocked ? [.. HistoricalStationTechnologies, "L02", "L09", "T01", "T02"] : []);
            if (stationUnlocked)
            {
                old.World.PurchasedPlots = 128;
                old.World.Inventory = new() { Slots = [null, null, null, null, new() { ItemId = ItemManager.IronOreId, Count = 6 }] };
            }
            old.UnlockedResearch = nodes.Where(node => node.Unlocked).Select(node => node.Id).ToList();
            old.StoredResearchData = oldBalance;
            old.ResearchQueue = stationUnlocked ? ["L05"] : [];
            old.CurrentResearchData = stationUnlocked ? 1200 : 0;
            var json = JsonSerializer.SerializeToNode(old, SaveManager.JsonOptions)!;
            foreach (var node in json["prototypes"]!["research"]!.AsArray()) node!.AsObject().Remove("features");
            var source = JsonSerializer.SerializeToUtf8Bytes(json, SaveManager.JsonOptions);
            File.WriteAllBytes(path, source);
            Require(saves.TryLoadGame(2, out _) && File.ReadAllBytes(path).AsSpan().SequenceEqual(source),
                "Loading a v19 slot failed or replaced the source before saving");
            CheckState();
            Require(saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && saves.TryLoadGame(2, out _),
                "Could not round-trip the migrated storage technology");
            CheckState();

            void CheckState()
            {
                var added = ResearchManager.GetNode(storageId);
                var world = GameManager.Instance.ActiveWorld!;
                RequireResourceDefinitions(baseline);
                Require(world.Inventory.SlotCount == (stationUnlocked ? 8 : 0) && research.PlotPurchaseLimit == (stationUnlocked ? 3 : 0) &&
                    (!stationUnlocked || world.OwnsPlot(3) && world.AvailablePlotPurchases == 2 &&
                        world.Inventory.Slot(4) is { Count: 6, Item.Id: ItemManager.IronOreId }),
                    "Migrating missing v19 feature metadata lost backpack stock, purchased land, or research grants");
                Require(research.IsUnlocked(added) == expanded &&
                    research.ExportUnlocks().ToHashSet().SetEquals((expanded ? old.UnlockedResearch.Append(storageId) : old.UnlockedResearch).Append("T00")) &&
                    research.StoredDataCapacity == (expanded ? 3000 : 1000) && research.StoredData == expectedBalance &&
                    research.Queue.SequenceEqual(old.ResearchQueue!) && research.CurrentProgress == (stationUnlocked ? ResearchManager.GetNode("L05").RequiredData - 1 : 0),
                    $"Data storage migration lost unlocks, balance or progress under the current L05 cost (K03={stationUnlocked}, balance={oldBalance})");
            }
        }
    }

    // Recreate historical costs and gates for fixtures representing pre-rebalance slots.
    private static GameSaveDocument HistoricalProgressionDocument(SaveManager saves, int slot = 1)
    {
        var doc = ReadLegacyBase(saves, slot);
        var saved = doc.Prototypes!;
        void Node(string id, int funds, int data, params string[] prerequisites)
        {
            var node = saved.Research.Single(n => n.Id == id);
            node.RequiredFunds = funds;
            node.RequiredData = data;
            node.Prerequisites = [.. prerequisites];
        }
        Node("P03", 210, 0, "P02", "K01");
        Node("M12", 400, 0, "P03");
        Node("M08", 210, 0, "P02", "K01");
        Node("M09", 210, 0, "P01", "K01");
        Node("M15", 400, 0, "M08", "P03");
        Node("M16", 400, 0, "M09", "M08", "P03");
        Node("M17", 770, 0, "M12", "M15", "M16");
        Node("M23", 210, 0, "P01", "K01");
        Node("M24", 400, 0, "M23", "M08", "P03");
        Node("M25", 1470, 0, "M17", "M24");
        Node("K03", 2800, 0, "K01", "M25");
        Node("M18", 0, 750, "K03");
        Node("P04", 0, 1500, "M18");
        Node("K04", 0, 1500, "K03", "P04");
        Node("M19", 0, 750, "K04");
        Node("P06", 0, 500, "M19");
        Node("K05", 0, 1500, "K04", "P06");
        Node("M20", 0, 1500, "K05");
        Node("M22", 0, 1000, "M20");
        Node("M28", 0, 2000, "M22");
        Node("M26", 0, 750, "M09", "K03");
        Node("P05", 0, 2000, "K05", "M28", "M26");
        Node("K06", 0, 5500, "K05", "P05");
        Node("K07", 0, 500, "K06");
        Node("L08", 0, 1500, "K04", "L01");
        Node("L09", 0, 750, "K03", "L02");
        Node("T02", 0, 1500, "T01");
        Node("T03", 0, 3000, "T02");
        Node("T04", 0, 6000, "T03");
        if (saved.Research.Single(n => n.Id == "K03").Unlocked)
        {
            SetCompleted(saved, [.. saved.Research.Where(n => n.Unlocked).Select(n => n.Id), .. HistoricalStationTechnologies]);
            doc.UnlockedResearch = saved.Research.Where(n => n.Unlocked).Select(n => n.Id).ToList();
        }
        return doc;
    }

    private static void RoundTripHistoricalProgression(SaveManager saves, PrototypeSnapshot baseline)
    {
        const string retired = "retired-study";
        var doc = HistoricalProgressionDocument(saves);
        var nodes = doc.Prototypes!.Research;
        nodes.RemoveAll(node => node.Id == "L10"); // This resource is new to the slot.
        nodes.Add(new() { Id = retired, Name = "Retired study", Description = "No longer offered", Category = ResearchCategory.Trade,
            Column = 31, RequiredData = 100, Prerequisites = ["K03"], Unlocked = true });
        nodes.Single(node => node.Id == "M17").Unlocked = false; // P04 was completed when it required only M18.
        var obsolete = nodes.Single(node => node.Id == "P06");
        obsolete.Name = "Old iris study";
        obsolete.Description = "Old prerequisites and grants";
        obsolete.Category = ResearchCategory.Trade;
        obsolete.Column = 32;
        obsolete.Prerequisites = ["K04"];
        obsolete.Items.Clear();
        obsolete.Recipes.Clear();
        doc.UnlockedResearch = nodes.Where(node => node.Unlocked).Select(node => node.Id).ToList();
        var expectedUnlocks = doc.UnlockedResearch.Where(id => id != retired).Append("T00").ToHashSet();
        nodes.Single(node => node.Id == "M17").Unlocked = true; // A present ID list wins over stale flags.
        doc.ResearchQueue = ["P06", retired, "K04", "M19", "T01"];
        doc.CurrentResearchData = 237;
        string path = saves.GetSlotFilePath(2);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, SaveManager.JsonOptions);
        File.WriteAllBytes(path, bytes);
        Require(saves.TryLoadGame(2, out _) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes),
            "Loading pre-rebalance definitions failed or rewrote the source slot");
        CheckState(0);
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _), "Could not round-trip historical progression");
        CheckState(0);
        var released = JsonSerializer.Deserialize<GameSaveDocument>(bytes, SaveManager.JsonOptions)!;
        released.Version = 24;
        released.ResearchQueue = ["L02", "M19", "T01"];
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(released, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out _), "Could not import a released slot with an invalid credit head");
        CheckState(0);

        // A legacy snapshot without the top-level list still records completion in its node flags.
        doc.UnlockedResearch = null;
        nodes.Single(node => node.Id == "M17").Unlocked = false;
        doc.ResearchQueue = ["M19", "T01"];
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(doc, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out _), "Could not import legacy node unlock flags");
        CheckState(237);

        void CheckState(int expectedData)
        {
            RequireResourceDefinitions(baseline);
            var research = ResearchManager.Instance;
            Require(expectedUnlocks.SetEquals(research.ExportUnlocks()) && Unlocked("P04") && !Unlocked("M17") && !Unlocked("L10") &&
                !research.HasPrerequisites(ResearchManager.GetNode("P04")), "Historical completion was gated again or a new or retired ID was granted");
            Require(research.Queue.SequenceEqual(new[] { "M19", "T01" }) && research.CurrentProgress == expectedData && GameManager.Instance.Funds == doc.World.Money,
                "Loading a changed research tree lost eligible queue entries, transferred invalid head data or changed credits");
        }
    }

    private static void MigrateCargoDrive(SaveManager saves)
    {
        const string core = "opposed_crystal_core", drive = "small_folding_engine", fast = "folding_engine_iris";
        var old = ReadLegacyBase(saves);
        old.Version = 20;
        var saved = old.Prototypes!;
        saved.Research.RemoveAll(node => node.Id is "M30" or "P07");
        RemoveContent(old, [core, drive], [core, drive]);
        var housing = saved.Research.Single(node => node.Id == "M18");
        housing.Column = 14; // The player's custom placement occupies the new M30 cell.
        var packing = saved.Research.Single(node => node.Id == "K05");
        packing.Prerequisites = ["K04"];
        string packingDescription = packing.Description;
        packing.Description = "Saved packing notes";
        var heatSink = saved.Research.Single(node => node.Id == "M19");
        heatSink.Prerequisites = ["K06"];
        saved.Research.Single(node => node.Id == "K07").Prerequisites = ["K06", "P06"];
        var iris = saved.Research.Single(node => node.Id == "P06");
        iris.Prerequisites = ["M19"];
        iris.Column = 14;
        var recipe = saved.Recipes.Single(recipe => recipe.Id == fast);
        recipe.Inputs = [new() { ResourceId = "folding_iris", Amount = 1 }, new() { ResourceId = "box_core", Amount = 1 }];
        recipe.DurationTicks = 40;
        saved.Items.Single(item => item.Id == FoldingEngines.Level1Id).ResearchValue = 340;
        saved.Research.Single(node => node.Id == ResearchManager.DataStorageTechnology).Features.Clear();
        old.ResearchQueue = ["K05"];
        old.CurrentResearchData = 567;
        old.StoredResearchData = 81;
        old.World.Buildings.Add(new() { Kind = BuildingKind.Assembler, CellX = 8, CellY = 8, SelectedRecipeId = fast,
            InputSlotFilters = ["folding_iris", "box_core"], Processing = new()
            {
                Inputs = [new() { SlotIndex = 0, ItemId = "folding_iris", Count = 2 }, new() { SlotIndex = 1, ItemId = "box_core", Count = 1 }],
                Jobs = [new() { RecipeId = fast, ItemId = "folding_iris", ElapsedTicks = 11, DurationTicks = 40 }]
            } });
        SaveFixture();
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && research.CurrentProject?.Id == "K05" && research.CurrentProgress == 567 && research.StoredData == 81 &&
            Unlocked("M30") && Unlocked("P07") && !Unlocked("P06") && !Unlocked("K05") && ItemManager.Instance.IsUnlocked(drive) &&
            RecipeManager.Instance.IsUnlocked(core) && MachineManager.Instance.GetInfo(BuildingKind.Assembler).FindRecipe(drive) != null &&
            ResearchManager.GetNode("M19").Prerequisites.SequenceEqual(new[] { "K04" }) &&
            ResearchManager.GetNode("P06").Prerequisites.SequenceEqual(new[] { "M19", "P07" }) &&
            ResearchManager.GetNode("K05").Prerequisites.SequenceEqual(new[] { "K04", "P07" }) &&
            ResearchManager.GetNode("K07").Prerequisites.SequenceEqual(new[] { "K06" }), "v20 lost an admitted packing project or granted its optional branch");
        Require(ResearchManager.GetNode(packing.Id).Description == packingDescription && research.GetResearchValue(FoldingEngines.Level1Id) == 340 &&
            ResearchManager.GetNode(ResearchManager.DataStorageTechnology).Features.SequenceEqual(new[] { ResearchFeature.DataStorage }) && world!.Money == old.World.Money &&
            world.At(LegacyCell(8, 8)) is { ProcessingElapsedTicks: 11, ProcessingDurationTicks: 40, InputCount: 3 } &&
            RecipeManager.Instance.GetInfo(fast).DurationTicks == 80 && !RecipeManager.Instance.IsUnlocked(fast),
            "v20 did not restore current research definitions alongside saved item values, recipe locks, credits and claimed work");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world), "Could not round-trip the migrated v20 queue and assembly");
        world!.AdvanceTicks(29);
        var machine = world.At(LegacyCell(8, 8))!;
        Require(machine.DisplayOutput()?.Id == FoldingEngines.Level1Id && machine.GetInputSlot(1) is { Count: 1, Item.Id: "folding_iris" } &&
            machine.InputCount == 1 && research.CurrentProgress == 596 && research.StoredData == 52,
            "The old iris job must finish its committed ingredients while queued research consumes one data per tick");
        Require(ResearchManager.GetNode("P07").Column < ResearchManager.GetNode("P06").Column && ResearchManager.GetNode("M18").Column == 11 &&
            ResearchManager.GetNode("M30").Column == 14, "A v20 study position displaced the current cargo-drive layout");

        old.ResearchQueue.Clear();
        old.CurrentResearchData = 0;
        recipe.Inputs[1].Amount = 2;
        recipe.DurationTicks = 93;
        old.World.Buildings.RemoveAt(old.World.Buildings.Count - 1);
        SaveFixture();
        Require(saves.TryLoadGame(2, out _) && !Unlocked("M30") && !Unlocked("P07") && !research.TryEnqueue("K05") && research.TryEnqueue("M30") &&
            !ItemManager.Instance.IsUnlocked(drive) && !RecipeManager.Instance.IsUnlocked(core) &&
            RecipeManager.Instance.GetInfo(fast) is { DurationTicks: 80 } current && current.Inputs.Any(i => i.ResourceId == "electric_motor" && i.Amount == 1),
            "Migration granted unearned packing access or restored an obsolete iris recipe");

        saved.Machines.Single(model => model.Kind == BuildingKind.Packer).Unlocked = true;
        old.World.Buildings.Add(new() { Kind = BuildingKind.Packer, CellX = 5, CellY = 5, Processing = new() });
        SaveFixture();
        Require(saves.TryLoadGame(2, out world) && world!.At(LegacyCell(5, 5)) is { Kind: BuildingKind.Packer, PendingPurchase: false } &&
            world.Money == old.World.Money && ItemManager.Instance.IsUnlocked(drive) && RecipeManager.Instance.IsUnlocked(drive) &&
            MachineManager.Instance.IsUnlocked(BuildingKind.Packer) && !Unlocked("K05") && !Unlocked("P06"),
            "A separately enabled packer lost its component supply, gained unrelated grants or was charged again");

        void SaveFixture() => File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(old));
    }

    private static void MigrateWildcardStudy(SaveManager saves)
    {
        var old = HistoricalProgressionDocument(saves);
        old.Version = 18;
        var saved = old.Prototypes!;
        saved.Research.RemoveAll(node => node.Id == ResearchManager.DataStorageTechnology);
        const int twiceStudied = 300 - 2 * ResearchManager.ResearchValueStep;
        SetLegacyStudy(saved, 2098);
        SetCompleted(saved, HistoricalStationTechnologies);
        old.ResearchQueue = ["M18"];
        old.CurrentResearchData = 70;
        old.StoredResearchData = 9000;
        saved.Recipes.Single(r => r.Id == LegacyStudy).DurationTicks = 90;
        saved.Items.Single(i => i.Id == ItemManager.IronOreId).ResearchValue = 75;
        var placed = old.World.Buildings.Single(b => b.Kind == BuildingKind.ResearchLab);
        placed.Processing = new() { Inputs = [new() { SlotIndex = 0, ItemId = Transceiver, Count = 2 }],
            Jobs = [new() { RecipeId = LegacyStudy, ItemId = Transceiver, ElapsedTicks = 7, DurationTicks = 90 }] };
        string path = saves.GetSlotFilePath(2);
        File.WriteAllBytes(path, LegacyBytes(old));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && world!.At(LegacyCell(8, 6)) is { InputCount: 2, ProcessingElapsedTicks: 0, ProcessingDurationTicks: 400 } &&
            research.CurrentProject?.Id == "M18" && research.CurrentProgress == 70 && research.StoredData == ResearchManager.LegacyStoredDataCapacity &&
            research.GetResearchValue(Transceiver) == twiceStudied && research.GetResearchValue(ItemManager.CopperOreId) == 50 &&
            research.GetResearchValue(ItemManager.CopperIngotId) == 100 && research.GetResearchValue(ItemManager.IronOreId) == 75,
            "Legacy study must retain its sample and research state while restarting as acceleration fuel");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) && research.GetResearchValue(Transceiver) == twiceStudied &&
            !File.ReadAllText(path).Contains(LegacyStudy), "Resaving repeated the decay migration or retained a per-item recipe reference");
        var station = world!.At(LegacyCell(8, 6))!;
        world.AdvanceTicks(83);
        Require(station.ProcessingElapsedTicks == 83 && station.InputCount == 2 && station.Machine!.IsAccelerating &&
            !station.Machine.StudyPausedForStorage && research.CurrentProgress == 236 && research.StoredData == 4834,
            "Migrated acceleration must run through full storage and pace the existing queue");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world), "Could not round-trip migrated acceleration");
        station = world!.At(LegacyCell(8, 6))!;
        Require(station.ProcessingElapsedTicks == 83, "Resaving restarted already migrated fuel");
        world.AdvanceTicks(317);
        Require(station.InputCount == 2 && station.ProcessingElapsedTicks == 165 && research.StoredData == 4670 &&
            research.GetResearchValue(Transceiver) == twiceStudied && research.SpeedPerTick == 1 && !station.IsProducing,
            "Migrated fuel must pause without decay when the restored queue completes");

        // Pooled machine saves stored the recipe index and had already removed the claimed sample.
        placed.Processing = null;
        placed.Machine = new() { Jobs = [new() { RecipeIndex = 0, ElapsedSeconds = 0.25 }] };
        File.WriteAllBytes(path, LegacyBytes(old));
        Require(saves.TryLoadGame(2, out world) && world!.At(LegacyCell(8, 6)) is { InputCount: 1, ProcessingElapsedTicks: 0, ProcessingDurationTicks: 400 } lab &&
            lab.Machine!.IsAccelerating && !lab.Machine.StudyPausedForStorage && lab.GetInputSlot(0).Item?.Id == Transceiver,
            "Legacy indexed job must restore its claimed fuel and restart acceleration once");
        research.SetResearchValue(Transceiver, 0);
        research.SetResearchValue(ItemManager.CopperOreId, 20);
        world!.AdvanceTicks(1);
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) && world!.At(LegacyCell(8, 6)) is { InputCount: 1, IsProducing: true, ProcessingElapsedTicks: 1 } &&
            research.GetResearchValue(Transceiver) == 0 && research.GetResearchValue(ItemManager.CopperOreId) == 20,
            "Fuel at zero research value must keep its saved progress and preserve independent item values");
    }

    private static void MigrateBoxedStudy(SaveManager saves)
    {
        var library = BlueprintManager.Instance;
        string original = library.SerializeToJson();
        try
        {
            Require(saves.TryLoadGame(1, out _), "Could not load the unlocked box fixture");
            var saved = HistoricalProgressionDocument(saves);
            saved.Version = 18;
            saved.ResearchQueue = [];
            SetLegacyStudy(saved.Prototypes!, 2100);
            // Produce the historical graph from an actual one-input recipe, with no explicit station filter.
            var prototypes = PrototypeCatalog.Capture();
            prototypes.Recipes.Single(r => r.Id == RecipeManager.StudyRecipeId).Inputs = [new() { ResourceId = Transceiver, Amount = 1 }];
            PrototypeCatalog.Restore(prototypes);
            var layout = new FactoryWorld(3, 3, freeBuild: true);
            var labCell = new Vector2I(0, 1);
            Require(layout.TryPlace(BuildingKind.ResearchLab, labCell, 0), "Could not place blueprint research station");
            const string id = "study-cutover";
            Require(library.SaveFromWorld(id, "Study cutover", 1, layout, out var blueprint, savePath: null).Ok,
                "Could not compile the transceiver-only blueprint");
            string revision = blueprint!.Compiled.Revision;
            var outer = new FactoryWorld(5, 5, freeBuild: true);
            var boxCell = new Vector2I(1, 1);
            Require(outer.TryPlace(BuildingKind.BoxLv1, boxCell, 0) && outer.AssignBoxBlueprint(outer.At(boxCell)!, blueprint),
                "Could not bind an installed legacy research station");
            var box = outer.Serialize().Buildings.Single();
            var device = box.Box!.Devices.Values.Single();
            device.Processing = new() { Inputs = [new() { ItemId = Transceiver, SlotIndex = 0, Count = 1 }],
                Jobs = [new() { RecipeId = LegacyStudy, ItemId = Transceiver, DurationTicks = 80, ElapsedTicks = 29 }] };
            var oldLibrary = System.Text.Json.Nodes.JsonNode.Parse(library.SerializeToJson())!.AsObject();
            oldLibrary.Remove("Version");
            Require(saves.TryLoadGame(1, out _), "Could not restore the wildcard catalog for library upgrade");
            library.DeserializeFromJson(oldLibrary.ToJsonString());
            var current = library.Get(id)!;
            Require(current.Compiled.Revision != revision && current.Compiled.EntryRoutes.Select(r => r.ResourceId).ToHashSet().SetEquals(ItemManager.Instance.ItemIds),
                "Upgrading the research library failed to expand the boxed station's admission");
            box.CellX = box.CellY = 5;
            saved.World.Buildings.Add(box);
            File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(saved));
            Require(saves.TryLoadGame(2, out var world) && world!.LoadWarnings.Count == 0 &&
                world.At(LegacyCell(5, 5))?.Box?.Devices.Values.Single() is { InputCount: 1, IsProducing: false, ProcessingElapsedTicks: 0, ProcessingDurationTicks: 400 },
                "Legacy boxed study must retain its claim as paused acceleration fuel when no project is queued");
            layout = new FactoryWorld(3, 3, freeBuild: true);
            Require(layout.TryPlace(BuildingKind.ResearchLab, labCell, 0), "Could not build the player's edited station layout");
            layout.At(labCell)!.SetInputSlotFilter(0, ItemManager.CopperOreId);
            Require(library.SaveFromWorld(id, "Edited lab", 1, layout, out var edited, savePath: null).Ok &&
                !BlueprintCompiler.MatchesPreviousRevision(edited!.Compiled, revision), "A player-edited blueprint still accepted the obsolete revision");
        }
        finally { library.DeserializeFromJson(original); }
    }

    private static void MigrateBackpackUploader(SaveManager saves)
    {
        const string sample = "gravity_wave_transceiver", first = FoldingEngines.Level1Id, second = FoldingEngines.Level2Id;
        var old = HistoricalProgressionDocument(saves);
        old.Version = 17;
        var saved = old.Prototypes!;
        saved.Research.RemoveAll(node => node.Id == "L06");
        var uploader = saved.Machines.Single(machine => machine.Kind == BuildingKind.Uploader);
        uploader.Unlocked = true;
        uploader.InputBufferSlots = [first, second];
        saved.Recipes.RemoveAll(recipe => recipe.Id == "upload");
        uploader.RecipeIds = ["upload:" + first, "upload:" + second];
        var p04 = saved.Research.Single(node => node.Id == "P04");
        p04.Buildings.Add(BuildingKind.Uploader);
        p04.Recipes.Add(uploader.RecipeIds[0]);
        saved.Research.Single(node => node.Id == "P05").Recipes.Add(uploader.RecipeIds[1]);
        foreach (string engine in new[] { first, second })
            saved.Recipes.Add(new() { Id = "upload:" + engine, Inputs = [new() { ResourceId = engine, Amount = 1 }] });
        var recipe = saved.Recipes.Single(r => r.Id == sample);
        recipe.Inputs[0].ResourceId = "box_core";
        recipe.Inputs[1].ResourceId = "etched_singularity_circuit";
        old.World.Buildings.Add(new() { Kind = BuildingKind.Uploader, CellX = 5, CellY = 5, InputSlotFilters = [first, second],
            Processing = new() { Inputs = [new() { SlotIndex = 0, ItemId = first, Count = 2 },
                new() { SlotIndex = 1, ItemId = second, Count = 1 }] } });
        old.World.Buildings.Add(new() { Kind = BuildingKind.Assembler, CellX = 8, CellY = 8, SelectedRecipeId = sample,
            InputSlotFilters = ["box_core", "etched_singularity_circuit"], Processing = new()
            {
                Inputs = [new() { SlotIndex = 0, ItemId = "box_core", Count = 1 }, new() { SlotIndex = 1, ItemId = "etched_singularity_circuit", Count = 1 }],
                Jobs = [new() { RecipeId = sample, ItemId = "box_core", ElapsedTicks = 47, DurationTicks = 80 }]
            } });
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(old));
        Require(saves.TryLoadGame(2, out var world) && world!.Money == old.World.Money && Unlocked("L02") && Unlocked("L06") &&
            world.At(LegacyCell(8, 8)) is { IsProducing: true, ProcessingElapsedTicks: 47 }, "Legacy upload rights or transceiver work were lost");
        world!.AdvanceTicks(40);
        var migratedUploader = world.At(LegacyCell(5, 5))!;
        Require(migratedUploader.InputCount == 3 && world.Inventory.BagEngines.Total == 0, "A targetless uploader drained migrated cargo");
        migratedUploader.Machine!.UploadTargetSlot = 0;
        world.AdvanceTicks(4);
        migratedUploader.Machine.UploadTargetSlot = 1;
        world.AdvanceTicks(4);
        Require(world.Inventory.BagEngines == new EngineStock(2, 1) && world.At(LegacyCell(5, 5))!.InputCount == 0 &&
            world.At(LegacyCell(8, 8))!.GetOutputSlot(0) is { Count: 1, Item.Id: sample } &&
            RecipeManager.Instance.GetInfo(sample).Inputs.Select(i => i.ResourceId).SequenceEqual(new[] { "electric_motor", "refined_singularity_crystal" }),
            "Migration did not deliver buffered engines and finish the in-progress sample under the new catalog");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) && world!.Inventory.BagEngines == new EngineStock(2, 1),
            "Resaving a migrated uploader lost or duplicated backpack engines");
    }

    private static void MigrateTargetSlotUploader(SaveManager saves)
    {
        const string upload = "upload", cargo = ItemManager.CopperOreId;
        var old = HistoricalProgressionDocument(saves);
        var saved = old.Prototypes!;
        SetLegacyStudy(saved, 2098);
        saved.Research.RemoveAll(node => node.Id is "L06" or "M29" or "M30" or "P07");
        string[] newParts = ["opposed_crystal_core", InstallationParts.SmallEngineId];
        RemoveContent(old, newParts, newParts);
        saved.Recipes.Single(recipe => recipe.Id == upload).Unlocked = true;
        var model = saved.Machines.Single(machine => machine.Kind == BuildingKind.Uploader);
        model.RecipeIds = [upload];
        model.Unlocked = true;
        var unlock = saved.Research.Single(node => node.Id == "P04");
        unlock.Recipes.Add(upload);
        unlock.Buildings.Add(BuildingKind.Uploader);
        old.StoredResearchData = 1700;
        old.World.Buildings.Add(new() { Kind = BuildingKind.Uploader, CellX = 5, CellY = 5, InputSlotFilters = [null, cargo],
            Processing = new() { Inputs = [new() { SlotIndex = 1, ItemId = cargo, PackingLevel = 1, Count = 2 }] } });

        foreach (int version in new[] { 17, 20 })
        {
            old.Version = version;
            string path = saves.GetSlotFilePath(2);
            byte[] original = LegacyBytes(old);
            File.WriteAllBytes(path, original);
            Require(saves.TryLoadGame(2, out var world) && world!.Money == old.World.Money &&
                File.ReadAllBytes(path).AsSpan().SequenceEqual(original) && Unlocked("L06") &&
                ResearchManager.Instance.StoredData == 1700 && ResearchManager.Instance.GetResearchValue(Transceiver) == 300 - 2 * ResearchManager.ResearchValueStep &&
                RecipeManager.Instance.IsUnlocked(upload) && RecipeManager.Instance.TryGetInfo(RecipeManager.StudyRecipeId, out _),
                $"Target-slot v{version} failed to migrate research, funds or upload rights without rewriting the slot");
            Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) && world!.At(LegacyCell(5, 5)) is { } uploader &&
                uploader.GetInputSlotFilter(1) == cargo && uploader.GetInputSlot(1) is { Count: 2, Item.PackingLevel: 1, Item.Id: cargo },
                $"Migrating target-slot v{version} lost the packed cargo or its input filter");
        }
    }

    private static void MigratePreBackpackSave(SaveManager saves)
    {
        var old = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        old.Prototypes!.Research.Single(node => node.Id == "K04").Description = "Saved prototype description";
        old.World.Money = 235;
        old.ResearchQueue = ["K05"];
        old.CurrentResearchData = 623; // The first 500 fund the iris portion split out of K05.
        old.StoredResearchData = 0;
        string path = saves.GetSlotFilePath(2);
        byte[] original = LegacyBytes(old);
        File.WriteAllBytes(path, original);

        var research = ResearchManager.Instance;
        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out _) &&
            File.ReadAllBytes(path).AsSpan().SequenceEqual(original) &&
            research.CurrentProject?.Id == "K05" && research.CurrentProgress == 123 &&
            ResearchManager.GetNode("K04").Description != "Saved prototype description" &&
            Unlocked("P06") && research.BackpackSlotCount == 0 && research.BackpackStackCapacity == 10,
            "Loading a pre-backpack save lost its queue or starting capacity, restored obsolete research text, or changed its source file");
        Require(!research.TryEnqueue("L09") && research.TryEnqueue("L02") && GameManager.Instance.Funds == 235,
            "Migrated backpack project could not wait behind its data predecessor");
        ResearchSystem.FundAndAdvance(ResearchManager.GetNode("K05").RequiredData - 123);
        ResearchSystem.SpendBank(220);
        Require(GameManager.Instance.Funds == 15 && research.TryEnqueue("L09") && !research.TryEnqueue("L10"), "Migrated backpack research has incorrect price or availability");
        ResearchSystem.FundAndAdvance(749);
        Require(research.CurrentProject?.Id == "L09" && research.BackpackSlotCount == 4 && !research.TryEnqueue("L10"),
            "An unfinished expansion increased capacity or admitted its dependent");
        ResearchSystem.FundAndAdvance(1);
        Require(research.BackpackSlotCount == 8 && research.BackpackStackCapacity == 10 && research.TryEnqueue("L10"),
            "Completing expansion did not unlock the extra slots and stack project independently");
        ResearchSystem.FundAndAdvance(ResearchManager.GetNode("L10").RequiredData);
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
        File.WriteAllBytes(path, LegacyBytes(old));
        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.Slot(0) is { Count: 4, Item.Id: ItemManager.IronOreId } &&
            world.Inventory.SlotCount == 4 && world.Money == old.World.Money && Unlocked("P04") &&
            !MachineManager.Instance.IsUnlocked(BuildingKind.Uploader), "Migration changed backpack stock or granted unowned logistics research");
        old.World.Inventory = null;
        old.ResearchQueue = ["L09"];
        old.CurrentResearchData = 271;
        File.WriteAllBytes(path, LegacyBytes(old));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out _) && research.BackpackSlotCount == 4 && research.CurrentProject?.Id == "L09" &&
            research.CurrentProgress == 271, "Migration lost the in-progress expansion of an empty backpack");

        var paid = PreEngineDocument(saves, 14, withBackpack: true);
        var expansion = paid.Prototypes!.Research.Single(node => node.Id == "L09");
        expansion.RequiredData = 800;
        SetCompleted(paid.Prototypes, [.. paid.Prototypes.Research.Where(node => node.Unlocked).Select(node => node.Id), "L02", "L09", "K05"]);
        paid.ResearchQueue = ["L10"];
        paid.CurrentResearchData = 321;
        paid.StoredResearchData = 27;
        paid.World.Inventory = new() { Hand = new() { ItemId = ItemManager.CopperOreId, Count = 2 },
            Slots = [null, null, null, null, null, null, null, new() { ItemId = ItemManager.IronOreId, Count = 9 }] };
        File.WriteAllBytes(path, LegacyBytes(paid));
        Require(saves.TryLoadGame(2, out world) && world!.Money == paid.World.Money && world.Inventory.SlotCount == 8 &&
            world.Inventory.Hand is { Count: 2, Item.Id: ItemManager.CopperOreId } && world.Inventory.Slot(7) is { Count: 9, Item.Id: ItemManager.IronOreId } &&
            research.CurrentProject?.Id == "L10" && research.CurrentProgress == 321 && research.StoredData == 27 &&
            ResearchManager.GetNode("L09").RequiredData == 750 && Unlocked("P04") && Unlocked("P06"),
            "Backpack v14 lost purchased capacity, queue, stock or legacy engine access, or kept an obsolete research cost");

        var combined = PreIrisDocument(saves, 13, withBackpack: true);
        SetCompleted(combined.Prototypes!, [.. HistoricalStationTechnologies, "M18", "P04", "K04", "L02", "L09"]);
        combined.ResearchQueue = ["K05"];
        combined.CurrentResearchData = 623;
        combined.World.Inventory = new() { Slots = [null, null, null, null, new() { ItemId = ItemManager.IronOreId, Count = 6 }] };
        File.WriteAllBytes(path, LegacyBytes(combined));
        Require(saves.TryLoadGame(2, out world) && world!.Inventory.Slot(4) is { Count: 6, Item.Id: ItemManager.IronOreId } &&
            world.Inventory.SlotCount == 8 && ResearchManager.GetNode("L09").Prerequisites.Count(id => id == "L02") == 1 &&
            Unlocked("P06") && research.CurrentProject?.Id == "K05" && research.CurrentProgress == 123 &&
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
        byte[] original = LegacyBytes(old);
        File.WriteAllBytes(path, original);
        var research = ResearchManager.Instance;
        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out var migrated) &&
            migrated!.PurchasedPlotCount == 0 && migrated.At(LegacyCell(6, 6))?.Kind == BuildingKind.Furnace &&
            !migrated.CanPlace(BuildingKind.Belt, Vector2I.Zero, 0), "A v12 factory did not migrate into its central plot");
        Require(ResearchManager.GetNode("P03").Column == 2 && ResearchManager.GetNode("P03").Description != custom.Description &&
            research.CurrentProject?.Id == "M18" && research.CurrentProgress == 25 && research.PlotPurchaseLimit == 0,
            "A v12 save overrode the current industry layout or lost a valid project or unlock");
        Require(expansion.Select(ResearchManager.GetNode).All(node => !research.IsUnlocked(node)) && research.TryEnqueue("T01"),
            "A migrated slot cannot begin the new research chain");
        ResearchSystem.FundAndAdvance(ResearchManager.GetNode("M18").RequiredData - 25 + ResearchManager.GetNode("T01").RequiredData);
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(original) && saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) &&
            research.CoreSize == 7 && research.PlotPurchaseLimit == 0 && !research.TryEnqueue("T02"), "Expansion progress or its new K04 gate did not survive the next save");
        foreach (string id in new[] { "P04", "K04" })
        {
            Require(research.TryEnqueue(id), $"Could not start {id} on the migrated factory");
            ResearchSystem.FundAndAdvance(ResearchManager.GetNode(id).RequiredData);
        }
        Require(research.TryEnqueue("T02"), "Completing the first box did not admit the newly added T02 study");

        ResearchSystem.FundAndAdvance(123);
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) && research.CurrentProgress == 123 &&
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
        File.WriteAllBytes(path, LegacyBytes(industrial));
        Require(saves.TryLoadGame(2, out var upgraded) && expansion.Select(ResearchManager.GetNode).All(node =>
                node.Category == ResearchCategory.Trade) &&
            research.CoreSize == 7 && research.PlotPurchaseLimit == 0 && research.CurrentProject?.Id == "T02" && research.CurrentProgress == 123 &&
            upgraded!.OwnsPlot(3) && upgraded.AvailablePlotPurchases == 0 && !upgraded.CanPurchasePlot(8) &&
            upgraded.Money == industrial.World.Money && ResearchManager.GetNode("L05").Column == 12 &&
            ResearchManager.GetNode("P03").Column == 2 && !MachineManager.Instance.IsUnlocked(BuildingKind.Uploader),
            "Loading a plot-branch v13 lost expansions or funds, changed the current layout, or granted optional uploader access");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out upgraded) && upgraded!.OwnsPlot(3) &&
            upgraded.Money == industrial.World.Money && research.CurrentProgress == 123, "Resaving repeated the v13 migration");
    }

    private static bool MigratedStock(FactoryWorld world, int first, int second)
    {
        var saved = world.Serialize();
        var stock = world.Inventory.BagEngines;
        foreach (var slot in saved.Inventory?.DeferredEngines ?? [])
        {
            if (slot?.ItemId == FoldingEngines.Level1Id) first -= slot.Count;
            if (slot?.ItemId == FoldingEngines.Level2Id) second -= slot.Count;
        }
        return saved.UploadedEnginesLv1 == 0 && saved.UploadedEnginesLv2 == 0 && stock == new EngineStock(first, second);
    }

    private static void MigrateMainlineFloor(SaveManager saves)
    {
        var old = HistoricalProgressionDocument(saves);
        old.Version = SaveManager.PrePlotSaveVersion;
        RemovePlots(old);
        RemoveBackpack(old);
        old.World.UploadedEnginesLv2 = 2;
        var buyer = old.Prototypes!.Research.Single(node => node.Id == "L05");
        buyer.Column = 13; // Occupied T01's current position in this mainline slot.
        buyer.RequiredData = 1800; // The saved 987 points fit the old cost, but exceed today's 800.
        old.ResearchQueue = ["L05"];
        old.CurrentResearchData = 987;
        old.StoredResearchData = 456;
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(old));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && world!.At(LegacyCell(6, 6))?.Kind == BuildingKind.Furnace &&
            world.PurchasedPlotCount == 0 && MigratedStock(world, 0, 2) && research.PlotPurchaseLimit == 0 &&
            ResearchManager.GetNode("L05").Column == 12 && ResearchManager.GetNode("T01").Column == 13 &&
            research.CurrentProject is { Id: "L05", RequiredData: 800 } && research.CurrentProgress == 799 && research.StoredData == 456,
            "A mainline v15 slot lost its floor, engines or clamped research progress, or overrode the current layout");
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
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(old));

        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out var world) && world!.Money == old.World.Money &&
            world.At(LegacyCell(5, 5))?.RemainingStock == 7 && !MachineManager.Instance.IsUnlocked(BuildingKind.GoldSource, 2),
            "Crate migration rejected a v13 slot, changed its stock, or granted a locked ore");
        var bulk = MachineManager.Instance.Create(BuildingKind.CopperSource, 2);
        Require(!bulk.Locked && bulk.PlacementPrice == 1000 * ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value,
            "Bulk crates lost the saved ore unlock or did not use the current unit price");
        var research = ResearchManager.Instance;
        var project = research.CurrentProject;
        Require(project is { Id: "L05", RequiredData: 800 } && project.Prerequisites.SequenceEqual(new[] { "K03", "L03" }) &&
            research.CurrentProgress == project.RequiredData - 1, "L05 did not use the current cost and clamp its in-flight data");
        ResearchSystem.FundAndAdvance(1);
        Require(MachineManager.Instance.IsUnlocked(BuildingKind.Buyer), "Migrated research did not unlock the procurement station");
    }

    private static void MigrateMainWithoutBackpack(SaveManager saves)
    {
        var old = HistoricalProgressionDocument(saves);
        old.Version = 15;
        RemoveBackpack(old);
        RemovePlots(old);
        var saved = old.Prototypes!;
        SetCompleted(saved, [.. HistoricalStationTechnologies, "M18", "P04", "K04", "M19", "P06"]);
        saved.Machines.Single(machine => machine.Kind == BuildingKind.Uploader).Unlocked = true; // P04 granted it in v15.
        var housing = saved.Recipes.Single(recipe => recipe.Id == "box_housing");
        housing.Inputs.Single().Amount = 2; // Valid v15 customization; this isn't a pre-iris recipe.
        saved.Machines.Single(machine => machine.Kind == BuildingKind.CopperSource && machine.Variant == 2).Unlocked = false;
        old.ResearchQueue = ["K05"];
        old.CurrentResearchData = 623;
        old.StoredResearchData = 18;
        old.World.UploadedEnginesLv1 = 3;
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(old));

        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.SlotCount == 4 && world.Money == old.World.Money &&
            world.Inventory.BagEngines.Level1 == 3 && Unlocked("L02") && Unlocked("L06") && !Unlocked("L09") && !Unlocked("L10") &&
            ResearchManager.GetNode("L09").Prerequisites.Count(id => id == "L02") == 1 &&
            research.CurrentProject?.Id == "K05" && research.CurrentProgress == 623 && research.StoredData == 18 &&
            RecipeManager.Instance.GetInfo("box_housing").Inputs.Single().Amount == 1 && !MachineManager.Instance.IsUnlocked(BuildingKind.CopperSource, 2),
            "Main v15 lost its existing upload capability or replayed an already applied engine/iris/crate migration");
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) && world!.Inventory.BagEngines == new EngineStock(3, 0), "Resaving duplicated pre-backpack engines into available slots");
    }

    private static void MigrateOverlappingV16(SaveManager saves)
    {
        var research = ResearchManager.Instance;
        string path = saves.GetSlotFilePath(2);
        var plots = HistoricalProgressionDocument(saves);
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
        File.WriteAllBytes(path, LegacyBytes(plots));
        Require(saves.TryLoadGame(2, out var world) && world!.PurchasedPlotCount == 1 && world.OwnsPlot(3) &&
            world.At(LegacyCell(1, 1))?.RemainingStock == 7 && world.At(LegacyCell(6, 6))?.Kind == BuildingKind.Furnace &&
            world.Money == plots.World.Money && world.Earned == plots.World.Earned && world.Inventory.SlotCount == 0 &&
            ResearchManager.GetNode("L04").Column == 13 && ResearchManager.GetNode("L09").Column == 12 &&
            research.CoreSize == 7 && research.PlotPurchaseLimit == 0 && research.CurrentProject is { Id: "T02", RequiredData: 1500 } project && project.Description != study.Description &&
            research.CurrentProgress == 319 && research.StoredData == 41, "Plot v16 lost its floor, credits or progress, or overrode current research definitions");

        var backpack = HistoricalProgressionDocument(saves);
        backpack.Version = 16;
        RemovePlots(backpack);
        backpack.Prototypes!.Research.Single(node => node.Id == "L02").Unlocked = true;
        SyncLegacyUnlocks(backpack);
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
            world.At(LegacyCell(6, 6))?.Kind == BuildingKind.Furnace && world.Money == 1250 && world.Earned == 827 &&
            world.Inventory.BagEngines == new EngineStock(2, 0) && world.Inventory.SlotCount == 4 && world.Inventory.Slot(0) is { Count: 5, Item.Id: ItemManager.IronOreId } &&
            research.PlotPurchaseLimit == 0 && research.CurrentProject?.Id == "L09" && research.CurrentProgress == 271 && research.StoredData == 33 &&
            saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && saves.TryLoadGame(2, out world) &&
            world!.At(LegacyCell(6, 6))?.Kind == BuildingKind.Furnace && world.Inventory.Slot(0).Count == 5 &&
            world.Inventory.BagEngines == new EngineStock(2, 0) && research.TryEnqueue("T01"),
            "Backpack v16 lost inventory, engines, numeric credits or queue; or its floor was recentered twice");
    }

    private static void MigrateCopperWire(SaveManager saves, int version)
    {
        var document = ReadLegacyBase(saves, 3);
        document.Version = version;
        var saved = document.Prototypes!;
        SetCompleted(saved, ["L02", "P02"]);
        document.UnlockedResearch = saved.Research.Where(node => node.Unlocked).Select(node => node.Id).ToList();
        const int legacyUnitPrice = 6;
        var savedWire = saved.Items.Single(item => item.Id == "copper_wire");
        savedWire.Name = version == 18 ? "铜线" : "铜板";
        savedWire.Value = legacyUnitPrice;
        saved.Recipes.Single(recipe => recipe.Id == "sale:copper_wire").Outputs.Single().Amount = legacyUnitPrice;
        saved.Machines.Single(machine => machine.Kind == BuildingKind.Processor).OutputStackLimit = version == 18 ? 2 : 4;
        saved.Recipes.Single(recipe => recipe.Id == "copper_wire").DurationTicks = 20;
        if (version == 18)
        {
            foreach (string id in new[] { "iron_plate", "copper_foil" })
                saved.Recipes.Single(recipe => recipe.Id == id).Outputs.Single().Amount = 2;
            saved.Recipes.Single(recipe => recipe.Id == "copper_foil").DurationTicks = 30;
        }
        else
            saved.Recipes.Single(recipe => recipe.Id == "copper_wire").Outputs.Single().Amount = 1;
        document.World.Inventory = new() { Slots = [new() { ItemId = "copper_wire", Count = 7 }] };
        document.World.Buildings.Add(new() { Kind = BuildingKind.Processor, CellX = 8, CellY = 6, SelectedRecipeId = "copper_wire" });
        string legacy = JsonSerializer.Serialize(document, SaveManager.JsonOptions);
        if (version == 19) legacy = legacy.Replace("copper_wire", "copper_plate", StringComparison.Ordinal);
        File.WriteAllText(saves.GetSlotFilePath(2), legacy);

        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.Slot(0) is { Count: 7, Item.Id: "copper_wire" } &&
            world.At(LegacyCell(8, 6))?.SelectedRecipeId == "copper_wire", $"Loading v{version} lost inventory or the selected processor recipe");
        foreach (var (id, ingot, amount, ticks) in new[] { ("iron_plate", "iron_ingot", 1, 20), ("copper_wire", "copper_ingot", 2, 40), ("copper_foil", "copper_ingot", 4, 120) })
        {
            var recipe = RecipeManager.Instance.GetInfo(id);
            Require(recipe.Inputs.Single().ResourceId == ingot && recipe.Inputs.Single().Amount == 1 &&
                recipe.Outputs.Single().ResourceId == id && recipe.Outputs.Single().Amount == amount && recipe.DurationTicks == ticks,
                $"Loading v{version} did not restore the standard {id} batch");
        }
        var wire = ItemManager.Instance.GetInfo("copper_wire");
        var sale = RecipeManager.Instance.GetInfo("sale:copper_wire");
        Require(world!.At(LegacyCell(8, 6))!.Definition.OutputStackLimit == 4 && L10n.Text(wire.Name) == L10n.Text("item.copper_wire.name"),
            $"Loading v{version} lost the processor capacity or copper wire display name");
        Require(wire.Value == 4 && sale.Inputs.Single() is { ResourceId: "copper_wire", Amount: 1 } &&
            sale.Outputs.Single() is { ResourceId: RecipeManager.FundsId, Amount: 4 },
            $"Loading v{version} restored an obsolete sale price");
        Require(saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && !File.ReadAllText(saves.GetSlotFilePath(2)).Contains("copper_plate", StringComparison.Ordinal),
            $"Resaving v{version} kept the old version or plate IDs");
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
        byte[] legacy = LegacyBytes(old);
        File.WriteAllBytes(path, legacy);

        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var loaded) && loaded!.Money == old.World.Money &&
            ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 2 &&
            research.GetResearchValue(Transceiver) == 0,
            "Migration lost funds, sample value or current ore pricing");
        Require(research.IsUnlocked(ResearchManager.GetNode("K04")) && research.IsUnlocked(ResearchManager.GetNode("K05")) &&
            research.IsUnlocked(ResearchManager.GetNode("P06")) &&
            research.Queue.SequenceEqual(new[] { "M28", "M26", "P05", "K06", "L05" }) && research.CurrentProgress == 987 && research.StoredData == 0,
            "Migration lost legacy box technology, queue order or in-progress research");
        Require(ItemManager.Instance.IsUnlocked(crystal) && RecipeManager.Instance.GetInfo("singularity_wafer").Inputs
            .Any(input => input.ResourceId == crystal), "Migration did not add the refined crystal or update wafer manufacturing");
        Require(loaded!.At(LegacyCell(5, 9)) is { IsProducing: true, ProcessingElapsedTicks: 7, InputCount: 2 } wafer &&
            wafer.GetInputSlot(0).Item?.Id == crystal, "Wafer cutover discarded the old processor's active job or stock");
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(legacy) && saves.SaveCurrentGame() &&
            saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && research.PlotPurchaseLimit == 0 && research.TryEnqueue("T01"),
            "Migration rewrote the source before saving or did not preserve access to expansion research");
    }

    private static void MigratePreEngineSave(SaveManager saves)
    {
        var old = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        var prototypes = old.Prototypes!;
        foreach (string id in new[] { "K04", "K05", "K06" }) prototypes.Research.Single(n => n.Id == id).Unlocked = true;
        old.ResearchQueue = [];
        old.World = new FactoryWorldSaveData { Money = 200, Buildings = [new() { Kind = BuildingKind.BoxLv2 }] };
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(old));

        Require(saves.TryLoadGame(2, out var world) && world!.At(LegacyCell(5, 5))?.Kind == BuildingKind.BoxLv2 &&
            world.Money == 200 && world.Inventory.BagEngines.Total == 0 && world.RemovalRefund(world.At(LegacyCell(5, 5))!) == 0,
            "Loading a pre-engine world charged or refunded its existing box shell");
        var research = ResearchManager.Instance;
        Require(research.IsUnlocked(ResearchManager.GetNode("P04")) && research.IsUnlocked(ResearchManager.GetNode("P05")) &&
            !research.IsUnlocked(ResearchManager.GetNode("K07")) && !MachineManager.Instance.IsUnlocked(BuildingKind.Uploader) &&
            MachineManager.Instance.GetInfo(BuildingKind.Assembler).CanSelectRecipe(RecipeManager.Instance.Create("folding_engine_mk2")),
            "The existing box tier did not receive its engine technology and manufacturing path");

        var pending = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        SetCompleted(pending.Prototypes!, HistoricalStationTechnologies.Select(id => id == "M25" ? "K02" : id).ToArray());
        pending.ResearchQueue = ["K04"];
        pending.CurrentResearchData = 987;
        ApplyMigration(pending);
        Require(pending.ResearchQueue!.SequenceEqual(new[] { "P04", "K04" }) && pending.CurrentResearchData == 237 &&
            pending.UnlockedResearch!.Contains("M18") && !pending.UnlockedResearch.Contains("K04"),
            "A pre-engine box project did not fund its new prerequisites in order");
    }

    private static void MigrateIrisCutover(SaveManager saves)
    {
        foreach (int version in new[] { SaveManager.PreCrateVariantsSaveVersion, SaveManager.PreIrisSaveVersion })
        {
            var old = PreIrisDocument(saves, version);
            var prototypes = old.Prototypes!;
            SetCompleted(prototypes, [.. HistoricalStationTechnologies, "M18", "P04", "K04", "M20", "M22", "M28"]);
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
            byte[] source = LegacyBytes(old);
            File.WriteAllBytes(path, source);
            Require(saves.TryLoadGame(2, out var world) && !saves.GetSlotSummary(2).IsIncompatible, $"Could not migrate v{version}");
            var research = ResearchManager.Instance;
            Require(research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentProgress == 123 && research.StoredData == 77 &&
                Unlocked("M19") && Unlocked("P06") && !Unlocked("K05") && Unlocked("M20") && Unlocked("M22"),
                "Iris split lost queue progress or existing early gold access");
            Require(ItemManager.Instance.IsUnlocked("folding_iris") && RecipeManager.Instance.IsUnlocked("folding_engine_iris") &&
                !ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) && !RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId) &&
                research.GetResearchValue(Transceiver) == 0 &&
                ResearchManager.GetNode("M12") is { RequiredFunds: 420 } motor && motor.Description != customNode.Description &&
                ResearchManager.GetNode("L05").RequiredData == 800,
                "Iris migration lost saved item or recipe overrides, or restored obsolete research definitions");
            Require(world!.Money == 211 && MigratedStock(world, 1, 0) &&
                world.At(LegacyCell(7, 5)) is { IsProducing: true, ProcessingElapsedTicks: 9, ProcessingDurationTicks: 75 } &&
                world.At(LegacyCell(5, 5)) is { IsProducing: true, ProcessingElapsedTicks: 9, InputCount: 100 } &&
                MachineManager.Instance.Create(BuildingKind.Packer).Price == 30 &&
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
                research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentProgress == 123 && MigratedStock(world!, 1, 0),
                "Resaving repeated the iris split or retrocharged the installed packer");
            world!.AdvanceTicks(31);
            Require(world.At(LegacyCell(5, 5))!.DisplayOutput()?.PackingLevel == 1 && MigratedStock(world, 1, 0) && world.Money == 211,
                "Restored legacy packer lost its in-flight work or consumed an engine at runtime");
        }

        var pending = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        SetCompleted(pending.Prototypes!, [.. HistoricalStationTechnologies, "M18", "P04", "K04"]);
        pending.ResearchQueue = ["K05", "K05", "L05"];
        pending.CurrentResearchData = 123;
        ApplyMigration(pending);
        Require(pending.ResearchQueue!.SequenceEqual(new[] { "P06", "K05", "L05" }) && pending.CurrentResearchData == 123 &&
            pending.Prototypes!.Research.Single(node => node.Id == "M19").Unlocked,
            "Pending K05 did not split into iris assembly before packing");

        var completed = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
        SetCompleted(completed.Prototypes!, [.. HistoricalStationTechnologies, "M18", "P04", "K04", "K05", "M20", "M22", "M28", "P05", "K06"]);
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
        SetCompleted(array.Prototypes!, [.. HistoricalStationTechnologies, "M18", "P04", "K04", "K05", "M20", "M22", "M28"]);
        array.ResearchQueue = ["P05", "K06"];
        array.CurrentResearchData = 987;
        ApplyMigration(array);
        Require(array.Prototypes!.Research.Single(node => node.Id == "M26") is { RequiredData: 6_000, Unlocked: false } &&
            array.ResearchQueue!.SequenceEqual(new[] { "M26", "P05", "K06" }) && array.CurrentResearchData == 987,
            "Pending P05 did not preserve its progress on the newly inserted diamond prerequisite");

        foreach (string head in new[] { "M19", "M20", "P05" })
        {
            var early = PreIrisDocument(saves, SaveManager.PreIrisSaveVersion);
            string[] unlocked = head == "P05" ? [.. HistoricalStationTechnologies, "M18", "P04", "K04", "M20", "M22", "M28"] : HistoricalStationTechnologies;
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
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(activeHousing));
        Require(saves.TryLoadGame(2, out var housingWorld) && housingWorld!.At(LegacyCell(5, 5)) is { IsProducing: true, InputCount: 12 } &&
            RecipeManager.Instance.GetInfo("box_housing").Inputs.Single().Amount == 1,
            "Housing cutover invalidated an active job's committed ingredients or full input stack");
        housingWorld!.AdvanceTicks(31);
        Require(housingWorld.At(LegacyCell(5, 5)) is { InputCount: 10, OutputCount: 1 }, "Restored housing job consumed the wrong saved quantity");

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
        var old = ReadLegacyBase(saves);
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
        File.WriteAllBytes(path, LegacyBytes(old));
        Require(saves.TryLoadGame(2, out var world), "Could not migrate a v17 uploader with a blocked job");
        var uploader = world!.At(Vector2I.Zero)!;
        world.AdvanceTicks(4);
        Require(uploader.Machine!.UploadTargetSlot == null && uploader.InputCount == 3 &&
            world.Inventory.BagEngines.Total == 0 && MachineManager.Instance.Create(BuildingKind.Uploader).Price == 30 &&
            RecipeManager.Instance.IsUnlocked("upload") && recipes.All(id => !RecipeManager.Instance.TryGetInfo(id, out _)),
            "Migrating an engine-only uploader lost cargo, chose a target or restored obsolete pricing");
        uploader.Machine.UploadTargetSlot = 1;
        world.AdvanceTicks(5);
        Require(world.Inventory.Slot(1).Count + uploader.InputCount == 3 && world.Inventory.Slot(1).Count > 0,
            "Migrated uploader could not settle its retained inputs");
        uploader.Machine.UploadTargetSlot = 2;
        world.AdvanceTicks(5);
        Require(uploader.InputCount == 0 && world.Inventory.BagEngines == new EngineStock(2, 1) && world.Money == 123,
            "Retargeting the migrated uploader changed the retained engine levels or counts");
    }

    private static void MigrateMainV22(SaveManager saves)
    {
        string path = saves.GetSlotFilePath(2);
        foreach (bool unlocked in new[] { false, true })
        {
            var doc = LegacyFactory(saves, 3, 22); // No research definitions in v22.
            if (unlocked) doc.UnlockedResearch!.AddRange(["L02", "L06"]);
            var factory = doc.Prototypes!;
            factory.Recipes.RemoveAll(r => r.Id == "upload");
            var uploader = factory.Machines.Single(m => m.Kind == BuildingKind.Uploader);
            uploader.RecipeIds.Clear(); uploader.Unlocked = unlocked;
            factory.Recipes.Single(r => r.Id == "iron_plate").Outputs.Single().Amount = 2;
            var foil = factory.Recipes.Single(r => r.Id == "copper_foil");
            foil.Outputs.Single().Amount = 2; foil.DurationTicks = 30;
            factory.Machines.Single(m => m.Kind == BuildingKind.Processor).OutputStackLimit = 2;
            doc.World.UploadedEnginesLv1 = 2;
            if (unlocked) doc.World.Buildings.Add(new() { Kind = BuildingKind.Uploader, CellX = 6, CellY = 6,
                Processing = new() { Inputs = [new() { SlotIndex = 0, ItemId = ItemManager.IronOreId, PackingLevel = 1, Count = 2 }] } });
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(doc, SaveManager.JsonOptions));
            Require(saves.TryLoadGame(2, out var world) && world != null && Unlocked("L06") == unlocked && RecipeManager.Instance.IsUnlocked("upload") == unlocked &&
                MachineManager.Instance.IsUnlocked(BuildingKind.Uploader) == unlocked && MigratedStock(world, 2, 0) && world.Inventory.BagEngines.Level1 == (unlocked ? 2 : 0) && RecipeManager.Instance.GetInfo("iron_plate").Outputs.Single().Amount == 1 &&
                RecipeManager.Instance.GetInfo("copper_foil") is { DurationTicks: 120 } updated && updated.Outputs.Single().Amount == 4 &&
                MachineManager.Instance.Create(BuildingKind.Processor).OutputStackLimit == 4,
                "A mainline v22 save lost legacy stock, upload rights or the metal rebalance");
            if (!unlocked) continue;
            var device = world!.At(LegacyCell(6, 6))!;
            world.AdvanceTicks(4);
            Require(device.InputCount == 2 && device.Machine!.UploadTargetSlot == null, "A migrated v22 uploader chose a target on its own");
            device.Machine!.UploadTargetSlot = 1;
            world.AdvanceTicks(4);
            Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) && world!.At(LegacyCell(6, 6))?.Machine?.UploadTargetSlot == 1 &&
                world.Inventory.Slot(1) is { Count: 2, Item.PackingLevel: 1 } && world.Inventory.BagEngines == new EngineStock(2, 0),
                "Resaving a v22 factory lost its target, packed cargo or legacy stock");
        }
    }

    private static void MigratePlanBranch(SaveManager saves)
    {
        var doc = HistoricalProgressionDocument(saves);
        doc.Version = 20;
        var saved = doc.Prototypes!;
        saved.Research.RemoveAll(node => node.Id is "L06" or "M29" or "M30" or "P07");
        RemoveContent(doc, ["opposed_crystal_core", InstallationParts.SmallEngineId], ["opposed_crystal_core", InstallationParts.SmallEngineId]);
        var funding = saved.Research.Single(node => node.Id == "P04");
        funding.Buildings.Add(BuildingKind.Uploader); funding.Recipes.Add("upload");
        SetLegacyStudy(saved, 2099);
        SetCompleted(saved, [.. HistoricalStationTechnologies, "M18", "P04", "K04", "K05", "P06", "L02"]);
        doc.World.Money = 0;
        doc.World.Buildings.Clear();
        doc.World.Buildings.Add(new() { Kind = BuildingKind.Packer, CellX = 5, CellY = 5, PendingPurchase = true,
            PendingPurchasePrice = 47, DeliveredEnginesLv1 = 1 });
        doc.World.Buildings.Add(new() { Kind = BuildingKind.Uploader, CellX = 7, CellY = 5, UploadTargetSlot = 2,
            Processing = new() { Inputs = [new() { SlotIndex = 1, ItemId = ItemManager.CopperOreId, PackingLevel = 1, Count = 2 }],
                Jobs = [new() { RecipeId = "upload", ItemId = ItemManager.CopperOreId, PackingLevel = 1, DurationTicks = 0 }] } });
        File.WriteAllBytes(saves.GetSlotFilePath(2), LegacyBytes(doc));
        Require(saves.TryLoadGame(2, out var world) && Unlocked("L06") && Unlocked("P07") && ItemManager.Instance.IsUnlocked(InstallationParts.SmallEngineId) &&
            ResearchManager.Instance.GetResearchValue(Transceiver) == 300 - ResearchManager.ResearchValueStep && world!.Money == 0 &&
            world.Inventory.BagEngines == new EngineStock(1, 0) && world.At(LegacyCell(5, 5)) is { PendingPurchase: true } plan && plan.PendingPurchasePrice == 47 &&
            plan.DeliveredParts.IsEmpty && plan.PendingPartsDemand == new InstallationParts(default, 1) && world.At(LegacyCell(7, 5))!.Machine!.UploadTargetSlot == 2,
            "A plan-branch v20 slot lost its paid unlocks, engine deposit, quoted price, uploader target or research decay");
        world!.AdvanceTicks(5);
        Require(world.Inventory.Slot(2) is { Count: 2, Item.PackingLevel: 1 } && saves.SaveCurrentGame() && saves.TryLoadGame(2, out world) &&
            world!.Inventory.BagEngines == new EngineStock(1, 0) && world.At(LegacyCell(5, 5))!.PendingPartsDemand.SmallEngines == 1,
            "Resaving a migrated plan repeated the old deposit refund or lost its pending demand");

        // A compiled box plan records its whole installation: only engines exceeding its shell demand are returned.
        doc.World.Buildings = [new() { Kind = BuildingKind.BoxLv1, PendingPurchase = true, DeliveredEnginesLv1 = 3,
            Box = new() { Definition = new() { ChildLevel1Engines = 1, Devices = [new("packer", new() { Kind = BuildingKind.Packer })] } } }];
        ApplyMigration(doc);
        Require(doc.World.UploadedEnginesLv1 == 1 && doc.World.Buildings.Single().DeliveredEnginesLv1 == 2,
            "Migrating a nested packer refunded a shell deposit or destroyed the surplus level-one engine");
    }

    private static void RemoveBackpack(GameSaveDocument document)
    {
        var nodes = document.Prototypes!.Research;
        nodes.RemoveAll(node => node.Id is "L02" or "L06" or "L09" or "L10");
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
    }

    private static GameSaveDocument PreIrisDocument(SaveManager saves, int version, bool withBackpack = false, bool withPlots = false)
    {
        var document = HistoricalProgressionDocument(saves);
        document.Version = version;
        if (!withPlots) RemovePlots(document);
        document.ResearchQueue = [];
        document.CurrentResearchData = document.StoredResearchData = 0;
        var saved = document.Prototypes!;
        SetLegacyStudy(saved, 42); // An extensively studied transceiver is exhausted under the new decay curve.
        saved.Research.RemoveAll(node => node.Id is "L06" or ResearchManager.DataStorageTechnology);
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

    private static byte[] LegacyBytes(GameSaveDocument document)
    {
        SyncLegacyUnlocks(document);
        return JsonSerializer.SerializeToUtf8Bytes(document, SaveManager.JsonOptions);
    }

    private static void SyncLegacyUnlocks(GameSaveDocument document) =>
        document.UnlockedResearch = document.Prototypes!.Research.Where(node => node.Unlocked).Select(node => node.Id).ToList();

    private static void ApplyMigration(GameSaveDocument document)
    {
        SyncLegacyUnlocks(document);
        PrototypeCatalog.ResetToResources();
        ResearchSaveMigration.Apply(document, PrototypeCatalog.Capture());
    }

    private static bool Unlocked(string id) => ResearchManager.Instance.IsUnlocked(ResearchManager.GetNode(id));

    private static void RejectLegacyPrototypeSnapshots(SaveManager saves)
    {
        var gm = GameManager.Instance;
        var heldWorld = gm.ActiveWorld;
        var oreValue = ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value;
        gm.IsPaused = true;
        foreach (int version in new[] { 6, 9, 10 })
        {
            var document = ReadLegacyBase(saves);
            document.Version = version;
            document.Prototypes!.Items.Single(i => i.Id == ItemManager.CopperOreId).Value = 999;
            if (version < 10)
                document.Prototypes.Items.Single(i => i.Id == ItemManager.SingularityOreId).Id = "singularity_ore";
            string path = saves.GetSlotFilePath(2);
            File.WriteAllText(path, JsonSerializer.Serialize(document, SaveManager.JsonOptions));
            byte[] original = File.ReadAllBytes(path);
            Require(!saves.TryLoadGame(2, out var rejected) && rejected == null, $"Loaded an incompatible v{version} prototype snapshot");
            Require(ReferenceEquals(gm.ActiveWorld, heldWorld) && gm.CurrentSaveSlot == 1 && gm.IsPaused &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == oreValue,
                $"Rejecting a v{version} snapshot changed the active session");
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(original), $"Rejecting a v{version} snapshot rewrote its slot");
        }
    }

	private static void MigrateFourWayLogistics(SaveManager saves)
	{
		var document = LegacyFactory(saves, 1, 30);
		var warehouse = document.Prototypes!.Machines.Single(machine => machine.Kind == BuildingKind.Warehouse);
		warehouse.OutputPorts = warehouse.OutputPorts.Take(1).ToList();
		warehouse.OutputBufferSlots = warehouse.OutputBufferSlots.Take(1).ToList();
		var buyer = document.Prototypes.Machines.Single(machine => machine.Kind == BuildingKind.Buyer);
		buyer.OutputPorts = buyer.OutputPorts.Take(1).ToList();
		buyer.InputBufferSlots = buyer.InputBufferSlots.Take(1).ToList();
		buyer.OutputBufferSlots = buyer.OutputBufferSlots.Take(1).ToList();
		var motor = document.Prototypes.Recipes.Single(recipe => recipe.Id == "electric_motor");
		motor.DurationTicks = 60;
		var diamond = document.Prototypes.Recipes.Single(recipe => recipe.Id == "industrial_diamond");
		diamond.DurationTicks = 120;
		diamond.Inputs[0].Amount = 2;
		document.World.Buildings.Add(new() { Kind = BuildingKind.Processor, CellX = 8, CellY = 8, SelectedRecipeId = diamond.Id,
			Processing = new() { Inputs = [new() { SlotIndex = 0, ItemId = "graphite", Count = 2 }],
				Jobs = [new() { RecipeId = diamond.Id, ItemId = "graphite", DurationTicks = 120, ElapsedTicks = 119 }] } });
		File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(document, SaveManager.JsonOptions));
		Require(saves.TryLoadGame(2, out var world) && world != null, "Could not load a legacy logistics save");
		Require(MachineManager.Instance.Create(BuildingKind.Warehouse).OutputPorts.Count == 4 &&
			MachineManager.Instance.Create(BuildingKind.Buyer).OutputPorts.Count == 4 &&
			MachineManager.Instance.Create(BuildingKind.Buyer).InputBufferSlots.Count == 4 &&
			RecipeManager.Instance.Create("electric_motor").DurationTicks == 30 &&
			RecipeManager.Instance.Create("industrial_diamond").DurationTicks == 160 &&
			RecipeManager.Instance.Create("industrial_diamond").Inputs[0].Amount == 4,
			"Legacy logistics snapshot retained obsolete ports, buffers or recipes");
		var building = saves.ReadSaveDocument(2)!;
		Require(building.Version == 30, "Loading a legacy slot must not silently rewrite its stored document");
		Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out world), "Could not resave the committed diamond batch");
		world!.AdvanceTicks(1);
		Require(world.At(LegacyCell(8, 8)) is { InputCount: 0, OutputCount: 1 } processor && processor.DisplayOutput()?.Id == diamond.Id,
			"Resaving lost the original two-graphite claim or the remaining tick");
	}

    private static void RoundTripTransportSnapshot(SaveManager saves)
    {
        var document = LegacyFactory(saves, 1, 31);
        var manager = MachineManager.Instance;
        var resources = manager.ExportPrototypeSnapshot().ToDictionary(m => (m.Kind, m.Variant));
        foreach (var machine in document.Prototypes!.Machines.Where(m => BuildingDefinition.IsTransportKind(m.Kind)))
        {
            machine.Name = $"Saved {machine.Kind} variant {machine.Variant}";
            machine.Price = 30 + machine.Variant;
            machine.Unlocked = machine.Kind != BuildingKind.Splitter && machine.Variant == 0;
        }
        File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(document, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out _), "Could not load the current transport snapshot");
        foreach (var kind in new[] { BuildingKind.Belt, BuildingKind.Splitter, BuildingKind.Crossing })
        {
            int routes = kind == BuildingKind.Crossing ? 3 : 1;
            Require(manager.VariantCount(kind) == 3 * routes, $"Snapshot lost a {kind} tier");
            for (int variant = 0; variant < 3 * routes; variant++)
            {
                int level = variant / routes + 1;
                var definition = manager.Create(kind, variant);
                var current = resources[(kind, variant)];
                Require(definition.Price == current.Price && definition.TransportLevel == level &&
                    manager.IsUnlocked(kind, variant) == (kind != BuildingKind.Splitter && variant == 0) &&
                    definition.Copy().BaseName == current.Name,
                    $"Legacy transport {kind}:{variant} lost its unlock or replaced current definitions");
            }
        }
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) &&
            manager.Create(BuildingKind.Crossing, 8).BaseName == resources[(BuildingKind.Crossing, 8)].Name &&
            !manager.IsUnlocked(BuildingKind.Crossing, 8) && manager.IsUnlocked(BuildingKind.Crossing, 0),
            "Transport variant locks did not survive resaving");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
