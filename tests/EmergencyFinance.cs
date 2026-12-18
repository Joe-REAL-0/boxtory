using System;
using System.IO;
using System.Threading.Tasks;
using Godot;

public partial class EmergencyFinance : Node
{
    public override async void _Ready()
    {
        TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
        var saves = SaveManager.Instance;
        var directory = Directory.CreateTempSubdirectory("boxtory-finance-");
        string originalDirectory = saves.SaveDirectoryPath;
        var game = GameManager.Instance;
        Credits startingFunds = game.StartingFunds;
        try
        {
            saves.SaveDirectoryPath = directory.FullName;
            FinanceAssets.Check();
            CheckStartingEconomy(saves, game);
            CheckLoanLedger(saves, game);
            CheckProductionRepayment(saves, game);
            await CheckExhaustedLoan(saves, game);
            await CheckWorkshop(saves, game);
            GD.Print("Emergency finance: rolling net, research spend, loan eligibility and settlement, HUD, slot refusal and exhausted-loan recovery passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
        finally
        {
            game.EndSession();
            game.StartingFunds = startingFunds;
            saves.SaveDirectoryPath = originalDirectory;
            directory.Delete(recursive: true);
        }
    }

    private static void CheckStartingEconomy(SaveManager saves, GameManager game)
    {
        Require(game.StartingFunds == 200, "New sessions must start with 200 credits");
        var research = ResearchManager.Instance;
        foreach (string id in new[] { "P02", "P03", "L02", "K01" })
        {
            Require(saves.TryStartNewSavedSession(1, "startup research"), "Could not start the economy fixture");
            var world = game.ActiveWorld!;
            var node = ResearchManager.GetNode(id);
            Require(world.Money == 200 && saves.ReadSaveDocument(1)!.World.Money == 200 &&
                node.RequiredFunds >= 220 && research.TryEnqueue(id), $"Invalid opening balance or technology price for {id}");
            world.AdvanceTicks(240);
            Require(world.Money == 0 && research.CurrentProgress == 200 && !research.IsUnlocked(node),
                $"Starting funds alone unlocked {id}");
            world = SaveAndReload(saves, 1);
            Require(world.Money == 0 && research.CurrentProject?.Id == id && research.CurrentProgress == 200 && !research.IsUnlocked(node),
                $"Reload lost saved spending or unlocked {id}");
            int remaining = node.RequiredFunds - research.CurrentProgress;
            world.CreditPlayerSale(remaining - 1);
            world.AdvanceTicks(remaining);
            Require(world.Money == 0 && research.CurrentProgress == node.RequiredFunds - 1 && !research.IsUnlocked(node),
                $"{id} unlocked before receiving its full credit cost");
            world.CreditPlayerSale(1);
            world.AdvanceTicks(1);
            Require(world.Money == 0 && research.IsUnlocked(node) && research.Queue.Count == 0,
                $"Sale income did not complete {id} at its exact cost");
        }
        game.EndSession();
    }

    private static void CheckLoanLedger(SaveManager saves, GameManager game)
    {
        var fresh = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 64 });
        fresh.AdvanceTicks(19);
        Require(!fresh.ShouldOfferEmergencyLoan && !fresh.TryAcceptEmergencyLoan(), "Low starting funds bypassed the complete one-second observation window");
        fresh.AdvanceTicks(1);
        Require(fresh.ShouldOfferEmergencyLoan, "Low starting funds did not qualify on tick 20");

        game.StartingFunds = 68;
        Require(saves.TryStartNewSavedSession(1, "loan ledger"), "Could not start the finance fixture");
        var world = game.ActiveWorld!;
        world.AdvanceTicks(20);
        Require(world.TrySpend(3) && world.Money == 65 && !world.ShouldOfferEmergencyLoan, "Exact starter-line funds must not qualify");
        Require(world.TrySpend(2) && world.ShouldOfferEmergencyLoan, "Spending below the starter-line cost did not qualify");
        world.CreditPlayerSale(2);
        Require(world.TrySpend(5) && world.Money == 60 && world.NetCreditsPerSecond == -8 && !world.ShouldOfferEmergencyLoan,
            "A genuine receipt was lost behind larger same-tick spending");
        world.AdvanceTicks(19);
        world = SaveAndReload(saves, 1);
        Require(world.NetCreditsPerSecond == -8 && !world.ShouldOfferEmergencyLoan, "Reload lost the rate or reset the age of the receipt");
        world.AdvanceTicks(1);
        Require(world.NetCreditsPerSecond == 0 && world.ShouldOfferEmergencyLoan, "The 20-tick window did not expire exactly on schedule");
        Require(world.TryAcceptEmergencyLoan() && !world.TryAcceptEmergencyLoan() && world.HasEmergencyLoan && !world.ShouldOfferEmergencyLoan &&
            world.Money == 160 && world.NetCreditsPerSecond == 100 && world.Earned == 2,
            "The loan was duplicated, counted as earnings or immediately repaid from its own proceeds");
        world = SaveAndReload(saves, 1);
        world.AdvanceTicks(19);
        Require(world.HasEmergencyLoan && world.Money == 160 && world.NetCreditsPerSecond == 100, "Reload lost liability or shortened its rate window");
        world.AdvanceTicks(1);
        Require(world.HasEmergencyLoan && world.NetCreditsPerSecond == 0 && world.TrySpend(99) && !world.ShouldOfferEmergencyLoan && !world.TryAcceptEmergencyLoan(),
            "Merely ticking while solvent repaid the loan or spending the principal admitted another loan");
        world.CreditPlayerSale(58);
        Require(world.HasEmergencyLoan && world.Money == 119 && world.NetCreditsPerSecond == -41, "The loan was repaid below 120 credits");
        world.CreditPlayerSale(1);
        Require(!world.HasEmergencyLoan && world.Money == 0 && world.NetCreditsPerSecond == -160 && world.Earned == 61 && !world.ShouldOfferEmergencyLoan,
            "Receipt at exactly 120 did not repay once, preserve gross earnings and restart the no-receipts clock");
        world = SaveAndReload(saves, 1);
        world.CreditPlayerSale(120);
        Require(!world.HasEmergencyLoan && world.Money == 120 && world.NetCreditsPerSecond == -40 && world.Earned == 181,
            "The repaid liability returned after loading or charged another receipt");
    }

    private static void CheckProductionRepayment(SaveManager saves, GameManager game)
    {
        game.StartingFunds = 65;
        Require(saves.TryStartNewSavedSession(1, "production repayment"), "Could not start the repayment fixture");
        var world = game.ActiveWorld!;
        var research = ResearchManager.Instance;
        research.ImportUnlocks(ResearchSystem.StationTechnologies);
        ResearchSystem.BuildStation(world, new(7, 6));
        Require(research.TryEnqueue("M08"), "Could not enqueue data research");
        research.ApplyData(40);
        world.AdvanceTicks(20);
        Require(research.CurrentProgress == 20 && research.StoredData == 20 && world.TryAcceptEmergencyLoan(),
            "Expected an active, funded project when taking the loan");

        // Even with 120 on hand, undoing an empty building purchase is not production income.
        var market = new Vector2I(6, 7);
        Require(world.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Market, Rotation = 2 }, market) &&
            world.UndoEdit() && world.HasEmergencyLoan && world.Money == 120, "A construction refund unlocked research");
        world = SaveAndReload(saves, 1);
        world.AdvanceTicks(20);
        Require(world.HasEmergencyLoan && research.CurrentProject?.Id == "M08" && research.CurrentProgress == 20 &&
            research.StoredData == 20 && world.ResearchDataPerSecond == 0, "A loaded loan allowed data spending or lost progress");

        var furnace = new Vector2I(7, 7);
        Require(world.TryPlace(BuildingKind.Furnace, furnace, 2) && world.At(furnace)!.TrySelectRecipe(RecipeManager.IronSmeltingId) &&
            world.TryPlace(BuildingKind.Market, market, 2), "Loan prevented building the repayment line");
        const int crates = 5;
        Credits sales = crates * 10 * ItemManager.Instance.GetInfo(ItemManager.IronIngotId).Value;
        Credits supplyCost = crates * MachineManager.Instance.Create(BuildingKind.IronSource).PlacementPrice;
        Credits beforeSupply = world.Money;
        for (int crate = 0; crate < crates; crate++)
        {
            Require(world.TryPlace(BuildingKind.IronSource, new(8, 7), 2), "Loan prevented supplying the furnace");
            world.AdvanceTicks(1200);
            if (crate < crates - 1) Require(world.HasEmergencyLoan && research.CurrentProgress == 20 && research.StoredData == 20,
                "Factory sales below the repayment threshold resumed research");
        }
        Require(!world.HasEmergencyLoan && world.Earned == sales && world.Money == beforeSupply + sales - supplyCost - 120 &&
            research.CurrentProgress == 40 && research.StoredData == 0, "Production did not repay the loan and resume the saved project");
    }

    private static FactoryWorld SaveAndReload(SaveManager saves, int slot)
    {
        if (!saves.SaveCurrentGame() || !saves.TryLoadGame(slot, out var restored) || restored == null)
            throw new InvalidOperationException($"Could not save and reload finance slot {slot}");
        return restored;
    }

    private async Task CheckExhaustedLoan(SaveManager saves, GameManager game)
    {
        const int slot = 2;
        const string name = "exhausted loan";
        game.StartingFunds = 200;
        Require(saves.TryStartNewSavedSession(3, "untouched neighbor") && saves.TryStartNewSavedSession(slot, name),
            "Could not stage isolated slots for debt recovery");
        byte[] first = File.ReadAllBytes(saves.GetSlotFilePath(1)), third = File.ReadAllBytes(saves.GetSlotFilePath(3));
        var world = game.ActiveWorld!;
        world.AdvanceTicks(20);
        Require(world.TrySpend(world.Money) && world.TryAcceptEmergencyLoan() && world.TrySpend(100),
            "Could not exhaust the first loan without making a sale");
        world.AdvanceTicks(20);

        var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
        main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
        AddChild(main);
        var host = main.GetNode<Node>("SceneContent");
        var workshop = (Workshop)host.GetChild(0);
        workshop.SetPhysicsProcess(false);
        var dialog = main.GetNode<Window>("GlobalUI/SessionOverlay/EmergencyLoanDialog");
        await Layout();
        Require(dialog.Visible && !((Button)dialog.FindChild("AcceptLoan", true, false)).IsVisibleInTree() &&
            !((Button)dialog.FindChild("DeclineLoan", true, false)).IsVisibleInTree() && !world.TryAcceptEmergencyLoan(),
            "Exhausting the principal offered another loan or a destructive refusal");
        long tick = world.CurrentTick, playTime = game.PlayTimeTicks;
        workshop._PhysicsProcess(BuildingManager.TickSeconds);
        Require(world.CurrentTick == tick && game.PlayTimeTicks == playTime, "The outstanding-debt decision failed to pause production");
        Click(dialog, "ContinueProduction");
        await Layout();
        for (int i = 0; i < 40; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        Require(!dialog.Visible && game.ActiveWorld == world && world.CurrentTick == tick + 40 && game.PlayTimeTicks == playTime + 40 &&
            world.Money == 0 && world.HasEmergencyLoan, "Continuing an insolvent factory did not resume simulation without another prompt or loan");

        // A small receipt is not recovery: slow production must not be interrupted at each sale.
        world.CreditPlayerSale(1);
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        Require(!dialog.Visible && !game.IsPaused, "A small sale rearmed debt distress while assets remained below the line cost");
        world.CreditPlayerSale(64); // Solvent again, but still below the 120-credit repayment threshold.
        await Layout();
        Require(world.HasEmergencyLoan && world.TrySpend(64), "Could not stage a distinct insolvency episode");
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        long savedTick = world.CurrentTick;
        Click(dialog, "SaveAndReturn");
        await Layout();
        var saved = saves.ReadSaveDocument(slot);
        Require(host.GetChild(0) is MainMenu && !dialog.Visible && !game.IsInSession && saved != null &&
            saved.SaveName == name && saved.World.HasEmergencyLoan && saved.World.Money == 1 && saved.World.WorldTick == savedTick,
            "Returning to the menu did not persist the current indebted factory");
        Require(saves.TryLoadGame(slot, out var restored) && restored != null, "Could not return to the saved indebted factory");
        game.LaunchSessionInWorkshop();
        ((Workshop)host.GetChild(0)).SetPhysicsProcess(false);
        await Layout();
        byte[] beforeRestart = File.ReadAllBytes(saves.GetSlotFilePath(slot));
        Click(dialog, "RestartSlot");
        await Layout();
        var confirmation = dialog.GetNode<Window>("DeleteConfirmation");
        Require(confirmation.Visible && !((Button)confirmation.FindChild("ConfirmDeletion", true, false)).IsVisibleInTree(),
            "Restart exposed a direct slot deletion");
        Click(confirmation, "CancelDeletion");
        await Layout();
        Require(!confirmation.Visible && dialog.Visible && game.ActiveWorld == restored &&
            File.ReadAllBytes(saves.GetSlotFilePath(slot)).AsSpan().SequenceEqual(beforeRestart), "Cancelling restart changed the world or its save");
        Click(dialog, "RestartSlot");
        await Layout();
        Click(confirmation, "ConfirmRestart");
        await Layout();
        var restarted = saves.ReadSaveDocument(slot);
        Require(!dialog.Visible && host.GetChild(0) is Workshop && game.IsInSession && game.CurrentSaveSlot == slot &&
            game.ActiveWorld != restored && game.ActiveWorld is { HasEmergencyLoan: false } fresh && fresh.Money == game.StartingFunds &&
            restarted != null && restarted.SlotIndex == slot && restarted.SaveName == name && !restarted.World.HasEmergencyLoan &&
            restarted.World.Money == game.StartingFunds && restarted.World.Earned == 0 &&
            File.ReadAllBytes(saves.GetSlotFilePath(1)).AsSpan().SequenceEqual(first) && File.ReadAllBytes(saves.GetSlotFilePath(3)).AsSpan().SequenceEqual(third),
            "Confirmed restart did not replace only the active slot with a fresh debt-free factory");
        main.QueueFree();
        await Layout();
        game.EndSession();
    }

    private async Task CheckWorkshop(SaveManager saves, GameManager game)
    {
        game.StartingFunds = 250;
        Require(saves.TryStartNewSavedSession(3, "keep this slot") && saves.TryStartNewSavedSession(2, "decline this slot"), "Could not populate three isolated slots");
        byte[] first = File.ReadAllBytes(saves.GetSlotFilePath(1)), third = File.ReadAllBytes(saves.GetSlotFilePath(3));
        byte[] initial = File.ReadAllBytes(saves.GetSlotFilePath(2));
        var research = ResearchManager.Instance;
        var world = game.ActiveWorld!;
        research.ImportUnlocks(ResearchSystem.StationTechnologies);
        ResearchSystem.BuildStation(world, new(7, 7));
        Require(research.TryEnqueue("M08") && research.TryEnqueue("L02"), "Could not start mixed data/credit queue");
        Require(research.TryEnqueue("M09") && research.TryEnqueue("M29") && research.TryEnqueue("L05"), "Could not stage a fifth queued project");
        int partial = ResearchManager.GetNode("M08").RequiredData - 2;
        research.ApplyData(partial);
        world.AdvanceTicks(partial + 20);
        world.CreditPlayerSale(4);
        var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
        main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
        AddChild(main);
        var host = main.GetNode<Node>("SceneContent");
        var workshop = (Workshop)host.GetChild(0);
        // Drive workshop physics one tick at a time; render frames still lay out and refresh real controls.
        workshop.SetPhysicsProcess(false);
        var overlay = main.GetNode<Control>("GlobalUI/SessionOverlay");
        var funds = overlay.GetNode<Control>("GlobalResources/Funds");
        var net = (Label)funds.FindChild("NetRate", true, false);
        var balance = (Label)funds.FindChild("Value", true, false);
        var dataWell = overlay.GetNode<Control>("GlobalResources/ResearchData");
        var dataBalance = (Label)dataWell.FindChild("Value", true, false);
        var researchRate = (Label)dataWell.FindChild("ResearchRate", true, false);
        var queue = overlay.GetNode<Control>("ResearchQueue");
        await Layout();
        var header = overlay.GetNode<Control>("WorkspaceTabs").GetGlobalRect();
        Require(queue.GetGlobalRect().Position.Y == overlay.GetGlobalRect().Position.Y && queue.GetGlobalRect().Position.X >= header.End.X &&
            queue.GetGlobalRect().End.Y <= header.End.Y && queue.GetChildCount() == 4 && research.Queue.Count == 5,
            "The queue must show at most four projects inside the top-right header, without dropping queued work");
        foreach (var child in queue.FindChildren("*", "Control", true, false))
            if (child is Control control && control.IsVisibleInTree())
                Require(control.GetGlobalRect().Position.Y >= header.Position.Y && control.GetGlobalRect().End.Y <= header.End.Y,
                    $"{control.GetPath()} overflows the top bar");
        Require(net.IsVisibleInTree() && balance.IsVisibleInTree() && net.Text == "+4 / s" && net.GetGlobalRect().Position.Y >= balance.GetGlobalRect().End.Y,
            "Net credits per second did not render below the balance");
        Require(researchRate.IsVisibleInTree() && researchRate.Text == "20 /s" &&
            researchRate.GetGlobalRect().Position.Y >= dataBalance.GetGlobalRect().End.Y &&
            Mathf.IsEqualApprox(researchRate.GetGlobalRect().Position.Y, net.GetGlobalRect().Position.Y),
            "Global research speed must be in points per second beneath research data, aligned with net income");
        Require(queue.GetNode<Control>("Entry0").GetGlobalRect().Position.X > queue.GetNode<Control>("Entry1").GetGlobalRect().Position.X &&
            !queue.GetNode<Control>("Entry1/Consumption").IsVisibleInTree(), "Research consumption appeared on a waiting tile or the head was not rightmost");
        CheckHead(queue, "0", "research_data");
        research.ApplyData(1);
        world.AdvanceTicks(1);
        await Layout();
        CheckHead(queue, "1", "research_data");
        research.ApplyData(1);
        world.AdvanceTicks(1);
        await Layout();
        Require(research.CurrentProject?.Id == "L02" && world.ResearchDataPerSecond == 2, "The last two banked data points did not finish the head");
        Require(research.Queue.Count == 4 && queue.GetChildCount() == 4 && queue.GetNode<Control>("Entry3/Icon") is MachineThumbControl,
            "The previously hidden buyer project did not enter the fourth visible slot after the head finished");
        CheckHead(queue, "0", "funds");
        Require(world.TrySpend(world.Money - 3), "Could not stage depleted credit research");
        world.AdvanceTicks(5);
        await Layout();
        Require(world.Money == 0 && research.CurrentProgress == 3 && world.ResearchCreditsPerSecond == 3 && world.ResearchDataPerSecond == 2 &&
            net.Text == "-205 / s", "Depleted research did not spend down to zero or continued at nominal speed");
        CheckHead(queue, "3", "funds");

        world.AdvanceTicks(12);
        Require(!world.ShouldOfferEmergencyLoan, "Workshop qualified early despite a receipt 19 ticks ago");
        workshop._PhysicsProcess(BuildingManager.TickSeconds);
        Require(world.ShouldOfferEmergencyLoan, "Workshop failed to enter decision state on the twentieth tick");
        long tick = world.CurrentTick, playTime = game.PlayTimeTicks;
        workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        var dialog = overlay.GetNode<Window>("EmergencyLoanDialog");
        Require(dialog.Visible && world.CurrentTick == tick && game.PlayTimeTicks == playTime, "Factory advanced while the loan decision was pending");
        var agreeButton = (Button)dialog.FindChild("AcceptLoan", true, false);
        var refuseButton = (Button)dialog.FindChild("DeclineLoan", true, false);
        var centerX = dialog.GetVisibleRect().GetCenter().X;
        Require(Mathf.IsEqualApprox((agreeButton.GetGlobalRect().GetCenter().X + refuseButton.GetGlobalRect().GetCenter().X) / 2, centerX),
            "The loan choices are not centered as a pair");
        foreach (var child in agreeButton.GetParent().GetParent().GetChildren())
            if (child is Label paragraph)
                Require(paragraph.HorizontalAlignment == HorizontalAlignment.Center && Mathf.IsEqualApprox(paragraph.GetGlobalRect().GetCenter().X, centerX) &&
                    dialog.GetVisibleRect().Encloses(paragraph.GetGlobalRect()), "The centered loan text is clipped or misaligned");
        workshop._PhysicsProcess(BuildingManager.TickSeconds);
        Require(world.CurrentTick == tick && game.PlayTimeTicks == playTime, "Factory advanced under the visible modal");
        Click(dialog, "AcceptLoan");
        await Layout();
        Require(!dialog.Visible && world.Money == 100 && world.HasEmergencyLoan && game.ActiveWorld == world,
            $"Accept did not settle: dialog={dialog.Visible}, funds={world.Money}, debt={world.HasEmergencyLoan}, tick={world.CurrentTick}");
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        Require(world.Money == 100 && research.CurrentProgress == 3 && world.ResearchCreditsPerSecond == 0 &&
            queue.GetNode<Label>("Entry0/Progress").Text == "等待还款", "Credit research spent loan proceeds or did not show the repayment wait");
        world.CreditPlayerSale(21);
        Require(world.Money == 1 && !world.HasEmergencyLoan, "Sale did not settle the accepted loan");
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        CheckHead(queue, "1", "funds");
        Require(research.CurrentProgress == 4 && world.Money == 0, "Credit research did not resume at its saved progress after repayment");
        Require(dialog.Visible && world.ShouldOfferEmergencyLoan && net.Text == "-1 / s", "Rolling income missed resumed research or the second decision was skipped");
        // Neither the native title-bar close request nor Escape is an explicit choice to discard a slot.
        dialog.EmitSignal(Window.SignalName.CloseRequested);
        dialog.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, inLocalCoords: true);
        dialog.PushInput(new InputEventKey { Keycode = Key.Escape }, inLocalCoords: true);
        await Layout();
        Require(dialog.Visible && !world.HasEmergencyLoan && world.ShouldOfferEmergencyLoan && game.ActiveWorld == world && File.Exists(saves.GetSlotFilePath(2)),
            "Closing or escaping the decision discarded the session or selected a financing option");
        Click(dialog, "DeclineLoan");
        await Layout();
        var confirmation = dialog.GetNode<Window>("DeleteConfirmation");
        Require(confirmation.Visible && game.ActiveWorld == world && File.ReadAllBytes(saves.GetSlotFilePath(2)).AsSpan().SequenceEqual(initial),
            "Clicking refuse must warn before deleting even an untouched initial save");
        Click(confirmation, "CancelDeletion");
        await Layout();
        Require(dialog.Visible && !confirmation.Visible && File.Exists(saves.GetSlotFilePath(2)), "Returning from deletion confirmation must preserve the save and the loan choice");
        Click(dialog, "DeclineLoan");
        await Layout();
        Click(confirmation, "ConfirmDeletion");
        await Layout();
        Require(host.GetChild(0) is MainMenu && !overlay.IsVisibleInTree() && !game.IsInSession && game.ActiveWorld == null,
            "Refusal did not leave the session and show the main menu");
        Require(!saves.SaveCurrentGame() && !File.Exists(saves.GetSlotFilePath(2)) &&
            File.ReadAllBytes(saves.GetSlotFilePath(1)).AsSpan().SequenceEqual(first) && File.ReadAllBytes(saves.GetSlotFilePath(3)).AsSpan().SequenceEqual(third),
            "Refusal/autosave recreated the active slot or modified a different occupied slot");
    }

    private async Task Layout()
    {
        // ProcessFrame fires before _Process; wait through one completed render/update pass.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static void CheckHead(Control queue, string amount, string asset)
    {
        var row = queue.GetNode<Control>("Entry0/Consumption");
        var number = row.GetNode<Label>("Amount");
        var icon = row.GetNode<TextureRect>("Icon");
        var unit = row.GetNode<Label>("Unit");
        Require(number.IsVisibleInTree() && icon.IsVisibleInTree() && unit.IsVisibleInTree() && number.Text == amount && unit.Text == "/ s" &&
            icon.Texture?.ResourcePath == $"res://assets/{asset}.svg" && number.GetGlobalRect().End.X <= icon.GetGlobalRect().Position.X &&
            icon.GetGlobalRect().End.X <= unit.GetGlobalRect().Position.X && row.GetGlobalRect().Position.Y >= queue.GetNode<Control>("Entry0/Progress").GetGlobalRect().End.Y,
            $"Head did not display {amount} [{asset}] / s under progress");
    }

    private static void Click(Window dialog, string name)
    {
        var button = (Button)dialog.FindChild(name, true, false);
        Require(dialog.Visible && button.IsVisibleInTree() && !button.Disabled, $"Loan action {name} is not visible and enabled");
        var point = button.GetGlobalTransformWithCanvas() * (button.Size * 0.5f);
        Require(dialog.GetVisibleRect().HasPoint(point), $"{name} at {point} is outside the loan window {dialog.GetVisibleRect()}");
        Viewport viewport = dialog;
        while (viewport is Window embedded && embedded.IsEmbedded()) viewport = embedded.GetParent().GetViewport();
        // A nested modal can be embedded directly in the root, not in its scene-tree parent window.
        point = viewport.GetScreenTransform().AffineInverse() * (dialog.GetScreenTransform() * point);
        viewport.PushInput(new InputEventMouseMotion { Position = point }, inLocalCoords: true);
        viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true }, inLocalCoords: true);
        viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
