#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal sealed partial class DebugConsole : CanvasLayer
{
	internal GodotLogCapture Log { private get; set; } = null!;
	internal Action<string> Submit { private get; set; } = null!;
	private readonly List<string> _batch = new();
	private RichTextLabel _output = null!;
	private LineEdit _input = null!;
	private Control? _previousFocus;
	private bool _previousPaused;

	public override void _Ready()
	{
		SetProcess(false);
		_output = GetNode<RichTextLabel>("Backdrop/Panel/Column/Output");
		_input = GetNode<LineEdit>("Backdrop/Panel/Column/Command");
		_input.TextSubmitted += text =>
		{
			_input.Clear();
			Submit(text);
			FlushLog();
		};
	}

	internal void Open()
	{
		_previousFocus = GetViewport().GuiGetFocusOwner();
		_previousPaused = GetTree().Paused;
		// Gameplay also polls physical keys in _Process; consuming GUI events alone would still pan the camera.
		GetTree().Paused = true;
		Visible = true;
		FlushLog();
		_input.Edit();
		SetProcess(true);
	}

	internal void Close()
	{
		Visible = false;
		SetProcess(false);
		GetTree().Paused = _previousPaused;
		if (_previousFocus is { } previous && GodotObject.IsInstanceValid(previous) && previous.IsInsideTree() &&
			previous.IsVisibleInTree() && previous.GetFocusModeWithOverride() != Control.FocusModeEnum.None)
			previous.GrabFocus();
		_previousFocus = null;
	}

	public override void _ExitTree()
	{
		if (Visible) GetTree().Paused = _previousPaused;
	}

	public override void _Process(double delta)
	{
		// A replacement scene can grab focus in _Ready even though the game is paused.
		if (!_input.HasFocus()) _input.Edit();
		FlushLog();
	}

	internal void ClearLog()
	{
		Log.ClearPending();
		_output.Clear();
	}

	private void FlushLog()
	{
		Log.DrainInto(_batch);
		if (_batch.Count == 0) return;
		foreach (string entry in _batch) _output.AddText(entry); // Plain text, never parse engine output as BBCode.
		_batch.Clear();
		// A trailing newline leaves an empty paragraph; multiline engine messages count towards the same cap.
		for (int excess = _output.GetParagraphCount() - GodotLogCapture.MaxLines - 1; excess > 0; excess--)
			_output.RemoveParagraph(0, noInvalidate: true);
	}
}
