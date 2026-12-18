#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Godot;

/// <summary>Selected core status and the building-wide recipe catalog.</summary>
internal sealed partial class ProductionStockView : VBoxContainer
{
	private static readonly PackedScene Prefab = GD.Load<PackedScene>("res://scene/prefab/inspector/production_stock_view.tscn");
	private static readonly PackedScene CoreTab = GD.Load<PackedScene>("res://scene/prefab/inspector/production_core_tab.tscn");
	private static readonly PackedScene RecipeCatalog = GD.Load<PackedScene>("res://scene/prefab/inspector/production_recipe_catalog.tscn");
	private static readonly PackedScene StageRow = GD.Load<PackedScene>("res://scene/prefab/inspector/production_stage_row.tscn");
	private static readonly PackedScene LogisticsRate = GD.Load<PackedScene>("res://scene/prefab/inspector/production_logistics_rate.tscn");
	private static readonly PackedScene ResearchPanel = GD.Load<PackedScene>("res://scene/prefab/inspector/production_research_readout.tscn");
	private static readonly PackedScene StockSlot = GD.Load<PackedScene>("res://scene/prefab/inspector/production_stock_slot.tscn");
	private static readonly PackedScene ProcessEntry = GD.Load<PackedScene>("res://scene/prefab/inspector/production_process.tscn");
	private static readonly PackedScene ItemTarget = GD.Load<PackedScene>("res://scene/prefab/inspector/production_target_item.tscn");
	private static readonly PackedScene FundsTarget = GD.Load<PackedScene>("res://scene/prefab/inspector/production_target_funds.tscn");
	private static readonly PackedScene DataTarget = GD.Load<PackedScene>("res://scene/prefab/inspector/production_target_data.tscn");
	internal static string StudyStoragePause => L10n.Text("ui.storage_full_sample_output_paused");
	private PlacedBuilding _building = null!;
	private TactileTabButton[] _tabs = [];
	private readonly List<StageCaption> _stageCaptions = new();
	private readonly List<SlotReadout> _slots = new();
	private readonly List<ProcessReadout> _processes = new();
	private readonly List<(Label Label, bool IsTradeStation)> _logisticsRates = new();
	private readonly List<MachineProgress> _machineProgress = new();
	private readonly List<(ProcessingStage Stage, Label Waiting, Label Blocked, Label Research)> _serviceStatus = new();
	private readonly List<ResearchReadout> _research = new();
	private readonly List<(RecipeInfo Control, List<ProcessOption> Options)> _recipeCatalog = new();
	private VBoxContainer? _boxRates;
	private Label? _fundsConsumption;
	private Label? _fundsProduction;
	private Label? _researchProduction;
	private Label? _researchAcceleration;
	private double _shownFundsConsumption = double.NaN;
	private double _shownFundsProduction = double.NaN;
	private double _shownResearchRate = double.NaN;
	private int _shownAcceleration = -1;
	private VBoxContainer _runtime = null!;
	private Label? _inputDelay;
	private Label? _outputDelay;
	private int _maxInputs, _maxOutputs;
	private int _selected = -1;
	private ItemInfo.StockInteraction? _interact;

	internal static ProductionStockView Create(PlacedBuilding building, ItemInfo.StockInteraction? interact, bool graphSelection = false)
	{
		var view = Prefab.Instantiate<ProductionStockView>();
		view.Bind(building, interact, graphSelection);
		return view;
	}

	internal void Bind(PlacedBuilding building, ItemInfo.StockInteraction? interact, bool graphSelection)
	{
		_building = building;
		_interact = interact;
		var cores = building.ProcessingCores;
		_tabs = !graphSelection && cores.Length > 1 ? new TactileTabButton[cores.Length] : Array.Empty<TactileTabButton>();
		if (cores.IsEmpty)
		{
			GetNode<Label>(!building.Definition.IsBox || building.Box != null ? "NoCore"
				: building.BlueprintLocked ? "Locked" : "MissingBlueprint").Show();
			return;
		}

		foreach (var core in cores)
		{
			foreach (var (_, stage) in core.Stages)
			{
				_maxInputs = Math.Max(_maxInputs, stage.InputSlotCount);
				_maxOutputs = Math.Max(_maxOutputs, stage.OutputSlotCount);
			}
		}
		if (building.Definition.IsBox)
		{
			_boxRates = GetNode<VBoxContainer>("BoxResourceRates");
			_fundsConsumption = _boxRates.GetNode<Label>("FundsConsumption");
			_fundsProduction = _boxRates.GetNode<Label>("FundsProduction");
			_researchProduction = _boxRates.GetNode<Label>("ResearchProduction");
			_researchAcceleration = _boxRates.GetNode<Label>("ResearchAcceleration");
		}
		if (_tabs.Length != 0) AddTabs(cores);
		if (building.Definition.RequiresRecipeSelection)
		{
			_runtime = GetNode<VBoxContainer>("CoreDetails");
		}
		else
		{
			_runtime = GetNode<VBoxContainer>("CoreRuntime");
			if (building.Definition.IsBox)
			{
				var delays = GetNode<HBoxContainer>("CoreDelays");
				delays.Show();
				_inputDelay = delays.GetNode<Label>("InputDelay");
				_outputDelay = delays.GetNode<Label>("OutputDelay");
			}
			else if (building.Kind is not (BuildingKind.Market or BuildingKind.Uploader)) AddRecipeCatalog(cores);
		}
		_runtime.Show();
		SelectCore(0, cores[0]);
	}

	private void AddTabs(ReadOnlySpan<ProcessingCore> cores)
	{
		var scroll = GetNode<ScrollContainer>("CoreTabBar");
		scroll.Show();
		var row = scroll.GetNode<HBoxContainer>("Tabs");
		for (int i = 0; i < _tabs.Length; i++)
		{
			int index = i;
			var core = cores[i];
			var button = _tabs[i] = CoreTab.Instantiate<TactileTabButton>();
			button.Name = $"Core{i + 1}";
			button.Pressed += () => SelectCore(index, core);
			row.AddChild(button);
		}
		RefreshTabCaptions();
	}

	private void RefreshTabCaptions()
	{
		for (int i = 0; i < _tabs.Length; i++)
		{
			_tabs[i].Text = L10n.Format("ui.core_571eec", i + 1);
			InfoManager.Instance.Register(_tabs[i], L10n.Format("ui.processing_core", i + 1),
				L10n.Format("ui.core_location", _building.DeviceLocation(_building.ProcessingCores[i].Id)));
		}
	}

	internal void SelectCore(string id)
	{
		var cores = _building.ProcessingCores;
		for (int i = 0; i < cores.Length; i++)
			if (cores[i].Id == id) { SelectCore(i, cores[i]); return; }
	}

	private void SelectCore(int index, ProcessingCore core)
	{
		if (_selected == index) return;
		if (_tabs.Length != 0)
		{
			if (_selected >= 0) _tabs[_selected].Active = false;
			_tabs[index].Active = true;
		}
		_selected = index;
		Clear(_runtime);
		_stageCaptions.Clear();
		_slots.Clear();
		_logisticsRates.Clear();
		_processes.Clear();
		_research.Clear();
		_machineProgress.Clear();
		_serviceStatus.Clear();

		foreach (var (id, stage) in core.Stages)
		{
			AddLogisticsRates(_runtime, stage);
			var row = StageRow.Instantiate<HBoxContainer>();
			_runtime.AddChild(row, forceReadableName: true);
			var device = _building.Box is { } box ? box.Devices[id] : _building;
			var caption = new StageCaption(_building, id, stage.Definition);
			_stageCaptions.Add(caption);
			BindBuffer(row.GetNode<VBoxContainer>("InputBuffer"), caption, stage, device, input: true);
			var output = row.GetNode<VBoxContainer>("OutputBuffer");
			output.Visible = _maxOutputs != 0;
			if (output.Visible) BindBuffer(output, caption, stage, device, input: false);

			var machine = row.GetNode<VBoxContainer>("MachineProgress");
			machine.Visible = stage.Definition.RequiresRecipeSelection && !stage.Recipes[0].IsStudy;
			if (machine.Visible)
				_machineProgress.Add(new(stage.Recipes[0], machine.GetNode<ProgressBar>("Progress"), machine.GetNode<Label>("Rate")));
			var processes = row.GetNode<VBoxContainer>("ActiveProcesses");
			processes.Visible = !machine.Visible && stage.Definition.Kind != BuildingKind.Uploader;
			if (processes.Visible) BindServiceProcesses(processes, caption, stage);
			if (!HasStudyRecipe(stage)) continue;
			var column = ResearchPanel.Instantiate<VBoxContainer>();
			_runtime.AddChild(column, forceReadableName: true);
			if (_building.Definition.IsBox) caption.BindHeading(column.GetNode<Label>("Heading"));
			_research.Add(new(stage, column.GetNode<ProgressBar>("Progress"), column.GetNode<Label>("ResearchProject"), column.GetNode<Label>("Gain")));
		}
		Refresh();
		if (_inputDelay != null) RefreshDelays(core);
	}

	// A stage name may contain a localized machine name and a nested box location.
	private sealed class StageCaption(PlacedBuilding building, string id, BuildingDefinition definition)
	{
		private Label? _heading;
		private string _headingKey = "";
		internal string Text { get; private set; } = Format(building, id, definition);

		private static string Format(PlacedBuilding building, string id, BuildingDefinition definition) =>
			building.Definition.IsBox ? $"{building.DeviceLocation(id)} · {definition.Name}" : definition.Name;

		internal void BindHeading(Label heading)
		{
			_heading = heading;
			_headingKey = heading.Text;
			heading.Text = $"{Text} · {L10n.Text(_headingKey)}";
		}

		internal void Refresh()
		{
			Text = Format(building, id, definition);
			if (_heading != null) _heading.Text = $"{Text} · {L10n.Text(_headingKey)}";
		}
	}

	private static void Clear(Control container)
	{
		for (int i = container.GetChildCount() - 1; i >= 0; i--)
		{
			var child = container.GetChild(i);
			container.RemoveChild(child);
			child.QueueFree();
		}
	}

	private void BindBuffer(VBoxContainer column, StageCaption caption, ProcessingStage stage, PlacedBuilding device, bool input)
	{
		var grid = column.GetNode<GridContainer>("Slots");
		int columns = Math.Min(grid.Columns, input ? _maxInputs : _maxOutputs);
		float slotSide = column.CustomMinimumSize.X;
		column.CustomMinimumSize = new Vector2(columns * slotSide + Math.Max(0, columns - 1) * grid.GetThemeConstant("h_separation"), 0);
		bool labeled = !stage.Definition.RequiresRecipeSelection;
		bool sample = input && stage.Definition.Kind == BuildingKind.ResearchLab;
		column.GetNode<Label>("SampleHeading").Visible = labeled && sample;
		column.GetNode<Label>("InputHeading").Visible = labeled && input && !sample;
		column.GetNode<Label>("OutputHeading").Visible = labeled && !input;
		int count = input ? stage.InputSlotCount : stage.OutputSlotCount;
		for (int i = 0; i < count; i++)
		{
			var slot = StockSlot.Instantiate<ItemInfo>();
			slot.BindStock(new(_building, device, input ? StockArea.Input : StockArea.Output, i), _interact);
			grid.AddChild(slot);
			_slots.Add(new(stage, i, input, slot, _building.Definition.IsBox ? caption : null));
		}
		column.GetNode<Label>("Empty").Visible = labeled && count == 0;
	}

	private void BindServiceProcesses(VBoxContainer column, StageCaption caption, ProcessingStage stage)
	{
		_serviceStatus.Add((stage, column.GetNode<Label>("Waiting"), column.GetNode<Label>("OutputBlocked"), column.GetNode<Label>("ResearchStatus")));
		foreach (var option in stage.Recipes)
		{
			var entry = ProcessEntry.Instantiate<VBoxContainer>();
			entry.Name = $"Process_{option.Recipe.Id}";
			column.AddChild(entry);
			var target = entry.GetNode<HBoxContainer>("Top/Target");
			bool buyer = stage.Definition.Kind == BuildingKind.Buyer && !option.IsStudy;
			target.GetNode<Label>("Sample").Visible = option.IsStudy;
			target.GetNode<Label>("Purchase").Visible = buyer;
			target.GetNode<Label>("Product").Visible = !buyer && !option.IsStudy;
			var resources = option.Recipe.Outputs.Count != 0 ? option.Recipe.Outputs : option.Recipe.Inputs;
			var targetIcon = option.IsStudy ? ItemTarget.Instantiate<ItemInfo>() : CreateTargetIcon(resources[0]);
			if (option.IsStudy) ((ItemInfo)targetIcon).SetStudyRecipe(option.Recipe);
			target.AddChild(targetIcon);
			var status = entry.GetNode<Label>("Top/Status");
			var bar = entry.GetNode<ProcessTickBar>("Ticks");
			_processes.Add(new(stage, caption, option, entry, bar, status, targetIcon as ItemInfo));
		}
	}

	private static Control CreateTargetIcon(ResourceAmount output)
	{
		string outputId = output.ResourceId;
		if (string.IsNullOrEmpty(outputId))
		{
			var wildcardItem = ItemTarget.Instantiate<ItemInfo>();
			InfoManager.Instance.Register(wildcardItem, L10n.Text("ui.product"), $"{RecipeInfo.WildcardName(output)} ×{output.Amount}");
			return wildcardItem;
		}
		if (outputId is RecipeManager.ResearchDataId or RecipeManager.FundsId)
		{
			bool data = outputId == RecipeManager.ResearchDataId;
			var icon = (data ? DataTarget : FundsTarget).Instantiate<TextureRect>();
			InfoManager.Instance.Register(icon, L10n.Text(data ? "ui.research_data" : "ui.funds_bf5249"));
			return icon;
		}

		var item = ItemTarget.Instantiate<ItemInfo>();
		item.SetItem(outputId, output.Amount);
		return item;
	}

	private void AddRecipeCatalog(ReadOnlySpan<ProcessingCore> cores)
	{
		var recipes = new SortedDictionary<string, (RecipeInfo Control, List<ProcessOption> Options)>(StringComparer.Ordinal);
		foreach (var core in cores)
			foreach (var (_, stage) in core.Stages)
				foreach (var option in stage.Recipes)
				{
					if (!recipes.TryGetValue(option.Recipe.Id, out var entry))
					{
						var recipe = RecipeInfo.Create(option.Recipe);
						entry = (recipe, new List<ProcessOption>());
						recipes.Add(option.Recipe.Id, entry);
					}
					entry.Options.Add(option);
				}
		if (recipes.Count == 0) return;
		var list = RecipeCatalog.Instantiate<VBoxContainer>();
		AddChild(list);
		// Two columns only for compact single-input, single-output flows.
		bool compact = recipes.Values.All(entry => entry.Options[0].Recipe is { Inputs.Count: 1, Outputs.Count: 1 } recipe &&
			recipe.Inputs[0].ResourceId.Length > 0 && recipe.Outputs[0].ResourceId.Length > 0);
		var grid = list.GetNode<GridContainer>("Grid");
		if (!compact) grid.Columns = 1;
		foreach (var entry in recipes.Values)
		{
			grid.AddChild(entry.Control);
			_recipeCatalog.Add(entry);
		}
	}

	private void RefreshDelays(ProcessingCore core)
	{
		var links = _building.CompiledBox?.CoreLinks;
		string noEntry = L10n.Text(core.HasInternalSupply ? "ui.internal_supply" : "ui.no_external_route");
		if (core.EntryRoutes.Count == 0 && links?.Any(link => link.ToCoreId == core.Id) == true) noEntry = L10n.Text("ui.supplied_by_upstream_core");
		SetDelay(_inputDelay!, core.EntryRoutes, input: true, empty: noEntry);
		SetDelay(_outputDelay!, core.ExitRoutes, input: false, empty:
			L10n.Text(core.ExitRoutes.Count == 0 && links?.Any(link => link.FromCoreId == core.Id) == true ? "ui.feeds_downstream_core" : "ui.no_external_route"));
	}

	private void SetDelay(Label label, IReadOnlyList<CoreBoundaryRoute> routes, bool input, string empty)
	{
		string heading = L10n.Text(input ? "ui.input_delay" : "ui.output_delay");
		if (routes.Count == 0)
		{
			label.Text = $"{heading} · {empty}";
			InfoManager.Instance.Register(label, "");
			return;
		}

		int min = int.MaxValue, max = 0;
		var tooltip = _building.Definition.IsBox ? new StringBuilder() : null;
		foreach (var route in routes)
		{
			int delay = route.DelayTicks;
			min = Math.Min(min, delay);
			max = Math.Max(max, delay);
			if (tooltip == null) continue;
			string port = BoxGeometry.PortLabel(_building.Definition.BoxLevel, route.PortIndex);
			string slot = $"{_building.DeviceLocation(route.StageId)} · {L10n.Text(_building.Box!.Devices[route.StageId].Definition.Name)} · {L10n.Text(input ? "ui.input_slot" : "ui.output_slot")} {route.SlotIndex + 1}";
			string item = L10n.Text(ItemManager.Instance.GetInfo(route.ResourceId).Name);
			string target = input ? $"{port} · {item} → {slot}" : $"{slot} → {port} · {item}";
			if (tooltip.Length > 0) tooltip.Append('\n');
			tooltip.Append(target).Append(" · ").Append(GameManager.FormatDuration(delay));
		}
		string summary = GameManager.FormatDuration(min, max);
		label.Text = $"{heading} · {summary}";
		InfoManager.Instance.Register(label, tooltip == null ? "" : L10n.Format("ui.blueprint_routes", heading), tooltip?.ToString() ?? "");
	}

	private void AddLogisticsRates(VBoxContainer content, ProcessingStage stage)
	{
		bool input = stage.InputSlotCount != 0 && stage.Definition.InputPorts.Count != 0;
		bool output = stage.OutputSlotCount != 0 && stage.Definition.OutputPorts.Count != 0;
		if (!input && !output) return;
		var label = LogisticsRate.Instantiate<Label>();
		label.Text = LogisticsRateText(stage.IsTradeStation);
		_logisticsRates.Add((label, stage.IsTradeStation));
		content.AddChild(label, forceReadableName: true);
	}

	private static string LogisticsRateText(bool isTradeStation) => L10n.Format("ui.transport_limit",
		isTradeStation ? L10n.Text("ui.no_cooldown") : ItemRateText(ProcessingStage.LogisticsItemsPerMinute));

	internal void Refresh()
	{
		foreach (var slot in _slots) slot.Refresh();
		RefreshProgress();
	}
	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		RefreshTabCaptions();
		foreach (var caption in _stageCaptions) caption.Refresh();
		if (_inputDelay != null && _selected >= 0) RefreshDelays(_building.ProcessingCores[_selected]);
		foreach (var (label, isTradeStation) in _logisticsRates) label.Text = LogisticsRateText(isTradeStation);
		_shownFundsConsumption = _shownFundsProduction = _shownResearchRate = double.NaN;
		_shownAcceleration = -1;
		foreach (var slot in _slots) slot.Invalidate();
		foreach (var progress in _machineProgress) progress.Invalidate();
		foreach (var research in _research) research.Invalidate();
		foreach (var process in _processes) process.Invalidate();
		Refresh();
		RefreshBoxRates();
	}


	private void RefreshBoxRates()
	{
		if (_boxRates == null) return;

		double fundsConsumption = 0;
		double fundsProduction = 0;
		double researchRate = 0;
		int acceleration = 0;
		foreach (var core in _building.ProcessingCores)
			foreach (var (_, stage) in core.Stages)
			{
				if (!stage.PoweredOn || stage.AccelerationPaused) continue;
				if (stage.Definition.Kind == BuildingKind.Market)
				{
					fundsProduction += MarketFundsRate(stage);
					continue;
				}
				if (stage.IsAccelerating) acceleration++;
				else if (HasStudyRecipe(stage) && !stage.StudyPausedForStorage && stage.DisplayInput() is { } sample &&
					sample.Id != ResearchManager.TransceiverId && (stage.FirstActive is { IsStudy: true } ||
					DisplayStudyRecipe(stage, sample) is { } study && ResearchManager.Instance.TryGetStudyDurationTicks(
						sample.Id, sample.PackingLevel, study.ResearchOutputMultiplier, out _)))
					researchRate += BuildingManager.TicksPerSecond;
				foreach (var option in stage.Recipes)
				{
					if (!option.Enabled && !option.Active) continue;
					int durationTicks = option.Active ? option.DurationTicks : option.Recipe.DurationTicks;
					if (stage.IsTradeStation) durationTicks = Math.Max(durationTicks, 1);
					double duration = durationTicks * BuildingManager.TickSeconds;
					if (duration <= 0) continue;
					fundsConsumption += option.FundsCost / duration;
					fundsProduction += option.DisplayFundsYield / duration;
				}
			}

		if (_shownFundsConsumption == fundsConsumption && _shownFundsProduction == fundsProduction &&
			_shownResearchRate == researchRate && _shownAcceleration == acceleration) return;
		_shownFundsConsumption = fundsConsumption;
		_shownFundsProduction = fundsProduction;
		_shownResearchRate = researchRate;
		_shownAcceleration = acceleration;
		_fundsConsumption!.Visible = fundsConsumption > 0;
		_fundsConsumption.Text = L10n.Format("ui.spending_s", Credits.FormatRate(fundsConsumption));
		_fundsProduction!.Visible = fundsProduction > 0;
		_fundsProduction.Text = L10n.Format("ui.income_s", Credits.FormatRate(fundsProduction));
		_researchProduction!.Visible = researchRate > 0;
		_researchProduction.Text = L10n.Format("ui.research_data_s", Credits.FormatRate(researchRate));
		_researchAcceleration!.Visible = acceleration > 0;
		_researchAcceleration.Text = L10n.Format("ui.research_speed_points_s", (Credits)((long)acceleration * BuildingManager.TicksPerSecond));
		_boxRates.Visible = fundsConsumption > 0 || fundsProduction > 0 || researchRate > 0 || acceleration > 0;
	}

	private static string FormatRate(double rate) => rate.ToString("G4", CultureInfo.InvariantCulture);

	private static double MarketFundsRate(ProcessingStage stage)
	{
		var active = stage.FirstActive;
		string? itemId = stage.InputSlotCount == 0 ? null : stage.GetInputSlot(0).Item?.Id;
		double maximum = 0;
		foreach (var option in stage.Recipes)
		{
			if (!option.Enabled && !option.Active) continue;
			int duration = option.Active ? option.DurationTicks : option.Recipe.DurationTicks;
			duration = Math.Max(duration, 1);
			double rate = option.DisplayFundsYield * BuildingManager.TicksPerSecond / duration;
			if (option == active || (active == null && itemId != null && option.Inputs.Length != 0 &&
				option.Inputs[0].Item.Id == itemId)) return rate;
			maximum = Math.Max(maximum, rate);
		}
		return maximum;
	}

	internal void RefreshProgress()
	{
		foreach (var (control, options) in _recipeCatalog)
		{
			bool enabled = false;
			foreach (var option in options) enabled |= option.Enabled || option.Active;
			control.Visible = enabled;
			if (enabled && options[0].IsStudy)
			{
				var option = options[0];
				if (option.Active) control.RefreshStudy(option.ActiveInputs[0].Item, option.DurationTicks);
				else
				{
					var sample = _building.Machine!.DisplayInput();
					control.RefreshStudy(sample != null && option.Recipe.Inputs[0].Matches(sample) ? sample : null);
				}
			}
		}
		RefreshBoxRates();
		bool poweredOn = _building.PoweredOn;
		foreach (var progress in _machineProgress) progress.Refresh(poweredOn);
		foreach (var process in _processes) process.Refresh();
		foreach (var (stage, waiting, blocked, research) in _serviceStatus)
		{
			bool idle = stage.PoweredOn && stage.FirstActive == null;
			research.Visible = idle && HasStudyRecipe(stage);
			blocked.Visible = idle && !research.Visible && stage.IsOutputBlocked;
			waiting.Visible = idle && !research.Visible && !blocked.Visible;
			if (research.Visible) research.Text = ResearchWaitingStatus(stage);
		}
		foreach (var research in _research) research.Refresh();
	}

	internal static bool HasStudyRecipe(ProcessingStage stage)
	{
		for (int i = 0; i < stage.Recipes.Count; i++)
			if (stage.Recipes[i].IsStudy) return true;
		return false;
	}

	// Prefer the running recipe; otherwise use the first eligible recipe in scheduling order.
	// Keep the first blocked match for explaining why the sample has not started.
	private static Recipe? DisplayStudyRecipe(ProcessingStage stage, ItemDefinition sample)
	{
		if (stage.FirstActive is { IsStudy: true } active) return active.Recipe;
		if (stage.Recipes.Count == 1)
		{
			var only = stage.Recipes[0];
			return only.IsStudy && only.Enabled && only.Recipe.Inputs[0].Matches(sample) ? only.Recipe : null;
		}
		Recipe? blocked = null;
		for (int i = 0; i < stage.Recipes.Count; i++)
		{
			var option = stage.Recipes[i];
			var recipe = option.Recipe;
			if (!option.IsStudy || !option.Enabled || !recipe.Inputs[0].Matches(sample)) continue;
			blocked ??= recipe;
			if (!ResearchManager.Instance.TryGetStudyDurationTicks(sample.Id, sample.PackingLevel, recipe.ResearchOutputMultiplier, out _)) continue;
			if (sample.Id == ResearchManager.TransceiverId || stage.IsPreview || !ResearchManager.Instance.IsDataStorageFull) return recipe;
		}
		return blocked;
	}

	internal static string ResearchWaitingStatus(ProcessingStage stage)
	{
		if (stage.DisplayInput() is not { } sample) return L10n.Text("ui.waiting_for_a_sample_or_fuel");
		bool fuel = sample.Id == ResearchManager.TransceiverId;
		if (!fuel && stage.StudyPausedForStorage) return L10n.Text("ui.storage_full_sample_output_paused");
		if (stage.AccelerationPaused) return L10n.Text("ui.acceleration_queue_empty");
		if (DisplayStudyRecipe(stage, sample) is not { } study)
			return L10n.Text(!fuel && ResearchManager.Instance.GetResearchValue(sample.Id) == 0 ? "ui.research_complete_try_another_sample" : "ui.no_matching_research_recipe");
		if (!ResearchManager.Instance.TryGetStudyDurationTicks(sample.Id, sample.PackingLevel, study.ResearchOutputMultiplier, out _))
			return RecipeInfo.StudyUnavailableText(sample.Id);
		return L10n.Text(fuel ? "ui.waiting_for_acceleration" : "ui.awaiting_research");
	}

	private sealed class SlotReadout(ProcessingStage stage, int index, bool input, ItemInfo control, StageCaption? caption)
	{
		private BufferSlot? _shown;
		private string _title = FormatTitle(index, input, caption);

		private static string FormatTitle(int index, bool input, StageCaption? caption)
		{
			string slot = $"{L10n.Text(input ? "ui.input_slot" : "ui.output_slot")} {index + 1}";
			return caption == null ? slot : $"{caption.Text} · {slot}";
		}

		internal void Invalidate()
		{
			_title = FormatTitle(index, input, caption);
			_shown = null;
		}

		internal void Refresh()
		{
			control.SetSlotFilter(input ? stage.GetInputSlotFilter(index) : stage.GetOutputSlotFilter(index));
			var slot = input ? stage.GetInputSlot(index) : stage.GetOutputSlot(index);
			if (input && HasStudyRecipe(stage))
				control.SetStudyRecipe(slot.Item is { } sample ? DisplayStudyRecipe(stage, sample) : null);
			if (_shown == slot) return;
			_shown = slot;
			control.SetItem(slot.Item?.Id, slot.Count, reserved: slot.Item != null && slot.Count == 0, packingLevel: slot.Item?.PackingLevel ?? 0);
			string text = slot.Item != null ? $"{_title} ×{slot.Count}" : _title;
			if (slot.Occupied > 0) text += $"\n{L10n.Text(input ? "ui.processing" : "ui.ready_to_output")} ×{slot.Occupied}";
			if (slot.Reserved > 0) text += $"\n{L10n.Text(input ? "ui.inbound" : "ui.outbound")} ×{slot.Reserved}";
			control.SetSlotDetails(text);
		}
	}

	private static double ItemRate(ProcessOption option, int duration)
	{
		long quantity = 0;
		if (option.Active)
		{
			for (int i = 0; i < option.ActiveOutputCount; i++) quantity += option.ActiveOutputs[i].Amount;
		}
		else
		{
			foreach (var output in option.Recipe.Outputs)
				if (output.ResourceId is not (RecipeManager.FundsId or RecipeManager.ResearchDataId)) quantity += output.Amount;
		}
		return quantity == 0 ? 0 : duration == 0 ? double.PositiveInfinity : (double)quantity * BuildingManager.TicksPerSecond * 60 / duration;
	}

	private static string ItemRateText(double rate) => double.IsPositiveInfinity(rate) ? L10n.Text("ui.items_min_fff062") : L10n.Format("ui.items_min", FormatRate(rate));

	private sealed class MachineProgress(ProcessOption option, ProgressBar bar, Label rateLabel)
	{
		private int _elapsed = -1, _duration = -1;
		private double _shownRate = -1;
		internal void Invalidate() => (_elapsed, _duration, _shownRate) = (-1, -1, -1);

		internal void Refresh(bool poweredOn)
		{
			int elapsed = option.Active ? option.ElapsedTicks : -1;
			int duration = option.Active ? option.DurationTicks : option.Recipe.DurationTicks;
			double rate = poweredOn ? ItemRate(option, duration) : 0;
			if (rate != _shownRate)
			{
				_shownRate = rate;
				rateLabel.Text = ItemRateText(rate);
			}
			if (elapsed == _elapsed && duration == _duration) return;
			(_elapsed, _duration) = (elapsed, duration);
			double value = elapsed < 0 ? 0 : duration == 0 ? 100 : 100.0 * elapsed / duration;
			bar.Value = value;
		}
	}

	private sealed class ResearchReadout(ProcessingStage stage, ProgressBar bar, Label project, Label gain)
	{
		private ResearchNode? _head;
		private string? _itemId;
		private int _progress = -1, _stored = -1, _capacity = -1, _packingLevel = -1;
		private int _snapshot = -1;
		private long _revision = -1;
		private string _sample = "";
		private Recipe? _recipe;
		private bool _paused, _accelerating, _poweredOn;

		internal void Invalidate()
		{
			_head = null;
			_itemId = null;
			_progress = _stored = _capacity = _packingLevel = _snapshot = -1;
			_revision = -1;
		}

		internal void Refresh()
		{
			bool poweredOn = stage.PoweredOn;
			var research = ResearchManager.Instance;
			var head = research.CurrentProject;
			var item = stage.DisplayInput();
			var recipe = item == null ? null : DisplayStudyRecipe(stage, item);
			int snapshot = stage.FirstActive is { IsStudy: true } active ? active.DurationTicks : 0;
			bool paused = item != null && (stage.StudyPausedForStorage || stage.AccelerationPaused);
			bool accelerating = stage.IsAccelerating;
			if (_head != head || _progress != research.CurrentProgress)
			{
				(_head, _progress) = (head, research.CurrentProgress);
				bar.Visible = head != null;
				bar.MaxValue = head?.RequiredProgress ?? 1;
				bar.Value = _progress;
				project.Text = head == null ? L10n.Text("ui.no_research_project") : L10n.Format("{0} · {1}/{2}", L10n.Text(head.Name), (Credits)_progress, (Credits)head.RequiredProgress);
				project.TooltipText = project.Text;
			}
			int level = item?.PackingLevel ?? -1;
			bool sampleChanged = _itemId != item?.Id || _packingLevel != level || _recipe != recipe || _snapshot != snapshot ||
				_revision != PrototypeCatalog.Revision || _accelerating != accelerating;
			if (sampleChanged)
			{
				(_itemId, _packingLevel, _recipe, _snapshot, _revision, _accelerating) = (item?.Id, level, recipe, snapshot, PrototypeCatalog.Revision, accelerating);
				int ticks = snapshot;
				if (item == null) _sample = L10n.Text("ui.waiting_for_a_sample_or_fuel");
				else if (recipe == null) _sample = L10n.Text(item.Id != ResearchManager.TransceiverId && research.GetResearchValue(item.Id) == 0
					? "ui.research_complete_try_another_sample" : "ui.no_matching_research_recipe");
				else if (ticks <= 0 && !research.TryGetStudyDurationTicks(item.Id, level, recipe.ResearchOutputMultiplier, out ticks))
					_sample = RecipeInfo.StudyUnavailableText(item.Id);
				else if (item.Id == ResearchManager.TransceiverId)
					_sample = L10n.Format("ui.research_speed_points_s_duration_produces_0_research_data", L10n.Text(item.Name), L10n.Text(accelerating ? "ui.accelerating" : "ui.acceleration_fuel"),
						(Credits)BuildingManager.TicksPerSecond, GameManager.FormatDuration(ticks));
				else _sample = L10n.Format("ui.packing_level_produces_research_data_per_second_duration", L10n.Text(item.Name), level, (Credits)BuildingManager.TicksPerSecond, GameManager.FormatDuration(ticks));
			}
			if (!sampleChanged && _stored == research.StoredData && _capacity == research.StoredDataCapacity && _paused == paused && _poweredOn == poweredOn) return;
			(_stored, _capacity, _paused, _poweredOn) = (research.StoredData, research.StoredDataCapacity, paused, poweredOn);
			string note = poweredOn && paused ? "\n" + (stage.AccelerationPaused ? L10n.Text("ui.acceleration_queue_empty") : StudyStoragePause) : stage.IsPreview ? L10n.Text("ui.blueprint_preview") : "";
			gain.Text = L10n.Format("ui.unallocated_data_9889ba", (Credits)_stored, (Credits)_capacity, note, poweredOn ? _sample : L10n.Text("ui.powered_off"));
		}
	}

	private sealed class ProcessReadout(ProcessingStage stage, StageCaption caption, ProcessOption option, Control entry, ProcessTickBar bar, Label status, ItemInfo? targetIcon)
	{
		private int _shownElapsed = -1;
		private int _shownDuration = -1;
		private double _shownRate = -1;
		private bool _shownPaused, _shownAccelerating, _shownPoweredOn;
		internal void Invalidate() => (_shownElapsed, _shownDuration, _shownRate) = (-1, -1, -1);

		internal void Refresh()
		{
			bool poweredOn = stage.PoweredOn;
			int elapsed = option.Active ? option.ElapsedTicks : -1;
			int duration = option.Active ? option.DurationTicks : -1;
			bool study = option.IsStudy;
			bool durationChanged = duration != _shownDuration;
			bool paused = study && (stage.StudyPausedForStorage || stage.AccelerationPaused);
			bool pauseChanged = paused != _shownPaused;
			_shownPaused = paused;
			bool powerChanged = poweredOn != _shownPoweredOn;
			_shownPoweredOn = poweredOn;
			bool accelerating = study && stage.IsAccelerating;
			bool accelerationChanged = accelerating != _shownAccelerating;
			_shownAccelerating = accelerating;
			if (option.Active)
			{
				double rate = study || !poweredOn ? 0 : ItemRate(option, duration);
				if (!study && rate != _shownRate)
				{
					_shownRate = rate;
					status.Text = ItemRateText(rate);
				}
				if (study && option.ActiveInputCount > 0)
				{
					var input = option.ActiveInputs[0];
					targetIcon!.SetItem(input.Item.Id, input.Amount, packingLevel: input.Item.PackingLevel);
					targetIcon.SetStudySnapshot(duration);
				}
				else if (targetIcon != null && option.ActiveOutputCount > 0)
				{
					var output = option.ActiveOutputs[0];
					targetIcon.SetItem(output.Item.Id, output.Amount, packingLevel: output.Item.PackingLevel);
				}
			}
			if (_shownElapsed == elapsed && !durationChanged && !pauseChanged && !accelerationChanged && !powerChanged) return;
			bool previouslyFinished = _shownElapsed >= 0 && _shownElapsed == _shownDuration;
			_shownDuration = duration;
			_shownElapsed = elapsed;
			entry.Visible = option.Active;
			if (!option.Active) return;

			bool finished = elapsed == duration;
			bar.SetProgress(elapsed, duration);
			if (durationChanged || previouslyFinished != finished || pauseChanged || accelerationChanged || powerChanged)
			{
				if (study)
					status.Text = !poweredOn ? L10n.Text("ui.powered_off") : accelerating ? L10n.Text("ui.accelerating_b90d84") :
						stage.AccelerationPaused ? L10n.Text("ui.acceleration_queue_empty") :
						paused ? L10n.Text("ui.storage_full_paused") : finished ? L10n.Text("ui.done") :
						L10n.Format("ui.data_s", (Credits)BuildingManager.TicksPerSecond);
				status.ThemeTypeVariation = paused || finished ? "ProcessWarning" : "ProcessStatus";
				string timing = L10n.Format("ui.duration", caption.Text, GameManager.FormatDuration(option.DurationTicks));
				InfoManager.Instance.Register(status, L10n.Text(study ? "ui.research_process" : "ui.processes"),
					!poweredOn ? timing : accelerating ? L10n.Format("ui.factory_research_speed_points_s_until_the_fuel_runs_out", timing, (Credits)BuildingManager.TicksPerSecond) :
					stage.AccelerationPaused ? timing + "\n" + L10n.Text("ui.acceleration_queue_empty") :
					paused ? L10n.Format("ui.production_resumes_once_the_queue_consumes_stored_data", timing, StudyStoragePause) :
					finished && !study ? L10n.Format("ui.done_waiting_for_output", timing) : timing);
			}
		}
	}
}
