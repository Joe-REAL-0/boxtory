#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;

/// <summary>Selected core status and the building-wide recipe catalog.</summary>
internal sealed partial class ProductionStockView : VBoxContainer
{
	private const int BufferColumns = 4;
	private const int BufferSlotSize = 36;
	private const int SlotGap = 3;
	private const int PercentWidth = 52;
	private readonly PlacedBuilding _building;
	private readonly TactileTabButton[] _tabs;
	private readonly List<SlotReadout> _slots = new();
	private readonly List<ProcessReadout> _processes = new();
	private readonly List<ResearchReadout> _research = new();
	private readonly List<RecipeInfo> _studyCatalog = new();
	private readonly ScrollContainer? _scroll;
	private readonly VBoxContainer? _runtime;
	private readonly Label? _inputDelay;
	private readonly Label? _outputDelay;
	private readonly int _inputColumns;
	private readonly int _outputColumns;
	private Label? _emptyProcesses;
	private int _selected = -1;

	internal ProductionStockView(PlacedBuilding building)
	{
		Name = "ProductionStock";
		_building = building;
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
		Clear(_runtime!);
		_slots.Clear();
		_processes.Clear();
		_research.Clear();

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
		foreach (var (id, stage) in core.Stages)
			foreach (var option in stage.Recipes)
			{
				var entry = new VBoxContainer { Name = $"Process_{option.Recipe.Id}", Visible = false };
				entry.AddThemeConstantOverride("separation", 2);
				column.AddChild(entry);
				var top = new Control { MouseFilter = MouseFilterEnum.Ignore };
				entry.AddChild(top);
				var target = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
				target.AddChild(Caption("生产:"));
				target.AddChild(CreateTargetIcon(option.Recipe.Outputs[0].ResourceId));
				top.AddChild(target);
				target.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
				target.OffsetRight = -PercentWidth - SlotGap;
				var status = Caption("", style.SignalCyan);
				status.HorizontalAlignment = HorizontalAlignment.Right;
				status.MouseFilter = MouseFilterEnum.Pass;
				top.AddChild(status);
				status.SetAnchorsAndOffsetsPreset(LayoutPreset.RightWide);
				status.OffsetLeft = -PercentWidth;
				top.CustomMinimumSize = new Vector2(0, BufferSlotSize);
				var bar = new ProcessTickBar();
				entry.AddChild(bar);
				string detail = _building.Definition.IsBox ? $"阶段 {id} · {stage.Definition.Name}" : $"加工等级 {stage.Definition.ProcessingLevel}";
				_processes.Add(new(option, entry, bar, status, detail));
			}
	}

	private static Control CreateTargetIcon(string outputId)
	{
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

		var item = ItemInfo.Create();
		item.Disabled = true;
		item.MouseFilter = MouseFilterEnum.Pass;
		item.CustomMinimumSize = new Vector2(BufferSlotSize, BufferSlotSize);
		item.SetItem(outputId);
		return item;
	}

	private void AddRecipeCatalog(VBoxContainer content, ReadOnlySpan<ProcessingCore> cores)
	{
		var list = new VBoxContainer { Name = "ProductionRecipes" };
		content.AddChild(list);
		AddLine(list, "可执行配方", StyleManager.Instance.SignalCyan);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var core in cores)
			foreach (var (_, stage) in core.Stages)
				foreach (var option in stage.Recipes)
					if (seen.Add(option.Recipe.Id))
					{
						var recipe = RecipeInfo.Create(option.Recipe);
						list.AddChild(recipe);
						if (option.Recipe.StudyItemId != null) _studyCatalog.Add(recipe);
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

	private void RefreshDelays(ProcessingCore core)
	{
		SetDelay(_inputDelay!, core.EntryRoutes, input: true, empty: core.HasInternalSupply ? "内部供料" : "无外部路线");
		SetDelay(_outputDelay!, core.ExitRoutes, input: false, empty: "无外部路线");
	}

	private void SetDelay(Label label, IReadOnlyList<CoreBoundaryRoute> routes, bool input, string empty)
	{
		string heading = input ? "输入延迟" : "输出延迟";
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
			string slot = $"{route.StageId} 槽 {route.SlotIndex + 1}";
			string item = ItemManager.Instance.GetInfo(route.ResourceId).Name;
			string path = route.Edges.Count == 0 ? "直连" : string.Join(" → ", route.Edges.Select(edge =>
				$"{edge.From.DeviceId}(出{edge.From.Port + 1}) → {edge.To.DeviceId}(入{edge.To.Port + 1})"));
			string target = input ? $"{port} · {item} → {slot}" : $"{slot} → {port} · {item}";
			if (tooltip.Length > 0) tooltip.Append('\n');
			tooltip.Append(target).Append(" · ").Append(delay).Append(" 刻\n").Append(path);
		}
		string summary = min == max ? $"{min} 刻" : $"{min}–{max} 刻";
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


	internal void Refresh()
	{
		foreach (var slot in _slots) slot.Refresh();
		RefreshProgress();
	}

	internal void RefreshProgress()
	{
		if (_emptyProcesses == null) return;
		foreach (var study in _studyCatalog) study.RefreshStudy();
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

	private sealed class ProcessReadout(ProcessOption option, Control entry, ProcessTickBar bar, Label status, string detail)
	{
		private int _shownElapsed = -1;
		private int _shownDuration = -1;
		private bool _shownPaused;

		internal bool Refresh()
		{
			int elapsed = option.Active ? option.ElapsedTicks : -1;
			int duration = option.Active ? option.DurationTicks : -1;
			bool paused = option.Active && option.Recipe.StudyItemId != null && ResearchManager.Instance.CurrentProject == null;
			bool pauseChanged = paused != _shownPaused;
			bool durationChanged = duration != _shownDuration;
			if (_shownElapsed == elapsed && !durationChanged && !pauseChanged) return option.Active;
			_shownPaused = paused;
			bool previouslyFinished = _shownElapsed >= 0 && _shownElapsed == _shownDuration;
			_shownDuration = duration;
			_shownElapsed = elapsed;
			entry.Visible = option.Active;
			if (!option.Active) return false;

			bool finished = elapsed == duration;
			bar.SetProgress(elapsed, duration);
			double percent = duration == 0 ? 100 : 100.0 * elapsed / duration;
			status.Text = $"{percent:0.##}%";
			if (durationChanged || pauseChanged || previouslyFinished != finished)
			{
				var style = StyleManager.Instance;
				status.AddThemeColorOverride("font_color", paused || finished ? style.SignalAmber : style.SignalCyan);
				string timing = $"{detail}\n耗时 {option.DurationTicks} 刻";
				InfoManager.Instance.Register(status, "加工进程", paused ? $"{timing}\n队列为空，暂停研究" : finished ? $"{timing}\n已完成，等待输出" : timing);
			}
			return true;
		}
	}
}

internal sealed partial class ProcessTickBar : Control
{
	private const int BlockHeight = 5, Gap = 1, MinimumPitch = 3;
	private int _elapsed, _duration;
	private int Columns => Math.Min(_duration, Math.Max(1, (int)(Size.X + Gap) / MinimumPitch));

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
		int rows = _duration > 0 && Size.X > 0 ? 1 + (_duration - 1) / Columns : 1;
		CustomMinimumSize = new Vector2(0, rows * (float)(BlockHeight + Gap) - Gap);
		QueueRedraw();
	}

	public override void _Draw()
	{
		if (_duration == 0 || Size.X <= 0) return;
		int columns = Columns;
		float pitch = (Size.X + Gap) / columns;
		var style = StyleManager.Instance;
		for (int i = 0; i < _duration; i++)
		{
			int col = i % columns;
			float x = Mathf.Floor(col * pitch);
			float width = Mathf.Floor((col + 1) * pitch) - Gap - x;
			DrawRect(new Rect2(x, i / columns * (float)(BlockHeight + Gap), width, BlockHeight),
				i < _elapsed ? style.SignalCyan : style.BorderStruct);
		}
	}
}
