#nullable enable
using Godot;

/// <summary>Category segmented button with bottom 2px SignalCyan indicator bar and tactile press feedback.</summary>
[Tool]
internal sealed partial class TactileTabButton : Button
{
	[Export] public bool SquareStyle { get; set; }
	[Export] public float UnderlineOffsetY { get; set; }
	private bool _active;
	[Export] public bool Active
	{
		get => _active;
		set { if (_active != value) { _active = value; QueueRedraw(); } }
	}

	public override void _Ready()
	{
		Flat = true;
		FocusMode = FocusModeEnum.None;
		MouseDefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		if (CustomMinimumSize == Vector2.Zero) CustomMinimumSize = new Vector2(58, 30);
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	internal void SetDisabledState(bool disabled)
	{
		if (Disabled == disabled) return;
		Disabled = disabled;
		MouseDefaultCursorShape = disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		QueueRedraw();
	}

	public override void _Draw()
	{
		bool hovered = !Disabled && IsHovered();
		bool pressed = !Disabled && IsPressed();
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;

		var fill = Disabled ? style.SurfaceRecessed
			: _active ? style.SurfaceActive : (hovered ? style.SurfaceHover : style.SurfaceKeycap);
		var border = Disabled ? style.BorderStruct.Darkened(0.25f)
			: _active ? style.SignalCyan : (hovered ? style.BevelLight : style.BorderStruct);
		var topBevel = Disabled ? style.BevelDark : _active ? style.SignalCyan.Darkened(0.35f) : style.BevelLight;

		if (SquareStyle)
			DrawRect(rect, pressed ? style.SurfaceRecessed : fill);
		else
			style.DrawKeycap(this, rect, fill, border, topBevel, style.BevelDark, topRightCut: 4f, pressed: pressed);

		if (_active && !Disabled)
		{
			float inset = SquareStyle ? 0f : 3f;
			float barY = rect.End.Y - (SquareStyle || pressed ? 2f : 3f) + UnderlineOffsetY;
			DrawRect(new Rect2(inset, barY, Size.X - 2f * inset, 2f), style.SignalCyan);
		}

		var font = _active && !Disabled ? style.UiBoldFont : style.UiFont;
		float textY = SquareStyle
			? (Size.Y - font.GetHeight(style.SizeLabelControl)) * 0.5f + font.GetAscent(style.SizeLabelControl)
			: 20f + (pressed ? 2f : 0f);
		DrawString(
			font,
			new Vector2(0f, textY),
			Atr(Text),
			HorizontalAlignment.Center,
			Size.X,
			style.SizeLabelControl,
			Disabled ? style.InkMuted
				: _active ? style.InkPrimary : (hovered ? style.InkPrimary : style.InkSecondary));
	}
}
