using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

public partial class LocalizationCatalog : Node
{
	private static void Require(bool condition, string message)
	{
		if (!condition) throw new InvalidOperationException(message);
	}

	public override async void _Ready()
	{
		var tutorial = TutorialManager.Instance;
		string previousPath = tutorial.StatePath;
		string previousDirectory = SaveManager.Instance.SaveDirectoryPath;
		var directory = Directory.CreateTempSubdirectory("boxtory-localization-");
		try
		{
			tutorial.StatePath = Path.Combine(directory.FullName, "tutorial.json");
			SaveManager.Instance.SaveDirectoryPath = directory.FullName;
			tutorial.ResetAll();
			CheckLegacyNames();
			CheckStarterLine();
			var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
			AddChild(main);
			Require(!tutorial.HasActiveTutorial, "Opening the main menu started a workshop tutorial.");
			GameManager.Instance.AttachSession(1, "Localization", 0, new FactoryWorld());
			GameManager.Instance.LaunchSessionInWorkshop();
			var ui = main.GetNode<GlobalSessionUI>("GlobalUI");
			var dialog = ui.GetNode<TutorialDialog>("SessionOverlay/TutorialDialog");
			var body = dialog.GetNode<RichTextLabel>("Margin/Rows/Body");
			TranslationServer.SetLocale(L10n.Chinese);
			await Frame();
			Require(dialog.IsVisibleInTree() && tutorial.ActiveId == TutorialManager.FirstProductionLine && body.Text.Length > 0 && body.Text != tutorial.CurrentRawText,
				$"Entering the workshop did not show the first production line before any player action. visible={dialog.IsVisibleInTree()}, active={tutorial.ActiveId}, body={body.Text}");
			string chineseOpening = body.Text;
			int openingSegments = tutorial.SegmentCount;
			TranslationServer.SetLocale(L10n.English);
			await Frame();
			Require(body.Text.Length > 0 && body.Text != chineseOpening && body.Text != tutorial.CurrentRawText, "The opening tutorial did not switch to English.");
			TranslationServer.SetLocale(L10n.Chinese);
			SoundTriggers.Pulse(SoundCue.BoxDeploy);
			for (int i = 0; i < openingSegments; i++) await Click(dialog);
			await Frame();
			Require(tutorial.ActiveId == "box_deploy" && tutorial.SegmentCount == 2 && body.Text.Length > 0 && body.Text != tutorial.CurrentRawText,
				$"Numbered tutorial did not display its first translated segment: active={tutorial.ActiveId}, segment={tutorial.SegmentIndex}/{tutorial.SegmentCount}, dialog={dialog.GetGlobalRect()}, body={body.Text}.");
			string firstSegment = body.Text;
			await Click(dialog);
			Require(tutorial.SegmentIndex == 1 && body.Text != firstSegment, "Click did not display the second numbered segment.");
			string chineseSegment = body.Text;
			var hud = main.GetNode<Node>("SceneContent").GetChild<Workshop>(0).GetNode<WorkshopHud>("UI/WorkshopHud");
			hud.SetCursorTelemetry(Vector2I.Zero, null, 0);
			TranslationServer.SetLocale(L10n.English);
			await Frame();
			Require(body.Text.Length > 0 && body.Text != chineseSegment && body.Text != tutorial.CurrentRawText, "Switching locale did not translate the active segment.");
			Require(hud.GetNode<Label>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Target").Text.Contains("Empty tile"), "Cursor telemetry retained the previous locale.");
			var english = ResourceLoader.Load<Translation>("res://data/localization/en/tutorial.po");
			TranslationServer.RemoveTranslation(english);
			Require(tutorial.CurrentText == chineseSegment && tutorial.SegmentCount == 2, "Missing English text did not fall back to Chinese without shortening the tutorial.");
			TranslationServer.AddTranslation(english);
			SoundTriggers.Pulse(SoundCue.LandPurchase);
			SoundTriggers.Pulse(SoundCue.LandPurchase);
			await Click(dialog);
			Require(tutorial.ActiveId == "land_purchase" && tutorial.IsPlayed("box_deploy"), "Finishing one tutorial did not advance to the queued tutorial.");
			await Click(dialog);
			Require(tutorial.SegmentIndex == 1 && body.Text.Length > 0 && body.Text != tutorial.CurrentRawText, "Second numbered segment was not loaded.");
			SoundTriggers.Pulse(SoundCue.BoxDeploy);
			await Click(dialog);
			Require(!tutorial.HasActiveTutorial && !dialog.Visible, "Played or duplicate queued tutorials replayed.");
			using (var state = JsonDocument.Parse(File.ReadAllText(tutorial.StatePath)))
				Require(state.RootElement.GetProperty("played").GetArrayLength() == 3 && tutorial.IsPlayed(TutorialManager.FirstProductionLine), "Completed tutorial state was not persisted.");
			ui.Menu.OpenMenu();
			ui.Menu.GetNode<Button>("%Settings").EmitSignal(BaseButton.SignalName.Pressed);
			var settings = ui.Menu.GetNode<SettingsPanel>("SettingsPanel");
			settings.GetNode<Button>("%ResetTutorial").EmitSignal(BaseButton.SignalName.Pressed);
			Require(!tutorial.IsPlayed(TutorialManager.FirstProductionLine) && !tutorial.IsPlayed("box_deploy") && !tutorial.IsPlayed("land_purchase"), "Settings did not reset played state.");
			settings.Close();
			ui.Menu.CloseMenu();
			SoundTriggers.Pulse(SoundCue.BoxDeploy);
			await Frame();
			Require(tutorial.SegmentIndex == 0 && dialog.Visible, "Reset tutorial could not replay.");
			Require(ui.BlocksWorld(dialog.GetGlobalRect().GetCenter()), "Tutorial dialog allowed world input through.");
			if (DisplayServer.GetName() != "headless")
			{
				await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
				using var image = GetViewport().GetTexture().GetImage();
				image.SavePng("res://.godot/localization-tutorial.png");
			}
			var skip = dialog.GetNode<Button>("Margin/Rows/Header/Skip");
			string autoId = tutorial.ActiveId!;
			int autoSegment = tutorial.SegmentIndex;
			dialog.AutoAdvanceDelay = 0.4;
			await ToSignal(GetTree().CreateTimer(0.25), SceneTreeTimer.SignalName.Timeout);
			var dialogViewport = dialog.GetViewport();
			var motionPosition = dialog.GetGlobalRect().GetCenter();
			dialogViewport.PushInput(new InputEventMouseMotion { Position = motionPosition, GlobalPosition = motionPosition }, inLocalCoords: true);
			await ToSignal(GetTree().CreateTimer(0.25), SceneTreeTimer.SignalName.Timeout);
			Require(tutorial.ActiveId == autoId && tutorial.SegmentIndex == autoSegment, "Dialog interaction did not reset the auto-advance countdown.");
			await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
			Require(tutorial.ActiveId != autoId || tutorial.SegmentIndex != autoSegment, "Idle tutorial dialog did not auto-advance after the timeout.");
			SoundTriggers.Pulse(SoundCue.LandPurchase);
			string skipId = tutorial.ActiveId!;
			dialog.AutoAdvanceDelay = 60;
			var skipPosition = skip.GetGlobalRect().GetCenter();
			dialogViewport.PushInput(new InputEventMouseMotion { Position = skipPosition, GlobalPosition = skipPosition }, inLocalCoords: true);
			dialogViewport.PushInput(new InputEventMouseButton { Position = skipPosition, GlobalPosition = skipPosition, ButtonIndex = MouseButton.Left, Pressed = true }, inLocalCoords: true);
			dialogViewport.PushInput(new InputEventMouseButton { Position = skipPosition, GlobalPosition = skipPosition, ButtonIndex = MouseButton.Left, Pressed = false }, inLocalCoords: true);
			await Frame();
			Require(!tutorial.HasActiveTutorial && !dialog.Visible, "Skip did not dismiss the tutorial.");
			Require(tutorial.IsPlayed(skipId) && tutorial.IsPlayed("land_purchase"), "Skip did not record the dismissed tutorials as played.");
			SoundTriggers.Pulse(SoundCue.LandPurchase);
			await Frame();
			Require(!tutorial.HasActiveTutorial, "A skipped tutorial replayed.");
			await CheckEmptySlotTooltip(main);
			await CheckBlueprintCaptions(main.GetNode<Node>("SceneContent").GetChild<Workshop>(0));
			GD.Print("Localization catalog passed: legacy/custom names, numbered segments, locale switch, Chinese fallback, click progression, auto-advance, skip, queue, persistence and settings reset.");
			GetTree().Quit();
		}
		catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
		finally
		{
			tutorial.StatePath = previousPath;
			SaveManager.Instance.SaveDirectoryPath = previousDirectory;
			directory.Delete(recursive: true);
		}
	}

	private async Task CheckEmptySlotTooltip(MainScene main)
	{
		ResearchManager.Instance.ImportUnlocks([ResearchManager.BackpackTechnology]);
		var backpack = main.GetNode<Node>("SceneContent").GetChild<Workshop>(0).GetNode<BackpackView>("UI/Backpack");
		backpack.Toggle();
		await Frame();
		var cell = (ItemInfo)backpack.FindChild("BagSlot0", recursive: true, owned: false);
		var position = cell.GetGlobalRect().GetCenter();
		cell.GetViewport().PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, inLocalCoords: true);
		var body = main.GetNode<RichTextLabel>("UI/info_canvas/HoverInfo/Body");
		foreach (string locale in new[] { L10n.Chinese, L10n.English })
		{
			TranslationServer.SetLocale(locale);
			await Frame();
			string expected = L10n.Text("ui.right_click_to_take_1_shift_right_click_to_take_up_to_10_left_click_to_s") + "\n" + L10n.Text("ui.any_item");
			Require(body.IsVisibleInTree() && body.GetParsedText() == expected, $"{locale}: empty backpack slot tooltip was '{body.GetParsedText()}'.");
		}
		backpack.Toggle();
	}

	private async Task CheckBlueprintCaptions(Workshop workshop)
	{
		ResearchManager.Instance.ImportUnlocks(["K04"], applyGrants: false);
		workshop.ShowWorkspace(WorkspaceKind.Blueprints);
		var bench = workshop.GetNode<BlueprintWorkbench>("BlueprintWorkbench");
		var mosaic = bench.GetNode<BlueprintMosaicEditor>("UI/BlueprintPanel/%BlueprintMosaicEditor");
		mosaic.Mosaic = mosaic.Mosaic.With(0, "red");
		var quadrant = mosaic.GetNode<Button>("Quadrant0");
		var layout = new FactoryWorld(3, 3, freeBuild: true);
		for (int x = 0; x < 3; x++) Require(layout.TryPlace(BuildingKind.Belt, new(x, 1), 0), "Could not create the test blueprint.");
		var manager = BlueprintManager.Instance;
		var scan = manager.SaveFromWorld(null, "ui.root", 1, layout, out var saved, savePath: null);
		Require(scan.Ok, scan.Message);
		var library = bench.GetNode<BlueprintLibraryWindow>("LibraryLayer/BlueprintLibraryWindow");
		library.Open();
		try
		{
			library.FindChild("Bp_" + saved!.Id, owned: false).EmitSignal(BaseButton.SignalName.Pressed);
			var metadata = library.GetNode<Label>("%Metadata");
			foreach (string locale in new[] { L10n.Chinese, L10n.English })
			{
				TranslationServer.SetLocale(locale);
				await Frame();
				Require(quadrant.TooltipText == $"{L10n.Text("ui.top_left")} · {L10n.Text("ui.red_block")}", $"{locale}: mosaic tooltip was '{quadrant.TooltipText}'.");
				Require(metadata.IsVisibleInTree() && metadata.Text.Split('\n')[0].EndsWith(L10n.Text("ui.root"), StringComparison.Ordinal),
					$"{locale}: blueprint location was '{metadata.Text}'.");
			}
		}
		finally { library.Close(); manager.Delete(saved!.Id, savePath: null); }
	}

	private static void CheckStarterLine()
	{
		var world = new FactoryWorld();
		Require(world.Money == 200, "The tutorial must start with 200 credits.");
		var crate = new Vector2I(1, 2);
		var furnace = crate + Vector2I.Right;
		Require(world.TryPlace(BuildingKind.IronSource, crate, 0) && world.TryPlace(BuildingKind.Furnace, furnace, 0) &&
			world.TryPlace(BuildingKind.Market, furnace + Vector2I.Right, 0) && world.At(furnace)!.TrySelectRecipe(RecipeManager.IronSmeltingId),
			"The tutorial layout or smelting recipe is unavailable at the start.");
		Require(world.Money == 135, "The starter line no longer costs 65 credits.");
		for (int tick = 0; tick < 600; tick++)
		{
			world.AdvanceTicks(1);
			Require(!world.ShouldOfferEmergencyLoan, "The tutorial line triggered emergency financing before selling its first crate.");
		}
		Require(world.Earned == 30 && world.Money == 165 && world.At(crate) == null, "The tutorial line did not sell the first crate for 30 credits.");
		Require(world.TryPlace(BuildingKind.IronSource, crate, 0), "Could not restock the tutorial line.");
		world.AdvanceTicks(600);
		Require(world.Money == 175, "Restocking the line did not earn 10 credits after ore costs.");
	}

	private static void CheckLegacyNames()
	{
		var items = ItemManager.Instance.ExportPrototypeSnapshot();
		var machines = MachineManager.Instance.ExportPrototypeSnapshot();
		var research = ResearchManager.Instance.ExportPrototypeSnapshot();
		var chineseItems = ResourceLoader.Load<Translation>("res://data/localization/zh/item.po");
		var chineseMachines = ResourceLoader.Load<Translation>("res://data/localization/zh/machine.po");
		var chineseResearch = ResourceLoader.Load<Translation>("res://data/localization/zh/research.po");
		foreach (var item in items) item.Name = chineseItems.GetMessage(item.Name).ToString();
		foreach (var machine in machines)
		{
			machine.Name = chineseMachines.GetMessage(machine.Name).ToString();
			machine.Description = chineseMachines.GetMessage(machine.Description).ToString();
		}
		foreach (var node in research)
		{
			node.Name = chineseResearch.GetMessage(node.Name).ToString();
			node.Description = chineseResearch.GetMessage(node.Description).ToString();
		}
		ItemManager.Instance.ImportPrototypeSnapshot(items);
		MachineManager.Instance.ImportPrototypeSnapshot(machines);
		ResearchManager.Instance.ImportPrototypeSnapshot(research);
		TranslationServer.SetLocale(L10n.English);
		Require(L10n.Text(ItemManager.Instance.GetInfo("iron_ore").Name) == "Iron Ore", "Legacy item name did not translate.");
		Require(!MachineManager.Instance.GetInfo(BuildingKind.Furnace).Name.Contains("machine."), "Legacy machine name leaked a key.");
		Require(L10n.Text(ResearchManager.GetNode("K00").Name) != research.First(node => node.Id == "K00").Name, "Legacy research name did not translate.");
		items.First(item => item.Id == "iron_ore").Name = "玩家自定义矿石";
		ItemManager.Instance.ImportPrototypeSnapshot(items);
		Require(L10n.Text(ItemManager.Instance.GetInfo("iron_ore").Name) == "玩家自定义矿石", "Custom prototype name was replaced.");
		PrototypeCatalog.ResetToResources();
	}

	private async Task Click(Control dialog)
	{
		await Frame();
		var viewport = dialog.GetViewport();
		var position = dialog.GetGlobalRect().GetCenter();
		viewport.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = true }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = false }, inLocalCoords: true);
		await Frame();
	}

	private async Task Frame()
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}
}
