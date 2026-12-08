#nullable enable
using System;
using Godot;

internal sealed partial class ProductionStockView : VBoxContainer
{
	private readonly ItemInfo[] _inputs;
	private readonly ItemInfo[] _outputs;
	private readonly ItemInfo _preview = ItemInfo.Create();
	private readonly VBoxContainer _previewGroup = new();
	private readonly ProgressBar _progress = new() { ShowPercentage = false, CustomMinimumSize = new Vector2(58, 5) };
	private readonly Label _status = Caption("");
	private readonly string? _defaultProduct;
	private int _displayedProgress = int.MinValue;

	public ProductionStockView(PlacedBuilding building)
	{
		var flow = new HBoxContainer();
		AddChild(flow);
		_inputs = AddSlots(flow, "输入缓存", building.InputSlots.Count);

		var center = new VBoxContainer { Alignment = AlignmentMode.Center, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		center.AddThemeConstantOverride("separation", 3);
		flow.AddChild(center);
		center.AddChild(StyleManager.Instance.ApplyLabelStyle(new Label { Text = ">>>", HorizontalAlignment = HorizontalAlignment.Center },
			StyleManager.Instance.MonoBoldFont, StyleManager.Instance.SizeTitlePanel, StyleManager.Instance.SignalCyan));
		_progress.AddThemeStyleboxOverride("background", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, 1, 0, 0));
		_progress.AddThemeStyleboxOverride("fill", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SignalCyan, StyleManager.Instance.SignalCyan, 0, 0, 0));
		center.AddChild(_progress);
		_preview.CustomMinimumSize = new Vector2(32, 32);
		_previewGroup.AddThemeConstantOverride("separation", 2);
		_previewGroup.AddChild(_preview);
		_previewGroup.AddChild(Caption("产物预览"));
		center.AddChild(_previewGroup);
		_outputs = AddSlots(flow, "输出缓存", building.OutputSlots.Count);
		AddChild(_status);

		_defaultProduct = DefaultProduct(building.Definition);
		Refresh(building);
	}

	private static string? DefaultProduct(BuildingDefinition definition)
	{
		foreach (var slot in definition.InputBufferSlots)
			foreach (string id in slot.AcceptedItemIds)
				if (definition.CanProcess(ItemManager.Instance.GetInfo(id)))
					return definition.ProductFor(id);
		return null;
	}

	private static Label Caption(string text) => StyleManager.Instance.ApplyLabelStyle(new Label
	{
		Text = text, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore
	}, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkSecondary);

	private static ItemInfo[] AddSlots(HBoxContainer flow, string caption, int count)
	{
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
		var input = building.ProcessingInput;
		string? nextProduct = input != null ? building.Definition.ProductFor(input.Id)
			: building.OutputCount == 0 ? _defaultProduct : null;
		_previewGroup.Visible = nextProduct != null;
		_preview.SetItem(nextProduct, ghost: true);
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
			100 => "100% · 已完成，等待输出",
			_ => $"加工中 {progress}%"
		};
		_status.Text = $"加工等级 {building.Definition.ProcessingLevel} · {status}";
		_status.AddThemeColorOverride("font_color", progress == -1 ? StyleManager.Instance.InkMuted
			: progress < 0 || progress == 100 ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
	}
}
