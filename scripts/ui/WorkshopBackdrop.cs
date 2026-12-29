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
		DrawStarfield(style);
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

	private void DrawStarfield(StyleManager style)
	{
		const int spacing = 28;
		const float cellAspect = 0.86f;
		int columns = Mathf.CeilToInt(Size.X / spacing) + 1;
		int rows = Mathf.CeilToInt(Size.Y / (spacing * cellAspect)) + 1;
		var dim = style.InkMuted.Lerp(style.InkSecondary, 0.55f);
		var bright = style.InkPrimary.Lerp(Colors.White, 0.5f);
		for (int y = 0; y < rows; y++)
			for (int x = 0; x < columns; x++)
			{
				uint h = Hash(x, y);
				if ((h & 0xFF) < 92) continue;
				float jitterX = ((h >> 8) & 0xFF) / 255f;
				float jitterY = ((h >> 16) & 0xFF) / 255f;
				var position = new Vector2((x + jitterX) * spacing, (y + jitterY) * spacing * cellAspect);
				float magnitude = ((h >> 24) & 0xFF) / 255f;
				float radius = magnitude > 0.92f ? 1.5f : magnitude > 0.62f ? 1f : 0.6f;
				var tone = magnitude > 0.86f ? bright : dim;
				if (magnitude > 0.96f) tone = style.SignalCyan.Lerp(bright, 0.45f);
				else if (magnitude < 0.12f) tone = style.SignalAmber.Lerp(dim, 0.45f);
				float alpha = Mathf.Lerp(0.28f, 0.85f, magnitude);
				DrawCircle(position, radius, new Color(tone, alpha));
			}
	}

	private static uint Hash(int x, int y)
	{
		uint value = (uint)(x * 374761393 + y * 668265263);
		value = (value ^ (value >> 13)) * 1274126177u;
		return value ^ (value >> 16);
	}
}
