#nullable enable
using System;
using Godot;

/// <summary>Exterior inlet tile and its separate playback button on the outward side.</summary>
internal sealed partial class BlueprintInletControl : Control
{
	private ItemInfo _item = null!;
	private Label _empty = null!;
	private BlueprintActionButton _play = null!;
	internal string? SelectedItem => _item.ItemId;

	internal static BlueprintInletControl Create(BuildingPort port, string label, Action toggle, Action inspect)
	{
		const int cell = FactoryBoard.CellSize;
		const int playSide = 16;
		var control = new BlueprintInletControl
		{
			Position = (Vector2)(port.Cell + port.Facing) * cell, Size = Vector2.One * cell,
			MouseFilter = MouseFilterEnum.Ignore, ZIndex = 7
		};
		var item = control._item = ItemInfo.Create();
		item.Name = "PreviewItem";
		item.CustomMinimumSize = Vector2.One * cell;
		item.Pressed += inspect;
		item.MouseDefaultCursorShape = CursorShape.PointingHand;
		control.AddChild(item);
		item.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		control._empty = new Label { Text = label, MouseFilter = MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		StyleManager.Instance.ApplyLabelStyle(control._empty, StyleManager.Instance.UiFont, 13, StyleManager.Instance.InkSecondary);
		item.AddChild(control._empty);
		control._empty.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

		const int gap = 3;
		var playPosition = Vector2.One * ((cell - playSide) * 0.5f) + (Vector2)port.Facing * ((cell + playSide) * 0.5f + gap);
		control._play = new BlueprintActionButton { Name = "Playback", SquareStyle = true, Position = playPosition, Size = Vector2.One * playSide };
		control._play.Pressed += toggle;
		control.AddChild(control._play);
		control.SetPortLabel(label);
		control.SetPlaying(false);

		return control;
	}

	internal void SetPortLabel(string label)
	{
		_empty.Text = label;
		_item.SetSlotDetails(L10n.Format("{0}入口 · 点击预览或选择接收物品", label));
	}

	internal void SetSelectedItem(string? id)
	{
		_item.SetItem(id);
		_empty.Visible = id == null;
	}

	internal void SetPlaying(bool playing) => ShowPlaybackState(_play, playing);

	internal void ShowPlaybackState(BlueprintActionButton button, bool playing)
	{
		button.LabelText = playing ? "■" : "▶";
		button.AccessibilityName = button.TooltipText = playing ? "停止所有入口并清空蓝图物品" : "播放入口预览";
		button.Accent = playing ? BlueprintActionButton.AccentKind.Danger : BlueprintActionButton.AccentKind.Primary;
		button.SetDisabledState(SelectedItem == null);
	}
}
