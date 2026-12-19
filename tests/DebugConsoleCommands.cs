#if BOXTORY_DEBUG
using System;
using System.IO;
using System.Threading.Tasks;
using Godot;

public partial class DebugConsoleCommands : Node
{
	public override async void _Ready()
	{
		var saves = SaveManager.Instance;
		var game = GameManager.Instance;
		var directory = Directory.CreateTempSubdirectory("boxtory-console-");
		string original = saves.SaveDirectoryPath;
		var tutorial = TutorialManager.Instance;
		string originalTutorial = tutorial.StatePath;
		try
		{
			ProcessMode = ProcessModeEnum.Always;
			saves.SaveDirectoryPath = directory.FullName;
			tutorial.StatePath = Path.Combine(directory.FullName, "tutorial.json");
			tutorial.ResetAll();
			TranslationServer.SetLocale(L10n.English);
			var manager = DebugManager.Instance ?? throw new InvalidOperationException("Run with -- --debug-mode");
			var console = manager.GetChild<DebugConsole>(0);
			var input = console.GetNode<LineEdit>("Backdrop/Panel/Column/Command");
			var choices = console.GetNode<ItemList>("Backdrop/Panel/Column/Choices");
			var output = console.GetNode<RichTextLabel>("Backdrop/Panel/Column/Output");
			void Press(Key key)
			{
				GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = true }, true);
				GetViewport().PushInput(new InputEventKey { Keycode = key }, true);
			}
			void Type(string text)
			{
				input.Clear();
				input.InsertTextAtCaret(text);
			}
			void Run(string line) { Type(line); Press(Key.Enter); }
			await Frame();
			Press(Key.Slash);
			Check(console.Visible && GetTree().Paused && input.HasFocus() && input.Text == "/" && choices.IsVisibleInTree() && choices.ItemCount > 0,
				"/ did not open the paused console with the slash prefix and command suggestions");
			Press(Key.Escape);
			Check(!console.Visible && !GetTree().Paused, "Esc did not close the slash-opened console");
			Press(Key.F2);
			Check(console.Visible && GetTree().Paused && input.HasFocus(), "F2 did not focus the paused console");
			Run("/resource credit 900");
			Check(output.GetParsedText().Contains("Start a workshop session first."), "Command mutated state without a session");
			Check(saves.TryStartNewSavedSession(1, "debug console"), "Could not start isolated session");
			var world = game.ActiveWorld!;
			var research = ResearchManager.Instance;
			string received = "";
			Check(manager.RegisterCommand("probe𠮷", "Unicode probe", args => received = args[0]), "Could not register runtime command");
			Type("/probe𠮷"); Press(Key.Tab); input.InsertTextAtCaret("中"); Press(Key.Enter);
			Check(received == "中", "Completion split a supplementary character or misplaced the caret");

			Type("/re"); Press(Key.Down); Press(Key.Tab);
			Check(input.Text == "/resource ", "Could not select and insert the second command match");
			Type("/reso");
			await Frame();
			Check(choices.IsVisibleInTree() && choices.ItemCount == 1 && choices.GetItemText(0) == "/resource", "Click completion candidate was missing");
			Vector2 choice = choices.GetGlobalTransformWithCanvas() * choices.GetItemRect(0, true).GetCenter();
			GetViewport().PushInput(new InputEventMouseMotion { Position = choice, GlobalPosition = choice }, true);
			GetViewport().PushInput(new InputEventMouseButton { Position = choice, GlobalPosition = choice, ButtonIndex = MouseButton.Left, Pressed = true }, true);
			GetViewport().PushInput(new InputEventMouseButton { Position = choice, GlobalPosition = choice, ButtonIndex = MouseButton.Left }, true);
			await Frame();
			Check(input.Text == "/resource " && input.HasFocus(), $"Clicking a candidate did not complete and refocus the input: '{input.Text}'");
			Type("/resource cr"); Press(Key.Tab); input.InsertTextAtCaret("123456789012345678901"); Press(Key.Enter);
			Check(world.Money.ToExactString() == "123456789012345678901" && game.Funds == world.Money && world.Earned == 0, "Balance was rounded or credited as earnings");
			Run("/resource data 27"); Run($"/resource data {research.StoredDataCapacity + 1}");
			Check(research.StoredData == 27, "Out-of-range data replaced a valid balance");

			Type("/item 2 Copper O 3"); input.CaretColumn = "/item 2 Copper O".Length;
			await Frame();
			Check(choices.IsVisibleInTree() && choices.ItemCount == 1 && choices.GetItemText(0).Contains("Copper Ore"), "Localized display-name completion did not appear");
			if (DisplayServer.GetName() != "headless")
			{
				using var image = GetWindow().GetTexture().GetImage();
				Check(image != null && !image.IsEmpty() && image.SavePng(Path.Combine(ProjectSettings.GlobalizePath("res://.godot"), "debug-console.png")) == Error.Ok, "Could not capture the window showing console completion");
			}
			Press(Key.Tab);
			Check(input.Text == "/item 2 copper_ore 3", "Completion lost the quantity after the caret");
			Press(Key.Enter);
			Run("/item 2 铜矿石 1"); Run("/item 2 \"Copper Ore\" 2"); Run("/item 2 Copper Ore 4");
			Run("/item 2 iron_ore 1"); Run("/item 2 Copper Ore 11"); Run("/item 9 copper_ore 1");
			Check(world.Inventory.Slot(1) is { Count: 10, Item.Id: "copper_ore" } && world.Inventory.Slot(0).Item == null, "Insertion replaced a slot, overflowed, or spilled into another slot");
			Run("/item 1 \"Copper Ore 1");
			Check(output.GetParsedText().Contains("Unclosed double quote."), "Malformed quote executed");

			Run("/research lock 碳矿加工");
			bool Unlocked(string id) => research.IsUnlocked(ResearchManager.GetNode(id));
			Check(Unlocked("K03") && !Unlocked("M09") && !Unlocked("T01") && !ItemManager.Instance.IsUnlocked("graphite"), "Research jumped by catalog order rather than the visible column");
			Run("/research unlock Factory Expansion I");
			Check(Unlocked("M09") && Unlocked("T01") && !Unlocked("K07") && ItemManager.Instance.IsUnlocked("graphite"), "Unlock omitted a peer or unlocked later projects");
			Run("/research lock Global Storage");
			Check(Unlocked("L02") && world.Inventory.Slot(1).Count == 10, "Jump stranded backpack items");
			Check(saves.TryStartNewSavedSession(2, "empty bag"), "Could not start empty workshop");
			Run("/research lock Global Storage");
			Check(!Unlocked("K01") && !Unlocked("L02") && Unlocked("K00") && research.TryEnqueue("K01"), "Relocked project cannot be requeued");
			research.AdvanceTick(1);
			Check(research.CurrentProgress == 1, "Fixture did not start research");
			Run("/research lock k01");
			Check(research.Queue.Count == 0 && research.GetProgress(ResearchManager.GetNode("K01")) == 0, "Jump retained queue or partial progress");
			Run("/research lock K00");
			Check(research.UnlockCount == 0 && research.TryEnqueue("K00"), "Starting column cannot be relocked and researched");
			Check(saves.SaveCurrentGame() && saves.TryLoadGame(2, out _) && !Unlocked("L01") && research.CurrentProject?.Id == "K00", "Loading silently restored all debug unlocks or lost queue");
			Credits balance = game.Funds;
			research.AdvanceTick(1);
			Check(Unlocked("K00") && research.Queue.Count == 0 && balance == game.Funds, "Zero-cost project failed to complete");

			await BgmMixRegression.CheckConsole(this, Run, Press, Frame);

			GD.Print("Godot replay marker");
			Run("clear"); Run("/logs");
			string replay = output.GetParsedText();
			Check(replay.Contains("Godot replay marker") && !replay.Contains("[>] /research"), "Clear erased engine history or /logs replayed console commands");
			Press(Key.Escape);
			Check(!console.Visible && !GetTree().Paused, "Console did not restore pause state");
			var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
			main.ProcessMode = ProcessModeEnum.Pausable; // The test driver runs Always; the workshop normally pauses behind F2.
			AddChild(main);
			Check(saves.TryStartNewSavedSession(3, "tutorial replay"), "Could not start the tutorial replay session");
			game.LaunchSessionInWorkshop();
			await Frame();
			var workshop = main.GetNode<Node>("SceneContent").GetChild<Workshop>(0);
			workshop.SetTimePaused(true);
			var dialog = (TutorialDialog)main.FindChild("TutorialDialog", owned: false);
			var body = dialog.GetNode<Control>("Margin/Rows/Body");
			var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
			Vector2 Cell(Vector2I cell) => board.GetGlobalTransformWithCanvas() * (((Vector2)cell + Vector2.One * .5f) * FactoryBoard.CellSize);
			async Task Click(Vector2 pos)
			{
				GetViewport().PushInput(new InputEventMouseMotion { Position = pos, GlobalPosition = pos }, true);
				GetViewport().PushInput(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Left, Pressed = true }, true);
				GetViewport().PushInput(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Left }, true);
				await Frame();
			}
			void Expect(string id, int page, int count, TutorialGoal goal) => Check(tutorial.ActiveId == id && tutorial.SegmentIndex == page - 1 && tutorial.SegmentCount == count && tutorial.CurrentGoal == goal,
				$"Expected {id} {page}/{count} ({goal}); got {tutorial.ActiveId} {tutorial.SegmentIndex + 1}/{tutorial.SegmentCount} ({tutorial.CurrentGoal}).");
			const string line = TutorialManager.FirstProductionLine;
			Expect(line, 1, 7, TutorialGoal.Read);
			await Click(body.GetGlobalRect().GetCenter());
			Expect(line, 2, 7, TutorialGoal.PlaceIronSource);
			var furnace = new Vector2I(7, 7);
			var market = furnace + Vector2I.Right;
			workshop.Select((int)BuildingKind.IronSource);
			await Click(Cell(furnace + Vector2I.Left));
			Expect(line, 3, 7, TutorialGoal.PlaceFurnace);
			workshop.Select((int)BuildingKind.Furnace);
			await Click(Cell(furnace));
			Expect(line, 3, 7, TutorialGoal.PlaceMarket);
			Press(Key.F2);
			Run("/tutorial invalid_id");
			Check(console.Visible && output.GetParsedText().Contains("invalid_id"), "Invalid tutorial did not leave the console open with an error");
			Expect(line, 3, 7, TutorialGoal.PlaceMarket);
			Type("/tutorial first_inc");
			await Frame();
			Press(Key.Tab);
			Check(input.Text.TrimEnd() == "/tutorial first_income", $"Tutorial completion failed: text='{input.Text}', choices={choices.ItemCount}, focus={input.HasFocus()}");
			Press(Key.Enter);
			Check(!console.Visible && !GetTree().Paused, "/tutorial did not restore gameplay input");
			Expect("first_income", 1, 3, TutorialGoal.Read);
			await Frame();
			await Click(body.GetGlobalRect().GetCenter());
			Expect("first_income", 2, 3, TutorialGoal.InspectMarket);
			workshop.Select((int)BuildingKind.Market);
			await Click(Cell(market));
			Expect("first_income", 2, 3, TutorialGoal.InspectMarket);
			await Click(Cell(market));
			Expect("first_income", 3, 3, TutorialGoal.Read);
			await Click(body.GetGlobalRect().GetCenter());
			Expect(line, 3, 7, TutorialGoal.PlaceMarket);
			Check(tutorial.FocusCell == furnace && tutorial.IsPlayed("first_income"), "Resuming the compound placement page lost its furnace or failed to persist first_income");
			Press(Key.F2); Run("/tutorial first_income");
			Expect("first_income", 1, 3, TutorialGoal.Read);
			// Gameplay cues from the research commands may still be paused behind F2.
			// Let the final one-shot finish before shutting down the audio engine.
			foreach (Node voice in GetNode<SoundManager>("/root/SoundManager").GetChildren())
				if (voice is AudioStreamPlayer { Playing: true } shot)
					await ToSignal(shot, AudioStreamPlayer.SignalName.Finished);
			GD.Print("Debug console passed: completion, resources, items, research, logs, paused audio mix and immediate tutorial replay with resumed guidance.");
			GetTree().Quit();
		}
		catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
		finally { game.EndSession(); tutorial.StatePath = originalTutorial; saves.SaveDirectoryPath = original; directory.Delete(true); }
	}

	private async Task Frame()
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	private static void Check(bool valid, string failure)
	{
		if (!valid) throw new InvalidOperationException(failure);
	}
}
#endif
