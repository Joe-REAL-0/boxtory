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

		// Backing plate behind chip so bottom-right legend stays legible over any world state
		var pillRect = new Rect2(0, 1f, Size.X, Size.Y - 2f);
		DrawRect(pillRect, new Color(StyleManager.Instance.SurfacePanelSolid, 0.88f));
		DrawRect(pillRect, _activeAccent ?? StyleManager.Instance.BorderStruct, false, 1f);

		var capRect = new Rect2(2f, 2f, keyWidth, Size.Y - 4f);
		var capFill = _activeAccent.HasValue
			? (_activeAccent.Value == StyleManager.Instance.SignalCoral
				? StyleManager.Instance.SignalCoralBacking
				: (_activeAccent.Value == StyleManager.Instance.SignalAmber
					? StyleManager.Instance.SignalAmberBacking
					: StyleManager.Instance.SurfaceActive))
			: (_hovered && Clickable ? StyleManager.Instance.SurfaceHover : StyleManager.Instance.SurfaceKeycap);
		var capBorder = _activeAccent ?? (_hovered && Clickable ? StyleManager.Instance.SignalCyan : StyleManager.Instance.BorderStruct);
		var capTop = _activeAccent ?? StyleManager.Instance.BevelLight;

		StyleManager.Instance.DrawKeycap(this, capRect, capFill, capBorder, capTop, StyleManager.Instance.BevelDark, topRightCut: 2f, pressed: _pressed);

		float shift = _pressed ? 2f : 0f;
		DrawString(
			StyleManager.Instance.MonoBoldFont,
			new Vector2(capRect.Position.X, 17f + shift),
			KeyText,
			HorizontalAlignment.Center,
			capRect.Size.X,
			StyleManager.Instance.SizeMicroTag,
			_activeAccent ?? StyleManager.Instance.InkPrimary);

		DrawString(
			StyleManager.Instance.UiFont,
			new Vector2(capRect.End.X + 6f, 18f),
			_displayAction,
			HorizontalAlignment.Left,
			Size.X - capRect.End.X - 6f,
			StyleManager.Instance.SizeBodyMeta,
			_activeAccent ?? (_hovered && Clickable ? StyleManager.Instance.InkPrimary : StyleManager.Instance.InkSecondary));
	}
}
