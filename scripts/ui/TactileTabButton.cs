#nullable enable
using Godot;
/// <summary>Station Console tab: no frame, 2px bottom SignalCyan underline when active; hover shows 1px BorderStrong underline.</summary>
[Tool]
internal sealed partial class TactileTabButton : Button
{
	[Export] public bool SquareStyle { get; set; }
	/// <summary>Solid full-width bar button (panel actions): filled body, 1px border, no underline.</summary>
	[Export] public bool SolidBar { get; set; }
	private bool _active;
	[Export] public bool Active
	{
		get => _active;
		set { if (_active != value) { _active = value; QueueRedraw(); } }
	}

	public override void _Ready()
	{
		Flat = true;
		StyleManager.Instance.HideButtonText(this);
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
		var rect = new Rect2(Vector2.Zero, Size);
		var style = StyleManager.Instance;

		if (SolidBar)
		{
			var state = Disabled ? StyleManager.ButtonState.Disabled
				: _active ? StyleManager.ButtonState.Pressed
				: hovered ? StyleManager.ButtonState.Hover
				: StyleManager.ButtonState.Normal;
			Color textCol = style.DrawOutlinedButton(this, rect, state, primary: _active && !Disabled);
			var barFont = _active && !Disabled ? style.UiBoldFont : style.UiFont;
			float barY = (Size.Y - barFont.GetHeight(style.SizeLabelControl)) * 0.5f + barFont.GetAscent(style.SizeLabelControl) - 1f;
			DrawString(barFont, new Vector2(0f, barY), Atr(Text), HorizontalAlignment.Center, Size.X, style.SizeLabelControl, textCol);
			return;
		}

		if (!Disabled && hovered && !_active)
			DrawRect(new Rect2(0f, Size.Y - 1f, Size.X, 1f), style.BorderStrong);

		if (_active && !Disabled)
			DrawRect(new Rect2(0f, Size.Y - 2f, Size.X, 2f), style.SignalCyan);

		var font = _active && !Disabled ? style.UiBoldFont : style.UiFont;
		float textY = (Size.Y - font.GetHeight(style.SizeLabelControl)) * 0.5f + font.GetAscent(style.SizeLabelControl) - 1f;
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
