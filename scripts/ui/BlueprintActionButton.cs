#nullable enable
using System;
using Godot;

/// <summary>
/// Tactile Blueprint keycap button supporting primary SignalCyan, neutral SurfaceKeycap,
/// warning SignalAmber, and destructive SignalCoral styles.
/// </summary>
[Tool]
public sealed partial class BlueprintActionButton : Button
{
	public enum AccentKind { Neutral, Primary, Amber, Danger }

	private string _shortcutTag = string.Empty;
	private AccentKind _accent = AccentKind.Neutral;
	[Export] public bool SquareStyle { get; set; }

	[Export] public string ShortcutTag
	{
		get => _shortcutTag;
		set { _shortcutTag = value; QueueRedraw(); }
	}

	[Export] public AccentKind Accent
	{
		get => _accent;
		set { _accent = value; QueueRedraw(); }
	}

	public override void _Ready()
	{
		Flat = true;
		StyleManager.Instance.HideButtonText(this);
		FocusMode = Disabled ? FocusModeEnum.None : FocusModeEnum.All;
		MouseDefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		FocusEntered += QueueRedraw;
		FocusExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public void SetDisabledState(bool disabled)
	{
		Disabled = disabled;
		FocusMode = disabled ? FocusModeEnum.None : FocusModeEnum.All;
		MouseDefaultCursorShape = disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		QueueRedraw();
	}

	public override void _Draw()
	{
		var sm = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, Size);
		bool hovered = !Disabled && IsHovered();
		bool pressed = !Disabled && IsPressed();
		var state = Disabled ? StyleManager.ButtonState.Disabled
			: pressed ? StyleManager.ButtonState.Pressed
			: hovered ? StyleManager.ButtonState.Hover
			: StyleManager.ButtonState.Normal;

		Color textCol = sm.DrawOutlinedButton(this, rect, state,
			primary: _accent == AccentKind.Primary,
			danger: _accent == AccentKind.Danger);
		if (_accent == AccentKind.Amber && !Disabled && !pressed)
			textCol = sm.SignalAmber;

		int fontSize = SquareStyle ? Math.Min(sm.SizeTitlePanel, Mathf.RoundToInt(Mathf.Min(Size.X, Size.Y) * 0.5f)) : sm.SizeTitlePanel;
		float baselineY = SquareStyle
			? Mathf.Round((Size.Y + sm.UiBoldFont.GetAscent(fontSize) - sm.UiBoldFont.GetDescent(fontSize)) * 0.5f)
			: Mathf.Round(Size.Y * 0.5f + 5f);
		DrawString(
			sm.UiBoldFont,
			new Vector2(0, baselineY),
			Atr(Text),
			HorizontalAlignment.Center,
			Size.X,
			fontSize,
			textCol);

		if (!string.IsNullOrEmpty(_shortcutTag))
		{
			DrawString(
				sm.MonoFont,
				new Vector2(Size.X - 54f, baselineY - 1f),
				_shortcutTag,
				HorizontalAlignment.Right,
				44f,
				sm.SizeMicroTag,
				Disabled ? sm.InkMuted : new Color(textCol, 0.75f));
		}

		if (HasFocus() && !Disabled)
			DrawRect(rect.Grow(-2f), _accent == AccentKind.Danger ? sm.SignalCoral : state == StyleManager.ButtonState.Pressed ? sm.OutlineHard : sm.SignalCyan, false, 2f);
	}
}
