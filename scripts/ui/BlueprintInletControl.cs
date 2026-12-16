#nullable enable
using System;
using Godot;

/// <summary>Exterior inlet tile and its separate playback button on the outward side.</summary>
internal sealed partial class BlueprintInletControl : Control
{
	private static PackedScene? _prefab;
	private ItemInfo _item = null!;
	private Label _empty = null!;
	private BlueprintActionButton _play = null!;
	private string _playCaption = "", _playHint = "";
	internal string? SelectedItem => _item.ItemId;

	internal static BlueprintInletControl Create(BuildingPort port, string label, Action toggle, Action inspect)
	{
		var control = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_inlet.tscn")).Instantiate<BlueprintInletControl>();
		control.Position = (Vector2)(port.Cell + port.Facing) * FactoryBoard.CellSize;
		var item = control._item = control.GetNode<ItemInfo>("PreviewItem");
		item.SetSlotDetails(string.Format(control.GetMeta("details").AsString(), label));
		item.Pressed += inspect;
		control._empty = item.GetNode<Label>("PortLabel");
		control._empty.Text = label;

		var play = control._play = control.GetNode<BlueprintActionButton>("Playback");
		control._playCaption = play.Text;
		control._playHint = play.TooltipText;
		var center = (control.Size - play.Size) * 0.5f;
		play.Position = center + (Vector2)port.Facing * (play.Position.X - center.X);
		play.Pressed += toggle;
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
		button.Text = playing ? _play.GetMeta("stop").AsString() : _playCaption;
		button.AccessibilityName = button.TooltipText = playing ? _play.GetMeta("stop_hint").AsString() : _playHint;
		button.Accent = playing ? BlueprintActionButton.AccentKind.Danger : BlueprintActionButton.AccentKind.Primary;
		button.SetDisabledState(SelectedItem == null);
	}
}
