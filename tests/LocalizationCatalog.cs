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
			var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
			AddChild(main);
			GameManager.Instance.AttachSession(1, "Localization", 0, new FactoryWorld());
			GameManager.Instance.LaunchSessionInWorkshop();
			var ui = main.GetNode<GlobalSessionUI>("GlobalUI");
			var dialog = ui.GetNode<TutorialDialog>("SessionOverlay/TutorialDialog");
			var body = dialog.GetNode<RichTextLabel>("Margin/Rows/Body");
			TranslationServer.SetLocale(L10n.Chinese);
			SoundTriggers.Pulse(SoundCue.MachinePlace);
			await Frame();
			Require(tutorial.SegmentCount == 3 && body.Text == "你放置了第一台生产机器。", "Numbered tutorial did not display its first Chinese segment.");
			await Click(dialog);
			Require(tutorial.SegmentIndex == 1 && body.Text.Contains("选择配方"), "Click did not display the second numbered segment.");
			var hud = main.GetNode<Node>("SceneContent").GetChild<Workshop>(0).GetNode<WorkshopHud>("UI/WorkshopHud");
			hud.SetCursorTelemetry(Vector2I.Zero, null, 0);
			TranslationServer.SetLocale(L10n.English);
			await Frame();
			Require(body.Text.StartsWith("Click a machine"), "Switching locale did not translate the active segment.");
			Require(hud.GetNode<Label>("BottomRightAnchor/SessionTelemetry/Margin/Readouts/Target").Text.Contains("Empty tile"), "Cursor telemetry retained the previous locale.");
			var english = ResourceLoader.Load<Translation>("res://data/localization/en/tutorial.po");
			TranslationServer.RemoveTranslation(english);
			Require(tutorial.CurrentText.Contains("选择配方") && tutorial.SegmentCount == 3, "Missing English text did not fall back to Chinese without shortening the tutorial.");
			TranslationServer.AddTranslation(english);
			SoundTriggers.Pulse(SoundCue.BeltPlace);
			SoundTriggers.Pulse(SoundCue.BeltPlace);
			await Click(dialog);
			Require(body.Text.StartsWith("Feed input materials"), "Third numbered segment was not loaded.");
			await Click(dialog);
			Require(tutorial.ActiveId == "place_belt" && tutorial.IsPlayed("place_machine"), "Finishing one tutorial did not advance to the queued tutorial.");
			SoundTriggers.Pulse(SoundCue.MachinePlace);
			await Click(dialog);
			await Click(dialog);
			await Click(dialog);
			Require(!tutorial.HasActiveTutorial && !dialog.Visible, "Played or duplicate queued tutorials replayed.");
			using (var state = JsonDocument.Parse(File.ReadAllText(tutorial.StatePath)))
				Require(state.RootElement.GetProperty("played").GetArrayLength() == 2, "Completed tutorial state was not persisted.");
			ui.Menu.OpenMenu();
			ui.Menu.GetNode<Button>("%Settings").EmitSignal(BaseButton.SignalName.Pressed);
			var settings = ui.Menu.GetNode<SettingsPanel>("SettingsPanel");
			settings.GetNode<Button>("%ResetTutorial").EmitSignal(BaseButton.SignalName.Pressed);
			Require(!tutorial.IsPlayed("place_machine") && !tutorial.IsPlayed("place_belt"), "Settings did not reset played state.");
			settings.Close();
			ui.Menu.CloseMenu();
			SoundTriggers.Pulse(SoundCue.MachinePlace);
			await Frame();
			Require(tutorial.SegmentIndex == 0 && dialog.Visible, "Reset tutorial could not replay.");
			Require(ui.BlocksWorld(dialog.GetGlobalRect().GetCenter()), "Tutorial dialog allowed world input through.");
			if (DisplayServer.GetName() != "headless")
			{
				await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
				using var image = GetViewport().GetTexture().GetImage();
				image.SavePng("res://.godot/localization-tutorial.png");
			}
			GD.Print("Localization catalog passed: legacy/custom names, numbered segments, locale switch, Chinese fallback, click progression, queue, persistence and settings reset.");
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
		var position = dialog.GetGlobalRect().GetCenter();
		Input.ParseInputEvent(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = true });
		Input.ParseInputEvent(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = false });
		await Frame();
	}

	private async Task Frame()
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}
}
