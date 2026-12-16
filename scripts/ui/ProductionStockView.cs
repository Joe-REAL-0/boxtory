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
	private const int BufferColumns = 4;
	private const int BufferSlotSize = 36;
	private const int SlotGap = 3;
	internal const string StudyStoragePause = "库存已满 · 全场研究暂停";
	private readonly PlacedBuilding _building;
	private readonly TactileTabButton[] _tabs;
	private readonly List<SlotReadout> _slots = new();
	private readonly List<ProcessReadout> _processes = new();
	private readonly List<MachineProgress> _machineProgress = new();
	private readonly List<(ProcessingStage Stage, Label Empty)> _serviceStatus = new();
	private readonly List<ResearchReadout> _research = new();
	private readonly List<(RecipeInfo Control, List<ProcessOption> Options)> _recipeCatalog = new();
	private VBoxContainer? _boxRates;
	private Label? _fundsConsumption;
	private Label? _fundsProduction;
	private Label? _researchProduction;
	private double _shownFundsConsumption = double.NaN;
	private double _shownFundsProduction = double.NaN;
	private double _shownResearchRate = double.NaN;
	private readonly VBoxContainer? _runtime;
	private readonly Label? _inputDelay;
	private readonly Label? _outputDelay;
	private readonly int _inputColumns;
	private readonly int _outputColumns;
	private int _selected = -1;
	private readonly ItemInfo.StockInteraction? _interact;

	internal ProductionStockView(PlacedBuilding building, ItemInfo.StockInteraction? interact, bool graphSelection = false)
	{
		Name = "ProductionStock";
		_building = building;
		_interact = interact;
		var cores = building.ProcessingCores;
		_tabs = !graphSelection && cores.Length > 1 ? new TactileTabButton[cores.Length] : Array.Empty<TactileTabButton>();
		if (cores.IsEmpty)
		{
			AddLine(this, !building.Definition.IsBox || building.Box != null ? "无加工核心"
				: building.BlueprintLocked ? "蓝图包含未解锁科技的建筑，解锁后自动运行" : "未绑定有效蓝图");
			return;
		}

		foreach (var core in cores)
		{
			foreach (var (_, stage) in core.Stages)
			{
				_inputColumns = Math.Max(_inputColumns, Math.Min(stage.InputSlotCount, BufferColumns));
				_outputColumns = Math.Max(_outputColumns, Math.Min(stage.OutputSlotCount, BufferColumns));
			}
		}
		if (building.Definition.IsBox)
		{
			var rates = new VBoxContainer { Name = "BoxResourceRates", Visible = false };
			_boxRates = rates;
			AddSectionHeading(rates, "理论速率");
			_fundsConsumption = AddLine(_boxRates, "");
			_fundsConsumption.Name = "FundsConsumption";
			_fundsProduction = AddLine(_boxRates, "");
			_fundsProduction.Name = "FundsProduction";
			_researchProduction = AddLine(_boxRates, "");
			_researchProduction.Name = "ResearchProduction";
			_fundsConsumption.AddThemeFontOverride("font", StyleManager.Instance.MonoFont);
			_fundsProduction.AddThemeFontOverride("font", StyleManager.Instance.MonoFont);
			_researchProduction.AddThemeFontOverride("font", StyleManager.Instance.MonoFont);
		}
		AddThemeConstantOverride("separation", 8);
		if (_tabs.Length != 0) AddTabs(cores);
		if (building.Definition.RequiresRecipeSelection)
		{
			_runtime = new VBoxContainer { Name = "CoreDetails" };
			AddChild(_runtime);
			SelectCore(0, cores[0]);
			return;
		}
		var delays = new HBoxContainer { Name = "CoreDelays", Visible = building.Definition.IsBox };
		delays.AddThemeConstantOverride("separation", 12);
		AddChild(delays);
		_inputDelay = AddDelayLabel(delays, "InputDelay");
		_outputDelay = AddDelayLabel(delays, "OutputDelay");
		_runtime = new VBoxContainer { Name = "CoreRuntime" };
		_runtime.AddThemeConstantOverride("separation", 8);
		AddChild(_runtime);
		if (!building.Definition.IsBox && building.Kind != BuildingKind.Uploader) AddRecipeCatalog(cores);
		if (_boxRates != null) AddChild(_boxRates);
		SelectCore(0, cores[0]);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion()) return;
		if (_selected < 0) return;
		var cores = _building.ProcessingCores;
		for (int i = 0; i < _tabs.Length; i++)
		{
			_tabs[i].LabelText = L10n.Format("核心 {0}", i + 1);
			InfoManager.Instance.Register(_tabs[i], L10n.Format("加工核心 {0}", i + 1), L10n.Format("核心位置：{0}", _building.DeviceLocation(cores[i].Id)));
		}
		_shownFundsConsumption = double.NaN;
		int index = _selected;
		_selected = -1;
		SelectCore(index, cores[index]);
	}

	private void AddTabs(ReadOnlySpan<ProcessingCore> cores)
	{
		var scroll = new ScrollContainer
		{
			Name = "CoreTabBar",
			VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
			MouseForcePassScrollEvents = false
		};
		AddChild(scroll);
		var row = new HBoxContainer();
		scroll.AddChild(row);
		for (int i = 0; i < _tabs.Length; i++)
		{
			int index = i;
			var core = cores[i];
			var button = _tabs[i] = new TactileTabButton { Name = $"Core{i + 1}", LabelText = L10n.Format("核心 {0}", i + 1) };
			button.Pressed += () => SelectCore(index, core);
			row.AddChild(button);
			InfoManager.Instance.Register(button, L10n.Format("加工核心 {0}", i + 1), L10n.Format("核心位置：{0}", _building.DeviceLocation(core.Id)));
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
		Clear(_runtime!);
		_slots.Clear();
		_processes.Clear();
		_research.Clear();
		_machineProgress.Clear();
		_serviceStatus.Clear();

		foreach (var (id, stage) in core.Stages)
		{
			AddLogisticsRates(_runtime!, stage);
			var row = new HBoxContainer { Name = "StageRow" };
			row.AddThemeConstantOverride("separation", 8);
			_runtime!.AddChild(row, forceReadableName: true);
			var device = _building.Box is { } box ? box.Devices[id] : _building;
			string stageLabel = _building.Definition.IsBox ? $"{_building.DeviceLocation(id)} · {stage.Definition.Name}" : stage.Definition.Name;
			AddBuffer(row, stageLabel, stage, device, input: true);
			if (stage.Definition.RequiresRecipeSelection && !stage.Recipes[0].IsStudy)
				AddMachineProgress(row, stage.Recipes[0]);
			else if (stage.Definition.Kind != BuildingKind.Uploader)
				AddServiceProcesses(row, stageLabel, stage);
			if (_outputColumns != 0) AddBuffer(row, stageLabel, stage, device, input: false);
			if (!HasStudyRecipe(stage)) continue;
			var title = _building.Definition.IsBox ? L10n.Format("{0} · 当前研究项目", stageLabel) : "当前研究项目";
			var column = new VBoxContainer();
			_runtime.AddChild(column);
			AddSectionHeading(column, title);
			var style = StyleManager.Instance;
			var bar = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(76, 8) };
			bar.AddThemeStyleboxOverride("background", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 0, 0));
			bar.AddThemeStyleboxOverride("fill", style.MakeFlatBox(style.SignalCyan, style.SignalCyan, 0, 0, 0));
			column.AddChild(bar);
			var project = AddLine(column, "");
			project.Name = "ResearchProject";
			project.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			project.AutowrapMode = TextServer.AutowrapMode.Off;
			var gain = AddLine(column, "", style.SignalCyan);
			gain.AddThemeFontOverride("font", style.MonoFont);
			_research.Add(new(stage, bar, project, gain));
		}
		Refresh();
		if (_inputDelay != null) RefreshDelays(core);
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

	private void AddBuffer(HBoxContainer row, string stageLabel, ProcessingStage stage, PlacedBuilding device, bool input)
	{
		int columns = input ? _inputColumns : _outputColumns;
		var column = new VBoxContainer
		{
			Name = input ? "InputBuffer" : "OutputBuffer",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(columns * BufferSlotSize + Math.Max(0, columns - 1) * SlotGap, 0)
		};
		row.AddChild(column);
		if (!stage.Definition.RequiresRecipeSelection)
		{
			var heading = Caption(input && stage.Definition.Kind == BuildingKind.ResearchLab ? "样品" : input ? "输入缓存" : "输出缓存");
			heading.HorizontalAlignment = HorizontalAlignment.Left;
			column.AddChild(heading);
		}
		var grid = new GridContainer { Name = "Slots", Columns = BufferColumns, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
		grid.AddThemeConstantOverride("h_separation", SlotGap);
		grid.AddThemeConstantOverride("v_separation", SlotGap);
		column.AddChild(grid);
		int count = input ? stage.InputSlotCount : stage.OutputSlotCount;
		for (int i = 0; i < count; i++)
		{
			var slot = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(BufferSlotSize, BufferSlotSize);
			slot.BindStock(new(_building, device, input ? StockArea.Input : StockArea.Output, i), _interact);
			grid.AddChild(slot);
			string title = $"{(input ? L10n.Text("输入槽") : L10n.Text("输出槽"))} {i + 1}";
			if (_building.Definition.IsBox) title = $"{stageLabel} · {title}";
			_slots.Add(new(stage, i, input, slot, title));
		}
		if (count == 0 && !stage.Definition.RequiresRecipeSelection) column.AddChild(Caption("—"));
	}

	private void AddMachineProgress(HBoxContainer row, ProcessOption option)
	{
		var column = new VBoxContainer { Name = "MachineProgress", CustomMinimumSize = new Vector2(104, 0),
			SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
		column.AddThemeConstantOverride("separation", 1);
		row.AddChild(column);
		var rate = Caption("", StyleManager.Instance.SignalCyan);
		rate.HorizontalAlignment = HorizontalAlignment.Right;
		column.AddChild(rate);
		var bar = new ProgressBar { Name = "Progress", ShowPercentage = false, CustomMinimumSize = new Vector2(0, 8) };
		bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = StyleManager.Instance.BorderStruct });
		bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = StyleManager.Instance.SignalCyan });
		column.AddChild(bar);
		_machineProgress.Add(new(option, bar, rate));
	}

	private void AddServiceProcesses(HBoxContainer row, string stageLabel, ProcessingStage stage)
	{
		var column = new VBoxContainer
		{
			Name = "ActiveProcesses", SizeFlagsHorizontal = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(176, 0)
		};
		column.AddThemeConstantOverride("separation", 6);
		row.AddChild(column);
		AddSectionHeading(column, "加工进程");
		var empty = Caption("等待原料", StyleManager.Instance.InkSecondary);
		empty.HorizontalAlignment = HorizontalAlignment.Left;
		column.AddChild(empty);
		_serviceStatus.Add((stage, empty));
		var style = StyleManager.Instance;
		foreach (var option in stage.Recipes)
		{
			var entry = new VBoxContainer { Name = $"Process_{option.Recipe.Id}", Visible = false };
			entry.AddThemeConstantOverride("separation", 2);
			column.AddChild(entry);
			var top = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
			entry.AddChild(top);
			var target = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
			target.AddChild(Caption(option.IsStudy ? "研究样品:" : stage.Definition.Kind == BuildingKind.Buyer ? "正在采购:" : "生产:"));
			var resources = option.Recipe.Outputs.Count != 0 ? option.Recipe.Outputs : option.Recipe.Inputs;
			var targetIcon = option.IsStudy ? CreateItemIcon() : CreateTargetIcon(resources[0]);
			if (option.IsStudy) ((ItemInfo)targetIcon).SetStudyRecipe(option.Recipe);
			target.AddChild(targetIcon);
			top.AddChild(target);
			var status = Caption("", style.SignalCyan);
			status.HorizontalAlignment = HorizontalAlignment.Right;
			status.AddThemeFontOverride("font", style.MonoBoldFont);
			status.MouseFilter = MouseFilterEnum.Pass;
			top.AddChild(status);
			var bar = new ProcessTickBar();
			entry.AddChild(bar);
			_processes.Add(new(stage, stageLabel, option, entry, bar, status, targetIcon as ItemInfo));
		}
	}

	private static ItemInfo CreateItemIcon()
	{
		var item = ItemInfo.Create();
		item.Disabled = true;
		item.MouseFilter = MouseFilterEnum.Pass;
		item.CustomMinimumSize = new Vector2(BufferSlotSize, BufferSlotSize);
		return item;
	}

	private static Control CreateTargetIcon(ResourceAmount output)
	{
		string outputId = output.ResourceId;
		if (string.IsNullOrEmpty(outputId))
		{
			var wildcardItem = CreateItemIcon();
			InfoManager.Instance.Register(wildcardItem, "产物", $"{RecipeInfo.WildcardName(output)} ×{output.Amount}");
			return wildcardItem;
		}
		if (outputId is RecipeManager.ResearchDataId or RecipeManager.FundsId)
		{
			bool data = outputId == RecipeManager.ResearchDataId;
			var icon = new TextureRect
			{
				Texture = GD.Load<Texture2D>(data ? "res://assets/research_data.svg" : "res://assets/funds.svg"),
				CustomMinimumSize = new Vector2(BufferSlotSize, BufferSlotSize),
				StretchMode = TextureRect.StretchModeEnum.KeepCentered,
				MouseFilter = MouseFilterEnum.Pass
			};
			InfoManager.Instance.Register(icon, data ? "研究数据" : "资金");
			return icon;
		}

		var item = CreateItemIcon();
		item.SetItem(outputId, output.Amount);
		return item;
	}

	private void AddRecipeCatalog(ReadOnlySpan<ProcessingCore> cores)
	{
		var list = new VBoxContainer { Name = "ProductionRecipes" };
		list.AddThemeConstantOverride("separation", 4);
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
		AddChild(list);
		AddSectionHeading(list, "可执行配方");
		// Two columns only for compact single-input, single-output flows.
		bool compact = recipes.Values.All(entry => entry.Options[0].Recipe is { Inputs.Count: 1, Outputs.Count: 1 } recipe &&
			recipe.Inputs[0].ResourceId.Length > 0 && recipe.Outputs[0].ResourceId.Length > 0);
		var grid = new GridContainer { Columns = compact ? 2 : 1, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		grid.AddThemeConstantOverride("h_separation", 4);
		grid.AddThemeConstantOverride("v_separation", 4);
		list.AddChild(grid);
		foreach (var entry in recipes.Values)
		{
			grid.AddChild(entry.Control);
			_recipeCatalog.Add(entry);
		}
	}

	private static Label AddDelayLabel(HBoxContainer row, string name)
	{
		var label = Caption("");
		var style = StyleManager.Instance;
		label.AddThemeFontOverride("font", style.MonoFont);
		label.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 5, 3));
		label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		label.Name = name;
		label.HorizontalAlignment = HorizontalAlignment.Left;
		label.MouseFilter = MouseFilterEnum.Pass;
		label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		row.AddChild(label);
		return label;
	}

	private void RefreshDelays(ProcessingCore core)
	{
		var links = _building.CompiledBox?.CoreLinks;
		string noEntry = core.HasInternalSupply ? L10n.Text("内部供料") : L10n.Text("无外部路线");
		if (core.EntryRoutes.Count == 0 && links?.Any(link => link.ToCoreId == core.Id) == true) noEntry = L10n.Text("上游核心供料");
		SetDelay(_inputDelay!, core.EntryRoutes, input: true, empty: noEntry);
		SetDelay(_outputDelay!, core.ExitRoutes, input: false, empty:
			core.ExitRoutes.Count == 0 && links?.Any(link => link.FromCoreId == core.Id) == true ? L10n.Text("送往下游核心") : L10n.Text("无外部路线"));
	}

	private void SetDelay(Label label, IReadOnlyList<CoreBoundaryRoute> routes, bool input, string empty)
	{
		string heading = input ? L10n.Text("输入延迟") : L10n.Text("输出延迟");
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
			string slot = $"{_building.DeviceLocation(route.StageId)} · {_building.Box!.Devices[route.StageId].Definition.Name} · {(input ? L10n.Text("输入槽") : L10n.Text("输出槽"))} {route.SlotIndex + 1}";
			string item = L10n.Text(ItemManager.Instance.GetInfo(route.ResourceId).Name);
			string target = input ? $"{port} · {item} → {slot}" : $"{slot} → {port} · {item}";
			if (tooltip.Length > 0) tooltip.Append('\n');
			tooltip.Append(target).Append(" · ").Append(GameManager.FormatDuration(delay));
		}
		string summary = GameManager.FormatDuration(min, max);
		label.Text = $"{heading} · {summary}";
		InfoManager.Instance.Register(label, tooltip == null ? "" : L10n.Format("{0} · 蓝图路线", heading), tooltip?.ToString() ?? "");
	}

	private static Label Caption(string text, Color? color = null) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, color ?? StyleManager.Instance.InkSecondary);

	private static Label AddLine(VBoxContainer content, string text, Color? color = null)
	{
		var label = Caption(text, color);
		label.HorizontalAlignment = HorizontalAlignment.Left;
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		content.AddChild(label);
		return label;
	}

	private static void AddLogisticsRates(VBoxContainer content, ProcessingStage stage)
	{
		bool input = stage.InputSlotCount != 0 && stage.Definition.InputPorts.Count != 0;
		bool output = stage.OutputSlotCount != 0 && stage.Definition.OutputPorts.Count != 0;
		if (!input && !output) return;
		string rate = stage.IsTradeStation ? L10n.Text("无冷却") : L10n.Format("{0}物品/min", FormatRate(ProcessingStage.LogisticsItemsPerMinute));
		AddLine(content, L10n.Format("物流上限：{0}", rate)).Name = "SlotLogisticsRates";
	}

	private static ColorRect Divider(bool vertical = false) => new()
	{
		Color = StyleManager.Instance.BorderStruct,
		MouseFilter = MouseFilterEnum.Ignore,
		CustomMinimumSize = vertical ? new Vector2(1, 0) : new Vector2(0, 1)
	};

	private static void AddSectionHeading(VBoxContainer column, string title)
	{
		column.AddChild(Divider());
		var style = StyleManager.Instance;
		column.AddChild(style.ApplyLabelStyle(new Label { Text = title }, style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
	}


	internal void Refresh()
	{
		foreach (var slot in _slots) slot.Refresh();
		RefreshProgress();
	}

	private void RefreshBoxRates()
	{
		if (_boxRates == null) return;

		double fundsConsumption = 0;
		double fundsProduction = 0;
		double researchRate = 0;
		foreach (var core in _building.ProcessingCores)
			foreach (var (_, stage) in core.Stages)
			{
				if (stage.Definition.Kind == BuildingKind.Market)
				{
					fundsProduction += MarketFundsRate(stage);
					continue;
				}
				if (HasStudyRecipe(stage) && stage.DisplayInput() is { } sample && DisplayStudyRecipe(stage, sample) is { } study &&
					study.TryGetDurationTicks(sample.PackingLevel, out int studyTicks))
				{
					var research = ResearchManager.Instance;
					if (research.GetSampleYield(sample.Id, sample.PackingLevel, study.ResearchOutputMultiplier) is long yield &&
						yield > 0 && (stage.IsPreview || research.CanApplySample(yield)))
						researchRate += studyTicks == 0 ? double.PositiveInfinity : yield / (studyTicks * BuildingManager.TickSeconds);
				}
				foreach (var option in stage.Recipes)
				{
					if (!option.Enabled && !option.Active) continue;
					int durationTicks = option.Active ? option.DurationTicks : option.Recipe.DurationTicks;
					if (stage.IsTradeStation) durationTicks = Math.Max(durationTicks, 1);
					double duration = durationTicks * BuildingManager.TickSeconds;
					if (duration <= 0) continue;
					fundsConsumption += option.FundsCost / duration;
					fundsProduction += option.FundsYield / duration;
				}
			}

		if (_shownFundsConsumption == fundsConsumption && _shownFundsProduction == fundsProduction &&
			_shownResearchRate == researchRate) return;
		_shownFundsConsumption = fundsConsumption;
		_shownFundsProduction = fundsProduction;
		_shownResearchRate = researchRate;
		_fundsConsumption!.Visible = fundsConsumption > 0;
		_fundsConsumption.Text = L10n.Format("资金消耗 ¥{0}/秒", Credits.FormatRate(fundsConsumption));
		_fundsProduction!.Visible = fundsProduction > 0;
		_fundsProduction.Text = L10n.Format("资金产出 ¥{0}/秒", Credits.FormatRate(fundsProduction));
		_researchProduction!.Visible = researchRate > 0;
		_researchProduction.Text = double.IsPositiveInfinity(researchRate) ? "研究数据 · 瞬时加工" : L10n.Format("研究数据 +{0} /秒", FormatRate(researchRate));
		_boxRates.Visible = fundsConsumption > 0 || fundsProduction > 0 || researchRate > 0;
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
			double rate = (double)option.FundsYield * BuildingManager.TicksPerSecond / duration;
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
				var sample = _building.Machine!.DisplayInput();
				control.RefreshStudy(sample != null && options[0].Recipe.Inputs[0].Matches(sample) ? sample : null);
			}
		}
		RefreshBoxRates();
		foreach (var progress in _machineProgress) progress.Refresh();
		foreach (var process in _processes) process.Refresh();
		foreach (var (stage, empty) in _serviceStatus)
		{
			empty.Visible = stage.FirstActive == null;
			if (empty.Visible) empty.Text = HasStudyRecipe(stage) ? ResearchWaitingStatus(stage)
				: stage.IsOutputBlocked ? "等待输出空间" : "等待原料";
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
			if (!recipe.TryGetDurationTicks(sample.PackingLevel, out _)) continue;
			var research = ResearchManager.Instance;
			if (stage.IsPreview || research.CanApplySample(research.GetSampleYield(sample.Id, sample.PackingLevel, recipe.ResearchOutputMultiplier))) return recipe;
		}
		return blocked;
	}

	internal static string ResearchWaitingStatus(ProcessingStage stage)
	{
		if (stage.StudyPausedForStorage) return StudyStoragePause;
		if (stage.DisplayInput() is not { } sample) return "等待样品";
		var research = ResearchManager.Instance;
		if (!stage.IsPreview && research.GetResearchValue(sample.Id) == 0) return "已研究完毕，请更换样品";
		if (DisplayStudyRecipe(stage, sample) is not { } study) return "没有匹配的研究配方";
		long? yield = research.GetSampleYield(sample.Id, sample.PackingLevel, study.ResearchOutputMultiplier);
		if (yield == null && !stage.IsPreview || !study.TryGetDurationTicks(sample.PackingLevel, out _)) return "样品包过大，请先解包";
		if (!stage.IsPreview && !research.CanApplySample(yield)) return "本批研究数据空间不足";
		return "等待研究";
	}

	private sealed class SlotReadout(ProcessingStage stage, int index, bool input, ItemInfo control, string title)
	{
		private BufferSlot? _shown;

		internal void Refresh()
		{
			control.SetSlotFilter(input ? stage.GetInputSlotFilter(index) : stage.GetOutputSlotFilter(index));
			var slot = input ? stage.GetInputSlot(index) : stage.GetOutputSlot(index);
			if (input && HasStudyRecipe(stage))
				control.SetStudyRecipe(slot.Item is { } sample ? DisplayStudyRecipe(stage, sample) : null);
			if (_shown == slot) return;
			_shown = slot;
			control.SetItem(slot.Item?.Id, slot.Count, reserved: slot.Item != null && slot.Count == 0, packingLevel: slot.Item?.PackingLevel ?? 0);
			string text = slot.Item != null ? $"{title} ×{slot.Count}" : title;
			if (slot.Occupied > 0) text += $"\n{(input ? L10n.Text("加工中") : L10n.Text("待出料"))} ×{slot.Occupied}";
			if (slot.Reserved > 0) text += $"\n{(input ? L10n.Text("运入中") : L10n.Text("运出中"))} ×{slot.Reserved}";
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

	private static string ItemRateText(double rate) => double.IsPositiveInfinity(rate) ? "∞物品/min" : L10n.Format("{0}物品/min", FormatRate(rate));

	private sealed class MachineProgress(ProcessOption option, ProgressBar bar, Label rateLabel)
	{
		private int _elapsed = -1, _duration = -1;
		private double _shownRate = -1;

		internal void Refresh()
		{
			int elapsed = option.Active ? option.ElapsedTicks : -1;
			int duration = option.Active ? option.DurationTicks : option.Recipe.DurationTicks;
			double rate = ItemRate(option, duration);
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
		private int _data = -1, _stored = -1, _capacity = -1, _packingLevel = -1;
		private long? _gain;
		private Recipe? _recipe;
		private bool _canSettle, _preview;

		internal void Refresh()
		{
			var research = ResearchManager.Instance;
			var head = research.CurrentProject;
			var item = stage.DisplayInput();
			var recipe = item == null ? null : DisplayStudyRecipe(stage, item);
			long? expected = item == null ? null : recipe == null ? research.GetResearchValue(item.Id) :
				research.GetSampleYield(item.Id, item.PackingLevel, recipe.ResearchOutputMultiplier);
			bool canSettle = recipe != null && research.CanApplySample(expected);
			if (_head == head && _data == research.CurrentData && _stored == research.StoredData && _capacity == research.StoredDataCapacity &&
				_itemId == item?.Id && _packingLevel == (item?.PackingLevel ?? -1) && _recipe == recipe &&
				_gain == expected && _canSettle == canSettle && _preview == stage.IsPreview) return;
			(_head, _data, _stored, _capacity) = (head, research.CurrentData, research.StoredData, research.StoredDataCapacity);
			(_itemId, _gain, _canSettle, _preview) = (item?.Id, expected, canSettle, stage.IsPreview);
			(_packingLevel, _recipe) = (item?.PackingLevel ?? -1, recipe);
			bar.Visible = head != null;
			bar.MaxValue = head?.RequiredData ?? 1;
			bar.Value = _data;
			project.Text = head == null ? "暂无研究项目" : $"{L10n.Text(head.Name)} · {_data}/{head.RequiredData}";
			project.TooltipText = project.Text;
			string stock = L10n.Format("未分配数据：{0} / {1}", _stored, _capacity);
			if (stage.StudyPausedForStorage) stock += $"\n{L10n.Text(StudyStoragePause)}";
			else if (stage.IsPreview) stock += L10n.Text("（蓝图预览）");
			string sample;
			if (item == null) sample = L10n.Text("等待样品");
			else if (recipe == null) sample = expected == 0 && !stage.IsPreview ? L10n.Text("已研究完毕，请更换样品") : L10n.Text("没有适用的研究配方");
			else
			{
				string amount = expected switch { null => L10n.Text("请先解包"), 0 => L10n.Text("已研究完毕"), _ => L10n.Format("预计 +{0} 数据", expected) };
				sample = L10n.Format("{0}（打包等级 {1}）：{2} · {3}", L10n.Text(item.Name), item.PackingLevel, amount, RecipeInfo.StudyDurationText(recipe, item.PackingLevel));
				if (expected is > 0 && !canSettle && !stage.IsPreview && !stage.StudyPausedForStorage) sample += L10n.Text(" · 本批数据空间不足");
			}
			gain.Text = $"{stock}\n{sample}";
		}
	}

	private sealed class ProcessReadout(ProcessingStage stage, string stageLabel, ProcessOption option, Control entry, ProcessTickBar bar, Label status, ItemInfo? targetIcon)
	{
		private int _shownElapsed = -1;
		private int _shownDuration = -1;
		private double _shownRate = -1;
		private bool _shownPaused;

		internal void Refresh()
		{
			int elapsed = option.Active ? option.ElapsedTicks : -1;
			int duration = option.Active ? option.DurationTicks : -1;
			bool study = option.IsStudy;
			bool durationChanged = duration != _shownDuration;
			bool paused = study && stage.StudyPausedForStorage;
			bool pauseChanged = paused != _shownPaused;
			_shownPaused = paused;
			if (option.Active)
			{
				double rate = study ? 0 : ItemRate(option, duration);
				if (!study && rate != _shownRate)
				{
					_shownRate = rate;
					status.Text = ItemRateText(rate);
				}
				if (study && option.ActiveInputCount > 0)
				{
					var input = option.ActiveInputs[0];
					targetIcon!.SetItem(input.Item.Id, input.Amount, packingLevel: input.Item.PackingLevel);
				}
				else if (targetIcon != null && option.ActiveOutputCount > 0)
				{
					var output = option.ActiveOutputs[0];
					targetIcon.SetItem(output.Item.Id, output.Amount, packingLevel: output.Item.PackingLevel);
				}
			}
			if (_shownElapsed == elapsed && !durationChanged && !pauseChanged) return;
			bool previouslyFinished = _shownElapsed >= 0 && _shownElapsed == _shownDuration;
			_shownDuration = duration;
			_shownElapsed = elapsed;
			entry.Visible = option.Active;
			if (!option.Active) return;

			bool finished = elapsed == duration;
			bar.SetProgress(elapsed, duration);
			if (durationChanged || previouslyFinished != finished || pauseChanged)
			{
				var style = StyleManager.Instance;
				if (study) status.Text = paused ? "满库暂停" : finished ? "等待结算" : "研究中";
				status.AddThemeColorOverride("font_color", paused || finished ? style.SignalAmber : style.SignalCyan);
				string timing = L10n.Format("{0} · 耗时 {1}", stageLabel, GameManager.FormatDuration(option.DurationTicks));
				InfoManager.Instance.Register(status, study ? "研究进程" : "加工进程",
					paused ? L10n.Format("{0}\n{1}。请选择研究项目。", timing, L10n.Text(StudyStoragePause)) :
					finished ? $"{timing}\n{(study ? L10n.Text("等待数据结算") : L10n.Text("已完成，等待输出"))}" : timing);
			}
		}
	}
}

internal sealed partial class ProcessTickBar : Control
{
	private const int BlockHeight = 6, Gap = 1, MinimumPitch = 4;
	private int _elapsed, _duration;
	// Packing can multiply a job into thousands of ticks; cap only the visual representation.
	private int DisplayTicks => Math.Min(_duration, 120);
	private int Columns => Math.Min(DisplayTicks, Math.Max(1, (int)(Size.X + Gap) / MinimumPitch));

	public ProcessTickBar()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		Resized += Relayout;
	}

	internal void SetProgress(int elapsed, int duration)
	{
		_elapsed = elapsed;
		if (_duration == duration) QueueRedraw();
		else
		{
			_duration = duration;
			Relayout();
		}
	}

	private void Relayout()
	{
		// Before the parent assigns a width, reserve a single row.
		int rows = DisplayTicks > 0 && Size.X > 0 ? 1 + (DisplayTicks - 1) / Columns : 1;
		CustomMinimumSize = new Vector2(0, rows * (float)(BlockHeight + Gap) - Gap);
		QueueRedraw();
	}

	public override void _Draw()
	{
		if (_duration == 0 || Size.X <= 0) return;
		int columns = Columns;
		float pitch = (Size.X + Gap) / columns;
		var style = StyleManager.Instance;
		for (int i = 0; i < DisplayTicks; i++)
		{
			int col = i % columns;
			float x = Mathf.Floor(col * pitch);
			float width = Mathf.Floor((col + 1) * pitch) - Gap - x;
			var block = new Rect2(x, i / columns * (float)(BlockHeight + Gap), width, BlockHeight);
			bool complete = (long)i * _duration < (long)_elapsed * DisplayTicks;
			DrawRect(block, complete ? style.SignalCyan : style.SurfaceRecessed);
			DrawRect(new Rect2(block.Position.X, block.End.Y - 1, width, 1), complete ? style.SignalCyanBacking : style.BorderStruct);
		}
	}
}
