#nullable enable
using Godot;

/// <summary>
/// Auto-hugging Container that renders a primary 8px 45-degree chamfered blueprint panel
/// with hard outer outline, structural border, optional top highlight, and optional 3px left accent spine.
/// </summary>
[Tool]
internal sealed partial class ChamferPanelContainer : PanelContainer
{
	[Export] public float Cut { get; set; } = 8f;
	[Export] public bool AllCorners { get; set; }
	[Export] public Color SpineColor { get; set; } = Colors.Transparent;
	public Color? AccentSpine { get => SpineColor.A > 0 ? SpineColor : null; set => SpineColor = value ?? Colors.Transparent; }
	internal bool BlackOutline { get; set; }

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
			BlackOutline ? Colors.Black : StyleManager.Instance.BorderStruct,
			topBevel: BlackOutline ? null : new Color(StyleManager.Instance.BevelLight, 0.45f),
			bottomShadow: BlackOutline ? Colors.Black : StyleManager.Instance.BevelDark,
			allCorners: AllCorners,
			outline: BlackOutline ? Colors.Black : null);

		if (AccentSpine is Color spine)
		{
			float topPad = Cut + 2f;
			float bottomPad = (AllCorners ? Cut : 0f) + 4f;
			float spineHeight = Mathf.Max(6f, Size.Y - topPad - bottomPad);
			DrawRect(new Rect2(2f, topPad, 3f, spineHeight), spine);
		}
	}
}
