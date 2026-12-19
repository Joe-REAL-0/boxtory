#nullable enable
using System.Collections.Generic;
using Godot;

/// <summary>
/// Auto-hugging container that renders a chamfered blueprint panel with structural border and optional highlight.
/// </summary>
[Tool]
internal sealed partial class ChamferPanelContainer : PanelContainer
{
	[Export] public float Cut { get; set; } = 8f;
	[Export] public bool AllCorners { get; set; }
	[Export] public Color SpineColor { get; set; } = Colors.Transparent;
	public Color? AccentSpine { get => SpineColor.A > 0 ? SpineColor : null; set => SpineColor = value ?? Colors.Transparent; }
	internal bool BlackOutline { get; set; }
	internal Color? HighlightBorder { get; set; }
	internal Color? BorderColor { get; set; }
	internal Color? GradientBorder { get; set; }
	private Vector2[]? _gradientPoints;
	private Color[]? _gradientColors;
	private Vector2 _gradientSize;
	private float _gradientCut;
	private bool _gradientAllCorners;
	private Color _gradientColor;

	public override void _Ready()
	{
		AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		StyleManager.Instance.DrawChamferPanel(
			this,
			rect,
			Cut,
			StyleManager.Instance.SurfacePanel,
			BorderColor ?? (BlackOutline ? Colors.Black : StyleManager.Instance.BorderStruct),
			topBevel: BlackOutline || GradientBorder.HasValue ? null : new Color(StyleManager.Instance.BevelLight, 0.45f),
			bottomShadow: BlackOutline ? Colors.Black : StyleManager.Instance.BevelDark,
			allCorners: AllCorners,
			outline: BlackOutline ? Colors.Black : null,
			highlightBorder: GradientBorder.HasValue
				? HighlightBorder ?? BorderColor ?? (BlackOutline ? Colors.Black : StyleManager.Instance.BorderStruct)
				: HighlightBorder);
		if (GradientBorder is Color gradient && Size.X > 6 && Size.Y > 6) DrawGradientBorder(gradient);

		if (AccentSpine is Color spine)
		{
			float topPad = Cut + 2f;
			float bottomPad = (AllCorners ? Cut : 0f) + 4f;
			float spineHeight = Mathf.Max(6f, Size.Y - topPad - bottomPad);
			DrawRect(new Rect2(2f, topPad, 3f, spineHeight), spine);
		}
	}

	private void DrawGradientBorder(Color color)
	{
		bool geometryChanged = _gradientPoints == null || _gradientSize != Size || _gradientCut != Cut || _gradientAllCorners != AllCorners;
		if (geometryChanged)
		{
			_gradientSize = Size;
			_gradientCut = Cut;
			_gradientAllCorners = AllCorners;
			var points = StyleManager.Instance.BuildChamferPolygon(new Rect2(Vector2.Zero, Size).Grow(-0.5f),
				Cut, AllCorners ? Cut : 0f, Cut, AllCorners ? Cut : 0f);
			float left = Mathf.Round(0.5f), right = Mathf.Round(Size.X - 0.5f);
			float fadeStart = Mathf.Lerp(left, right, 0.4f);
			var path = new List<Vector2>(points.Length + 3);
			for (int i = 0; i < points.Length; i++)
			{
				Vector2 from = points[i], to = points[(i + 1) % points.Length];
				path.Add(from);
				if ((from.X < fadeStart && to.X > fadeStart) || (from.X > fadeStart && to.X < fadeStart))
					path.Add(from.Lerp(to, (fadeStart - from.X) / (to.X - from.X)));
			}
			path.Add(points[0]);
			_gradientPoints = path.ToArray();
			_gradientColors = new Color[_gradientPoints.Length];
		}
		if (geometryChanged || _gradientColor != color)
		{
			_gradientColor = color;
			float left = Mathf.Round(0.5f), right = Mathf.Round(Size.X - 0.5f);
			for (int i = 0; i < _gradientPoints!.Length; i++)
			{
				float x = Mathf.Clamp((_gradientPoints[i].X - left) / (right - left), 0f, 1f);
				float alpha = Mathf.Clamp((x - 0.4f) / 0.6f, 0f, 1f);
				_gradientColors![i] = new Color(color, color.A * alpha);
			}
		}
		DrawPolylineColors(_gradientPoints!, _gradientColors!, 2f, false);
	}
}
