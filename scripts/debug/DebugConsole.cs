#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal sealed partial class DebugConsole : CanvasLayer
{
	internal GodotLogCapture Log { get; init; } = null!;
	internal Action<string> Submit { get; init; } = null!;
	private readonly List<string> _batch = new();
	private RichTextLabel _output = null!;
	private LineEdit _input = null!;
	private Control? _previousFocus;
	private bool _previousPaused;

	public override void _Ready()
	{
		Layer = 110; // Main's persistent information canvas is layer 100.
		Visible = false;
		SetProcess(false);
		var style = StyleManager.Instance;
		var backdrop = new ColorRect { Color = new Color(0.02f, 0.04f, 0.06f, 0.78f), MouseFilter = Control.MouseFilterEnum.Stop };
		AddChild(backdrop);
		backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var panel = new PanelContainer();
		backdrop.AddChild(panel);
		panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		panel.SetAnchorAndOffset(Side.Left, 0.06f, 0);
		panel.SetAnchorAndOffset(Side.Top, 0.06f, 0);
		panel.SetAnchorAndOffset(Side.Right, 0.94f, 0);
		panel.SetAnchorAndOffset(Side.Bottom, 0.94f, 0);
		panel.AddThemeStyleboxOverride("panel", style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 12, 10));

		var column = new VBoxContainer();
		panel.AddChild(column);
		column.AddChild(style.ApplyLabelStyle(new Label { Text = "DEBUG // 调试控制台　·　F2 / Esc 关闭" },
			style.MonoBoldFont, style.SizeLabelControl, style.SignalCyan));

		_output = new RichTextLabel
		{
			Name = "Output",
			ScrollFollowing = true,
			SelectionEnabled = true,
			SizeFlagsVertical = Control.SizeFlags.ExpandFill,
			FocusMode = Control.FocusModeEnum.None
		};
		_output.AddThemeFontOverride("normal_font", style.MonoFont);
		_output.AddThemeFontSizeOverride("normal_font_size", style.SizeBodyMeta);
		column.AddChild(_output);

		_input = new LineEdit { Name = "Command", PlaceholderText = "输入 help 查看命令，Enter 执行", MaxLength = 512, KeepEditingOnTextSubmit = true };
		_input.AddThemeFontOverride("font", style.MonoFont);
		_input.TextSubmitted += text =>
		{
			_input.Clear();
			Submit(text);
			FlushLog();
		};
		column.AddChild(_input);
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
