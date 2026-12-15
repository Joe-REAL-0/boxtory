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
            RoundTripTransportSnapshot(saves);
            MigratePreExpansionResearch(saves);
            MigrateMainlineFloor(saves);
            MigratePreCrateVariantsSave(saves);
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

    private static void MigratePreExpansionResearch(SaveManager saves)
    {
        var old = PreEngineDocument(saves, SaveManager.PreEngineSaveVersion);
        old.World.Width = old.World.Height = 5;
        old.World.PurchasedPlots = null;
        foreach (var building in old.World.Buildings) { building.CellX -= 5; building.CellY -= 5; }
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
        var industrial = PreEngineDocument(saves, SaveManager.PreCrateVariantsSaveVersion);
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
        old.World.Width = old.World.Height = 5;
        old.World.PurchasedPlots = null;
        old.World.UploadedEnginesLv2 = 2;
        foreach (var building in old.World.Buildings) { building.CellX -= 5; building.CellY -= 5; }
        old.Prototypes!.Research.RemoveAll(node => node.Id is "T01" or "T02" or "T03" or "T04");
        var buyer = old.Prototypes.Research.Single(node => node.Id == "L05");
        buyer.Column = 13; // Custom position in a mainline slot; T01 must not displace it.
        old.ResearchQueue = ["L05"];
        old.CurrentResearchData = 987;
        old.StoredResearchData = 456;
        File.WriteAllBytes(saves.GetSlotFilePath(2), JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out var world) && world!.At(new(6, 6))?.Kind == BuildingKind.Furnace &&
            world.PurchasedPlotCount == 0 && world.UploadedEngines.Level2 == 2 && research.UnlockedLandPairs == 0 &&
            ResearchManager.GetNode("L05").Column == 13 && ResearchManager.GetNode("T01").Column > 13 &&
            research.CurrentProject?.Id == "L05" && research.CurrentData == 987 && research.StoredData == 456,
            "A mainline v15 slot lost its floor, engines, custom layout or iris-era research progress");
    }

    private static void MigratePreCrateVariantsSave(SaveManager saves)
    {
        var old = PreIrisDocument(saves, SaveManager.PreCrateVariantsSaveVersion);
        var prototypes = old.Prototypes!;
        var buyer = prototypes.Research.Single(node => node.Id == "L05");
        buyer.Column = 13;
        buyer.Prerequisites = ["K04", "L03"];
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

    private static void MigrateLegacyResearch(SaveManager saves)
    {
        var old = saves.ReadSaveDocument(1)!;
        old.Version = 11;
        string[] completed = ["f0", "f1", "f2", "f3", "r1"];
        old.UnlockedResearch = [.. completed];
        old.ResearchQueue = ["r2", "r_b2"];
        old.CurrentResearchData = 987;
        var prototypes = old.Prototypes!;
        prototypes.Research = completed.Select(id => new ResearchPrototypeSnapshot { Id = id, Unlocked = true }).ToList();
        const string crystal = "refined_singularity_crystal";
        prototypes.Items.RemoveAll(item => item.Id == crystal);
        prototypes.Recipes.RemoveAll(recipe => recipe.Outputs.Any(output => output.ResourceId == crystal));
        prototypes.Recipes.Single(recipe => recipe.Id == "singularity_wafer").Inputs
            .Single(input => input.ResourceId == crystal).ResourceId = ItemManager.SingularityOreId;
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
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(legacy) && saves.SaveCurrentGame() &&
            saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && research.UnlockedLandPairs == 0 && research.TryEnqueue("T01"),
            "Migration rewrote the source before saving or did not preserve access to expansion research");
    }

    private static GameSaveDocument PreEngineDocument(SaveManager saves, int version)
    {
        var old = saves.ReadSaveDocument(1)!;
        old.Version = version;
        var prototypes = old.Prototypes!;
        var newItems = new[] { "folding_engine", "folding_engine_mk2", "industrial_diamond", "array_tuner", "folding_iris" }.ToHashSet();
        var newRecipes = prototypes.Recipes.Where(r => newItems.Contains(r.Id) || r.Id == "folding_engine_iris" || r.Id.StartsWith("upload:", StringComparison.Ordinal))
            .Select(r => r.Id).ToHashSet();
        prototypes.Items.RemoveAll(i => newItems.Contains(i.Id));
        prototypes.Recipes.RemoveAll(r => newRecipes.Contains(r.Id));
        prototypes.Machines.RemoveAll(m => m.Kind == BuildingKind.Uploader);
        prototypes.Machines.RemoveAll(m => m.Variant != 0 && !string.IsNullOrEmpty(m.SourceItemId));
        foreach (var machine in prototypes.Machines)
        {
            machine.RecipeIds.RemoveAll(newRecipes.Contains);
            machine.AcceptedItemIds.RemoveAll(newItems.Contains);
            if (machine.Kind == BuildingKind.BoxLv2) machine.Price = 140;
        }
        prototypes.Research.RemoveAll(n => n.Id is "P04" or "P05" or "P06" or "M26");
        var nodes = prototypes.Research.ToDictionary(node => node.Id);
        var transceiver = nodes["M25"];
        transceiver.Id = "K02";
        transceiver.Category = ResearchCategory.Main;
        transceiver.Prerequisites.Add("K01");
        nodes["K03"].Prerequisites = ["K02"];
        nodes["K04"].Prerequisites = ["K03"];
        nodes["K04"].RequiredData = 3000;
        nodes["K05"].Prerequisites = ["K04"];
        nodes["K05"].RequiredData = 2000;
        nodes["K06"].Prerequisites = ["K05"];
        nodes["K06"].RequiredData = 7500;
        nodes["M19"].Category = ResearchCategory.Resource;
        nodes["M19"].Prerequisites = ["K03"];
        nodes["M20"].Prerequisites = ["K03"];
        nodes["M28"].Prerequisites = ["K06", "M22"];
        nodes["L05"].Prerequisites = ["K04", "L03"];
        foreach (var (id, column) in new (string, int)[]
        {
            ("K05", 13), ("K06", 14), ("K07", 16), ("M19", 12), ("M20", 13), ("M22", 14), ("M28", 15), ("L05", 13)
        }) nodes[id].Column = column;
        if (version == SaveManager.PreEngineSaveVersion)
            prototypes.Research.RemoveAll(node => node.Id is "T01" or "T02" or "T03" or "T04");
        else nodes["T01"].Column = 12;
        return old;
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
            world.Money == 200 && world.UploadedEngines.Total == 0 && world.RemovalRefund(world.At(new(5, 5))!) == 0,
            "Loading a pre-engine world charged or refunded its existing box shell");
        var research = ResearchManager.Instance;
        Require(research.IsUnlocked(ResearchManager.GetNode("P04")) && research.IsUnlocked(ResearchManager.GetNode("P05")) &&
            !research.IsUnlocked(ResearchManager.GetNode("K07")) && MachineManager.Instance.IsUnlocked(BuildingKind.Uploader) &&
            MachineManager.Instance.GetInfo(BuildingKind.Assembler).CanSelectRecipe(RecipeManager.Instance.Create("folding_engine_mk2")),
            "The existing box tier did not receive its engine technology and manufacturing path");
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
            Require(world!.Money == 211 && world.UploadedEngines.Level1 == 1 &&
                world.At(new(7, 5)) is { IsProducing: true, ProcessingElapsedTicks: 9, ProcessingDurationTicks: 75 } &&
                world.At(new(5, 5)) is { IsProducing: true, ProcessingElapsedTicks: 9, InputCount: 100 } &&
                MachineManager.Instance.Create(BuildingKind.Packer).Price == 47 &&
                RecipeManager.Instance.GetInfo("box_housing").Inputs.Single().Amount == 1,
                "Migration changed existing machine work, deployment balance or inactive housing quantity");
            Require(MachineManager.Instance.GetInfo(BuildingKind.Assembler).CanSelectRecipe(RecipeManager.Instance.Create("folding_engine_iris")) &&
                MachineManager.Instance.GetInfo(BuildingKind.Warehouse).AcceptedItemIds.Contains("folding_iris") &&
                !MachineManager.Instance.GetInfo(BuildingKind.Uploader).AcceptedItemIds.Contains("folding_iris"),
                "Migration did not integrate the iris manufacturing and transport models");
            Require(!research.TryEnqueue("P05") && ItemManager.Instance.IsUnlocked("gold_ingot") &&
                MachineManager.Instance.IsUnlocked(BuildingKind.GoldSource, 2), "Early gold access lost its unlocks or bypassed the P05 gate");
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(source), "Loading the cutover rewrote the source save");
            Require(saves.SaveCurrentGame() && saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && saves.TryLoadGame(2, out world) &&
                research.Queue.SequenceEqual(new[] { "K05", "L05" }) && research.CurrentData == 123 && world!.UploadedEngines.Level1 == 1,
                "Resaving repeated the iris split or retrocharged the installed packer");
            world!.AdvanceTicks(31);
            Require(world.At(new(5, 5))!.DisplayOutput()?.PackingLevel == 1 && world.UploadedEngines.Level1 == 1 && world.Money == 211,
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
        var shell = PreIrisDocument(saves, SaveManager.LegacyResearchSaveVersion);
        shell.Prototypes!.Research = [new() { Id = "f0", Unlocked = true }, new() { Id = "f2", Unlocked = true }];
        ApplyMigration(shell);
        Require(shell.Prototypes.Research.Single(node => node.Id == "M18").Unlocked && shell.Prototypes.Research.Single(node => node.Id == "M19").Unlocked &&
            !shell.Prototypes.Research.Single(node => node.Id == "K03").Unlocked && !shell.Prototypes.Research.Single(node => node.Id == "K04").Unlocked &&
            shell.Prototypes.Items.Single(item => item.Id == "copper_heat_sink").Unlocked,
            "Legacy f2 lost its material processes or received unearned station/box milestones");

        var gold = PreIrisDocument(saves, SaveManager.LegacyResearchSaveVersion);
        gold.Prototypes!.Research = [new() { Id = "f3", Unlocked = true }];
        ApplyMigration(gold);
        Require(gold.Prototypes.Research.Single(node => node.Id == "M20").Unlocked && gold.Prototypes.Research.Single(node => node.Id == "M22").Unlocked &&
            !gold.Prototypes.Research.Single(node => node.Id == "K05").Unlocked,
            "Legacy f3 received packing while preserving its early gold line");

        var completed = PreIrisDocument(saves, SaveManager.LegacyResearchSaveVersion);
        completed.Prototypes!.Research = new[] { "f0", "f1", "f2", "f3", "r1", "r2" }
            .Select(id => new ResearchPrototypeSnapshot { Id = id, Unlocked = true }).ToList();
        completed.ResearchQueue = ["r2", "r_b1"];
        completed.CurrentResearchData = 321;
        completed.StoredResearchData = 9;
        ApplyMigration(completed);
        Require(completed.Prototypes.Research.Where(node => node.Id is "P06" or "M26" or "P05" or "K06").All(node => node.Unlocked) &&
            completed.Prototypes.Items.Where(item => item.Id is "industrial_diamond" or "basic_control_board" or "folding_engine_mk2").All(item => item.Unlocked) &&
            completed.ResearchQueue!.SequenceEqual(new[] { "L04" }) && completed.CurrentResearchData == 0 && completed.StoredResearchData == 330 &&
            !completed.Prototypes.Research.Single(node => node.Id == "K07").Unlocked,
            "Legacy r2 lost advanced manufacturing, head overflow or the unpaid finale");

        var packer = PreIrisDocument(saves, SaveManager.LegacyResearchSaveVersion);
        packer.Prototypes!.Research = new[] { "f0", "f1", "f2", "f3", "r1" }
            .Select(id => new ResearchPrototypeSnapshot { Id = id, Unlocked = true }).ToList();
        packer.ResearchQueue = ["r_b2", "r_b2", "r_b1"];
        packer.CurrentResearchData = 1750;
        ApplyMigration(packer);
        Require(packer.Prototypes.Research.Single(node => node.Id == "P06").Unlocked && !packer.Prototypes.Research.Single(node => node.Id == "K05").Unlocked &&
            packer.ResearchQueue!.SequenceEqual(new[] { "K05", "L05", "L04" }) && packer.CurrentResearchData == 1250,
            "Legacy packing queue did not split in order or applied duplicate progress");
    }

    private static GameSaveDocument PreIrisDocument(SaveManager saves, int version)
    {
        var document = saves.ReadSaveDocument(1)!;
        document.Version = version;
        document.World.Width = document.World.Height = 5;
        document.World.PurchasedPlots = null;
        foreach (var building in document.World.Buildings) { building.CellX -= 5; building.CellY -= 5; }
        document.ResearchQueue = [];
        document.CurrentResearchData = document.StoredResearchData = 0;
        var saved = document.Prototypes!;
        string[] newRecipes = ["folding_iris", "folding_engine_iris"];
        saved.Items.RemoveAll(item => item.Id == "folding_iris");
        saved.Recipes.RemoveAll(recipe => newRecipes.Contains(recipe.Id));
        saved.Research.RemoveAll(node => node.Id is "P06" or "M26" or "T01" or "T02" or "T03" or "T04");
        foreach (var machine in saved.Machines)
        {
            machine.AcceptedItemIds.Remove("folding_iris");
            machine.RecipeIds.RemoveAll(newRecipes.Contains);
        }
        if (version == SaveManager.PreCrateVariantsSaveVersion)
            saved.Machines.RemoveAll(machine => machine.Variant != 0 && !string.IsNullOrEmpty(machine.SourceItemId));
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
