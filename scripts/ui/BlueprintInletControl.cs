#nullable enable
using System;
using Godot;

/// <summary>Exterior inlet tile: inspect via the item slot or toggle its preview below.</summary>
internal sealed partial class BlueprintInletControl : Control
{
	private ItemInfo _item = null!;
	private Label _empty = null!;
	private BlueprintActionButton _play = null!;
	internal string? SelectedItem => _item.ItemId;

	internal static BlueprintInletControl Create(BuildingPort port, string label, Action toggle, Action inspect)
	{
		const int cell = FactoryBoard.CellSize;
		var control = new BlueprintInletControl
		{
			Position = (Vector2)(port.Cell + port.Facing) * cell, Size = Vector2.One * cell,
			MouseFilter = MouseFilterEnum.Ignore, ZIndex = 7
		};
		var item = control._item = ItemInfo.Create();
		item.Name = "PreviewItem";
		item.Position = new Vector2(2, 1);
		item.CustomMinimumSize = new Vector2(cell - 4, 30);
		item.Size = item.CustomMinimumSize;
		item.GetNode<TextureRect>("Icon").Scale = Vector2.One * 0.75f;
		item.GetNode<TextureRect>("Icon").PivotOffset = Vector2.One * 16;
		item.SetSlotDetails($"{label}入口 · 点击查看预览和准入规则");
		item.Pressed += inspect;
		item.MouseDefaultCursorShape = CursorShape.PointingHand;
		control.AddChild(item);
		control._empty = new Label { Text = label, MouseFilter = MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		StyleManager.Instance.ApplyLabelStyle(control._empty, StyleManager.Instance.UiFont, 13, StyleManager.Instance.InkSecondary);
		item.AddChild(control._empty);
		control._empty.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

		const int playSide = 16;
		control._play = new BlueprintActionButton { Name = "Playback", SquareStyle = true, Position = new Vector2(0, cell - playSide), Size = Vector2.One * playSide };
		control._play.Pressed += toggle;
		control.AddChild(control._play);
		control.SetPlaying(false);

		return control;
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
