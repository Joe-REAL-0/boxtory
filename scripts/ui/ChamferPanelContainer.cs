#nullable enable
using Godot;

/// <summary>
/// Auto-hugging flat rectangular panel (Station Console). Name kept for scene compatibility;
/// Cut/AllCorners are ignored (HUD panels are square, 0 chamfer).
/// </summary>
[Tool]
internal sealed partial class ChamferPanelContainer : PanelContainer
{
	[Export] public float Cut { get; set; } = 8f;
	[Export] public bool AllCorners { get; set; }
	/// <summary>Left 3px status spine color; fills the panel body height.</summary>
	[Export] public Color SpineColor { get; set; } = Colors.Transparent;
	public Color? AccentSpine { get => SpineColor.A > 0 ? SpineColor : null; set => SpineColor = value ?? Colors.Transparent; }
	internal bool BlackOutline { get; set; }
	internal Color? HighlightBorder { get; set; }
	internal Color? BorderColor { get; set; }

	public override void _Ready()
	{
		AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
	}

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, Size);
		if (rect.Size.X <= 2 || rect.Size.Y <= 2) return;

		// Panel body: solid fill, 1px outer OutlineHard for floating panels, 1px inner BorderStruct.
		style.DrawFlatPanel(this, rect, style.SurfacePanelSolid,
			BorderColor ?? style.BorderStruct,
			BlackOutline ? style.OutlineHard : null);

		if (HighlightBorder is Color highlight && Size.X > 4 && Size.Y > 4)
			DrawRect(rect.Grow(-1.5f), highlight, false, 2f);

		if (AccentSpine is Color spine)
			DrawRect(new Rect2(1f, 1f, 3f, Mathf.Max(3f, Size.Y - 2f)), spine);
	}
}
