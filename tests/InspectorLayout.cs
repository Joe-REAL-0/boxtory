using System;
using System.Threading.Tasks;
using Godot;

public partial class InspectorLayout : Node
{
	public override async void _Ready()
	{
		TranslationServer.SetLocale(L10n.Chinese); // Assertions match the zh source copy regardless of user settings.
		try
		{
			var area = new Control { Size = new Vector2(1080, 480) };
			AddChild(area);
			var hud = WorkshopHud.Create();
			area.AddChild(hud);
			var warehouse = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Warehouse), Vector2I.Zero, 0, false);
			hud.SetInspection(warehouse, 0);
			var panel = (Control)hud.FindChild("BuildingInspector", true, false);
			var scroll = (ScrollContainer)panel.FindChild("InspectorScroll", true, false);
			var footer = hud.GetNode<Control>("BottomRightAnchor");
			await SettleLayout();
			await CheckScrollable(panel, scroll, footer);

			area.Size = new Vector2(1080, 720);
			await SettleLayout();
			if (scroll.GetVScrollBar().Visible || panel.GetGlobalRect().End.Y > footer.GetGlobalRect().Position.Y - 8)
				throw new InvalidOperationException("Warehouse details did not fit after increasing the available height.");
			// A taller telemetry panel must leave the last control reachable even without a viewport resize.
			footer.GetNode<Control>("SessionTelemetry").CustomMinimumSize = new Vector2(0, 260);
			await SettleLayout();
			await CheckScrollable(panel, scroll, footer);
			await CheckWorkspaceTabs();
			await CheckThroughputLimits(hud);
			await CheckBoxedResearchHeading(hud);
			GD.Print("Inspector layout passed: short viewport, expanded viewport and taller telemetry.");
			GetTree().Quit();
		}
		catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
	}

	private async Task CheckBoxedResearchHeading(WorkshopHud hud)
	{
		ResearchManager.Instance.ImportUnlocks(ResearchSystem.StationTechnologies);
		var layout = new FactoryWorld(3, 3, freeBuild: true);
		if (!layout.TryPlace(BuildingKind.ResearchLab, new(0, 1), 0)) throw new InvalidOperationException("Could not place research station.");
		var scan = BlueprintCompiler.Compile(layout, 1, _ => null);
		if (!scan.Ok) throw new InvalidOperationException(scan.Message);
		var blueprint = new BoxBlueprint { Id = "localization-lab", Level = 1, Buildings = BlueprintManager.ExportWorldBuildings(layout), Compiled = scan.Compiled };
		var world = new FactoryWorld(3, 3, freeBuild: true);
		if (!world.TryPlace(BuildingKind.BoxLv1, Vector2I.One, 0) || !world.AssignBoxBlueprint(world.At(Vector2I.One)!, blueprint))
			throw new InvalidOperationException("Could not install the research blueprint.");
		hud.SetInspection(world.At(Vector2I.One), 0);
		hud.FindChild("BoxPort0", owned: false).EmitSignal(BaseButton.SignalName.Pressed);
		hud.FindChild("GraphCore0", owned: false).EmitSignal(BaseButton.SignalName.Pressed);
		var heading = hud.FindChild("ResearchReadout", owned: false).GetNode<Label>("Heading");
		foreach (string locale in new[] { L10n.Chinese, L10n.English })
		{
			TranslationServer.SetLocale(locale);
			await SettleLayout();
			string suffix = MachineManager.Instance.GetInfo(BuildingKind.ResearchLab).Name + " · " + L10n.Text("ui.current_project_88615a");
			if (!heading.IsVisibleInTree() || !heading.Text.EndsWith(suffix, StringComparison.Ordinal))
				throw new InvalidOperationException($"{locale}: boxed research heading was '{heading.Text}'.");
		}
	}

	private async Task CheckThroughputLimits(WorkshopHud hud)
	{
		foreach (var kind in new[] { BuildingKind.Furnace, BuildingKind.Market })
		{
			var building = new PlacedBuilding(MachineManager.Instance.Create(kind), Vector2I.Zero, 0, false);
			if (kind == BuildingKind.Furnace && !building.TrySelectRecipe(RecipeManager.IronSmeltingId))
				throw new InvalidOperationException("Could not select the furnace recipe.");
			hud.SetInspection(building, 0);
			foreach (string locale in new[] { L10n.Chinese, L10n.English, L10n.Chinese })
			{
				TranslationServer.SetLocale(locale);
				await SettleLayout();
				var label = (Label)hud.FindChild("SlotLogisticsRates", recursive: true, owned: false);
				string rate = kind == BuildingKind.Market ? L10n.Text("ui.no_cooldown") : L10n.Format("ui.items_min", ProcessingStage.LogisticsItemsPerMinute);
				if (!label.IsVisibleInTree() || label.Text.Contains("ui.") || label.Text != L10n.Format("ui.transport_limit", rate))
					throw new InvalidOperationException($"{kind}/{locale}: unexpected throughput readout '{label.Text}'.");
			}
		}
	}

	private async Task CheckWorkspaceTabs()
	{
		var ui = GD.Load<PackedScene>("res://scene/global_ui.tscn").Instantiate<GlobalSessionUI>();
		AddChild(ui);
		ui.GetNode<Control>("SessionOverlay").Show();
		var tabs = ui.GetNode<HBoxContainer>("SessionOverlay/WorkspaceTabs/Tabs");
		var status = ui.GetNode<Label>("%ModeStatus");
		foreach (string locale in new[] { L10n.English, L10n.Chinese })
		{
			TranslationServer.SetLocale(locale);
			await SettleLayout();
			var seam = status.GetGlobalRect();
			foreach (Button tab in tabs.GetChildren())
			{
				var rect = tab.GetGlobalRect();
				if (rect.Position.X < seam.Position.X || rect.End.X > seam.End.X || rect.End.Y > seam.Position.Y)
					throw new InvalidOperationException($"{tab.Name} sticks out of the workspace header in {locale}: {rect}.");
			}
		}
	}

	private async Task SettleLayout()
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	private async Task CheckScrollable(Control panel, ScrollContainer scroll, Control footer)
	{
		if (panel.GetGlobalRect().End.Y > footer.GetGlobalRect().Position.Y - 8 || !scroll.GetVScrollBar().Visible)
			throw new InvalidOperationException($"Overlapping or unscrollable details: panel={panel.GetGlobalRect()}, footer={footer.GetGlobalRect()}, page={scroll.Size}.");
		scroll.ScrollVertical = (int)scroll.GetVScrollBar().MaxValue;
		await SettleLayout();
		var body = (Control)scroll.GetChild(0);
		if (scroll.ScrollVertical == 0 || body.GetGlobalRect().End.Y > scroll.GetGlobalRect().End.Y + 1)
			throw new InvalidOperationException("Last warehouse control was clipped after scrolling to the bottom.");
	}
}
