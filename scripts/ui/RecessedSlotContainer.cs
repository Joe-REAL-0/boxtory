#nullable enable
using Godot;

/// <summary>Recessed well container for numeric readouts, directional tags, and badges.</summary>
[Tool]
internal sealed partial class RecessedSlotContainer : PanelContainer
{
	private Color? _alertBorder;
	public Color? AlertBorder
	{
		get => _alertBorder;
		set { _alertBorder = value; QueueRedraw(); }
	}

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		StyleManager.Instance.DrawRecessedWell(this, rect, borderOverride: _alertBorder);
		if (_alertBorder is Color alert)
			DrawRect(rect, alert, false, 1f);
	}
}
