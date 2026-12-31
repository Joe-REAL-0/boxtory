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
			await CheckCrossingInspector();
			await CheckCorridorPortInspector();
			var area = new Control { Size = new Vector2(1080, 480) };
			AddChild(area);
			var hud = WorkshopHud.Create();
			area.AddChild(hud);
			var warehouse = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.Warehouse), Vector2I.Zero, 0, false);
			hud.SetInspection(warehouse, 0);
			foreach (var kind in new[] { BuildingKind.Buyer, BuildingKind.IronSource })
			{
				var building = new PlacedBuilding(MachineManager.Instance.Create(kind), Vector2I.Zero, 0, false);
				if (kind == BuildingKind.Buyer) building.SetInputSlotFilter(0, ItemManager.CopperOreId);
				hud.SetInspection(building, 0);
				if (hud.FindChild(kind + "Ports", true, false) is not PortDiagram)
					throw new InvalidOperationException($"{kind} output inspector did not bind.");
				if (kind == BuildingKind.Buyer)
				{
					if (hud.FindChild("WarehouseInventory", true, false) != null)
						throw new InvalidOperationException("Buyer inspector still lists the four cache slots.");
					if (hud.FindChild("Products", true, false) is not Control products ||
						!HasRecipeInfo(products))
						throw new InvalidOperationException("Buyer recipe selector does not show the purchase recipe with RecipeInfo.");
					if (hud.FindChild("Output0", true, false) is not ItemInfo outputSlot || outputSlot.EmptyMark.Length != 0)
						throw new InvalidOperationException("Buyer outlet slot should not show a filterable empty mark.");
				}
				else if (hud.FindChild("Source", true, false) is ItemInfo source &&
					source.GetNode<Label>("Quantity") is { Visible: true } quantity &&
					quantity.Text == $"×{building.RemainingStock}")
					;
				else throw new InvalidOperationException("Source inspector center slot did not show the remaining stock quantity.");
				hud.SetInspection(building, 0);
			}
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

	private static bool HasRecipeInfo(Node node)
	{
		if (node is RecipeInfo) return true;
		foreach (var child in node.GetChildren())
			if (HasRecipeInfo(child)) return true;
		return false;
	}

	private async Task CheckCrossingInspector()
	{
		var research = ResearchManager.Instance;
		var unlocks = research.ExportUnlocks();
		const int tierBase = 3;
		bool wasUnlocked = MachineManager.Instance.IsUnlocked(BuildingKind.Crossing, tierBase);
		var viewport = new SubViewport { Size = new(1080, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
		AddChild(viewport);
		try
		{
			research.ImportUnlocks([.. unlocks, ResearchManager.BackpackTechnology]);
			MachineManager.Instance.SetUnlocked(BuildingKind.Crossing, tierBase, true);
			var world = new FactoryWorld(3, 3);
			if (!world.TryPlace(BuildingKind.Crossing, Vector2I.One, 1, tierBase, mirrored: true))
				throw new InvalidOperationException("Could not place the rotated, mirrored crossing.");
			var crossing = world.At(Vector2I.One)!;
			string[] cargo = [ItemManager.CopperOreId, ItemManager.IronOreId, ItemManager.CopperIngotId, ItemManager.IronIngotId];
			for (int i = 0; i < cargo.Length; i++)
				if (crossing.PutStock(i < 2 ? StockArea.Input : StockArea.Output, i % 2,
					ItemManager.Instance.Create(cargo[i], packingLevel: i == 3 ? 1 : 0), 1, world.CurrentTick) != 1)
					throw new InvalidOperationException($"Could not seed crossing slot {i}.");

			var hud = WorkshopHud.Create();
			viewport.AddChild(hud);
			hud.StockWorld = world;
			int changes = 0;
			hud.ConfigurationChanged += () => changes++;
			hud.StockChanged += () => hud.SetInspection(crossing, 0);
			hud.SetInspection(crossing, 0);
			await SettleLayout();
			var ports = (Control)hud.FindChild("CrossingPorts", owned: false);
			var sprite = ports.GetNode<Control>("CrossingSprite");
			var button = sprite.GetNode<Button>("SwitchRoute");
			string[] names = ["North", "East", "South", "West"];
			Vector2I[] directions = [Vector2I.Up, Vector2I.Right, Vector2I.Down, Vector2I.Left];
			// Mirroring left/right, then rotating clockwise, sends local W/S/E/N to S/W/N/E.
			int[][] compassSlots = [[2, 3, 0, 1], [3, 2, 0, 1], [1, 2, 0, 3]];
			for (int step = 0; step <= 3; step++)
			{
				int route = step % 3;
				if (world.At(Vector2I.One) != crossing || crossing.Definition.Variant != tierBase + route ||
					crossing.Rotation != 1 || !crossing.Mirrored || changes != step)
					throw new InvalidOperationException($"After {step} clicks: variant {crossing.Definition.Variant}, {changes} configuration changes.");
				var center = sprite.GetGlobalRect().GetCenter();
				for (int side = 0; side < names.Length; side++)
				{
					var arm = ports.GetNode<Control>(names[side]);
					if (arm.GetChildCount() != 1 || arm.GetChild(0) is not ItemInfo slot || !slot.IsVisibleInTree())
						throw new InvalidOperationException($"{names[side]} must show exactly one ItemInfo.");
					var rect = slot.GetGlobalRect();
					Vector2 direction = directions[side];
					var delta = rect.GetCenter() - center;
					if (delta.Dot(direction) <= 0 || Mathf.Abs(delta.Cross(direction)) > 1 || rect.Intersects(sprite.GetGlobalRect()))
						throw new InvalidOperationException($"{names[side]} is misplaced relative to the thumbnail: {delta}.");
					int index = compassSlots[route][side];
					var port = (index < 2 ? crossing.InputPorts : crossing.OutputPorts)[index % 2];
					if (port.Facing != directions[side] || slot.ItemId != cargo[index])
						throw new InvalidOperationException($"Route {route}: {names[side]} should show {cargo[index]}, got {slot.ItemId} (port facing {port.Facing}).");
				}
				if (step == 2)
				{
					if (DisplayServer.GetName() != "headless")
					{
						await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
						using var image = viewport.GetTexture().GetImage();
						if (image.SavePng(ProjectSettings.GlobalizePath("res://.godot/crossing-inspector.png")) != Error.Ok)
							throw new InvalidOperationException("Could not capture the crossing inspector.");
					}
					// West was input B; it must now withdraw from, and deposit back into, output B.
					var west = ports.GetNode<Control>("West").GetChild<ItemInfo>(0);
					Click(viewport, west.GetGlobalRect().GetCenter());
					if (world.Inventory.Hand is not { Item.Id: ItemManager.IronIngotId, Item.PackingLevel: 1, Count: 1 } ||
						crossing.CrossingOutputSlots[1] != null || west.ItemId != null)
						throw new InvalidOperationException("West did not withdraw the displayed packed output after switching.");
					Click(viewport, west.GetGlobalRect().GetCenter());
					if (world.Inventory.Hand.Item != null || crossing.CrossingOutputSlots[1]?.PackingLevel != 1 || west.ItemId != cargo[3])
						throw new InvalidOperationException("West did not return the packed output to its lane.");
				}
				if (step == 3) break;
				if (!button.IsVisibleInTree() || !button.GetGlobalRect().HasPoint(center))
					throw new InvalidOperationException("SwitchRoute does not cover the center of the thumbnail.");
				Click(viewport, center);
				await SettleLayout();
			}
		}
		finally
		{
			viewport.Free();
			research.ImportUnlocks(unlocks);
			MachineManager.Instance.SetUnlocked(BuildingKind.Crossing, tierBase, wasUnlocked);
		}
	}

	private async Task CheckCorridorPortInspector()
	{
		var viewport = new SubViewport { Size = new Vector2I(1080, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
		AddChild(viewport);
		var research = ResearchManager.Instance;
		var unlocks = research.ExportUnlocks();
		try
		{
			research.ImportUnlocks([.. unlocks, ResearchManager.BackpackTechnology]);
			var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
			{
				Width = FactoryWorld.MapWidth, Height = FactoryWorld.MapHeight,
				PurchasedPlots = (1u << FactoryWorld.PlotCount) - 1,
			});
			var device = world.At(FactoryWorld.CorridorAt(0).CapA)!;
			var cargo = ItemManager.Instance.Create(ItemManager.IronIngotId, packingLevel: 1);
			if (device.PutStock(StockArea.Output, 0, cargo, 1, world.CurrentTick) != 1)
				throw new InvalidOperationException("Could not fill the teleporter output.");
			var hud = WorkshopHud.Create();
			viewport.AddChild(hud);
			hud.StockWorld = world;
			hud.StockChanged += () => hud.SetInspection(device, 0);
			hud.SetInspection(device, 0);
			await SettleLayout();
			var diagram = hud.FindChild("CorridorPortPorts", owned: false);
			string[] arms = ["West", "North", "East", "South"];
			for (int i = 0; i < arms.Length; i++)
			{
				var toggle = diagram.GetNode(arms[i]).GetChild<VerticalSwitch>(0);
				if (toggle.ButtonPressed != (i == 0)) throw new InvalidOperationException($"Wrong initial {arms[i]} switch.");
				Click(viewport, toggle.GetGlobalRect().GetCenter());
				if (device.IsInputPortActive(i) != (i != 0) || device.IsOutputEnabled(i) != (i != 0))
					throw new InvalidOperationException($"Clicking {arms[i]} did not switch both directions.");
			}
			var slot = (ItemInfo)hud.FindChild("InspectorStockView", owned: false).FindChild("Slot", owned: false);
			Click(viewport, slot.GetGlobalRect().GetCenter());
			if (world.Inventory.Hand.Item?.PackingLevel != 1 || device.OutputCount != 0 || slot.ItemId != null)
				throw new InvalidOperationException("Could not withdraw packed teleporter cargo.");
			Click(viewport, slot.GetGlobalRect().GetCenter());
			if (world.Inventory.Hand.Item != null || device.GetOutputSlot(0).Item?.PackingLevel != 1 || slot.ItemId != cargo.Id)
				throw new InvalidOperationException("Could not put cargo back in the shared output.");
		}
		finally
		{
			viewport.QueueFree();
			research.ImportUnlocks(unlocks);
		}

		}

	private static void Click(Viewport viewport, Vector2 point)
	{
		viewport.PushInput(new InputEventMouseMotion { Position = point }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true }, inLocalCoords: true);
		viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, inLocalCoords: true);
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
		var workspace = ui.GetNode<Control>("SessionOverlay/WorkspaceTabs");
		var tabs = ui.GetNode<HBoxContainer>("SessionOverlay/WorkspaceTabs/Tabs");
		var status = ui.GetNode<Label>("%ModeStatus");
		foreach (string locale in new[] { L10n.English, L10n.Chinese })
		{
			TranslationServer.SetLocale(locale);
			await SettleLayout();
			var bounds = workspace.GetGlobalRect();
			var statusRect = status.GetGlobalRect();
			if (statusRect.Position.X <= bounds.Position.X || statusRect.End.X >= bounds.End.X || statusRect.Size.X >= bounds.Size.X)
				throw new InvalidOperationException($"Mode status is not narrower than the workspace header in {locale}: {statusRect} / {bounds}.");
			foreach (Button tab in tabs.GetChildren())
			{
				var rect = tab.GetGlobalRect();
				if (rect.End.Y > statusRect.Position.Y)
					throw new InvalidOperationException($"{tab.Name} overlaps the mode status in {locale}: {rect}.");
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
