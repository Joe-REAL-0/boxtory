#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Godot;

internal sealed partial class DebugConsole : CanvasLayer
{
	internal GodotLogCapture Log { private get; set; } = null!;
	internal Action<string> Submit { private get; set; } = null!;
	internal Func<string, int, IReadOnlyList<DebugCompletion>> Complete { private get; set; } = null!;
	private readonly List<string> _batch = new();
	private RichTextLabel _output = null!;
	private LineEdit _input = null!;
	private ItemList _choices = null!;
	private IReadOnlyList<DebugCompletion> _matches = Array.Empty<DebugCompletion>();
	private int _selection;
	private int _lastCaret = -1;
	private bool _textChanged;
	private Control? _previousFocus;
	private bool _previousPaused;

	public override void _Ready()
	{
		SetProcess(false);
		SetProcessInput(false);
		_output = GetNode<RichTextLabel>("Backdrop/Panel/Column/Output");
		_input = GetNode<LineEdit>("Backdrop/Panel/Column/Command");
		_choices = GetNode<ItemList>("Backdrop/Panel/Column/Choices");
		_choices.ItemSelected += index => _selection = (int)index;
		_choices.ItemClicked += (index, _, button) =>
		{
			if (button == (long)MouseButton.Left) ApplyCompletion((int)index);
		};
		_input.TextChanged += _ => _textChanged = true;
		_input.TextSubmitted += text =>
		{
			_input.Clear();
			_textChanged = true;
			Submit(text);
			FlushLog();
		};
	}

	internal void Open(string initialText = "")
	{
		_previousFocus = GetViewport().GuiGetFocusOwner();
		_previousPaused = GetTree().Paused;
		// Gameplay also polls physical keys in _Process; consuming GUI events alone would still pan the camera.
		GetTree().Paused = true;
		Visible = true;
		FlushLog();
		_input.Edit();
		if (initialText.Length != 0)
		{
			_input.Text = initialText;
			_input.CaretColumn = initialText.Length;
		}
		_textChanged = true;
		RefreshChoices();
		SetProcessInput(true);
		SetProcess(true);
	}

	internal void Close()
	{
		Visible = false;
		SetProcess(false);
		SetProcessInput(false);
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
		RefreshChoices();
		FlushLog();
	}

	public override void _Input(InputEvent input)
	{
		// Handle completion before LineEdit or viewport focus navigation consumes the key.
		if (input is not InputEventKey { Pressed: true } key || key.Keycode is not (Key.Up or Key.Down or Key.Tab)) return;
		RefreshChoices();
		if (_matches.Count == 0) return;
		GetViewport().SetInputAsHandled();
		if (key.Keycode == Key.Tab)
		{
			if (key.Echo) return;
			ApplyCompletion(_selection);
			return;
		}
		_selection = (_selection + (key.Keycode == Key.Down ? 1 : _matches.Count - 1)) % _matches.Count;
		_choices.Select(_selection);
		_choices.EnsureCurrentIsVisible();
	}

	private void ApplyCompletion(int index)
	{
		if (index < 0 || index >= _matches.Count) return;
		var completion = _matches[index];
		string text = completion.Insert(_input.Text, out int caret);
		_input.Text = text;
		_input.Deselect();
		int column = 0;
		foreach (var _ in text.AsSpan(0, caret).EnumerateRunes()) column++;
		_input.CaretColumn = column;
		_input.GrabFocus();
		_textChanged = true;
		RefreshChoices();
	}

	private void RefreshChoices()
	{
		// LineEdit has no caret-changed signal. Poll its integer column, not its marshalled Text.
		int column = _input.CaretColumn;
		if (!_textChanged && column == _lastCaret) return;
		_lastCaret = column;
		_textChanged = false;
		string text = _input.Text;
		int offset = 0;
		foreach (var rune in text.EnumerateRunes())
		{
			if (column-- == 0) break;
			offset += rune.Utf16SequenceLength;
		}
		_matches = Complete(text, offset);
		_choices.Clear();
		for (int i = 0; i < _matches.Count; i++) _choices.AddItem(_matches[i].Label);
		_selection = 0;
		_choices.Visible = _matches.Count > 0;
		if (_choices.Visible)
		{
			_choices.Select(0);
			_choices.EnsureCurrentIsVisible();
		}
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
