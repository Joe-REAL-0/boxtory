using Godot;

[Tool]
public sealed partial class MainMenuArtwork : Control
{
	private Vector2 FixtureCenter => new(Mathf.Round(Size.X * 0.712f), Mathf.Round(Size.Y * 0.49f));

	public override void _Draw()
	{
		var sm = StyleManager.Instance;
		DrawRect(new Rect2(Vector2.Zero, Size), sm.BgCanvas);
		DrawChamber(sm);
		DrawFixture(sm);
	}

	private void DrawChamber(StyleManager sm)
	{
		float w = Size.X;
		float h = Size.Y;
		float sill = Mathf.Round(h * 0.695f);
		DrawRect(new Rect2(0f, sill, w, h - sill), sm.SurfacePanelSolid);
		DrawLine(new Vector2(0f, sill), new Vector2(w, sill), sm.BoardGridLine, 2f);

		// Recessed observation wall, structural ribs and floor seams.
		var wall = new Rect2(w * 0.395f, 54f, w * 0.605f + 80f, sill - 80f);
		if (wall.Size.Y <= 2f) return;
		DrawColoredPolygon(sm.BuildChamferPolygon(wall, 44f, 0f, 0f, 44f), sm.SurfacePanelSolid);
		var rim = sm.BuildChamferPolygon(wall.Grow(-6f), 40f, 0f, 0f, 40f);
		for (int i = 1; i < rim.Length; i++)
			DrawLine(rim[i - 1], rim[i], sm.BoardGridLine);
		DrawLine(rim[^1], rim[0], sm.BoardGridLine);

		for (int x = 0; x < w + 64f; x += 64)
		{
			float top = x < wall.Position.X + 56f ? 0f : wall.Position.Y + 12f;
			DrawLine(new Vector2(x, top), new Vector2(x, sill - 2f), sm.BoardTileA);
			DrawLine(new Vector2(x, sill + 2f), new Vector2(x + (x - w * 0.5f) * 0.35f, h), sm.BoardGridLine);
		}
		for (float y = sill + 24f, pitch = 32f; y < h; y += pitch, pitch += 8f)
			DrawLine(new Vector2(0f, y), new Vector2(w, y), sm.BoardGridLine);

		// Two rigid bulkheads continue out of frame rather than enclosing the screen in a UI border.
		foreach (float x in new[] { w * 0.428f, w * 0.956f })
		{
			DrawPolyline(new[] { new Vector2(x - 32f, 0f), new Vector2(x - 32f, 34f), new Vector2(x, 66f), new Vector2(x, sill) }, sm.BoardGridLine, 2f);
			DrawLine(new Vector2(x + 8f, 76f), new Vector2(x + 8f, sill - 18f), sm.BoardTileB, 4f);
		}
	}

	private void DrawFixture(StyleManager sm)
	{
		// A recessed measurement plate keeps the distorted field separate from the chamber walls.
		var c = FixtureCenter;
		var bed = new Rect2(c - new Vector2(224f, 160f), new Vector2(448f, 320f));
		var baseFront = new Rect2(bed.Position + new Vector2(8f, 10f), bed.Size - new Vector2(16f, 0f));
		DrawColoredPolygon(sm.BuildChamferPolygon(baseFront, 30f, 30f, 24f, 24f), sm.BoardTileA);
		DrawLine(new Vector2(bed.Position.X + 32f, bed.End.Y + 8f), new Vector2(bed.End.X - 32f, bed.End.Y + 8f), sm.BorderStruct, 2f);
		sm.DrawChamferPanel(this, bed, 30f, sm.SurfacePanelSolid, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		var cavity = bed.Grow(-12f);
		DrawColoredPolygon(sm.BuildChamferPolygon(cavity, 20f, 20f, 20f, 20f), sm.BoardTileB);
		DrawFixtureGrid(c, sm);
		sm.DrawCornerBrackets(this, cavity.Grow(-9f), sm.InkMuted, 12f);

		// Opposed copper windings sit outside the measurement field.
		var copperFace = new Color(0xb4602fff);
		var copperEdge = new Color(0xe08b4eff);
		for (int side = -1; side <= 1; side += 2)
		{
			var coil = c + new Vector2(side * 209f - 5f, -22f);
			DrawRect(new Rect2(coil - Vector2.One * 3f, new Vector2(16f, 48f)), sm.SurfaceRecessed);
			for (int i = 0; i < 5; i++)
			{
				var winding = coil + new Vector2(0f, i * 9f);
				DrawRect(new Rect2(winding, new Vector2(10f, 6f)), copperFace);
				DrawRect(new Rect2(winding, new Vector2(10f, 2f)), copperEdge);
			}
		}

		for (int i = 0; i < 9; i++)
		{
			float x = c.X - 48f + i * 12f;
			DrawLine(new Vector2(x, c.Y + 156f), new Vector2(x, c.Y + (i % 4 == 0 ? 149f : 153f)), sm.BevelLight, 2f);
		}
		DrawPolyline(new[] { c + new Vector2(72f, 160f), c + new Vector2(72f, 177f), c + new Vector2(78f, 177f) }, sm.BevelLight);
	}

	private void DrawFixtureGrid(Vector2 c, StyleManager sm)
	{
		// Sample both line families through the same radial map, so intersections stay joined.
		const int pitch = 16, step = 4, halfWidth = 192, halfHeight = 136;
		System.Span<Vector2> points = stackalloc Vector2[2 * halfWidth / step + 1];
		System.Span<Color> colors = stackalloc Color[points.Length];
		for (int direction = 0; direction < 2; direction++)
		{
			bool horizontal = direction == 0;
			int along = horizontal ? halfWidth : halfHeight;
			int across = horizontal ? halfHeight : halfWidth;
			int count = 2 * along / step + 1;
			for (int line = -(across / pitch) * pitch; line <= across; line += pitch)
			{
				for (int i = 0; i < count; i++)
				{
					int sample = i * step - along;
					var p = horizontal ? new Vector2(sample, line) : new Vector2(line, sample);
					float r = p.Length();
					float falloff = Mathf.Max(0f, 1f - r / 136f);
					// r' = r - k(1-r/R)²: radial stretch increases inward; the collapsed core is hidden by the cube.
					float mapped = Mathf.Max(0f, r - 120f * falloff * falloff);
					points[i] = c + (r > 0f ? p * (mapped / r) : Vector2.Zero);
					colors[i] = sm.BevelLight.Lerp(sm.SignalCyan, falloff * 0.85f);
				}
				DrawPolylineColors(points[..count], colors[..count], 1f, true);
			}
		}
	}
}
