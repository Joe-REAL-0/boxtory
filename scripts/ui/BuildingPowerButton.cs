using Godot;

internal sealed partial class BuildingPowerButton : BaseButton
{
	private static readonly Texture2D Key = GD.Load<Texture2D>("res://assets/ui/building_power_key.svg");
	private static readonly Color OffColor = new("979797");

	internal static void DrawKey(CanvasItem canvas, Rect2 square, bool on) =>
		canvas.DrawTextureRect(Key, square, false, on ? StyleManager.Instance.SignalCyan : OffColor);

	public override void _Draw()
	{
		var square = new Rect2(Vector2.Zero, Size);
		DrawKey(this, square, ButtonPressed);
		if (HasFocus() || IsHovered()) DrawRect(square.Grow(-0.5f), StyleManager.Instance.InkPrimary, false, 1);
	}
}
