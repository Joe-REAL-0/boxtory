#nullable enable
using Godot;

/// <summary>Crisp pixel status LED indicator in the Inspector header.</summary>
[Tool]
internal sealed partial class StatusDotControl : Control
{
	private Color _statusColor = StyleManager.Instance.InkMuted;
	[Export] public Color StatusColor
	{
		get => _statusColor;
		set { if (_statusColor != value) { _statusColor = value; QueueRedraw(); } }
	}

	public StatusDotControl()
	{
		CustomMinimumSize = new Vector2(12, 22);
		MouseFilter = MouseFilterEnum.Ignore;
	}

	public override void _Draw()
	{
		var box = new Rect2(2f, (Size.Y - 8f) * 0.5f, 8f, 8f);
		DrawRect(box, StyleManager.Instance.OutlineHard);
		DrawRect(box.Grow(-1f), _statusColor);
	}
}
