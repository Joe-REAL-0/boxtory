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
            Require(saves.TryStartNewSavedSession(1, "snapshot A"), "New session failed");
            var originalWorld = gm.ActiveWorld!;
            MachineManager.Instance.Grant(BuildingKind.Furnace);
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
            var grant = changed.Research.Single(n => n.Id == ResearchManager.Smelting);
            grant.Items.Add(ItemManager.CopperIngotId);
            grant.Recipes.Add(RecipeManager.CopperSmeltingId);
            PrototypeCatalog.Restore(changed);
            ResearchManager.Instance.SetResearchValue(ItemManager.CopperOreId, 42);
            Require(saves.SaveCurrentGame(), "Cannot save prototype changes");
            var savedDocument = saves.ReadSaveDocument(1)!;
            Require(savedDocument.Prototypes != null && savedDocument.Prototypes.Items.Single(i => i.Id == ItemManager.CopperOreId).Value == 17,
                "Save omitted current prototype values");
            string json = File.ReadAllText(saves.GetSlotFilePath(1));
            Require(!json.Contains("nativeInstance") && !json.Contains("resourcePath"), "Save serialized Godot object internals");

            PrototypeCatalog.ResetToResources();
            Require(saves.TryLoadGame(1, out var loaded) && loaded != null, "Cannot load prototype snapshot");
            Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == 17 && ResearchManager.Instance.GetResearchValue(ItemManager.CopperOreId) == 42,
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
            Require(ResearchManager.Instance.TryEnqueue(ResearchManager.Smelting), "Could not enqueue unlock fixture");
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
            LegacyTransportSnapshot(saves);
            LegacySingularitySource(saves);
            GD.Print("Prototype persistence: full snapshots, research item/recipe grants, pre-world restore, load/new-game rollback, mandatory menu autosave, resource reset and slot isolation passed.");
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

    private static void LegacySingularitySource(SaveManager saves)
    {
        const BuildingKind source = BuildingKind.SingularityOreSource;
        string recipeId = RecipeManager.SourceId(ItemManager.SingularityOreId);
        foreach (bool unlocked in new[] { false, true })
        {
            var document = saves.ReadSaveDocument(1)!;
            document.Version = 9;
            var prototypes = document.Prototypes!;
            prototypes.Machines.RemoveAll(m => m.Kind == source);
            prototypes.Recipes.RemoveAll(r => r.Id == recipeId);
            var smelting = prototypes.Research.Single(r => r.Id == ResearchManager.Smelting);
            smelting.Buildings.Remove(source);
            smelting.Unlocked = unlocked;
            File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(document, SaveManager.JsonOptions));
            Require(saves.TryLoadGame(2, out _) && MachineManager.Instance.Create(source).Locked == !unlocked,
                "A v9 save did not inherit the singularity source unlock from Smelting");
            if (unlocked) continue;
            var research = ResearchManager.Instance;
            Require(research.TryEnqueue(ResearchManager.Smelting), "Could not start Smelting on the migrated save");
            research.ApplyData(smelting.RequiredData);
            Require(!MachineManager.Instance.Create(source).Locked, "Completing Smelting did not unlock the migrated source");
        }
    }

    private static void LegacyTransportSnapshot(SaveManager saves)
    {
        var document = saves.ReadSaveDocument(1)!;
        document.Version = 6;
        var machines = document.Prototypes!.Machines;
        machines.RemoveAll(m => m.Kind switch
        {
            BuildingKind.Belt or BuildingKind.Splitter => m.Variant > 0,
            BuildingKind.Crossing => m.Variant >= 3,
            _ => false,
        });
        foreach (var m in machines.Where(m => BuildingDefinition.IsTransportKind(m.Kind)))
        {
            m.Name = $"Saved {m.Kind} route {m.Variant}";
            m.Price = 30 + m.Variant;
            m.Unlocked = m.Kind != BuildingKind.Splitter && m.Variant != 1;
        }
        File.WriteAllText(saves.GetSlotFilePath(2), JsonSerializer.Serialize(document, SaveManager.JsonOptions));
        Require(saves.TryLoadGame(2, out _), "Could not load the version-six machine snapshot");
        var manager = MachineManager.Instance;
        foreach (var kind in new[] { BuildingKind.Belt, BuildingKind.Splitter, BuildingKind.Crossing })
        {
            int routes = kind == BuildingKind.Crossing ? 3 : 1;
            Require(manager.VariantCount(kind) == 3 * routes, $"Migration did not restore every {kind} tier");
            for (int variant = 0; variant < 3 * routes; variant++)
            {
                int route = variant % routes, level = variant / routes + 1;
                var definition = manager.Create(kind, variant);
                Require(definition.Price == 30 + route && definition.TransportLevel == level &&
                    manager.IsUnlocked(kind, variant) == (kind != BuildingKind.Splitter && route != 1) &&
                    definition.Copy().Name == $"Saved {kind} route {route} Lv.{level}",
                    $"Migration or copying lost the saved prototype for {kind}:{variant}");
            }
        }
        Require(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) &&
            manager.Create(BuildingKind.Crossing, 8).Name == "Saved Crossing route 2 Lv.3",
            "Resaving a migrated prototype duplicated its level suffix");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
