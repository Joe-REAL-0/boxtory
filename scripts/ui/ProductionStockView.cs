#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>The queue head is the current recipe; the output may still contain the previous job.</summary>
internal sealed partial class ProductionStockView : VBoxContainer
{
	private readonly ItemInfo _input = ItemInfo.Create();
	private readonly ItemInfo _output = ItemInfo.Create();
	private readonly ProgressBar _progress = new() { ShowPercentage = false, CustomMinimumSize = new Vector2(58, 5) };
	private readonly Label _status = Caption("");
	private readonly Label _inputCaption = Caption("输入缓存");
	private readonly Label _outputCaption = Caption("产物预览");
	private readonly HFlowContainer _breakdown = new();
	private readonly List<(ItemDefinition Item, Label Label, int Count)> _inputs = new();
	private int _displayedProgress = int.MinValue;

	public ProductionStockView(PlacedBuilding building)
	{
		var flow = new HBoxContainer();
		AddChild(flow);
		AddSlot(flow, _input, _inputCaption);

		var center = new VBoxContainer { Alignment = AlignmentMode.Center, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		center.AddThemeConstantOverride("separation", 3);
		flow.AddChild(center);
		center.AddChild(StyleManager.Instance.ApplyLabelStyle(new Label { Text = ">>>", HorizontalAlignment = HorizontalAlignment.Center },
			StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeTitlePanel, StyleManager.Instance.SignalCyan));
		_progress.AddThemeStyleboxOverride("background", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, 1, 0, 0));
		_progress.AddThemeStyleboxOverride("fill", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SignalCyan, StyleManager.Instance.SignalCyan, 0, 0, 0));
		center.AddChild(_progress);
		AddSlot(flow, _output, _outputCaption);
		AddChild(_status);
		AddChild(_breakdown);

		for (int i = 0; i < ItemManager.Instance.ItemIds.Count; i++)
		{
			var item = ItemManager.Instance.GetInfo(ItemManager.Instance.ItemIds[i]);
			if (!building.Definition.Accepts(item)) continue;
			var label = Caption("");
			label.Visible = false;
			_breakdown.AddChild(label);
			_inputs.Add((item, label, 0));
		}
		Refresh(building);
	}

	private static Label Caption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

	private static void AddSlot(HBoxContainer flow, ItemInfo slot, Label caption)
	{
		var column = new VBoxContainer { CustomMinimumSize = new Vector2(66, 0) };
		column.AddThemeConstantOverride("separation", 2);
		flow.AddChild(column);
		column.AddChild(slot);
		column.AddChild(caption);
	}

	public void Refresh(PlacedBuilding building)
	{
		var input = building.InputBuffer;
		var head = input.Count == 0 ? null : input[0];
		int headCount = 0, distinct = 0;
		for (int i = 0; i < _inputs.Count; i++)
		{
			var (item, label, previous) = _inputs[i];
			int count = 0;
			for (int j = 0; j < input.Count; j++)
				if (input[j].Id == item.Id) count++;
			if (count != 0) distinct++;
			if (item.Id == head?.Id) headCount = count;
			if (count == previous) continue;
			label.Visible = count != 0;
			if (count != 0) label.Text = $"{item.Name} ×{count}";
			_inputs[i] = (item, label, count);
		}
		_breakdown.Visible = distinct > 1;
		_input.SetItem(head?.Id, headCount);
		_inputCaption.Text = head?.Name ?? "输入空闲";

		var output = building.OutputBuffer;
		if (output.Count != 0)
		{
			_output.SetItem(output[0].Id, output.Count);
			_outputCaption.Text = "输出缓存";
		}
		else
		{
			// No job selected yet: preview the first accepted recipe in catalog order.
			string? recipeInput = head?.Id ?? (_inputs.Count != 0 ? _inputs[0].Item.Id : null);
			_output.SetItem(recipeInput == null ? null : building.Definition.ProductFor(recipeInput), ghost: true);
			_outputCaption.Text = "产物预览";
		}
		RefreshProgress(building);
	}

	public void RefreshProgress(PlacedBuilding building)
	{
		double duration = building.ProcessingDurationSeconds;
		int progress = duration <= 0 ? (building.OutputBuffer.Count == 0 ? -1 : 100)
			: building.ProcessingElapsedSeconds >= duration ? 100
			: Math.Clamp((int)(100 * building.ProcessingElapsedSeconds / duration), 0, 99);
		if (_displayedProgress == progress) return;
		_displayedProgress = progress;
		_progress.Value = Math.Max(0, progress);
		string status = progress switch
		{
			-1 => "空闲 · 等待输入",
			100 => "100% · 已完成，等待输出",
			_ => $"加工中 {progress}%"
		};
		_status.Text = $"加工等级 {building.Definition.ProcessingLevel} · {status}";
		_status.AddThemeColorOverride("font_color", progress < 0 ? StyleManager.Instance.InkMuted : progress == 100 ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
	}
}
