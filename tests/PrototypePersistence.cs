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
            MigrateLegacyResearch(saves);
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
        var old = saves.ReadSaveDocument(1)!;
        old.Version = 12;
        old.World.Width = old.World.Height = 5;
        old.World.PurchasedPlots = null;
        foreach (var building in old.World.Buildings) { building.CellX -= 5; building.CellY -= 5; }
        var nodes = old.Prototypes!.Research;
        string[] expansion = ["T01", "T02", "T03", "T04"];
        nodes.RemoveAll(node => expansion.Contains(node.Id));
        var custom = nodes.Single(node => node.Id == "P03");
        custom.Column = 12;
        custom.Description = "Saved industry layout";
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
        Require(saves.SaveCurrentGame(), "Could not save in-progress expansion research");
        var industrial = saves.ReadSaveDocument(2)!;
        industrial.World.PurchasedPlots = 128;
        for (int i = 0; i < expansion.Length; i++)
        {
            var study = industrial.Prototypes!.Research.Single(node => node.Id == expansion[i]);
            study.Description = "开放初始厂区指定方向的两块土地。";
            study.Category = ResearchCategory.Industry;
            study.Column = 13 + i; // P03 already occupies industrial column 12 in this slot.
        }
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(industrial, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var upgraded) && expansion.Select(ResearchManager.GetNode).All(node =>
                node.Category == ResearchCategory.Trade && node.Description.Contains("购买机会")) &&
            research.UnlockedLandPairs == 1 && research.CurrentProject?.Id == "T02" && research.CurrentData == 123 &&
            upgraded!.OwnsPlot(7) && upgraded.AvailablePlotPurchases == 1 && upgraded.CanPurchasePlot(3) &&
            ResearchManager.GetNode("L05").Column == 13, "Loading an expansion chain lost its progress, opportunities or descriptions");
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
            research.Queue.SequenceEqual(new[] { "K06", "L05" }) && research.CurrentData == 987 && research.StoredData == 0,
            "Migration lost legacy box technology, queue order or in-progress research");
        Require(ItemManager.Instance.IsUnlocked(crystal) && RecipeManager.Instance.GetInfo("singularity_wafer").Inputs
            .Any(input => input.ResourceId == crystal), "Migration did not add the refined crystal or update wafer manufacturing");
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(legacy) && saves.SaveCurrentGame() &&
            saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion && research.UnlockedLandPairs == 0 && research.TryEnqueue("T01"),
            "Migration rewrote the source before saving or did not preserve access to expansion research");
    }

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
