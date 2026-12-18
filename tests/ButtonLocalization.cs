using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;

// Compare the rendered captions, not Button.Text: Godot keeps the untranslated key there.
public partial class ButtonLocalization : Node
{
	private SubViewport _viewport = null!;

	public override async void _Ready()
	{
		var saves = SaveManager.Instance;
		string previousDirectory = saves.SaveDirectoryPath;
		var directory = Directory.CreateTempSubdirectory("boxtory-buttons-");
		try
		{
			saves.SaveDirectoryPath = directory.FullName;
			TranslationServer.SetLocale(L10n.Chinese);
			_viewport = new SubViewport { Size = new(1080, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
			AddChild(_viewport);
			AddChild(new TextureRect { Texture = _viewport.GetTexture(), Size = _viewport.Size });
			var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
			_viewport.AddChild(main);
			var host = main.GetNode<Node>("SceneContent");
			var menu = host.GetChild<MainMenu>(0);
			CheckFontCoverage(menu.GetThemeDefaultFont());
			await CheckScreen("main", menu.GetNode<Button>("%Start"), menu.GetNode<Button>("LanguageShortcut"));
			menu.OpenSaveSelection();
			var savePanel = menu.GetNode<SaveSelectPanel>("SaveSelectPanel");
			var slot = savePanel.GetNode<Control>("%Slots").GetChild(0);
			var name = slot.GetNode<LineEdit>("%SaveName");
			name.Text = "退出游戏";
			await CheckScreen("saves", slot.GetNode<Button>("%Primary"));
			if (name.Text != "退出游戏") throw new InvalidOperationException("Changing locale replaced the typed save name.");
			savePanel.Close();

			GameManager.Instance.AttachSession(1, "Localization", 0, new FactoryWorld());
			GameManager.Instance.LaunchSessionInWorkshop();
			var workshop = host.GetChild<Workshop>(0);
			workshop.SetTimePaused(true);
			workshop.SetMode(1);
			var hud = workshop.GetNode<WorkshopHud>("UI/WorkshopHud");
			var ui = main.GetNode<GlobalSessionUI>("GlobalUI");
			var categories = hud.GetNode<Control>("FloatingBuildDockAnchor/BuildCategoryBar/Margin/Categories");
			await CheckScreen("build", ui.GetNode<Button>("%BlueprintTab"), categories.GetNode<Button>("Category1"),
				categories.GetNode<KeycapActionChip>("Exit"));

			TranslationServer.SetLocale(L10n.English);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var dock = hud.GetNode<Control>("FloatingBuildDockAnchor/BuildCategoryBar");
			await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
			var title = hud.FindChild("IronSource", true, false).GetNode<Label>("Content/Title");
			if (title.Text != MachineManager.Instance.Create(BuildingKind.IronSource).Name)
				throw new InvalidOperationException("The visible build card kept its previous language.");
			if (dock.GetGlobalRect().Intersects(hud.GetNode<Control>("BottomRightAnchor").GetGlobalRect()))
				throw new InvalidOperationException("The translated build dock overlaps the session controls.");
			TranslationServer.SetLocale(L10n.Chinese);

			workshop.Select((int)BuildingKind.IronSource);
			var hints = hud.GetNode<Control>("PlacementStripAnchor/PlacementStrip/Margin/Hints");
			await CheckScreen("placement", hints.GetNode<KeycapActionChip>("Rotate"), hints.GetNode<KeycapActionChip>("Variant"));

			workshop.OpenEscapeMenu();
			await CheckScreen("escape", ui.Menu.GetNode<Button>("%Resume"), ui.Menu.GetNode<Button>("%QuickSave"));
			ui.Menu.CloseMenu();
			await CheckResearchTitles(host);
			GD.Print("Localization passed: main menu, saves, workspace tabs, build dock, placement hints, Escape menu and research titles.");
			GetTree().Quit();
		}
		catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
		finally
		{
			saves.SaveDirectoryPath = previousDirectory;
			directory.Delete(recursive: true);
		}
	}

	private static void CheckFontCoverage(Font themeFont)
	{
		var characters = new HashSet<Rune>();
		foreach (string path in ProjectSettings.GetSetting("internationalization/locale/translations").AsStringArray())
		{
			var catalog = GD.Load<Translation>(path);
			foreach (string key in catalog.GetMessageList())
				foreach (var rune in catalog.GetMessage(key).ToString().EnumerateRunes())
					if (!Rune.IsControl(rune)) characters.Add(rune);
		}
		var style = StyleManager.Instance;
		foreach (var font in new[] { themeFont, style.UiFont, style.UiBoldFont, style.MonoFont, style.MonoBoldFont })
			foreach (var rune in characters)
				if (!font.HasChar(rune.Value))
					throw new InvalidOperationException($"{font.ResourcePath}: missing '{rune}' (U+{rune.Value:X4}).");
	}

	private async Task CheckResearchTitles(Node host)
	{
		var nodes = ResearchManager.Nodes;
		ResearchManager.Instance.ImportUnlocks(nodes.Select(n => n.Id).ToArray(), applyGrants: false);
		SceneManager.Instance.SwitchScene(GD.Load<PackedScene>("res://scene/research_tree.tscn"));
		var map = host.GetChild<ResearchTree>(0).GetNode<Control>("%ResearchMap");
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		var first = map.GetNode<Control>("FirstCard");
		var cardSize = first.Size;
		int normalSize = first.GetNode<Label>("%Title").GetThemeFontSize("font_size");
		foreach (string locale in new[] { L10n.English, L10n.Chinese })
		{
			TranslationServer.SetLocale(locale);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
			foreach (var node in nodes)
			{
				var card = map.FindChild(node.Id, recursive: true, owned: false).GetParent<Control>();
				var title = card.GetNode<Label>("%Title");
				string text = L10n.Text(node.Name);
				var font = title.GetThemeFont("font");
				int size = title.GetThemeFontSize("font_size");
				float width = title.Size.X;
				var lastGlyph = title.GetCharacterBounds(text.Length - 1);
				if (!title.IsVisibleInTree() || !lastGlyph.HasArea() || !new Rect2(Vector2.Zero, title.Size).Encloses(lastGlyph) ||
					title.GetLineCount() != 1 || font.GetStringSize(text, fontSize: size).X > width || size > normalSize ||
					(size < normalSize && font.GetStringSize(text, fontSize: size + 1).X <= width) || card.Size != cardSize)
					throw new InvalidOperationException($"{locale}/{node.Id}: '{text}', visible={title.IsVisibleInTree()}, lines={title.GetLineCount()}, " +
						$"glyph={lastGlyph}, label={title.Size}, size={size}/{normalSize}, width={font.GetStringSize(text, fontSize: size).X}, card={card.Size}/{cardSize}.");
			}
			using var image = _viewport.GetTexture().GetImage();
			image.SavePng(ProjectSettings.GlobalizePath($"res://.godot/button-localization/research-{locale}.png"));
		}
	}

	private async Task CheckScreen(string screen, params Control[] controls)
	{
		// Let dock/placement entry animations finish before comparing pixels.
		await ToSignal(GetTree().CreateTimer(0.2), SceneTreeTimer.SignalName.Timeout);
		var sources = controls.Select(c => c is Button b ? b.Text : ((KeycapActionChip)c).ActionText).ToArray();
		var chinese = await Capture("zh");
		TranslationServer.SetLocale(L10n.English);
		var english = await Capture("en");
		var expected = sources.Select(source => L10n.Text(source)).ToArray();
		for (int i = 0; i < controls.Length; i++) SetCaption(controls[i], expected[i]);
		var literal = await Capture();
		for (int i = 0; i < controls.Length; i++)
		{
			if (!english[i].AsSpan().SequenceEqual(literal[i]) || chinese[i].AsSpan().SequenceEqual(english[i]))
				throw new InvalidOperationException($"{screen}/{controls[i].Name} did not render {expected[i]} in English.");
			SetCaption(controls[i], sources[i]);
		}
		TranslationServer.SetLocale(L10n.Chinese);
		var restored = await Capture();
		for (int i = 0; i < controls.Length; i++)
			if (!chinese[i].AsSpan().SequenceEqual(restored[i]))
				throw new InvalidOperationException($"{screen}/{controls[i].Name} did not return to Chinese.");

		async Task<byte[][]> Capture(string? locale = null)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
			using var image = _viewport.GetTexture().GetImage();
			if (locale != null)
			{
				string directory = ProjectSettings.GlobalizePath("res://.godot/button-localization");
				Directory.CreateDirectory(directory);
				image.SavePng(Path.Combine(directory, $"{screen}-{locale}.png"));
			}
			return controls.Select(c =>
			{
				if (!c.IsVisibleInTree()) throw new InvalidOperationException($"{screen}/{c.Name} is hidden.");
				using var crop = image.GetRegion((Rect2I)c.GetGlobalRect().Grow(-4));
				return crop.GetData();
			}).ToArray();
		}
	}

	private static void SetCaption(Control control, string text)
	{
		if (control is Button button) button.Text = text;
		else ((KeycapActionChip)control).ActionText = text;
	}
}
