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
            Require(originalWorld.TryPlace(BuildingKind.ResearchLab, new(3, 1), 0) &&
                originalWorld.At(new(3, 1)) is { PendingPurchase: false }, "Could not build a paid research station");
            Require(originalWorld.TryPlace(BuildingKind.Furnace, new(1, 1), 0), "Cannot create saved machine");
            Require(originalWorld.At(new(1, 1))!.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Cannot configure saved machine");
            Require(originalWorld.At(new(1, 1))!.Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId)), "Cannot stage saved inventory");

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
            Require(loaded!.At(new(1, 1))!.Definition.Price == 77 && loaded.At(new(1, 1))!.GetInputSlot(0).Item?.Value == 17,
                "World reconstructed before saved prototypes were applied");
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, true);
			int itemLockFunds = 0;
			loaded.At(new(1, 1))!.Machine!.Start(ref itemLockFunds);
			Require(!loaded.At(new(1, 1))!.IsProducing, "Unlocked recipe produced a locked item");
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
            int funds = 0;
            loaded.At(new(1, 1))!.Machine!.Start(ref funds);
            Require(!loaded.At(new(1, 1))!.IsProducing, "Locked recipe started production");
            var restoredGrant = ResearchManager.GetNode("K04");
            Require(restoredGrant.Description == grant.Description && restoredGrant.Category == grant.Category && restoredGrant.Column == grant.Column,
                "Load lost research prototype metadata");
            Require(research.TryEnqueue("K04"), "Could not enqueue unlock fixture");
            ResearchManager.Instance.ApplyData(grant.RequiredData);
            Require(ItemManager.Instance.IsUnlocked(ItemManager.CopperIngotId) && RecipeManager.Instance.IsUnlocked(RecipeManager.CopperSmeltingId),
                "Research did not unlock both item and recipe");
            loaded.At(new(1, 1))!.Machine!.Start(ref funds);
            Require(loaded.At(new(1, 1))!.ProcessingDurationTicks == 75, "Unlocked process ignored saved recipe prototype");
            Require(saves.SaveCurrentGame(), "Cannot save newly unlocked active process");
			ItemManager.Instance.SetUnlocked(ItemManager.CopperOreId, false);
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
			Require(saves.SaveCurrentGame() && saves.TryLoadGame(1, out loaded) && loaded!.At(new(1, 1))!.IsProducing,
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
            MigratePreBackpackSave(saves);
            MigrateExistingBackpack(saves);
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
        var old = saves.ReadSaveDocument(1)!;
        old.Version = 12;
        old.World.Inventory = null;
        old.Prototypes!.Research.RemoveAll(node => node.Id is "L02" or "L09" or "L10");
        old.World.Money = 215;
        old.ResearchQueue = ["K05"];
        old.CurrentResearchData = 123;
        old.StoredResearchData = 0;
        string path = saves.GetSlotFilePath(2);
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions);
        File.WriteAllBytes(path, original);

        var research = ResearchManager.Instance;
        Require(!saves.GetSlotSummary(2).IsIncompatible && saves.TryLoadGame(2, out _) &&
            File.ReadAllBytes(path).AsSpan().SequenceEqual(original) &&
            research.CurrentProject?.Id == "K05" && research.CurrentData == 123 &&
            ResearchManager.GetNode("K04").Description == "Saved prototype description" &&
            research.BackpackSlotCount == 0 && research.BackpackStackCapacity == 10,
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
        var old = saves.ReadSaveDocument(1)!;
        old.Version = 13;
        old.Prototypes!.Research.RemoveAll(node => node.Id == "L02");
        old.Prototypes.Research.Single(node => node.Id == "L09").Prerequisites.Remove("L02");
        old.World.Inventory = new() { Slots = [new() { ItemId = ItemManager.IronOreId, Count = 4 }] };
        string path = saves.GetSlotFilePath(2);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out var world) && world!.Inventory.Slot(0) is { Count: 4, Item.Id: ItemManager.IronOreId } &&
            world.Inventory.SlotCount == 4 && world.Money == old.World.Money, "Migration charged for or lost an existing backpack");
        old.World.Inventory = null;
        old.ResearchQueue = ["L09"];
        old.CurrentResearchData = 271;
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(old, SaveManager.JsonOptions));
        var research = ResearchManager.Instance;
        Require(saves.TryLoadGame(2, out _) && research.BackpackSlotCount == 4 && research.CurrentProject?.Id == "L09" &&
            research.CurrentData == 271, "Migration lost the in-progress expansion of an empty backpack");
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
            saves.ReadSaveDocument(2)!.Version == SaveManager.CurrentSaveVersion, "Migration rewrote the source before saving or failed to persist the new version");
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
