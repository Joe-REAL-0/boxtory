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

	internal ProductionStockView(PlacedBuilding building)
	{
		Name = "ProductionStock";
		_building = building;
		var cores = building.ProcessingCores;
		_tabs = cores.Length > 1 ? new TactileTabButton[cores.Length] : Array.Empty<TactileTabButton>();
		if (cores.IsEmpty)
		{
			AddLine(this, building.Definition.IsBox && building.Box == null ? "未绑定有效蓝图" : "无加工核心");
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
			InfoManager.Instance.Register(button, $"加工核心 {i + 1} · {core.Id}");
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
			var title = _building.Definition.IsBox ? $"阶段 {id} · 科研进度" : "科研进度";
			var column = new VBoxContainer();
			_runtime.AddChild(column);
			column.AddChild(Caption(title, StyleManager.Instance.SignalCyan));
			var bar = new ProgressBar { ShowPercentage = true, CustomMinimumSize = new Vector2(76, 8) };
			column.AddChild(bar);
			var gain = Caption("");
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
				slot.SetAcceptedItems((input ? stage.Definition.InputBufferSlots : stage.Definition.OutputBufferSlots)[i].AcceptedItemIds);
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
				var recipe = RecipeLine(option.Recipe, stage.Definition.Kind);
				recipe.SizeFlagsHorizontal = SizeFlags.ExpandFill;
				top.AddChild(recipe);
				var status = Caption("", style.SignalCyan);
				status.MouseFilter = MouseFilterEnum.Pass;
				top.AddChild(status);
				var bar = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 5) };
				bar.AddThemeStyleboxOverride("background", background);
				bar.AddThemeStyleboxOverride("fill", fill);
				entry.AddChild(bar);
				string detail = _building.Definition.IsBox ? $"阶段 {id} · {stage.Definition.Name}" : $"加工等级 {stage.Definition.ProcessingLevel}";
				_processes.Add(new(option, entry, bar, status, $"{detail}\n耗时 {Seconds(option.Duration)}"));
			}
	}

	private static void AddRecipeCatalog(VBoxContainer content, ReadOnlySpan<ProcessingCore> cores)
	{
		var list = new VBoxContainer { Name = "ProductionRecipes" };
		content.AddChild(list);
		AddLine(list, "可执行配方", StyleManager.Instance.SignalCyan);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var core in cores)
			foreach (var (_, stage) in core.Stages)
				foreach (var option in stage.Recipes)
					if (seen.Add(option.Recipe.Id)) list.AddChild(RecipeLine(option.Recipe, stage.Definition.Kind));
	}

	private static HBoxContainer RecipeLine(Recipe recipe, BuildingKind kind)
	{
		var row = new HBoxContainer { Name = "Recipe" };
		row.AddThemeConstantOverride("separation", 4);
		AddResources(row, recipe.Inputs);
		row.AddChild(Caption(">>>", StyleManager.Instance.SignalCyan));
		if (kind == BuildingKind.ResearchLab) row.AddChild(Caption("科研进度", StyleManager.Instance.SignalAmber));
		else AddResources(row, recipe.Outputs);
		return row;
	}

	private static void AddResources(HBoxContainer row, IReadOnlyList<ResourceAmount> resources)
	{
		if (resources.Count == 0) row.AddChild(Caption("—"));
		foreach (var (id, amount) in resources)
		{
			if (id == RecipeManager.FundsId)
			{
				row.AddChild(Caption($"¥{amount}", StyleManager.Instance.SignalAmber));
				continue;
			}
			var item = ItemInfo.Create();
			item.CustomMinimumSize = new Vector2(32, 32);
			item.SetItem(id, amount);
			row.AddChild(item);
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
		var tooltip = _building.Definition.IsBox ? new StringBuilder("蓝图路线 · 无排队时延") : null;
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
			tooltip.Append('\n').Append(target).Append(" · ").Append(Seconds(delay)).Append('\n').Append(path);
		}
		string summary = min == max ? Seconds(min) : $"{FormatTime(min)}–{Seconds(max)}";
		label.Text = $"{heading} · {summary}";
		InfoManager.Instance.Register(label, tooltip?.ToString() ?? "");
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

	internal void RefreshProgress()
	{
		if (_emptyProcesses == null) return;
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
		private int _shownGain = int.MinValue;

		internal void Refresh()
		{
			if (bar.Value != stage.ResearchProgress) bar.Value = stage.ResearchProgress;
			var item = stage.DisplayInput();
			int expected = item == null ? -1 : ResearchManager.ProgressPercentForValue(ResearchManager.Instance.GetResearchValue(item));
			if (expected == _shownGain) return;
			_shownGain = expected;
			gain.Text = expected < 0 ? "满100% +1科技" : expected == 0 ? "无进度 (+0%)" : $"本次 +{expected}%";
		}
	}

	private sealed class ProcessReadout(ProcessOption option, Control entry, ProgressBar bar, Label status, string detail)
	{
		private int _shown = -1;

		internal bool Refresh()
		{
			int value = !option.Active ? -1 : option.Elapsed >= option.Duration ? 100 :
				Math.Clamp((int)(100 * option.Elapsed / option.Duration), 0, 99);
			if (_shown == value) return option.Active;
			int previous = _shown;
			_shown = value;
			entry.Visible = option.Active;
			if (!option.Active) return false;

			bar.Value = value;
			status.Text = $"{value}%";
			if (previous < 0 || (previous == 100) != (value == 100))
			{
				var style = StyleManager.Instance;
				status.AddThemeColorOverride("font_color", value == 100 ? style.SignalAmber : style.SignalCyan);
				InfoManager.Instance.Register(status, value == 100 ? $"{detail}\n已完成，等待输出" : detail);
			}
			return true;
		}
	}
}
