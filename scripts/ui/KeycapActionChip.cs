#nullable enable
using System;
using Godot;

/// <summary>
/// Tactile micro-keycap chip used in Keybind Legend, Build Dock exit tag, and Placement Strip:
/// Renders a physical [KEY] cap (2px bottom thickness, 2px press sink) paired with an action label.
/// </summary>
[Tool]
internal sealed partial class KeycapActionChip : Control
{
	public event Action? Clicked;

	[Export] public string KeyText { get; set; } = "";
	private string _actionText = "";
	private string _displayAction = "";
	[Export] public bool Clickable { get; set; }
	private bool _hovered;
	private bool _pressed;
	private Color? _activeAccent;

	public Color? ActiveAccent
	{
		get => _activeAccent;
		set { _activeAccent = value; QueueRedraw(); }
	}

	[Export] public string ActionText
	{
		get => _actionText;
		set
		{
			if (_actionText == value) return;
			_actionText = value;
			if (IsInsideTree()) RefreshActionText();
		}
	}

	public override void _Notification(int what)
	{
		if (what == NotificationEnterTree || what == NotificationTranslationChanged)
			RefreshActionText();
	}

	private void RefreshActionText()
	{
		_displayAction = Atr(_actionText);
		UpdateMinimumSize();
		QueueRedraw();
	}

	public override void _Ready()
	{
		MouseFilter = Clickable ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
		if (Clickable)
			MouseDefaultCursorShape = CursorShape.PointingHand;

		MouseEntered += () => { _hovered = true; QueueRedraw(); };
		MouseExited += () => { _hovered = false; _pressed = false; QueueRedraw(); };
	}

	public override Vector2 _GetMinimumSize()
	{
		float keyWidth = Mathf.Max(24f, KeyText.Length * 8f + 12f);
		if ((int)keyWidth % 2 != 0) keyWidth += 1f;
		var style = StyleManager.Instance;
		float labelWidth = Mathf.Ceil(style.UiFont.GetStringSize(_displayAction, fontSize: style.SizeBodyMeta).X) + 12f;
		return new Vector2(keyWidth + labelWidth, 26f);
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (!Clickable) return;
		if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
		{
			if (mb.Pressed)
			{
				_pressed = true;
				QueueRedraw();
			}
			else
			{
				bool trigger = _pressed && _hovered;
				_pressed = false;
				QueueRedraw();
				if (trigger) Clicked?.Invoke();
			}
			AcceptEvent();
		}
	}

	public override void _Draw()
	{
		float keyWidth = Mathf.Max(24f, KeyText.Length * 8f + 12f);
		if ((int)keyWidth % 2 != 0) keyWidth += 1f;

		var sm = StyleManager.Instance;
		// Opaque backing plate so the legend stays legible over any world state.
		var plateRect = new Rect2(0, 0, Size.X, Size.Y);
		sm.DrawFlatPanel(this, plateRect, sm.SurfacePanelSolid, sm.BorderStruct, sm.OutlineHard);

		var capRect = new Rect2(2f, 2f, keyWidth, Size.Y - 4f);
		var capFill = _pressed ? sm.SignalCyan
			: _activeAccent == sm.SignalCoral ? sm.SignalCoralBacking
			: _activeAccent == sm.SignalAmber ? sm.SignalAmberBacking
			: _activeAccent.HasValue ? sm.SurfaceActive
			: _hovered && Clickable ? sm.SurfaceHover : sm.SurfaceKeycap;
		var capBorder = _pressed ? sm.SignalCyan
			: _activeAccent ?? (_hovered && Clickable ? sm.BorderStrong : sm.BorderStruct);
		sm.DrawKeycap(this, capRect, capFill, capBorder);

		var keyCol = _pressed ? sm.OutlineHard : _activeAccent ?? sm.InkPrimary;
		DrawString(
			sm.MonoBoldFont,
			new Vector2(capRect.Position.X, 18f),
			KeyText,
			HorizontalAlignment.Center,
			capRect.Size.X,
			sm.SizeMicroTag,
			keyCol);

		DrawString(
			sm.UiFont,
			new Vector2(capRect.End.X + 6f, 18f),
			_displayAction,
			HorizontalAlignment.Left,
			Size.X - capRect.End.X - 6f,
			sm.SizeBodyMeta,
			_pressed ? sm.OutlineHard : _activeAccent ?? (_hovered && Clickable ? sm.InkPrimary : sm.InkSecondary));
	}
}
