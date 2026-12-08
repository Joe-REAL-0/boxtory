#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal sealed partial class ProductionStockView : VBoxContainer
{
	private readonly ItemInfo[] _inputs;
	private readonly ItemInfo[] _outputs;
	private readonly ProgressBar _progress = new() { ShowPercentage = false, CustomMinimumSize = new Vector2(58, 5) };
	private readonly Label _status = Caption("");
	private int _displayedProgress = int.MinValue;

	private readonly bool _isResearchLab;
	private readonly ProgressBar? _researchProgress;
	private readonly Label? _researchPercentLabel;
	private readonly Label? _researchGainLabel;
	private int _displayedResearchProgress = int.MinValue;
	private int _displayedExpectedGain = int.MinValue;
	public ProductionStockView(PlacedBuilding building)
	{
		_isResearchLab = building.Kind == BuildingKind.ResearchLab;
		var flow = new HBoxContainer();
		AddChild(flow);
		_inputs = AddSlots(flow, "输入缓存", building.Definition.InputBufferSlots);

		var center = new VBoxContainer { Alignment = AlignmentMode.Center, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		center.AddThemeConstantOverride("separation", 3);
		flow.AddChild(center);
		center.AddChild(StyleManager.Instance.ApplyLabelStyle(new Label { Text = ">>>", HorizontalAlignment = HorizontalAlignment.Center },
			StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeTitlePanel, StyleManager.Instance.SignalCyan));
		_progress.AddThemeStyleboxOverride("background", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, 1, 0, 0));
		_progress.AddThemeStyleboxOverride("fill", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SignalCyan, StyleManager.Instance.SignalCyan, 0, 0, 0));
		center.AddChild(_progress);
		if (_isResearchLab)
		{
			_outputs = Array.Empty<ItemInfo>();
			var rpColumn = new VBoxContainer { CustomMinimumSize = new Vector2(82, 0), Alignment = AlignmentMode.Center };
			rpColumn.AddThemeConstantOverride("separation", 3);
			flow.AddChild(rpColumn);
			_researchPercentLabel = StyleManager.Instance.ApplyLabelStyle(new Label { Text = "0%", HorizontalAlignment = HorizontalAlignment.Center },
				StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeTitlePanel, StyleManager.Instance.SignalCyan);
			rpColumn.AddChild(_researchPercentLabel);
			_researchProgress = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(76, 6) };
			_researchProgress.AddThemeStyleboxOverride("background", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, 1, 0, 0));
			_researchProgress.AddThemeStyleboxOverride("fill", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SignalAmber, StyleManager.Instance.SignalAmber, 0, 0, 0));
			rpColumn.AddChild(_researchProgress);
			_researchGainLabel = Caption("");
			rpColumn.AddChild(_researchGainLabel);
		}
		else
			_outputs = AddSlots(flow, "输出缓存", building.Definition.OutputBufferSlots);
		AddChild(_status);
		Refresh(building);
	}

	private static Label Caption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

	private static ItemInfo[] AddSlots(HBoxContainer flow, string caption, IReadOnlyList<BufferSlotDefinition> definitions)
	{
		int count = definitions.Count;
		var column = new VBoxContainer { Alignment = AlignmentMode.Center };
		column.AddThemeConstantOverride("separation", 2);
		flow.AddChild(column);
		var grid = new GridContainer { Columns = Math.Clamp(count, 1, 4), SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
		grid.AddThemeConstantOverride("h_separation", 2);
		grid.AddThemeConstantOverride("v_separation", 2);
		column.AddChild(grid);
		var slots = new ItemInfo[count];
		for (int i = 0; i < slots.Length; i++)
		{
			var slot = slots[i] = ItemInfo.Create();
			slot.CustomMinimumSize = new Vector2(40, 40);
			slot.SetAcceptedItems(definitions[i].AcceptedItemIds);
			grid.AddChild(slot);
		}
		column.AddChild(Caption(caption));
		return slots;
	}

	public void Refresh(PlacedBuilding building)
	{
		for (int i = 0; i < _inputs.Length; i++)
		{
			var stack = building.InputSlots[i];
			_inputs[i].SetItem(stack.Count > 0 ? stack.Item?.Id : null, stack.Count);
		}
		for (int i = 0; i < _outputs.Length; i++)
		{
			var stack = building.OutputSlots[i];
			_outputs[i].SetItem(stack.Count > 0 ? stack.Item?.Id : null, stack.Count);
		}
		if (_isResearchLab)
		{
			int rp = building.ResearchProgress;
			var head = building.ProcessingInput;
			int expectedGain = head == null ? -1 : ResearchManager.ProgressPercentForValue(ResearchManager.Instance.GetResearchValue(head));
			if (_displayedResearchProgress != rp || _displayedExpectedGain != expectedGain)
			{
				_displayedResearchProgress = rp;
				_displayedExpectedGain = expectedGain;
				_researchProgress!.Value = rp;
				_researchPercentLabel!.Text = $"{rp}%";
				_researchGainLabel!.Text = expectedGain < 0 ? "满100% +1科技" : expectedGain == 0 ? "无进度 (+0%)" : $"本次 +{expectedGain}%";
			}
		}
		RefreshProgress(building);
	}

	public void RefreshProgress(PlacedBuilding building)
	{
		double duration = building.ProcessingDurationSeconds;
		int progress = duration <= 0 ? (building.InputCount > 0 ? -3 : building.OutputCount > 0 ? -2 : -1)
			: building.ProcessingElapsedSeconds >= duration ? 100
			: Math.Clamp((int)(100 * building.ProcessingElapsedSeconds / duration), 0, 99);
		if (_displayedProgress == progress) return;
		_displayedProgress = progress;
		_progress.Value = Math.Max(0, progress);
		string status = progress switch
		{
			-3 => "输入已就绪 · 等待加工",
			-2 => "输出缓存有货",
			-1 => "空闲 · 等待输入",
			100 => _isResearchLab ? "100% · 研究完成" : "100% · 已完成，等待输出",
			_ => _isResearchLab ? $"研究中 {progress}%" : $"加工中 {progress}%"
		};
		_status.Text = $"加工等级 {building.Definition.ProcessingLevel} · {status}";
		_status.AddThemeColorOverride("font_color", progress == -1 ? StyleManager.Instance.InkMuted
			: progress < 0 || progress == 100 ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
	}
}
