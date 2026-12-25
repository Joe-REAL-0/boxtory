#nullable enable
using System;
using Godot;

/// <summary>Main-menu credits modal listing the production team contact.</summary>
public sealed partial class CreditsPanel : Control
{
	public event Action? Closed;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		GetNode<Button>("%Back").Pressed += Close;
	}

	public void Open()
	{
		Visible = true;
		GetNode<Button>("%Back").GrabFocus();
	}

	public void Close()
	{
		if (!Visible) return;
		Visible = false;
		Closed?.Invoke();
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (!Visible) return;
		if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
		{
			GetViewport().SetInputAsHandled();
			Close();
		}
	}
}
