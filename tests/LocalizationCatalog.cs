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
			var ui = main.GetNode<GlobalSessionUI>("GlobalUI");
			var dialog = ui.GetNode<TutorialDialog>("SessionOverlay/TutorialLayer/Guidance/TutorialDialog");
			var body = dialog.GetNode<RichTextLabel>("Margin/Rows/Body");
			var progress = dialog.GetNode<Label>("Margin/Rows/Header/Progress");
			var chinese = ResourceLoader.Load<Translation>("res://data/localization/zh/tutorial.po");
			var english = ResourceLoader.Load<Translation>("res://data/localization/en/tutorial.po");
			const string line = TutorialManager.FirstProductionLine, income = TutorialManager.FirstIncome, copy = TutorialManager.ProductionLineCopy;
			static string Paragraph(Translation catalog, string id, int paragraph)
			{
				string key = $"tutorial.{id}.{paragraph}";
				string text = catalog.GetMessage(key).ToString();
				Require(text.Length != 0 && text != key, $"Missing original paragraph {catalog.Locale}/{key}.");
				return text;
			}
			void ExpectPage(string id, int page, int count, TutorialGoal goal, string text)
			{
				Require(dialog.IsVisibleInTree() && tutorial.ActiveId == id && tutorial.CurrentGoal == goal &&
					tutorial.SegmentIndex == page - 1 && tutorial.SegmentCount == count,
					$"Expected {id} {page}/{count} ({goal}); got {tutorial.ActiveId} {tutorial.SegmentIndex + 1}/{tutorial.SegmentCount} ({tutorial.CurrentGoal}), visible={dialog.IsVisibleInTree()}.");
				Require(body.Text == text && tutorial.CurrentText == text, $"{id} {page}/{count} ({goal}) expected verbatim '{text}'; dialog='{body.Text}', manager='{tutorial.CurrentText}'.");
				string counter = goal == TutorialGoal.Read ? L10n.Format("ui.click_to_continue", page, count) : $"{page} / {count}";
				Require(progress.Text == counter, $"{id}: expected page counter '{counter}', got '{progress.Text}'.");
				if (goal == TutorialGoal.Read) Require(ui.TutorialHighlightRect == null, $"Read page {id} {page} unexpectedly highlighted {ui.TutorialHighlightRect}.");
			}
			void ExpectIdle() => Require(!tutorial.HasActiveTutorial && tutorial.SegmentIndex == 0 && tutorial.SegmentCount == 0 &&
				tutorial.CurrentText.Length == 0 && !dialog.IsVisibleInTree() && ui.TutorialHighlightRect == null,
				$"Expected no tutorial; got {tutorial.ActiveId}, page {tutorial.SegmentIndex + 1}/{tutorial.SegmentCount}, visible={dialog.IsVisibleInTree()}, highlight={ui.TutorialHighlightRect}.");
			ExpectIdle(); // The main menu is not a workshop.
			foreach (bool inEnglish in new[] { false, true })
			{
				var catalog = inEnglish ? english : chinese;
				var locale = inEnglish ? L10n.English : L10n.Chinese;
				int count = inEnglish ? 7 : 8;
				TranslationServer.SetLocale(locale);
				tutorial.ResetAll();
				var world = new FactoryWorld();
				GameManager.Instance.AttachSession(inEnglish ? 2 : 1, $"Localization {locale}", 0, world);
				GameManager.Instance.LaunchSessionInWorkshop();
				var workshop = main.GetNode<Node>("SceneContent").GetChild<Workshop>(0);
				var hud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
				var board = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
				Vector2 Cell(Vector2I cell) => board.GetGlobalTransformWithCanvas() * (((Vector2)cell + Vector2.One * .5f) * FactoryBoard.CellSize);
				Control Target(string name) => hud.FindChild(name, owned: false) is Control control && control.IsVisibleInTree() ? control :
					throw new InvalidOperationException($"{name} not visible in {locale}/{hud.Mode} for {tutorial.ActiveId}/{tutorial.CurrentGoal}, pickerOpen={hud.IsPickerOpen}.");
				void ExpectTarget(Vector2 point, string name) => Require(ui.TutorialHighlightRect is { } rect && rect.HasPoint(point),
					$"{locale}/{tutorial.CurrentGoal}: expected highlight at {name} ({point}), got {ui.TutorialHighlightRect}.");
				void Page(int displayPage, TutorialGoal goal, int paragraph, string? clause = null) =>
					ExpectPage(line, displayPage, count, goal, clause ?? Paragraph(catalog, line, paragraph));
				var build = hud.GetNode<Control>("BottomRightAnchor/KeybindLegend/Build");
				async Task SelectCard(BuildingKind kind, int category)
				{
					if (hud.Mode != HudMode.Build) await Click(build);
					if (hud.FindChild(kind.ToString(), owned: false) is not Control card || !card.IsVisibleInTree())
						await Click(Target($"Category{category}"));
					var requested = Target(kind.ToString());
					ExpectTarget(Center(requested), requested.Name);
					await Click(requested);
					Require(workshop.GetSelection() == (int)kind, $"{locale}: clicking {kind} selected {workshop.GetSelection()} instead.");
				}
				var furnace = new Vector2I(2, 2);
				var source = furnace + Vector2I.Left;
				var market = furnace + Vector2I.Right;
				await Frame();
				Page(1, TutorialGoal.Read, 1);
				if (inEnglish)
				{
					await Click(body);
					Page(2, TutorialGoal.PlaceIronSource, 2);
					ExpectTarget(Center(Target("Pause")), "pause chip");
					await PressSpace();
					Require(workshop.IsTimePaused, "English ore-box paragraph: Space did not pause the workshop.");
					ExpectTarget(Center(build), "Build");
					await SelectCard(BuildingKind.IronSource, 0);
					await ClickAt(Cell(source));
					Page(3, TutorialGoal.PlaceFurnace, 3);
				}
				else
				{
					workshop.SetTimePaused(true);
					TranslationServer.SetLocale(L10n.English);
					await Frame();
					ExpectPage(line, 1, 7, TutorialGoal.Read, Paragraph(english, line, 1));
					TranslationServer.SetLocale(L10n.Chinese);
					await Frame();
					Page(1, TutorialGoal.Read, 1);
					TranslationServer.RemoveTranslation(english);
					try
					{
						TranslationServer.SetLocale(L10n.English);
						await Frame();
						Page(1, TutorialGoal.Read, 1); // Chinese text and its eight-page action plan must fall back together.
					}
					finally { TranslationServer.AddTranslation(english); }
					TranslationServer.SetLocale(L10n.Chinese);
					await Frame();
					await Click(body);
					Page(2, TutorialGoal.Read, 2); // Acknowledging the welcome must not skip the contract.
					await Click(body);
					Page(3, TutorialGoal.PlaceFurnace, 3, "先按B打开建筑模式,找到冶炼炉,把它摆下来,");
					await Click(body);
					await ToSignal(GetTree().CreateTimer(10.2), SceneTreeTimer.SignalName.Timeout);
					Page(3, TutorialGoal.PlaceFurnace, 3, "先按B打开建筑模式,找到冶炼炉,把它摆下来,"); // Neither text clicks nor idle time place a furnace.
					ExpectTarget(Center(build), "Build");
					await Click(build);
					ExpectTarget(Center(Target("Furnace")), "Furnace");
					await Click(Target("Category0")); // The catalog still permits browsing away.
					ExpectTarget(Center(Target("Category1")), "furnace category");
				}
				await SelectCard(BuildingKind.Furnace, 1);
				string placementText = body.Text;
				await ClickAt(Cell(furnace));
				if (inEnglish)
				{
					Page(3, TutorialGoal.PlaceMarket, 3); // Same paragraph; no recipe selected yet.
					await SelectCard(BuildingKind.Market, 0);
					ExpectTarget(Cell(market), "sale tile before recipe selection");
					await ClickAt(Cell(market));
				}
				string inspectionText = inEnglish ? Paragraph(english, line, 4) : "之后点击这个冶炼炉,在其中选择冶炼铁锭的配方";
				if (!inEnglish) Require(placementText + inspectionText == Paragraph(chinese, line, 3), "The split furnace instruction must reproduce every character of Chinese paragraph 3.");
				Page(4, TutorialGoal.InspectFurnace, inEnglish ? 4 : 3, inspectionText);
				if (!inEnglish)
				{
					// English still needs its ore box; switching back must remember this furnace.
					TranslationServer.SetLocale(L10n.English);
					await Frame();
					ExpectPage(line, 2, 7, TutorialGoal.PlaceIronSource, Paragraph(english, line, 2));
					TranslationServer.SetLocale(L10n.Chinese);
					await Frame();
					Page(4, TutorialGoal.InspectFurnace, 3, inspectionText);
					Require(tutorial.FocusCell == furnace, "Switching page plans lost the placed furnace.");
				}
				ExpectTarget(Cell(furnace), "placed furnace");
				await ClickAt(Cell(furnace));
				Page(4, TutorialGoal.ChooseIronRecipe, inEnglish ? 4 : 3, inspectionText);
				var inspector = Target("BuildingInspector");
				Require(dialog.GetGlobalRect().End.X < inspector.GetGlobalRect().Position.X, "Tutorial covered the furnace inspector.");
				var selector = Target("MachineRecipeSelector");
				ExpectTarget(Center(selector), "recipe selector");
				if (!inEnglish) Capture("tutorial-inspector"); // Never suspend a windowed run with the transient picker open.
				await Click(selector);
				Require(hud.IsPickerOpen, $"{locale}: selector click did not open the recipe picker; focus={GetViewport().GuiGetFocusOwner()?.GetPath()}.");
				var recipe = Target(RecipeManager.IronSmeltingId);
				ExpectTarget(Center(recipe), "iron recipe option");
				await Click(recipe);
				Require(world.At(furnace)?.SelectedRecipeId == RecipeManager.IronSmeltingId,
					$"{locale}: recipe click did not configure furnace: pickerOpen={hud.IsPickerOpen}, focus={GetViewport().GuiGetFocusOwner()?.GetPath()}.");
				if (!inEnglish)
				{
					Page(5, TutorialGoal.PlaceMarket, 4);
					await SelectCard(BuildingKind.Market, 0);
					await ClickAt(Cell(new Vector2I(4, 4)));
					Page(5, TutorialGoal.PlaceMarket, 4); // Right kind, not connected to the furnace.
					Require(dialog.GetGlobalRect().Position.X > GetViewport().GetVisibleRect().GetCenter().X, "Tutorial stayed left with inspector closed.");
					await SelectCard(BuildingKind.Market, 0);
					await ClickAt(Cell(market));
					Page(6, TutorialGoal.PlaceIronSource, 5);
					await SelectCard(BuildingKind.IronSource, 0);
					await ClickAt(Cell(source));
				}
				Page(inEnglish ? 5 : 7, TutorialGoal.EarnIncome, inEnglish ? 5 : 6);
				SoundTriggers.Pulse(SoundCue.Income); // A notification is not a sale at this station.
				Page(inEnglish ? 5 : 7, TutorialGoal.EarnIncome, inEnglish ? 5 : 6);
				await PressSpace();
				Require(!workshop.IsTimePaused, $"{locale}: Space did not resume the workshop.");
				world.AdvanceTicks(600);
				await Frame();
				Require(world.Earned == 30, $"{locale}: production line sold {world.Earned} credits; expected ten iron ingots for 30 credits.");
				if (inEnglish)
				{
					Page(6, TutorialGoal.Read, 6);
					await Click(body);
				}
				Page(count, TutorialGoal.OpenResearch, 7);
				await Click(ui.TutorialTab(WorkspaceKind.Research));
				Require(tutorial.IsPlayed(line), $"{locale}: opening Research did not persist the production lesson.");
				ExpectPage(income, 1, 3, TutorialGoal.Read, Paragraph(catalog, income, 1));
				await Click(ui.TutorialTab(WorkspaceKind.Factory));
				if (!inEnglish)
				{
					hud.SetCursorTelemetry(Vector2I.Zero, null, 0);
					TranslationServer.SetLocale(L10n.English);
					await Frame();
					ExpectPage(income, 1, 3, TutorialGoal.Read, Paragraph(english, income, 1));
					Require(hud.GetNode<Label>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Target").Text.Contains("Empty tile"), "Cursor telemetry retained the previous locale.");
					TranslationServer.SetLocale(L10n.Chinese);
					await Frame();
				}
				await Click(body);
				ExpectPage(income, 2, 3, TutorialGoal.InspectMarket, Paragraph(catalog, income, 2));
				await ClickAt(Cell(market));
				ExpectPage(income, 3, 3, TutorialGoal.Read, Paragraph(catalog, income, 3));
				await Click(body);
				ExpectPage(copy, 1, 3, TutorialGoal.SelectProductionLine, Paragraph(catalog, copy, 1));
				Require(ui.TutorialHighlightRect != null, $"{locale}: the copy tutorial did not highlight the production line.");
				tutorial.SkipAll();
				await Frame();
				ExpectIdle();
				using var state = JsonDocument.Parse(File.ReadAllText(tutorial.StatePath));
				Require(state.RootElement.GetProperty("played").GetArrayLength() == 3 && tutorial.IsPlayed(income) && tutorial.IsPlayed(copy),
					$"{locale}: completed tutorials were not persisted.");
			}
			ui.Menu.OpenMenu();
			ui.Menu.GetNode<Button>("%Settings").EmitSignal(BaseButton.SignalName.Pressed);
			var settings = ui.Menu.GetNode<SettingsPanel>("SettingsPanel");
			settings.GetNode<Button>("%ResetTutorial").EmitSignal(BaseButton.SignalName.Pressed);
			Require(!tutorial.IsPlayed(TutorialManager.FirstProductionLine) && !tutorial.IsPlayed("first_income"), "Settings did not reset played state.");
			settings.Close();
			ui.Menu.CloseMenu();
			SoundTriggers.Pulse(SoundCue.BoxDeploy);
			await Frame();
			Require(tutorial.SegmentIndex == 0 && dialog.Visible, "Reset tutorial could not replay.");
			Require(ui.BlocksWorld(dialog.GetGlobalRect().GetCenter()), "Tutorial dialog allowed world input through.");
			Capture("localization-tutorial");
			SoundTriggers.Pulse(SoundCue.LandPurchase);
			string skipId = tutorial.ActiveId!;
			await Click(dialog.GetNode<Button>("Margin/Rows/Header/Skip"));
			await Frame();
			Require(!tutorial.HasActiveTutorial && !dialog.Visible, "Skip did not dismiss the tutorial.");
			Require(tutorial.IsPlayed(skipId) && tutorial.IsPlayed("land_purchase"), "Skip did not record the dismissed tutorials as played.");
			SoundTriggers.Pulse(SoundCue.LandPurchase);
			await Frame();
			Require(!tutorial.HasActiveTutorial, "A skipped tutorial replayed.");
			await CheckEmptySlotTooltip(main);
			await CheckBlueprintCaptions(main.GetNode<Node>("SceneContent").GetChild<Workshop>(0));
			GD.Print("Localization catalog passed: guided tutorials, fallback, replay, skip, persistence, empty-slot tooltips and blueprint captions.");
			GetTree().Quit();
		}
		catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
		finally
		{
			GameManager.Instance.EndSession();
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
			string expected = L10n.Text("ui.inventory_click_controls") + "\n" + L10n.Text("ui.any_item");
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
		items.First(item => item.Id == "engine_housing").Name = "折叠光圈";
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
		research.First(node => node.Id == "P06").Name = "折叠光圈装配";
		ItemManager.Instance.ImportPrototypeSnapshot(items);
		MachineManager.Instance.ImportPrototypeSnapshot(machines);
		ResearchManager.Instance.ImportPrototypeSnapshot(research);
		TranslationServer.SetLocale(L10n.English);
		Require(L10n.Text(ItemManager.Instance.GetInfo("iron_ore").Name) == "Iron Ore", "Legacy item name did not translate.");
		Require(L10n.Text(ItemManager.Instance.GetInfo("engine_housing").Name) == L10n.Text("item.engine_housing.name") &&
			L10n.Text(ResearchManager.GetNode("P06").Name) == L10n.Text("research.p06.name"), "Legacy stock or research name failed translation");
		Require(!MachineManager.Instance.GetInfo(BuildingKind.Furnace).Name.Contains("machine."), "Legacy machine name leaked a key.");
		Require(L10n.Text(ResearchManager.GetNode("K00").Name) != research.First(node => node.Id == "K00").Name, "Legacy research name did not translate.");
		items.First(item => item.Id == "iron_ore").Name = "玩家自定义矿石";
		ItemManager.Instance.ImportPrototypeSnapshot(items);
		Require(L10n.Text(ItemManager.Instance.GetInfo("iron_ore").Name) == "玩家自定义矿石", "Custom prototype name was replaced.");
		PrototypeCatalog.ResetToResources();
	}

	private static Vector2 Center(Control control) => control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
	private Task Click(Control control) => ClickAt(Center(control));

	private async Task PressSpace()
	{
		GetViewport().PushInput(new InputEventKey { Keycode = Key.Space, Pressed = true }, true);
		GetViewport().PushInput(new InputEventKey { Keycode = Key.Space }, true);
		await Frame();
	}

	private async Task ClickAt(Vector2 position)
	{
		var viewport = GetViewport();
		viewport.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, true);
		viewport.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = true }, true);
		viewport.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left }, true);
		await Frame();
	}

	private void Capture(string name)
	{
		if (DisplayServer.GetName() == "headless") return;
		using var image = GetWindow().GetTexture().GetImage();
		Require(image != null && !image.IsEmpty() && image.SavePng($"res://.godot/{name}.png") == Error.Ok,
			$"Could not capture {name} from the rendered window ({DisplayServer.GetName()}).");
	}

	private async Task Frame()
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}
}
