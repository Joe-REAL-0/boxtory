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
            CheckIntermittentProduction();
            await CheckWorkshop(saves, game);
            GD.Print("Emergency finance: ledger, research, optional HUD aid, uninterrupted slow sales and saved decline cooldown passed.");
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
        fresh.AdvanceTicks(119);
        Require(!fresh.ShouldOfferEmergencyLoan && !fresh.TryAcceptEmergencyLoan() && !fresh.TryDeclineEmergencyLoan(),
            "Low starting funds bypassed the six-second observation period");
        fresh.AdvanceTicks(1);
        Require(fresh.ShouldOfferEmergencyLoan && fresh.Money == 64 && !fresh.HasEmergencyLoan, "Low starting funds did not qualify for optional aid on tick 120");
        Require(fresh.TryAcceptEmergencyLoan() && fresh.TrySpend(164), "Could not exhaust the principal without a sale");
        fresh.AdvanceTicks(120);
        Require(fresh.HasEmergencyLoan && fresh.Money == 0 && !fresh.ShouldOfferEmergencyLoan && !fresh.TryAcceptEmergencyLoan() && !fresh.TryDeclineEmergencyLoan(),
            "An outstanding debt allowed another offer or a second loan");

        game.StartingFunds = 68;
        Require(saves.TryStartNewSavedSession(1, "loan ledger"), "Could not start the finance fixture");
        var world = game.ActiveWorld!;
        world.AdvanceTicks(120);
        Require(world.TrySpend(3) && world.Money == 65 && !world.ShouldOfferEmergencyLoan, "Exact starter-line funds must not qualify");
        Require(world.TrySpend(2) && world.ShouldOfferEmergencyLoan, "Spending below the starter-line cost did not qualify");
        world.CreditPlayerSale(2);
        Require(world.TrySpend(5) && world.Money == 60 && world.NetCreditsPerSecond == -8 && !world.ShouldOfferEmergencyLoan,
            "A genuine receipt was lost behind larger same-tick spending");
        world.AdvanceTicks(19);
        world = SaveAndReload(saves, 1);
        Require(world.NetCreditsPerSecond == -8 && !world.ShouldOfferEmergencyLoan, "Reload lost the rate or reset the age of the receipt");
        world.AdvanceTicks(1);
        Require(world.NetCreditsPerSecond == 0 && !world.ShouldOfferEmergencyLoan, "The one-second HUD window also expired the six-second receipt history");
        world.AdvanceTicks(99);
        world = SaveAndReload(saves, 1);
        Require(!world.ShouldOfferEmergencyLoan, "Reload discarded the receipt at age 119");
        world.AdvanceTicks(1);
        Require(world.ShouldOfferEmergencyLoan, "Reload reset the receipt age instead of offering on tick 120");
        Require(world.TryAcceptEmergencyLoan() && !world.TryAcceptEmergencyLoan() && world.HasEmergencyLoan && !world.ShouldOfferEmergencyLoan &&
            world.Money == 160 && world.NetCreditsPerSecond == 100 && world.Earned == 2,
            "The loan was duplicated, counted as earnings or immediately repaid from its own proceeds");
        world = SaveAndReload(saves, 1);
        world.AdvanceTicks(19);
        Require(world.HasEmergencyLoan && world.Money == 160 && world.NetCreditsPerSecond == 100, "Reload lost liability or shortened its rate window");
        world.AdvanceTicks(1);
        Require(world.HasEmergencyLoan && world.NetCreditsPerSecond == 0 && world.TrySpend(99) && !world.ShouldOfferEmergencyLoan && !world.TryAcceptEmergencyLoan(),
            "Merely ticking while solvent repaid the loan or spending the principal admitted another loan");
        world.CreditPlayerSale(238);
        Require(world.HasEmergencyLoan && world.Money == 299 && world.NetCreditsPerSecond == 139, "The loan was repaid below 300 credits");
        world.CreditPlayerSale(1);
        Require(!world.HasEmergencyLoan && world.Money == 180 && world.NetCreditsPerSecond == 20 && world.Earned == 241 && !world.ShouldOfferEmergencyLoan,
            "Receipt at exactly 300 did not repay only 120 and preserve gross earnings");
        world = SaveAndReload(saves, 1);
        world.CreditPlayerSale(120);
        Require(!world.HasEmergencyLoan && world.Money == 300 && world.NetCreditsPerSecond == 140 && world.Earned == 361,
            "The repaid liability returned after loading or charged another receipt");
    }

    private static void CheckProductionRepayment(SaveManager saves, GameManager game)
    {
        game.StartingFunds = 65;
        Require(saves.TryStartNewSavedSession(1, "production repayment"), "Could not start the repayment fixture");
        var world = game.ActiveWorld!;
        var research = ResearchManager.Instance;
        research.ImportUnlocks(ResearchSystem.StationTechnologies);
        ResearchSystem.BuildStation(world, FactoryWorld.PlotCenter(0) + new Vector2I(0, -1));
        world.AdvanceTicks(100);
        Require(research.TryEnqueue("M08"), "Could not enqueue data research");
        research.ApplyData(40);
        world.AdvanceTicks(20);
        Require(research.CurrentProgress == 20 && research.StoredData == 20 && world.TryAcceptEmergencyLoan(),
            "Expected an active, funded project when taking the loan");

        // A sale while the purchase is outstanding leaves 285; only undoing the purchase brings cash to 300.
        var market = FactoryWorld.PlotCenter(0) + new Vector2I(-1, 0);
        Require(world.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Market, Rotation = 2 }, market), "Could not stage a refundable market purchase");
        world.CreditPlayerSale(180);
        Require(world.UndoEdit() && world.HasEmergencyLoan && world.Money == 300, "A construction refund unlocked research");
        world = SaveAndReload(saves, 1);
        world.AdvanceTicks(20);
        Require(world.HasEmergencyLoan && research.CurrentProject?.Id == "M08" && research.CurrentProgress == 20 &&
            research.StoredData == 20 && world.ResearchDataPerSecond == 0, "A loaded loan allowed data spending or lost progress");

        var furnace = FactoryWorld.PlotCenter(0);
        Require(world.TryPlace(BuildingKind.Furnace, furnace, 2) && world.At(furnace)!.TrySelectRecipe(RecipeManager.IronSmeltingId) &&
            world.TryPlace(BuildingKind.Market, market, 2), "Loan prevented building the repayment line");
        const int crates = 5;
        Credits sales = crates * 10 * ItemManager.Instance.GetInfo(ItemManager.IronIngotId).Value;
        Credits supplyCost = crates * MachineManager.Instance.Create(BuildingKind.IronSource).PlacementPrice;
        Credits beforeSupply = world.Money;
        Credits earnedBeforeSupply = world.Earned;
        for (int crate = 0; crate < crates; crate++)
        {
            Require(world.TryPlace(BuildingKind.IronSource, FactoryWorld.PlotCenter(0) + new Vector2I(1, 0), 2), "Loan prevented supplying the furnace");
            world.AdvanceTicks(1200);
            if (crate < crates - 1) Require(world.HasEmergencyLoan && research.CurrentProgress == 20 && research.StoredData == 20,
                "Factory sales below the repayment threshold resumed research");
        }
        Require(!world.HasEmergencyLoan && world.Earned == earnedBeforeSupply + sales && world.Money == beforeSupply + sales - supplyCost - 120 &&
            research.CurrentProgress == 40 && research.StoredData == 0, "Production did not repay the loan and resume the saved project");
    }

    private static void CheckIntermittentProduction()
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 64, TicksWithoutReceipts = 120 });
        var furnace = new Vector2I(2, 2);
        Require(world.TryAcceptEmergencyLoan() && world.TryPlace(BuildingKind.Furnace, furnace, 0) &&
            world.At(furnace)!.TrySelectRecipe(RecipeManager.IronSmeltingId) && world.TryPlace(BuildingKind.Market, furnace + Vector2I.Right, 0) &&
            world.TryPlace(BuildingKind.IronSource, furnace + Vector2I.Left, 0) && world.Money == 99, "Could not stage the starter iron line with debt");

        // Start the iron run at 279; the seventh ingot brings cash to 300. Spend the reserve to test production with no cash on hand.
        world.CreditPlayerSale(180);
        while (world.HasEmergencyLoan && world.CurrentTick < 400) world.AdvanceTicks(1);
        Require(!world.HasEmergencyLoan && world.Money == 180 && world.Earned == 201, "The seventh ingot did not leave the 180-credit reserve");
        Require(world.TrySpend(180), "Could not stage the gap between sales with zero funds");
        for (int ingot = 1; ingot <= 3; ingot++)
        {
            for (int gap = 1; gap < 40; gap++)
            {
                world.AdvanceTicks(1);
                Require(!world.ShouldOfferEmergencyLoan && world.Money == (ingot - 1) * 3, $"Spurious aid or sale at tick {gap} after an iron payout");
            }
            world.AdvanceTicks(1);
            Require(!world.ShouldOfferEmergencyLoan && world.Money == ingot * 3, "The next ingot did not sell on the 40th tick");
        }
        world.AdvanceTicks(119);
        Require(!world.ShouldOfferEmergencyLoan && world.Earned == 210, "The last sale was not given a full six-second observation window");
        world.AdvanceTicks(1);
        Require(world.ShouldOfferEmergencyLoan && !world.HasEmergencyLoan && world.Money == 9, "The exhausted starter line did not offer optional aid after a true outage");
    }

    private static FactoryWorld SaveAndReload(SaveManager saves, int slot)
    {
        if (!saves.SaveCurrentGame() || !saves.TryLoadGame(slot, out var restored) || restored == null)
            throw new InvalidOperationException($"Could not save and reload finance slot {slot}");
        return restored;
    }

    private async Task CheckWorkshop(SaveManager saves, GameManager game)
    {
        game.StartingFunds = 250;
        Require(saves.TryStartNewSavedSession(3, "keep this slot") && saves.TryStartNewSavedSession(2, "decline this slot"), "Could not populate three isolated slots");
        byte[] first = File.ReadAllBytes(saves.GetSlotFilePath(1)), third = File.ReadAllBytes(saves.GetSlotFilePath(3));
        var research = ResearchManager.Instance;
        var world = game.ActiveWorld!;
        research.ImportUnlocks(ResearchSystem.StationTechnologies);
        ResearchSystem.BuildStation(world, FactoryWorld.PlotCenter(0));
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
        var head = queue.GetNode<Control>("Entry0").GetGlobalRect();
        var waiting = queue.GetNode<Control>("Entry1").GetGlobalRect();
        Require(head.Size.X == head.Size.Y && head.Size.X > waiting.Size.X && waiting.End.X < head.Position.X,
            "The rightmost research project must be a larger square");
        for (int i = 1; i < queue.GetChildCount(); i++)
        {
            var tile = queue.GetNode<Control>($"Entry{i}");
            Require(tile.Size.X == tile.Size.Y && !tile.GetNode<Label>("Progress").IsVisibleInTree(),
                "A waiting tile was not square or showed the head's progress");
        }
        var tip = main.GetNode<Control>("UI/info_canvas/HoverInfo");
        async Task HoverProject(Rect2 tile, string id)
        {
            GetViewport().PushInput(new InputEventMouseMotion { Position = tile.GetCenter() }, inLocalCoords: true);
            await Layout();
            var project = ResearchManager.GetNode(id);
            var body = tip.GetNode<RichTextLabel>("Body").Text;
            Require(tip.IsVisibleInTree() && tip.GetNode<Label>("Title").Text == L10n.Text(project.Name) &&
                body.Contains(project.RequiredFunds > 0 ? "信用点" : "数据") && body.Contains(project.RequiredProgress.ToString()),
                $"Wrong name or total resource cost on hover for {id}: {body}");
        }
        await HoverProject(waiting, "L02");
        await HoverProject(head, "M08");
        CheckHead(queue, "99%");
        research.ApplyData(1);
        world.AdvanceTicks(1);
        await Layout();
        CheckHead(queue, "99%");
        research.ApplyData(1);
        world.AdvanceTicks(1);
        await Layout();
        Require(research.CurrentProject?.Id == "L02" && world.ResearchDataPerSecond == 2, "The last two banked data points did not finish the head");
        Require(research.Queue.Count == 4 && queue.GetChildCount() == 4 && queue.GetNode<Control>("Entry3/Icon").IsVisibleInTree(),
            "The previously hidden buyer project did not enter the fourth visible slot after the head finished");
        CheckHead(queue, "0%");
        // InfoManager reads the queue's updated registration on the next frame.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(tip.GetNode<Label>("Title").Text == L10n.Text(ResearchManager.GetNode("L02").Name),
            "The tooltip kept the completed project under a stationary pointer");
        Require(world.TrySpend(world.Money - 3), "Could not stage depleted credit research");
        world.AdvanceTicks(5);
        await Layout();
        Require(world.Money == 0 && research.CurrentProgress == 3 && world.ResearchCreditsPerSecond == 3 && world.ResearchDataPerSecond == 2 &&
            net.Text == "-205 / s", "Depleted research did not spend down to zero or continued at nominal speed");
        CheckHead(queue, "1%");

        var dialog = overlay.GetNode<Control>("EmergencyLoanDialog");
        world.AdvanceTicks(112); // Seven ticks since the last receipt above.
        await Layout();
        Require(!dialog.IsVisibleInTree() && !world.ShouldOfferEmergencyLoan, "Workshop qualified before six seconds without a receipt");
        workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        var bounds = overlay.GetGlobalRect();
        var panel = dialog.GetGlobalRect();
        Require(dialog.IsVisibleInTree() && bounds.Encloses(panel) && panel.GetCenter().X < bounds.GetCenter().X && panel.GetCenter().Y > bounds.GetCenter().Y,
            $"Loan offer must be in the lower-left HUD: {panel} within {bounds}");
        foreach (string name in new[] { "AcceptLoan", "DeclineLoan" })
        {
            var choice = (Button)dialog.FindChild(name, true, false);
            Require(choice.IsVisibleInTree() && !choice.Disabled && panel.Encloses(choice.GetGlobalRect()), $"HUD offer clips or disables {name}");
        }
        // A hidden wrapped label can initially measure as a single narrow column. The first offer,
        // and subsequent language/mode changes, must hug their contents instead of retaining that height.
        foreach (var locale in new[] { L10n.Chinese, L10n.English, L10n.Chinese })
        {
            TranslationServer.SetLocale(locale);
            foreach (var mode in new[] { HudMode.Build, HudMode.Inspect })
            {
                workshop.SetMode((int)mode);
                await Layout();
                panel = dialog.GetGlobalRect();
                var terms = dialog.GetNode<Label>("%Terms");
                var cooldown = dialog.GetNode<Label>("%Cooldown");
                var actions = dialog.GetNode<Button>("%AcceptLoan").GetGlobalRect().Merge(dialog.GetNode<Button>("%DeclineLoan").GetGlobalRect());
                Require(bounds.Encloses(panel) && panel.Encloses(terms.GetGlobalRect()) && panel.Encloses(cooldown.GetGlobalRect()) &&
                    panel.Encloses(actions) && terms.GetLineCount() > 1 && terms.Size.Y >= terms.GetLineCount() * terms.GetLineHeight() &&
                    panel.End.Y - actions.End.Y <= 16 && Mathf.IsEqualApprox(panel.End.Y, bounds.End.Y - (mode == HudMode.Build ? 324 : 64)),
                    $"Loan text or actions escaped the compact {locale} {mode} offer: {panel}, actions {actions}");
            }
        }
        long tick = world.CurrentTick, playTime = game.PlayTimeTicks;
        workshop._PhysicsProcess(BuildingManager.TickSeconds);
        Require(!game.IsPaused && world.CurrentTick == tick + 1 && game.PlayTimeTicks == playTime + 1 && !world.HasEmergencyLoan,
            "Displaying the offer paused simulation or automatically credited a loan");
        var menu = overlay.GetNode<EscapeMenu>("EscapeMenu");
        PressKey(workshop.GetViewport(), Key.Space);
        Require(workshop.IsTimePaused && game.IsPaused, "The aid offer swallowed the workshop pause shortcut");
        PressKey(workshop.GetViewport(), Key.Space);
        PressKey(workshop.GetViewport(), Key.Escape);
        await Layout();
        Require(menu.IsVisibleInTree() && workshop.IsEscapeMenuOpen() && game.IsPaused, "The aid offer blocked the regular Escape menu");
        Click(menu, "QuickSave");
        Require(saves.ReadSaveDocument(2)!.World.WorldTick == world.CurrentTick && world.ShouldOfferEmergencyLoan,
            "A regular quick-save failed or selected the aid offer");
        Click(menu, "Resume");
        await Layout();
        Require(!menu.IsVisibleInTree() && !game.IsPaused && dialog.IsVisibleInTree(), "Resume did not restore the workshop and optional offer");
        Click(dialog, "AcceptLoan");
        await Layout();
        Require(!dialog.Visible && world.Money == 100 && world.HasEmergencyLoan && game.ActiveWorld == world,
            $"Accept did not settle: dialog={dialog.Visible}, funds={world.Money}, debt={world.HasEmergencyLoan}, tick={world.CurrentTick}");
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        await HoverProject(head, "L02");
        Require(world.Money == 100 && research.CurrentProgress == 3 && world.ResearchCreditsPerSecond == 0 &&
            tip.GetNode<RichTextLabel>("Body").Text.Contains("等待还款"), "Credit research spent loan proceeds or did not show the repayment wait");
        CheckHead(queue, "1%");
        world.CreditPlayerSale(201);
        Require(world.Money == 181 && !world.HasEmergencyLoan, "A sale crossing 300 did not settle the loan for 120");
        Require(world.TrySpend(180), "Could not stage the next credit research tick with one credit left");
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        await Layout();
        CheckHead(queue, "2%");
        Require(research.CurrentProgress == 4 && world.Money == 0, "Credit research did not resume at its saved progress after repayment");
        Require(!dialog.IsVisibleInTree() && !world.ShouldOfferEmergencyLoan && net.Text == "-1 / s", "A one-second gap after repayment was mistaken for a factory outage");
        // Twenty ticks since repayment; 99 more should still leave the HUD quiet.
        world.AdvanceTicks(99);
        await Layout();
        Require(!dialog.IsVisibleInTree() && !world.ShouldOfferEmergencyLoan, "A post-repayment outage qualified a tick early");
        world.AdvanceTicks(1);
        await Layout();
        Require(dialog.IsVisibleInTree() && world.ShouldOfferEmergencyLoan, "A full six-second production outage did not offer aid");
        world.CreditPlayerSale(1);
        await Layout();
        Require(!dialog.IsVisibleInTree() && !world.ShouldOfferEmergencyLoan && !world.HasEmergencyLoan, "New income did not withdraw the unanswered offer");
        world.AdvanceTicks(120);
        await Layout();
        byte[] beforeDecline = File.ReadAllBytes(saves.GetSlotFilePath(2));
        Click(dialog, "DeclineLoan");
        await Layout();
        Require(!dialog.IsVisibleInTree() && !world.ShouldOfferEmergencyLoan && !world.TryDeclineEmergencyLoan() && !world.TryAcceptEmergencyLoan() &&
            !world.HasEmergencyLoan && world.Money == 0 && game.ActiveWorld == world && host.GetChild(0) == workshop && !game.IsPaused &&
            File.ReadAllBytes(saves.GetSlotFilePath(2)).AsSpan().SequenceEqual(beforeDecline) &&
            File.ReadAllBytes(saves.GetSlotFilePath(1)).AsSpan().SequenceEqual(first) && File.ReadAllBytes(saves.GetSlotFilePath(3)).AsSpan().SequenceEqual(third),
            "Declining changed funds, liability, session, or a save slot instead of just hiding the offer");
        workshop.SetTimePaused(true);
        tick = world.CurrentTick;
        for (int i = 0; i < 20; i++) workshop._PhysicsProcess(BuildingManager.TickSeconds);
        Require(world.CurrentTick == tick, "Paused simulation advanced the cooldown clock");
        workshop.SetTimePaused(false);
        world.AdvanceTicks(7300);
        main.QueueFree();
        await Layout();
        Require(saves.SaveCurrentGame(), "Could not save the partially elapsed decline cooldown");
        Require(saves.TryLoadGame(3, out var neighbor) && neighbor != null && neighbor.TrySpend(neighbor.Money),
            "Could not stage an independent world during the decline cooldown");
        neighbor!.AdvanceTicks(120);
        Require(neighbor.ShouldOfferEmergencyLoan, "Declining aid suppressed offers in a different save slot");
        Require(saves.TryLoadGame(2, out var restored) && restored != null, "Could not reload the saved decline cooldown");
        world = restored!;
        world.AdvanceTicks(4699);
        Require(!world.ShouldOfferEmergencyLoan && !world.TryAcceptEmergencyLoan(), "The saved cooldown ended on or before running tick 11999");
        world.AdvanceTicks(1);
        Require(world.ShouldOfferEmergencyLoan && !world.HasEmergencyLoan && world.Money == 0, "Cooldown did not end on running tick 12000 after refusal");
    }

    private async Task Layout()
    {
        // ProcessFrame fires before _Process; wait through one completed render/update pass.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static void CheckHead(Control queue, string percent)
    {
        var tile = queue.GetNode<Control>("Entry0");
        var badge = tile.GetNode<Label>("Progress");
        var rect = badge.GetGlobalRect();
        var head = tile.GetGlobalRect();
        Require(badge.IsVisibleInTree() && badge.Text == percent && head.Encloses(rect) &&
            rect.GetCenter().X > head.GetCenter().X && rect.GetCenter().Y > head.GetCenter().Y &&
            !tile.HasNode("Consumption"), $"Expected only a bottom-right {percent} progress badge on the active project");
    }

    private static void PressKey(Viewport viewport, Key key)
    {
        viewport.PushInput(new InputEventKey { Keycode = key, Pressed = true }, inLocalCoords: true);
        viewport.PushInput(new InputEventKey { Keycode = key }, inLocalCoords: true);
    }

    private static void Click(Control dialog, string name)
    {
        var button = (Button)dialog.FindChild(name, true, false);
        Require(dialog.IsVisibleInTree() && button.IsVisibleInTree() && !button.Disabled, $"{name} is not visible and enabled");
        var point = button.GetGlobalTransformWithCanvas() * (button.Size * 0.5f);
        var viewport = dialog.GetViewport();
        Require(viewport.GetVisibleRect().HasPoint(point), $"{name} at {point} is outside the viewport");
        viewport.PushInput(new InputEventMouseMotion { Position = point }, inLocalCoords: true);
        viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true }, inLocalCoords: true);
        viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
