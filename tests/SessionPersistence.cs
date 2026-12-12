using System;
using System.IO;
using System.Text.Json;
using Godot;

public partial class SessionPersistence : Node
{
    public override void _Ready()
    {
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
                bool production = kind is BuildingKind.Cutter or BuildingKind.Furnace or BuildingKind.FurnaceMkII or BuildingKind.ResearchLab or BuildingKind.Market or BuildingKind.Buyer or BuildingKind.Packer or BuildingKind.Unpacker;
                Require(defaults.ShowsProductionLight(building) == production && !preferences.ShowsProductionLight(building),
                    $"Incorrect light eligibility for {kind} without a blueprint");
            }
            Require(Engine.PhysicsTicksPerSecond == BuildingManager.TicksPerSecond && Engine.PhysicsTicksPerSecond == 20,
                "Physics and simulation must use the same fixed rate");
            Require(MachineManager.Instance.GetInfo(BuildingKind.Belt).HalfTransferTicks == 20 && RecipeManager.Instance.GetInfo(RecipeManager.SourceId(ItemManager.WoodId)).DurationTicks == 13, "Applying player preferences changed the simulation timing");
            CheckResourceBoxPersistence();

            gm.StartingFunds = 123;
            Require(saves.TryStartNewSavedSession(1, "Original"), "Could not start saved session");
            var world = gm.ActiveWorld!;
            var fresh = saves.ReadSaveDocument(1)!;
            Require(world.Money == 123 && fresh.World.Money == 123 && fresh.World.WorldTick == 0 && fresh.PlayTimeTicks == 0,
                "New save did not use the configured start state");
            var research = ResearchManager.Instance;
            Require(research.TryEnqueue(ResearchManager.AutoPurchase), "Could not queue buyer research");
            research.ApplyData(5000);
            Require(research.TryEnqueue(ResearchManager.Smelting) && research.TryEnqueue(ResearchManager.Warehousing), "Could not queue rollback fixture");
            research.ApplyData(123);
            research.SetResearchValue(ItemManager.WoodId, 91);
            Require(world.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0), "Could not place buyer");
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
            Require(!MachineManager.Instance.Create(BuildingKind.Buyer).Locked && research.CurrentProject?.Id == ResearchManager.Smelting &&
                research.Queue.Count == 2 && research.Queue[1] == ResearchManager.Warehousing && research.CurrentData == 123 &&
                research.GetResearchValue(ItemManager.WoodId) == 91, "Failed restart lost the active session's research state");
            Require(File.ReadAllBytes(saves.GetSlotFilePath(1)).AsSpan().SequenceEqual(oldBytes), "Write failure changed the original slot");
            Directory.Delete(blockedTarget);
            Require(saves.TrySaveCurrentGameAs(2, "Renamed") && gm.IsPaused && gm.ActiveWorld == world, "Retry did not preserve paused world");
            var committed = saves.ReadSaveDocument(2)!;
            Require(gm.CurrentSaveSlot == 2 && committed.SaveName == "Renamed" && committed.PlayTimeTicks == 350 && committed.World.Money == world.Money, "Save-as retry wrote the wrong session");

            var buyer = committed.World.Buildings[0];
            buyer.InputSlotAcceptedItemIds = null;
            buyer.PurchaseItemId = "unknown-item";
            var restored = FactoryWorld.Deserialize(committed.World);
            restored.AdvanceTicks(13);
            Require(restored.Money == world.Money && restored.At(Vector2I.Zero)!.GetInputSlotAcceptedItemIds(0).Count == 0, "Unknown item charged the buyer");
            buyer.PurchaseItemId = ItemManager.PlankId;
            restored = FactoryWorld.Deserialize(committed.World);
            Require(restored.Money == world.Money, "Loading a selected purchase charged the buyer before the first tick");
            restored.AdvanceTicks(1);
            Require(restored.At(Vector2I.Zero)!.IsProducing && restored.At(Vector2I.Zero)!.DisplayOutput() == null,
                "Selected purchase did not start on the first tick");
            restored.AdvanceTicks(RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.PlankId)).DurationTicks);
            Require(restored.Money == world.Money - ItemManager.Instance.GetInfo(ItemManager.PlankId).Value &&
                restored.At(Vector2I.Zero)!.DisplayOutput()?.Id == ItemManager.PlankId, "Valid purchase was not restored");
            var activeWorld = new FactoryWorld(3, 3, freeBuild: true);
            Require(activeWorld.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0), "Could not place active buyer");
            var activeBuyer = activeWorld.At(Vector2I.Zero)!;
            activeBuyer.SetInputSlotAcceptedItemIds(0, new[] { ItemManager.WoodId });
            activeWorld.AdvanceTicks(1);
            activeBuyer.SetInputSlotAcceptedItemIds(0, new[] { ItemManager.PlankId });
            Require(activeBuyer.IsProducing, "Changing buyer selection cancelled its paid purchase");
            var activeRestore = FactoryWorld.Deserialize(activeWorld.Serialize());
            activeRestore.AdvanceTicks(RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId)).DurationTicks);
            var restoredActiveBuyer = activeRestore.At(Vector2I.Zero)!;
            Require(activeRestore.Money == activeWorld.Money && restoredActiveBuyer.GetInputSlotAcceptedItemIds(0) is [ItemManager.PlankId] &&
                restoredActiveBuyer.DisplayOutput()?.Id == ItemManager.WoodId,
                "Selection change lost the active purchase or restored the wrong recipe");
            restoredActiveBuyer.SetInputSlotAcceptedItemIds(0, Array.Empty<string>());
            var bufferedRestore = FactoryWorld.Deserialize(activeRestore.Serialize());
            bufferedRestore.AdvanceTicks(RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId)).DurationTicks);
            Require(bufferedRestore.Money == activeRestore.Money &&
                bufferedRestore.At(Vector2I.Zero)!.DisplayOutput()?.Id == ItemManager.WoodId,
                "Clearing buyer selection lost or charged again for its restored buffered purchase");

            File.WriteAllText(saves.GetSlotFilePath(3), """
                {"version":4,"playTimeSeconds":17.5,"tickDurationSeconds":2,"travelDurationSeconds":1,
                 "world":{"worldTime":1.25,"remainingToNextTickSeconds":0.1,"money":90}}
                """);
            Require(saves.GetSlotSummary(3).PlayTimeTicks == 350 && saves.TryLoadGame(3, out var migrated) &&
                gm.PlayTimeTicks == 350 && migrated!.CurrentTick == 25, "Legacy clocks were not converted to ticks");
            Require(saves.SaveCurrentGame(), "Could not rewrite a migrated session");
            using var json = JsonDocument.Parse(File.ReadAllBytes(saves.GetSlotFilePath(3)));
            var root = json.RootElement;
            var board = root.GetProperty("world");
            Require(root.GetProperty("playTimeTicks").GetInt64() == 350 && board.GetProperty("worldTick").GetInt64() == 25 &&
                !root.TryGetProperty("playTimeSeconds", out _) && !root.TryGetProperty("tickDurationSeconds", out _) &&
                !root.TryGetProperty("travelDurationSeconds", out _) && !board.TryGetProperty("worldTime", out _) &&
                !board.TryGetProperty("remainingToNextTickSeconds", out _), "Rewritten session retained legacy clocks");
            var inFlightWorld = new FactoryWorld(3, 3, freeBuild: true);
            Require(inFlightWorld.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0), "Could not place in-flight buyer");
            Require(inFlightWorld.TryPlace(BuildingKind.Belt, Vector2I.Right, 0), "Could not place purchase receiver");
            var inFlightBuyer = inFlightWorld.At(Vector2I.Zero)!;
            inFlightBuyer.SetInputSlotAcceptedItemIds(0, new[] { ItemManager.WoodId });
            inFlightWorld.AdvanceTicks(1 + RecipeManager.Instance.GetInfo(RecipeManager.PurchaseId(ItemManager.WoodId)).DurationTicks);
            inFlightBuyer.SetInputSlotAcceptedItemIds(0, new[] { ItemManager.PlankId });
            var inFlightRestore = FactoryWorld.Deserialize(inFlightWorld.Serialize());
            Require(inFlightRestore.HasMovingItems, "Buyer selection change cancelled an in-flight shipment");
            var deliveredBelt = inFlightRestore.At(Vector2I.Right)!;
            inFlightRestore.AdvanceTicks(deliveredBelt.Definition.HalfTransferTicks + 1);
            Require(deliveredBelt.BeltMovingItem?.Id == ItemManager.WoodId && deliveredBelt.GetInputSlot(0).Count == 0,
                "Restored in-flight purchase was rerouted to the newly selected recipe or failed to enter belt motion");

            GD.Print("Session persistence: fixed ticks, legacy migration, save-as rollback, resource stock and active/buffered/in-flight buyer restoration passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
        finally
        {
            saves.SaveDirectoryPath = originalDirectory;
            directory.Delete(recursive: true);
        }
    }

    private static void CheckResourceBoxPersistence()
    {
        foreach (var kind in new[] { BuildingKind.Source, BuildingKind.CopperSource, BuildingKind.IronSource })
        {
            var definition = MachineManager.Instance.Create(kind);
            string id = definition.SourceItemId!;
            int unitValue = ItemManager.Instance.GetInfo(id).Value;
            var source = new PlacedBuilding(definition, Vector2I.Zero, 0, false);
            Require(definition.Price == 0 && definition.PlacementPrice == 10 * unitValue &&
                source.GetInputSlot(0).Count == 10 && source.GetOutputSlot(0).Count == 0,
                $"{kind} must charge for the ten items placed into its input slot");

            source = PlacedBuilding.Deserialize(new BuildingSaveData { Kind = kind, RemainingStock = 3,
                InputBuffer = [], OutputBuffer = [new() { Id = id }] });
            Require(source.GetInputSlot(0).Count == 2 && source.GetOutputSlot(0).Count == 1 &&
                source.RemainingStock == 3 && source.StoredItemValue == 3 * unitValue,
                $"{kind} legacy migration duplicated its staged item");

            var receiver = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Market), Vector2I.Right, 0, false);
            while (source.RemainingStock > 0)
            {
                int remaining = source.RemainingStock;
                source.Process(sourceDue: true);
                source.Process(sourceDue: true); // A blocked output cannot stage a second item.
                source = PlacedBuilding.Deserialize(source.Serialize());
                Require(source.OutputCount == 1 && source.InputCount == remaining - 1 &&
                    source.RemainingStock == remaining && source.StoredItemValue == remaining * unitValue,
                    $"{kind} did not preserve the input/output split across a save");
                var item = source.BeginDelivery(0, source.OutputBuffer[0]);
                receiver.ReserveInput(0, item);
                Require(source.StoredItemValue == remaining * unitValue && receiver.StoredItemValue == 0,
                    $"{kind} lost ownership before delivery");
                source.CompleteOutputDelivery(0, item);
                receiver.AcceptDelivery(0, item);
                int balance = 0;
                var market = receiver.Machine!;
                market.Start(ref balance);
                Require(source.RemainingStock == remaining - 1 && market.DrainFunds() == unitValue,
                    $"{kind} did not transfer exactly one item");
            }
            Require(PlacedBuilding.Deserialize(source.Serialize()).RemainingStock == 0,
                $"Loading an exhausted {kind} replenished its stock");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
