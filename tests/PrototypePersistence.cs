using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class PrototypePersistence : Node
{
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
            ResearchSystem.BuildStation(originalWorld, new(8, 6));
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
            PrototypeCatalog.Restore(changed);
            research.SetResearchValue("gravity_wave_transceiver", 42);
            Require(saves.SaveCurrentGame(), "Cannot save session progress");
            var savedDocument = saves.ReadSaveDocument(1)!;
            Require(savedDocument.ResearchValues != null &&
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
            Require(loaded!.At(new(6, 6))!.Definition.Price == baseline.Machines.Single(m => m.Kind == BuildingKind.Furnace).Price &&
                loaded.At(new(6, 6))!.GetInputSlot(0).Item?.Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "World was reconstructed without current resource definitions");
            RequireResourceDefinitions(baseline);
            Require(research.ExportUnlocks().ToHashSet().SetEquals(savedDocument.UnlockedResearch!), "Load lost completed research");

            Credits funds = 0;
            loaded.At(new(6, 6))!.Machine!.Start(ref funds);
            Require(!loaded.At(new(6, 6))!.IsProducing, "Locked recipe started production");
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
            loaded.At(new(6, 6))!.Machine!.Start(ref funds);
            Require(loaded.At(new(6, 6))!.ProcessingDurationTicks == baseline.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks,
                "New batch ignored the recipe duration");
            Require(saves.SaveCurrentGame(), "Cannot save newly unlocked active process");
			ItemManager.Instance.SetUnlocked(ItemManager.CopperOreId, false);
			RecipeManager.Instance.SetUnlocked(RecipeManager.CopperSmeltingId, false);
			Require(saves.SaveCurrentGame() && saves.TryLoadGame(1, out loaded) && loaded!.At(new(6, 6))!.IsProducing,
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
            Require(ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value &&
                RecipeManager.Instance.Create(RecipeManager.CopperSmeltingId).DurationTicks == baseline.Recipes.Single(r => r.Id == RecipeManager.CopperSmeltingId).DurationTicks &&
                MachineManager.Instance.Create(BuildingKind.Buyer).Locked,
                "Menu retained session research state or definitions");
            Require(saves.TryLoadGame(1, out _) && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "Menu reset changed the current resource definitions");
            Require(saves.TryStartNewSavedSession(3, "fresh B") && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "New game inherited another session's prototypes");
            Require(saves.TryLoadGame(1, out _) && ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == baseline.Items.Single(i => i.Id == ItemManager.CopperOreId).Value,
                "Switching save slots changed the active resource catalog");
            RejectUnsupportedVersions(saves);
            GD.Print("Persistence: session research values, rollback, slot isolation and version rejection passed.");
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
        saved.World.Money = 17;
        File.WriteAllBytes(saves.GetSlotFilePath(1), JsonSerializer.SerializeToUtf8Bytes(saved, SaveManager.JsonOptions));

        Require(saves.TryLoadGame(1, out var world) && world!.Money == 17 && ResearchManager.Nodes.All(research.IsUnlocked) &&
            world.Inventory.SlotCount == 8 && world.Inventory.StackCapacity == 20 && research.Queue.Count == 0 &&
            MachineManager.Instance.IsUnlocked(BuildingKind.ResearchLab), "Debug load restored locks or charged for automatic research grants");
    }
#endif

    private static void RejectUnsupportedVersions(SaveManager saves)
    {
        var gm = GameManager.Instance;
        var heldWorld = gm.ActiveWorld;
        var oreValue = ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value;
        gm.IsPaused = true;
        foreach (int version in new[] { 2, 21, 31, 33 })
        {
            var document = saves.ReadSaveDocument(1)!;
            document.Version = version;
            string path = saves.GetSlotFilePath(2);
            File.WriteAllText(path, JsonSerializer.Serialize(document, SaveManager.JsonOptions));
            byte[] original = File.ReadAllBytes(path);
            Require(saves.GetSlotSummary(2) is { IsIncompatible: true } && !saves.TryLoadGame(2, out var rejected) && rejected == null,
                $"Loaded an unsupported v{version} save");
            Require(ReferenceEquals(gm.ActiveWorld, heldWorld) && gm.CurrentSaveSlot == 1 && gm.IsPaused &&
                ItemManager.Instance.GetInfo(ItemManager.CopperOreId).Value == oreValue,
                $"Rejecting a v{version} save changed the active session");
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(original), $"Rejecting a v{version} save rewrote its slot");
        }
    }
    private static bool Unlocked(string id) => ResearchManager.Instance.IsUnlocked(ResearchManager.GetNode(id));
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

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
