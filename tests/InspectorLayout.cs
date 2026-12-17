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
			GD.Print("Inspector layout passed: short viewport, expanded viewport and taller telemetry.");
			GetTree().Quit();
		}
		catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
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
