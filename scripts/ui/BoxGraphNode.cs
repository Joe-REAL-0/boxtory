using System.Collections.Generic;
using Godot;

internal sealed partial class BoxGraphNode : BaseButton
{
	private bool _active;
	internal List<BoxRouteEdge> Inputs { get; } = new();
	internal List<BoxRouteEdge> Outputs { get; } = new();
	internal int Column { get; set; }
	internal int Row { get; set; }
	internal string Category => GetNode<Label>("Category").Text;
	internal string Caption { get => GetNode<Label>("Caption").Text; set => GetNode<Label>("Caption").Text = value; }
	internal bool Active { get => _active; set { if (_active == value) return; _active = value; QueueRedraw(); } }

	public override void _Ready()
	{
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		FocusEntered += QueueRedraw;
		FocusExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		var rect = new Rect2(Vector2.Zero, Size);
		bool highlighted = Active || HasFocus() || IsHovered();
		style.DrawKeycap(this, rect.Grow(-1), Active ? style.SurfaceActive : IsHovered() ? style.SurfaceHover : style.SurfaceKeycap,
			highlighted ? style.SignalCyan : style.BorderStruct, style.BevelLight, style.BevelDark, topRightCut: 0f, pressed: IsPressed());
	}
}
