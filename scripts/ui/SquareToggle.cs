using Godot;

/// <summary>Blueprint checkbox. The project theme supplies its square on/off indicators.</summary>
public sealed partial class SquareToggle : CheckBox
{
	public const int IndicatorGutter = 24;

	public override void _Ready()
	{
		var sm = StyleManager.Instance;
		AddThemeFontOverride("font", sm.UiFont);
		AddThemeFontSizeOverride("font_size", sm.SizeLabelControl);
		MouseDefaultCursorShape = CursorShape.PointingHand;
	}
}
