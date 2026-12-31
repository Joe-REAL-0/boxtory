#nullable enable
using Godot;

/// <summary>
/// Centralized Tactile Blueprint design tokens, typography, chamfered geometry primitives,
/// tactile keycap/well rendering, hazard hatching, and native-free control styling.
/// </summary>
public sealed class StyleManager
{
	// Drawing primitives and fonts do not depend on a running game or on autoload order.
	public static StyleManager Instance { get; } = new();
	private StyleManager() { }

	// 3.1 Blueprint Surfaces
	public Color BgCanvas { get; } = new("0B1016");
	public Color BoardTileA { get; } = new("141D26");
	public Color BoardTileB { get; } = new("17212B");
	public Color BoardGridLine { get; } = new("22303F");
	// Station deck plating for owned plots stays light against the starfield backdrop.
	public Color PlotTileA { get; } = new("CFD9E2");
	public Color PlotTileB { get; } = new("C7D2DC");
	public Color PlotGridLine { get; } = new("9CAEC0");
	public Color CorridorDeck { get; } = new("F7F8FA");
	public Color CorridorDeckHighlight { get; } = new("FFFFFF");
	public Color CorridorDeckShadow { get; } = new("DCE2E8");
	public Color CorridorFlange { get; } = new("73889C");
	public Color CorridorFlangeSeam { get; } = new("4B5C6D");
	public Color SurfacePanel { get; } = new(0x11 / 255f, 0x18 / 255f, 0x21 / 255f, 0.96f);
	public Color SurfacePanelSolid { get; } = new("111821");
	public Color SurfaceRecessed { get; } = new("0A0F15");
	public Color SurfaceKeycap { get; } = new("1A2430");
	public Color SurfaceHover { get; } = new("233142");
	public Color SurfaceActive { get; } = new("162B30");

	// 3.2 Bevel & Structural Lines
	public Color OutlineHard { get; } = new("06090D");
	public Color BorderStruct { get; } = new("2B3B4E");
	public Color BevelLight { get; } = new("394E66");
	public Color BevelDark { get; } = new("080C11");

	// 3.3 Signal Accents & Ink
	public Color ToggleBlue { get; } = new("499DFF");
	public Color SignalCyan { get; } = new("3CE2C0");
	public Color SignalCyanBacking { get; } = new("123532");
	public Color SignalAmber { get; } = new("F5B942");
	public Color SignalAmberBacking { get; } = new("382B12");
	public Color SignalCoral { get; } = new("FF5D52");
	public Color SignalCoralBacking { get; } = new("3A171A");
	private static readonly Color ProductionGreen = new("63DC71");
	private static readonly Color ProductionOrange = new("F59440");
	internal Color ProductionLightColor(bool poweredOn, bool producing) =>
		!poweredOn ? SignalCoral : producing ? ProductionGreen : ProductionOrange;

	public Color InkPrimary { get; } = new("ECF2F8");
	public Color InkSecondary { get; } = new("8FA3B8");
	public Color InkMuted { get; } = new("52657A");
	public Color BorderStrong { get; } = new("52657A");

	// 5. Typography Sizes
	public int SizeDataHero => 20;
	public int SizeTitlePanel => 15;
	public int SizeLabelControl => 13;
	public int SizeBodyMeta => 12;
	public int SizeMicroTag => 11;

	private Font? _uiFont, _uiBoldFont, _monoFont, _monoBoldFont;
	public Font UiFont => _uiFont ??= GD.Load<Font>("res://assets/ui/ui_font.tres");
	public Font UiBoldFont => _uiBoldFont ??= GD.Load<Font>("res://assets/ui/ui_bold_font.tres");
	public Font MonoFont => _monoFont ??= GD.Load<Font>("res://assets/ui/mono_font.tres");
	public Font MonoBoldFont => _monoBoldFont ??= GD.Load<Font>("res://assets/ui/mono_bold_font.tres");

	/// <summary>Builds polygon vertices for a chamfered rectangle with individual 45-degree corner cuts.</summary>
	public Vector2[] BuildChamferPolygon(Rect2 rect, float topLeft, float topRight, float bottomRight, float bottomLeft)
	{
		float x0 = Mathf.Round(rect.Position.X);
		float y0 = Mathf.Round(rect.Position.Y);
		float x1 = Mathf.Round(rect.End.X);
		float y1 = Mathf.Round(rect.End.Y);
		float maxCut = Mathf.Max(0f, Mathf.Min(x1 - x0, y1 - y0) * 0.5f);

		float tl = Mathf.Clamp(topLeft, 0f, maxCut);
		float tr = Mathf.Clamp(topRight, 0f, maxCut);
		float br = Mathf.Clamp(bottomRight, 0f, maxCut);
		float bl = Mathf.Clamp(bottomLeft, 0f, maxCut);

		var pts = new System.Collections.Generic.List<Vector2>(8);
		if (tl > 0f) { pts.Add(new Vector2(x0, y0 + tl)); pts.Add(new Vector2(x0 + tl, y0)); }
		else pts.Add(new Vector2(x0, y0));

		if (tr > 0f) { pts.Add(new Vector2(x1 - tr, y0)); pts.Add(new Vector2(x1, y0 + tr)); }
		else pts.Add(new Vector2(x1, y0));

		if (br > 0f) { pts.Add(new Vector2(x1, y1 - br)); pts.Add(new Vector2(x1 - br, y1)); }
		else pts.Add(new Vector2(x1, y1));

		if (bl > 0f) { pts.Add(new Vector2(x0 + bl, y1)); pts.Add(new Vector2(x0, y1 - bl)); }
		else pts.Add(new Vector2(x0, y1));

		return pts.ToArray();
	}

	/// <summary>
	/// Draws a chamfered blueprint panel with hard outer outline, inner structural border,
	/// optional top bevel highlight, bottom physical thickness shadow, and corner crosshair ticks.
	/// </summary>
	public void DrawChamferPanel(
		CanvasItem canvas,
		Rect2 rect,
		float cut,
		Color fill,
		Color border,
		Color? topBevel = null,
		Color? bottomShadow = null,
		bool allCorners = false,
		Color? outline = null,
		Color? highlightBorder = null)
	{
		if (rect.Size.X <= 2 || rect.Size.Y <= 2) return;

		float tl = cut;
		float tr = allCorners ? cut : 0f;
		float br = cut;
		float bl = allCorners ? cut : 0f;

		// Outer 2px hard black silhouette + drop thickness
		var outerRect = rect.Grow(1f);
		var outerPoly = BuildChamferPolygon(outerRect, tl > 0 ? tl + 1 : 0, tr > 0 ? tr + 1 : 0, br > 0 ? br + 1 : 0, bl > 0 ? bl + 1 : 0);
		canvas.DrawColoredPolygon(outerPoly, outline ?? OutlineHard);

		if (bottomShadow.HasValue)
		{
			var shadowPoly = BuildChamferPolygon(new Rect2(rect.Position + new Vector2(0, 2), rect.Size), tl, tr, br, bl);
			canvas.DrawColoredPolygon(shadowPoly, bottomShadow.Value);
		}

		// Main panel body
		var bodyPoly = BuildChamferPolygon(rect, tl, tr, br, bl);
		canvas.DrawColoredPolygon(bodyPoly, fill);

		// Top bevel highlight strip inside top edge
		if (topBevel.HasValue)
		{
			float xStart = rect.Position.X + tl + 1f;
			float xEnd = rect.End.X - tr - 1f;
			if (xEnd > xStart)
				canvas.DrawRect(new Rect2(xStart, rect.Position.Y + 1f, xEnd - xStart, 2f), topBevel.Value);
		}

		// Crisp 1px structural polyline border
		var inset = rect.Grow(-0.5f);
		var strokePts = BuildChamferPolygon(inset, tl, tr, br, bl);
		var closed = new Vector2[strokePts.Length + 1];
		strokePts.CopyTo(closed, 0);
		closed[^1] = strokePts[0];
		canvas.DrawPolyline(closed, border, 1f, false);
		if (highlightBorder.HasValue) canvas.DrawPolyline(closed, highlightBorder.Value, 2f, false);
	}

	public enum ButtonState { Normal, Hover, Pressed, Selected, Disabled }

	/// <summary>Flat rectangular panel: solid fill + 1px structural border, optional 1px outer outline.</summary>
	public void DrawFlatPanel(CanvasItem canvas, Rect2 rect, Color fill, Color border, Color? outerOutline = null)
	{
		if (rect.Size.X <= 2 || rect.Size.Y <= 2) return;
		canvas.DrawRect(rect, outerOutline ?? fill);
		var body = outerOutline.HasValue ? rect.Grow(-1f) : rect;
		canvas.DrawRect(body, fill);
		canvas.DrawRect(body.Grow(-0.5f), border, false, 1f);
	}

	/// <summary>
	/// Station Console outlined button (Section 5.1). Returns the text color for the state.
	/// No displacement, no bevel, no chamfer.
	/// </summary>
	public Color DrawOutlinedButton(
		CanvasItem canvas,
		Rect2 rect,
		ButtonState state,
		bool primary = false,
		bool danger = false,
		bool secondary = false)
	{
		Color fill, border, text;
		if (danger)
		{
			fill = state == ButtonState.Pressed ? SignalCoral : state == ButtonState.Hover ? SignalCoralBacking : SurfacePanelSolid;
			border = SignalCoral;
			text = state == ButtonState.Pressed ? OutlineHard : SignalCoral;
			if (state == ButtonState.Disabled) { fill = SurfacePanelSolid; border = BorderStruct; text = InkMuted; }
		}
		else if (primary)
		{
			fill = state == ButtonState.Hover ? SignalCyan.Lightened(0.08f) : SignalCyan;
			border = state == ButtonState.Hover ? InkPrimary : SignalCyan;
			text = OutlineHard;
			if (state == ButtonState.Disabled) { fill = SurfacePanelSolid; border = BorderStruct; text = InkMuted; }
		}
		else if (secondary)
		{
			fill = state == ButtonState.Hover ? SurfaceHover : Colors.Transparent;
			border = state == ButtonState.Pressed ? SignalCyan : BorderStrong;
			text = state == ButtonState.Pressed ? SignalCyan : state == ButtonState.Hover ? InkPrimary : InkSecondary;
			if (state == ButtonState.Disabled) { fill = Colors.Transparent; border = BorderStruct; text = InkMuted; }
		}
		else
		{
			switch (state)
			{
				case ButtonState.Hover:
					fill = SurfaceHover; border = BorderStrong; text = InkPrimary; break;
				case ButtonState.Pressed:
					fill = SignalCyan; border = SignalCyan; text = OutlineHard; break;
				case ButtonState.Selected:
					fill = SurfaceActive; border = SignalCyan; text = SignalCyan; break;
				case ButtonState.Disabled:
					fill = SurfacePanelSolid; border = BorderStruct; text = InkMuted; break;
				default:
					fill = SurfaceKeycap; border = BorderStruct; text = InkPrimary; break;
			}
		}

		if (fill.A > 0)
		{
			canvas.DrawRect(rect, fill);
			canvas.DrawRect(rect.Grow(-0.5f), border, false, 1f);
		}
		else
		{
			canvas.DrawRect(rect.Grow(-0.5f), border, false, 1f);
		}
		return text;
	}

	/// <summary>
	/// Station Console flat control surface (no keycap bevel, no chamfer, no press sink).
	/// </summary>
	public void DrawKeycap(
		CanvasItem canvas,
		Rect2 rect,
		Color fill,
		Color border,
		bool pressed = false)
	{
		if (rect.Size.X <= 2 || rect.Size.Y <= 2) return;
		canvas.DrawRect(rect, fill);
		if (pressed) canvas.DrawRect(rect.Grow(-1f), SignalCyan, false, 2f);
		canvas.DrawRect(rect.Grow(-0.5f), border, false, 1f);
	}

	/// <summary>
	/// Recessed well (icon box, inventory slot, numeric readout): darker solid fill + 1px structural border, no inner shadow.
	/// </summary>
	public void DrawRecessedWell(CanvasItem canvas, Rect2 rect, Color? fillOverride = null, Color? borderOverride = null)
	{
		if (rect.Size.X <= 2 || rect.Size.Y <= 2) return;
		canvas.DrawRect(rect, fillOverride ?? SurfaceRecessed);
		canvas.DrawRect(rect.Grow(-0.5f), borderOverride ?? BorderStruct, false, 1f);
	}

	/// <summary>Flat scrollbar: SurfaceRecessed track, BorderStrong square grabber; hover and press use InkSecondary.</summary>
	public void StyleScrollContainer(ScrollContainer scroll)
	{
		foreach (var bar in new ScrollBar[] { scroll.GetVScrollBar(), scroll.GetHScrollBar() })
		{
			bar.AddThemeStyleboxOverride("scroll", MakeScrollBarBox(SurfaceRecessed));
			bar.AddThemeStyleboxOverride("scroll_focus", MakeScrollBarBox(SurfaceRecessed));
			bar.AddThemeStyleboxOverride("grabber", MakeScrollBarBox(BorderStrong));
			bar.AddThemeStyleboxOverride("grabber_highlight", MakeScrollBarBox(InkSecondary));
			bar.AddThemeStyleboxOverride("grabber_pressed", MakeScrollBarBox(InkSecondary));
		}
	}

	private static StyleBoxFlat MakeScrollBarBox(Color bg)
	{
		var box = new StyleBoxFlat { BgColor = bg, ContentMarginLeft = 3, ContentMarginRight = 3, ContentMarginTop = 3, ContentMarginBottom = 3 };
		box.SetCornerRadiusAll(0);
		return box;
	}

	/// <summary>
	/// Draws clipped 45-degree hazard hatching stripes (spacing 8px, line width 2px) inside a rectangle.
	/// Used exclusively for demolish mode, invalid placement, or insufficient funds.
	/// </summary>
	public void DrawHazardHatching(CanvasItem canvas, Rect2 rect, Color stripeColor, float spacing = 8f, float width = 2f)
	{
		if (rect.Size.X <= 1f || rect.Size.Y <= 1f) return;
		float w = rect.Size.X;
		float h = rect.Size.Y;
		for (float d = -h; d < w + h; d += spacing)
		{
			// Line segment x + y_local = d + h  or  y_local = x - d (45 deg up-right: x increases, y decreases)
			// Let's use clean 45-degree forward slash (/): x + y = k, where k runs from 0 to w + h
			float k = d + h;
			if (k < 0f || k > w + h) continue;

			float xA = Mathf.Max(0f, k - h);
			float yA = k - xA;
			float xB = Mathf.Min(w, k);
			float yB = k - xB;

			if ((xB - xA) * (xB - xA) + (yB - yA) * (yB - yA) > 1f)
			{
				canvas.DrawLine(
					rect.Position + new Vector2(xA, yA),
					rect.Position + new Vector2(xB, yB),
					stripeColor,
					width,
					false);
			}
		}
	}

	/// <summary>Draws four L-shaped corner brackets around a rectangle (world hover/selection or blueprint accents).</summary>
	public void DrawCornerBrackets(CanvasItem canvas, Rect2 rect, Color color, float armLength = 10f, float thickness = 2f)
	{
		float arm = Mathf.Min(armLength, Mathf.Min(rect.Size.X, rect.Size.Y) * 0.42f);
		float half = thickness * 0.5f;
		var tl = rect.Position + new Vector2(half, half);
		var tr = new Vector2(rect.End.X - half, rect.Position.Y + half);
		var bl = new Vector2(rect.Position.X + half, rect.End.Y - half);
		var br = rect.End - new Vector2(half, half);

		// Top-Left
		canvas.DrawLine(tl, tl + new Vector2(arm, 0), color, thickness, false);
		canvas.DrawLine(tl, tl + new Vector2(0, arm), color, thickness, false);
		// Top-Right
		canvas.DrawLine(tr, tr + new Vector2(-arm, 0), color, thickness, false);
		canvas.DrawLine(tr, tr + new Vector2(0, arm), color, thickness, false);
		// Bottom-Left
		canvas.DrawLine(bl, bl + new Vector2(arm, 0), color, thickness, false);
		canvas.DrawLine(bl, bl + new Vector2(0, -arm), color, thickness, false);
		// Bottom-Right
		canvas.DrawLine(br, br + new Vector2(-arm, 0), color, thickness, false);
		canvas.DrawLine(br, br + new Vector2(0, -arm), color, thickness, false);
	}

	/// <summary>Stops Godot's built-in Button text from drawing under a custom _Draw label.</summary>
	public void HideButtonText(Button button)
	{
		foreach (string name in new[] { "font_color", "font_hover_color", "font_pressed_color",
			"font_hover_pressed_color", "font_focus_color", "font_disabled_color", "font_outline_color" })
			button.AddThemeColorOverride(name, Colors.Transparent);
		button.AddThemeConstantOverride("outline_size", 0);
	}

	/// <summary>Applies typography token overrides to a Label.</summary>
	public Label ApplyLabelStyle(Label label, Font font, int fontSize, Color color)
	{
		label.AddThemeFontOverride("font", font);
		label.AddThemeFontSizeOverride("font_size", fontSize);
		label.AddThemeColorOverride("font_color", color);
		return label;
	}

	internal StyleBoxFlat MakeFlatBox(Color bg, Color border, int borderWidth, int padX, int padY)
	{
		var box = new StyleBoxFlat
		{
			BgColor = bg,
			BorderColor = border,
			ContentMarginLeft = padX,
			ContentMarginRight = padX,
			ContentMarginTop = padY,
			ContentMarginBottom = padY
		};
		box.SetBorderWidthAll(borderWidth);
		box.SetCornerRadiusAll(0);
		return box;
	}
}
