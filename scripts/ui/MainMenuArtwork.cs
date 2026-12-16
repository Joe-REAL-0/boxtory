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
		// The sloped front apron, recessed bed and jaws give the fixture a physical section.
		var c = FixtureCenter;
		var bed = new Rect2(c + new Vector2(-208f, -151f), new Vector2(416f, 302f));
		var baseFront = new Rect2(bed.Position + new Vector2(8f, 14f), bed.Size - new Vector2(16f, 0f));
		DrawColoredPolygon(sm.BuildChamferPolygon(baseFront, 30f, 30f, 24f, 24f), sm.BoardTileA);
		DrawLine(new Vector2(bed.Position.X + 32f, bed.End.Y + 12f), new Vector2(bed.End.X - 32f, bed.End.Y + 12f), sm.BorderStruct, 2f);
		sm.DrawChamferPanel(this, bed, 30f, sm.SurfacePanelSolid, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		var cavity = bed.Grow(-16f);
		DrawColoredPolygon(sm.BuildChamferPolygon(cavity, 20f, 20f, 20f, 20f), sm.SurfaceRecessed);
		sm.DrawCornerBrackets(this, cavity.Grow(-14f), sm.BorderStruct, 16f);

		for (int x = -170; x <= 170; x += 340)
		for (int y = -114; y <= 114; y += 228)
		{
			var fastener = c + new Vector2(x, y);
			DrawRect(new Rect2(fastener, new Vector2(8f, 6f)), sm.BorderStruct);
			DrawRect(new Rect2(fastener, new Vector2(6f, 2f)), sm.BevelLight);
		}
		DrawRect(new Rect2(c + new Vector2(-158f, -18f), new Vector2(316f, 58f)), sm.BoardTileB);
		DrawRect(new Rect2(c + new Vector2(-18f, -108f), new Vector2(36f, 216f)), sm.BoardTileB);
		DrawRect(new Rect2(c + new Vector2(-80f, -63f), new Vector2(160f, 126f)), sm.BorderStruct);
		DrawRect(new Rect2(c + new Vector2(-76f, -59f), new Vector2(152f, 118f)), sm.BoardTileA);
		DrawFixtureGrid(c, sm);

		DrawClamp(c + new Vector2(-176f, -34f), false, sm);
		DrawClamp(c + new Vector2(86f, -34f), true, sm);
		DrawJaw(c, -1f, sm);
		DrawJaw(c, 1f, sm);

		// The body is a solid black cube silhouette; the only cyan marks are the displaced grid segments.
		var top = c + new Vector2(0f, -48f);
		var left = c + new Vector2(-42f, -26f);
		var right = c + new Vector2(42f, -26f);
		DrawColoredPolygon(new[] { top, right, right + new Vector2(0f, 50f), c + new Vector2(0f, 46f), left + new Vector2(0f, 50f), left }, Colors.Black);
		DrawLine(left + new Vector2(0f, 50f), left, sm.InkSecondary);
		DrawLine(left, top, sm.InkSecondary);
		DrawLine(top, right, sm.InkMuted);

		for (int i = 0; i < 9; i++)
		{
			float x = c.X - 48f + i * 12f;
			DrawLine(new Vector2(x, c.Y + 132f), new Vector2(x, c.Y + (i % 4 == 0 ? 122f : 126f)), sm.BevelLight, 2f);
		}
		DrawPolyline(new[] { c + new Vector2(72f, 151f), c + new Vector2(72f, 177f), c + new Vector2(78f, 177f) }, sm.BevelLight);
	}

	private void DrawFixtureGrid(Vector2 c, StyleManager sm)
	{
		for (int x = -64; x <= 64; x += 16)
			DrawLine(c + new Vector2(x, -58f), c + new Vector2(x, 58f), sm.BorderStruct);
		for (int y = -48; y <= 48; y += 16)
		{
			if (y is not (-16 or 16))
			{
				DrawLine(c + new Vector2(-76f, y), c + new Vector2(76f, y), sm.BorderStruct);
				continue;
			}
			for (int sign = -1; sign <= 1; sign += 2)
			{
				var outer = c + new Vector2(sign * 76f, y);
				var elbow = c + new Vector2(sign * 62f, y);
				var shift = c + new Vector2(sign * 60f, y + 2f);
				DrawLine(outer, elbow, sm.BorderStruct);
				DrawLine(elbow, shift, sm.SignalCyan);
				DrawLine(shift, c + new Vector2(sign * 42f, y + 2f), sm.BorderStruct);
			}
		}
	}

	private void DrawClamp(Vector2 position, bool right, StyleManager sm)
	{
		var basePlate = new Rect2(position, new Vector2(90f, 68f));
		sm.DrawChamferPanel(this, basePlate, 10f, sm.SurfaceKeycap, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		var well = new Rect2(position + new Vector2(right ? 32f : 10f, 12f), new Vector2(48f, 44f));
		sm.DrawRecessedWell(this, well);
		var copperShade = new Color("7A3F2A");
		var copperFace = new Color("B4602F");
		var copperEdge = new Color("E08B4E");
		for (int i = 0; i < 4; i++)
		{
			var winding = new Rect2(well.Position + new Vector2(6f + i * 10f, 7f), new Vector2(7f, 29f));
			DrawRect(winding, copperShade);
			DrawRect(new Rect2(winding.Position, new Vector2(5f, 24f)), copperFace);
			DrawRect(new Rect2(winding.Position, new Vector2(2f, 24f)), copperEdge);
		}
		DrawRect(new Rect2(position + new Vector2(right ? 18f : 66f, 14f), new Vector2(6f, 2f)), sm.SignalAmber);
	}

	private void DrawJaw(Vector2 c, float sign, StyleManager sm)
	{
		Vector2 Point(float x, float y) => c + new Vector2(x, y * sign);
		var pivot = new Rect2(Point(-22f, 86f) - new Vector2(0f, 14f), new Vector2(44f, 28f));
		sm.DrawChamferPanel(this, pivot, 5f, sm.SurfaceKeycap, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		DrawColoredPolygon(new[] { Point(-25f, 74f), Point(25f, 74f), Point(25f, 56f), Point(14f, 45f), Point(-14f, 45f), Point(-25f, 56f) }, sm.BorderStruct);
		DrawLine(Point(-20f, 72f), Point(-20f, 58f), sm.InkMuted, 2f);
		DrawLine(Point(-14f, 46f), Point(14f, 46f), sm.BevelLight, 2f);
	}
}
