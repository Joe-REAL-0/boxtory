#nullable enable
using System;
using Godot;

/// <summary>
/// Tactile Blueprint keycap button supporting primary SignalCyan, neutral SurfaceKeycap,
/// warning SignalAmber, and destructive SignalCoral styles.
/// </summary>
public sealed partial class BlueprintActionButton : Button
{
	public enum AccentKind { Neutral, Primary, Amber, Danger }

	private string _labelText = string.Empty;
	private string _shortcutTag = string.Empty;
	private AccentKind _accent = AccentKind.Neutral;
	internal bool SquareStyle { get; init; }

	public string LabelText
	{
		get => _labelText;
		set { _labelText = value; QueueRedraw(); }
	}

	public string ShortcutTag
	{
		get => _shortcutTag;
		set { _shortcutTag = value; QueueRedraw(); }
	}

	public AccentKind Accent
	{
		get => _accent;
		set { _accent = value; QueueRedraw(); }
	}

	public BlueprintActionButton() { }

	public BlueprintActionButton(string labelText, AccentKind accent = AccentKind.Neutral, Vector2? minSize = null, string shortcutTag = "")
	{
		_labelText = labelText;
		_accent = accent;
		_shortcutTag = shortcutTag;
		CustomMinimumSize = minSize ?? new Vector2(180, 40);
	}

	public override void _Ready()
	{
		Flat = true;
		Text = string.Empty;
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

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) QueueRedraw();
	}

	public override void _Draw()
	{
		var sm = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, Size);
		bool hovered = !Disabled && IsHovered();
		bool pressed = !Disabled && IsPressed();

		Color fill;
		Color border;
		Color topBevel;
		Color textCol;
		Color? spineCol = null;

		if (Disabled)
		{
			fill = sm.SurfaceRecessed;
			border = sm.BorderStruct.Darkened(0.25f);
			topBevel = sm.BevelDark;
			textCol = sm.InkMuted;
		}
		else
		{
			switch (_accent)
			{
				case AccentKind.Primary:
					fill = hovered ? sm.SignalCyanBacking.Lightened(0.10f) : sm.SurfaceActive;
					border = sm.SignalCyan;
					topBevel = sm.SignalCyan.Darkened(0.30f);
					textCol = hovered ? sm.InkPrimary : sm.SignalCyan;
					spineCol = sm.SignalCyan;
					break;
				case AccentKind.Amber:
					fill = hovered ? sm.SignalAmberBacking.Lightened(0.08f) : sm.SignalAmberBacking;
					border = sm.SignalAmber;
					topBevel = sm.SignalAmber.Darkened(0.35f);
					textCol = hovered ? sm.InkPrimary : sm.SignalAmber;
					spineCol = sm.SignalAmber;
					break;
				case AccentKind.Danger:
					fill = hovered ? sm.SignalCoralBacking.Lightened(0.08f) : sm.SignalCoralBacking;
					border = sm.SignalCoral;
					topBevel = sm.SignalCoral.Darkened(0.35f);
					textCol = hovered ? sm.InkPrimary : sm.SignalCoral;
					spineCol = sm.SignalCoral;
					break;
				default:
					fill = hovered ? sm.SurfaceHover : sm.SurfaceKeycap;
					border = hovered ? sm.BevelLight : sm.BorderStruct;
					topBevel = sm.BevelLight;
					textCol = hovered ? sm.InkPrimary : sm.InkSecondary;
					break;
			}
		}

		if (SquareStyle)
		{
			DrawRect(rect, fill);
			DrawRect(new Rect2(0.5f, 0.5f, Mathf.Max(0, Size.X - 1), Mathf.Max(0, Size.Y - 1)), border, false, 1f);
		}
		else
			sm.DrawKeycap(this, rect, fill, border, topBevel, sm.BevelDark, topRightCut: 6f, pressed: pressed);
		if (!SquareStyle && spineCol is Color spine)
		{
			float yOff = pressed ? 2f : 0f;
			DrawRect(new Rect2(1f, 3f + yOff, 3f, Mathf.Max(4f, Size.Y - 6f - yOff)), spine);
		}

		if (!SquareStyle && _accent == AccentKind.Danger && !Disabled)
		{
			sm.DrawHazardHatching(this, rect.Grow(-2f), new Color(sm.SignalCoral, 0.14f), 10f, 2f);
		}

		int fontSize = SquareStyle ? Math.Min(sm.SizeTitlePanel, Mathf.RoundToInt(Mathf.Min(Size.X, Size.Y) * 0.5f)) : sm.SizeTitlePanel;
		float baselineY = SquareStyle
			? Mathf.Round((Size.Y + sm.UiBoldFont.GetAscent(fontSize) - sm.UiBoldFont.GetDescent(fontSize)) * 0.5f)
			: Mathf.Round(Size.Y * 0.5f + 5f) + (pressed ? 2f : 0f);
		DrawString(
			sm.UiBoldFont,
			new Vector2(0, baselineY),
			L10n.Text(_labelText),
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

		if (!SquareStyle && HasFocus() && !Disabled)
			sm.DrawCornerBrackets(this, rect.Grow(-4f), sm.InkPrimary, 7f, 2f);
	}
}
