using Godot;

// Screen-space chamber linework does not move with either workbench camera.
[Tool]
internal sealed partial class WorkshopBackdrop : Control
{
	public override void _Ready() => Resized += QueueRedraw;

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		DrawRect(new Rect2(Vector2.Zero, Size), style.BgCanvas);
		var rib = style.BgCanvas.Lerp(style.BoardGridLine, 0.56f);
		var inner = style.BgCanvas.Lerp(style.BoardGridLine, 0.3f);
		var center = (Size * 0.5f).Round();
		var rail = new Rect2(32, 44, Size.X - 64, Size.Y - 88);
		if (rail.Size.X <= 0 || rail.Size.Y <= 0) return;
		DrawRect(rail, inner, false, 1);

		for (int side = -1; side <= 1; side += 2)
		{
			float x = center.X + side * Mathf.Round(Size.X * 0.38f);
			float shoulder = x - side * 48;
			DrawLine(new Vector2(x, 0), new Vector2(x, 112), rib);
			DrawLine(new Vector2(x, 112), new Vector2(shoulder, 160), rib);
			DrawLine(new Vector2(shoulder, 160), new Vector2(shoulder, Size.Y - 160), rib);
			DrawLine(new Vector2(shoulder, Size.Y - 160), new Vector2(x, Size.Y - 112), rib);
			DrawLine(new Vector2(x, Size.Y - 112), new Vector2(x, Size.Y), rib);
			for (int i = -2; i <= 2; i++)
			{
				float y = center.Y + i * 20;
				DrawLine(new Vector2(shoulder, y), new Vector2(shoulder + side * 12, y), inner, 2);
			}
		}
	}
}
