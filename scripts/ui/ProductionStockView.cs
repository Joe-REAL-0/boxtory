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
	private readonly PlacedBuilding _building;
	private readonly TactileTabButton[] _tabs;
	private readonly List<SlotReadout> _slots = new();
	private readonly List<ProcessReadout> _processes = new();
	private readonly List<ResearchReadout> _research = new();
	private readonly List<RecipeInfo> _studyCatalog = new();
	private readonly List<(RecipeInfo Control, List<ProcessOption> Options)> _recipeCatalog = new();
	private VBoxContainer? _boxRates;
	private Label? _fundsConsumption;
	private Label? _fundsProduction;
	private Label? _researchProduction;
	private double _shownFundsConsumption = double.NaN;
	private double _shownFundsProduction = double.NaN;
	private double _shownResearchRate = double.NaN;
	private readonly ScrollContainer? _scroll;
	private readonly VBoxContainer? _runtime;
	private readonly Label? _inputDelay;
	private readonly Label? _outputDelay;
	private readonly int _inputColumns;
	private readonly int _outputColumns;
	private Label? _emptyProcesses;
	private int _selected = -1;
	private ProcessingCore? _selectedCore;
	private double _shownTravel = double.NaN;
	private readonly Action<ItemInfo, StockLocation> _sellRequested;

	internal ProductionStockView(PlacedBuilding building, Action<ItemInfo, StockLocation> sellRequested)
	{
		Name = "ProductionStock";
		_building = building;
		_sellRequested = sellRequested;
		var cores = building.ProcessingCores;
		_tabs = cores.Length > 1 ? new TactileTabButton[cores.Length] : Array.Empty<TactileTabButton>();
		if (cores.IsEmpty)
		{
			AddLine(this, !building.Definition.IsBox || building.Box != null ? "无加工核心"
				: building.BlueprintLocked ? "蓝图包含未解锁科技的建筑，解锁后自动运行" : "未绑定有效蓝图");
			return;
		}

		foreach (var core in cores)
		{
			int inputs = 0, outputs = 0;
			foreach (var (_, stage) in core.Stages)
			{
				inputs += stage.InputSlotCount;
				outputs += stage.OutputSlotCount;
			}
			_inputColumns = Math.Max(_inputColumns, Math.Min(inputs, BufferColumns));
			_outputColumns = Math.Max(_outputColumns, Math.Min(outputs, BufferColumns));
		}
		if (building.Definition.IsBox)
		{
			_boxRates = new VBoxContainer { Name = "BoxResourceRates", Visible = false };
			AddChild(_boxRates);
			_fundsConsumption = AddLine(_boxRates, "");
			_fundsConsumption.Name = "FundsConsumption";
			_fundsProduction = AddLine(_boxRates, "");
			_fundsProduction.Name = "FundsProduction";
			_researchProduction = AddLine(_boxRates, "");
			_researchProduction.Name = "ResearchProduction";
			_fundsProduction.MouseFilter = MouseFilterEnum.Pass;
			InfoManager.Instance.Register(_fundsProduction, "资金产出 · 理论速率",
				"汇总所有核心的启用配方及进行中的任务。出售站共用一个输入槽，优先采用当前任务或缓存物品的售价，否则采用启用售价的最大值。瞬时出售按每段运输时间输入一个物品估算，运输时间为零时采用刻间隔。实际速率受供料与路线限制。");
		}
		AddThemeConstantOverride("separation", 8);
		if (_tabs.Length != 0) AddTabs(cores);
		var delays = new HBoxContainer { Name = "CoreDelays" };
		delays.AddThemeConstantOverride("separation", 12);
		AddChild(delays);
		_inputDelay = AddDelayLabel(delays, "InputDelay");
		_outputDelay = AddDelayLabel(delays, "OutputDelay");
		_scroll = new ScrollContainer
		{
			Name = "CoreDetails",
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
			CustomMinimumSize = new Vector2(0, building.Definition.IsBox ? 300 : 228),
			MouseForcePassScrollEvents = false
		};
		AddChild(_scroll);
		var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		content.AddThemeConstantOverride("separation", 10);
		var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		margin.AddThemeConstantOverride("margin_right", 4);
		_scroll.AddChild(margin);
		margin.AddChild(content);

		_runtime = new VBoxContainer();
		content.AddChild(_runtime);
		AddRecipeCatalog(content, cores);
		SelectCore(0, cores[0]);
		RefreshBoxRates();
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
			var button = _tabs[i] = new TactileTabButton { Name = $"Core{i + 1}", LabelText = $"核心 {i + 1}" };
			button.Pressed += () => SelectCore(index, core);
			row.AddChild(button);
			InfoManager.Instance.Register(button, $"加工核心 {i + 1}", $"核心编号：{core.Id}");
		}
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
		_selectedCore = core;
		Clear(_runtime!);
		_slots.Clear();
		_processes.Clear();
		_research.Clear();
		_shownTravel = double.NaN;

		var row = new HBoxContainer { Name = "CoreRuntime" };
		row.AddThemeConstantOverride("separation", 12);
		_runtime!.AddChild(row);
		AddBuffer(row, core, input: true);
		AddProcesses(row, core);
		if (_outputColumns != 0) AddBuffer(row, core, input: false);
		foreach (var (id, stage) in core.Stages)
		{
			if (stage.Definition.Kind != BuildingKind.ResearchLab) continue;
			var title = _building.Definition.IsBox ? $"阶段 {id} · 当前研究项目" : "当前研究项目";
			var column = new VBoxContainer();
			_runtime.AddChild(column);
			column.AddChild(Caption(title, StyleManager.Instance.SignalCyan));
			var bar = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(76, 8) };
			column.AddChild(bar);
			var gain = Caption("");
			gain.Name = "ResearchProject";
			column.AddChild(gain);
			_research.Add(new(stage, bar, gain));
		}
		_scroll!.ScrollVertical = 0;
		Refresh();
		RefreshDelays(core);
		if (IsNodeReady()) UpdateDelayProcessing();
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

	private void AddBuffer(HBoxContainer row, ProcessingCore core, bool input)
	{
		int columns = input ? _inputColumns : _outputColumns;
		var column = new VBoxContainer
		{
			Name = input ? "InputBuffer" : "OutputBuffer",
			CustomMinimumSize = new Vector2(columns * BufferSlotSize + Math.Max(0, columns - 1) * SlotGap, 0)
		};
		row.AddChild(column);
		column.AddChild(Caption(input ? "输入缓存" : "输出缓存"));
		var grid = new GridContainer { Name = "Slots", Columns = BufferColumns, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		grid.AddThemeConstantOverride("h_separation", SlotGap);
		grid.AddThemeConstantOverride("v_separation", SlotGap);
		column.AddChild(grid);
		foreach (var (id, stage) in core.Stages)
		{
			int count = input ? stage.InputSlotCount : stage.OutputSlotCount;
			for (int i = 0; i < count; i++)
			{
				var slot = ItemInfo.Create();
				slot.CustomMinimumSize = new Vector2(BufferSlotSize, BufferSlotSize);
				slot.SetAcceptedItems(input ? stage.GetInputSlotAcceptedItemIds(i) : stage.Definition.OutputBufferSlots[i].AcceptedItemIds);
				var device = _building.Box is { } box ? box.Devices[id] : _building;
				slot.BindStock(new(_building, device, input ? StockArea.Input : StockArea.Output, i), _sellRequested);
				grid.AddChild(slot);
				string title = $"{(input ? "输入槽" : "输出槽")} {i + 1}";
				if (_building.Definition.IsBox) title = $"阶段 {id} · {stage.Definition.Name}\n{title}";
				_slots.Add(new(stage, i, input, slot, title));
			}
		}
		if (grid.GetChildCount() == 0) column.AddChild(Caption("—"));
	}

	private void AddProcesses(HBoxContainer row, ProcessingCore core)
	{
		var column = new VBoxContainer
		{
			Name = "ActiveProcesses", SizeFlagsHorizontal = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(160, 0)
		};
		column.AddThemeConstantOverride("separation", 6);
		row.AddChild(column);
		column.AddChild(Caption("加工进程"));
		_emptyProcesses = Caption("暂无加工进程", StyleManager.Instance.InkMuted);
		column.AddChild(_emptyProcesses);
		var style = StyleManager.Instance;
		var background = style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 0, 0);
		var fill = style.MakeFlatBox(style.SignalCyan, style.SignalCyan, 0, 0, 0);
		foreach (var (id, stage) in core.Stages)
			foreach (var option in stage.Recipes)
			{
				var entry = new VBoxContainer { Name = $"Process_{option.Recipe.Id}", Visible = false };
				entry.AddThemeConstantOverride("separation", 2);
				column.AddChild(entry);
				var top = new HBoxContainer();
				entry.AddChild(top);
				var recipe = RecipeInfo.Create(option.Recipe);
				recipe.SizeFlagsHorizontal = SizeFlags.ExpandFill;
				top.AddChild(recipe);
				var study = option.Recipe.StudyItemId != null ? recipe : null;
				var status = Caption("", style.SignalCyan);
				status.MouseFilter = MouseFilterEnum.Pass;
				top.AddChild(status);
				var bar = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 5) };
				bar.AddThemeStyleboxOverride("background", background);
				bar.AddThemeStyleboxOverride("fill", fill);
				entry.AddChild(bar);
				string detail = _building.Definition.IsBox ? $"阶段 {id} · {stage.Definition.Name}" : $"加工等级 {stage.Definition.ProcessingLevel}";
				_processes.Add(new(option, entry, bar, status, detail, study));
			}
	}

	private void AddRecipeCatalog(VBoxContainer content, ReadOnlySpan<ProcessingCore> cores)
	{
		var list = new VBoxContainer { Name = "ProductionRecipes" };
		content.AddChild(list);
		AddLine(list, "可执行配方", StyleManager.Instance.SignalCyan);
		var recipes = new Dictionary<string, (RecipeInfo Control, List<ProcessOption> Options)>(StringComparer.Ordinal);
		foreach (var core in cores)
			foreach (var (_, stage) in core.Stages)
				foreach (var option in stage.Recipes)
				{
					if (!recipes.TryGetValue(option.Recipe.Id, out var entry))
					{
						var recipe = RecipeInfo.Create(option.Recipe);
						list.AddChild(recipe);
						entry = (recipe, new List<ProcessOption>());
						recipes.Add(option.Recipe.Id, entry);
						_recipeCatalog.Add(entry);
						if (option.Recipe.StudyItemId != null) _studyCatalog.Add(recipe);
					}
					entry.Options.Add(option);
				}
	}

	private static Label AddDelayLabel(HBoxContainer row, string name)
	{
		var label = Caption("");
		label.Name = name;
		label.HorizontalAlignment = HorizontalAlignment.Left;
		label.MouseFilter = MouseFilterEnum.Pass;
		label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		row.AddChild(label);
		return label;
	}

	// Godot enables an overridden _Process before _Ready, including for empty views.
	public override void _Ready() => UpdateDelayProcessing();

	private void UpdateDelayProcessing() => SetProcess(_building.Definition.IsBox &&
		_selectedCore is { } core && (core.EntryRoutes.Count != 0 || core.ExitRoutes.Count != 0));

	public override void _Process(double delta) => RefreshDelays(_selectedCore!);

	private void RefreshDelays(ProcessingCore core)
	{
		double travel = GameManager.Instance.TravelDurationSeconds;
		if (_shownTravel == travel) return;
		_shownTravel = travel;
		SetDelay(_inputDelay!, core.EntryRoutes, travel, input: true, empty: core.HasInternalSupply ? "内部供料" : "无外部路线");
		SetDelay(_outputDelay!, core.ExitRoutes, travel, input: false, empty: "无外部路线");
	}

	private void SetDelay(Label label, IReadOnlyList<CoreBoundaryRoute> routes, double travel, bool input, string empty)
	{
		string heading = input ? "输入延迟" : "输出延迟";
		if (routes.Count == 0)
		{
			label.Text = $"{heading} · {empty}";
			InfoManager.Instance.Register(label, "");
			return;
		}

		double min = double.PositiveInfinity, max = 0;
		var tooltip = _building.Definition.IsBox ? new StringBuilder() : null;
		foreach (var route in routes)
		{
			double delay = route.DelaySeconds(travel);
			min = Math.Min(min, delay);
			max = Math.Max(max, delay);
			if (tooltip == null) continue;
			string port = BoxGeometry.PortLabel(_building.Definition.BoxLevel, route.PortIndex);
			string slot = $"{route.StageId} 槽 {route.SlotIndex + 1}";
			string item = ItemManager.Instance.GetInfo(route.ResourceId).Name;
			string path = route.Edges.Count == 0 ? "直连" : string.Join(" → ", route.Edges.Select(edge =>
				$"{edge.From.DeviceId}(出{edge.From.Port + 1}) → {edge.To.DeviceId}(入{edge.To.Port + 1})"));
			string target = input ? $"{port} · {item} → {slot}" : $"{slot} → {port} · {item}";
			if (tooltip.Length > 0) tooltip.Append('\n');
			tooltip.Append(target).Append(" · ").Append(Seconds(delay)).Append('\n').Append(path);
		}
		string summary = min == max ? Seconds(min) : $"{FormatTime(min)}–{Seconds(max)}";
		label.Text = $"{heading} · {summary}";
		InfoManager.Instance.Register(label, tooltip == null ? "" : $"{heading} · 蓝图路线", tooltip?.ToString() ?? "");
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

	private static string FormatTime(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);
	private static string Seconds(double seconds) => FormatTime(seconds) + " s";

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
				foreach (var option in stage.Recipes)
				{
					if (!option.Enabled && !option.Active) continue;
					double duration = option.Active ? option.Duration : option.Recipe.DurationSeconds;
					if (duration <= 0) continue;
					fundsConsumption += option.FundsCost / duration;
					fundsProduction += option.FundsYield / duration;
					foreach (var output in option.Recipe.Outputs)
						if (output.ResourceId == RecipeManager.ResearchDataId)
							researchRate += output.Amount / duration;
				}
			}

		if (_shownFundsConsumption == fundsConsumption && _shownFundsProduction == fundsProduction &&
			_shownResearchRate == researchRate) return;
		_shownFundsConsumption = fundsConsumption;
		_shownFundsProduction = fundsProduction;
		_shownResearchRate = researchRate;
		_fundsConsumption!.Visible = fundsConsumption > 0;
		_fundsConsumption.Text = $"资金消耗 {FormatRate(fundsConsumption)} /秒";
		_fundsProduction!.Visible = fundsProduction > 0;
		_fundsProduction.Text = $"资金产出 {FormatRate(fundsProduction)} /秒";
		_researchProduction!.Visible = researchRate > 0;
		_researchProduction.Text = $"研究数据 +{FormatRate(researchRate)} /秒";
		_boxRates.Visible = fundsConsumption > 0 || fundsProduction > 0 || researchRate > 0;
	}

	private static string FormatRate(double rate) => rate.ToString("G4", CultureInfo.InvariantCulture);

	private static double MarketFundsRate(ProcessingStage stage)
	{
		var active = stage.FirstActive;
		string? itemId = stage.InputSlotCount == 0 ? null : stage.GetInputSlot(0).Item?.Id;
		double travel = GameManager.Instance.TravelDurationSeconds;
		double interval = travel > 0 ? travel : GameManager.Instance.TickDurationSeconds;
		double maximum = 0;
		foreach (var option in stage.Recipes)
		{
			if (!option.Enabled && !option.Active) continue;
			double duration = option.Active ? option.Duration : option.Recipe.DurationSeconds;
			if (duration <= 0) duration = interval;
			if (duration <= 0) continue;
			double rate = option.FundsYield / duration;
			if (option == active || (active == null && itemId != null && option.Inputs.Length != 0 &&
				option.Inputs[0].Item.Id == itemId)) return rate;
			maximum = Math.Max(maximum, rate);
		}
		return maximum;
	}

	internal void RefreshProgress()
	{
		if (_emptyProcesses == null) return;
		foreach (var study in _studyCatalog) study.RefreshStudy();
		foreach (var (control, options) in _recipeCatalog)
		{
			bool enabled = false;
			foreach (var option in options) enabled |= option.Enabled || option.Active;
			control.Visible = enabled;
		}
		RefreshBoxRates();
		bool active = false;
		foreach (var process in _processes) active |= process.Refresh();
		foreach (var research in _research) research.Refresh();
		_emptyProcesses.Visible = !active;
	}

	private sealed class SlotReadout(ProcessingStage stage, int index, bool input, ItemInfo control, string title)
	{
		private BufferSlot? _shown;

		internal void Refresh()
		{
			if (input) control.SetAcceptedItems(stage.GetInputSlotAcceptedItemIds(index));
			var slot = input ? stage.GetInputSlot(index) : stage.GetOutputSlot(index);
			if (_shown == slot) return;
			_shown = slot;
			control.SetItem(slot.Item?.Id, slot.Count, reserved: slot.Item != null && slot.Count == 0);
			string text = slot.Item != null ? $"{title} ×{slot.Count}" : title;
			if (slot.Occupied > 0) text += $"\n{(input ? "加工占用" : "产出预留")} ×{slot.Occupied}";
			if (slot.Reserved > 0) text += $"\n{(input ? "在途预留" : "发运中")} ×{slot.Reserved}";
			control.SetSlotDetails(text);
		}
	}

	private sealed class ResearchReadout(ProcessingStage stage, ProgressBar bar, Label gain)
	{
		private ResearchNode? _head;
		private int _data = -1, _gain = -1;

		internal void Refresh()
		{
			var research = ResearchManager.Instance;
			var head = research.CurrentProject;
			var item = stage.DisplayInput();
			int expected = item == null ? 0 : research.GetResearchValue(item.Id);
			if (_head == head && _data == research.CurrentData && _gain == expected) return;
			_head = head;
			_data = research.CurrentData;
			_gain = expected;
			bar.MaxValue = head?.RequiredData ?? 1;
			bar.Value = _data;
			gain.Text = head == null ? "研究队列为空 · 等待项目" : $"{head.Name} · {_data}/{head.RequiredData} 数据";
			if (expected > 0 && head != null) gain.Text += $" · 预计 +{expected}";
		}
	}


	private sealed class ProcessReadout(ProcessOption option, Control entry, ProgressBar bar, Label status, string detail, RecipeInfo? study)
	{
		private int _shown = -1;
		private double _shownDuration = -1;
		private bool _shownPaused;

		internal bool Refresh()
		{
			int value = !option.Active ? -1 : option.Elapsed >= option.Duration ? 100 :
				Math.Clamp((int)(100 * option.Elapsed / option.Duration), 0, 99);
			if (option.Active) study?.RefreshStudy(option.Duration);
			double duration = option.Active ? option.Duration : -1;
			bool durationChanged = duration != _shownDuration;
			bool paused = option.Active && study != null && ResearchManager.Instance.CurrentProject == null;
			bool pauseChanged = paused != _shownPaused;
			if (_shown == value && !durationChanged && !pauseChanged) return option.Active;
			_shownPaused = paused;
			_shownDuration = duration;
			int previous = _shown;
			_shown = value;
			entry.Visible = option.Active;
			if (!option.Active) return false;

			bar.Value = value;
			status.Text = paused ? $"暂停 · {value}%" : $"{value}%";
			if (durationChanged || pauseChanged || previous < 0 || (previous == 100) != (value == 100))
			{
				var style = StyleManager.Instance;
				status.AddThemeColorOverride("font_color", paused || value == 100 ? style.SignalAmber : style.SignalCyan);
				string timing = $"{detail}\n耗时 {Seconds(duration)}";
				InfoManager.Instance.Register(status, "加工进程", paused ? $"{timing}\n队列为空，暂停研究" : value == 100 ? $"{timing}\n已完成，等待输出" : timing);
			}
			return true;
		}
	}
}
