using System;
using Godot;

/// <summary>Map-space camera shared by the two boards and the research chart. Bounds constrain the center, not the viewport edges.</summary>
internal sealed class WorkspaceCamera(float minZoom = 1f, float maxZoom = 3f)
{
	private const float PanSpeed = 440f;
	private const float FollowRate = 12f;
	private Vector2 _anchor;
	internal Vector2 Center { get; private set; }
	internal float Zoom { get; private set; } = 1f;

	internal void Reset(Vector2 center, float zoom)
	{
		Zoom = Mathf.Clamp(zoom, minZoom, maxZoom);
		MoveTo(center);
	}

	internal void MoveTo(Vector2 center) => Center = _anchor = center;
	internal void AimAt(Vector2 target) => _anchor = target;

	internal bool Pan(double delta, bool allowKeys, Rect2 bounds)
	{
		var direction = allowKeys ? new Vector2(
			(Input.IsPhysicalKeyPressed(Key.D) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.A) ? 1 : 0),
			(Input.IsPhysicalKeyPressed(Key.S) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.W) ? 1 : 0)) : Vector2.Zero;
		var start = _anchor;
		var velocity = direction.Normalized() * (PanSpeed / Zoom);
		_anchor = (start + velocity * (float)delta).Clamp(bounds.Position, bounds.End);
		if (Center == _anchor && start == _anchor) return false;
		double decay = Math.Exp(-FollowRate * delta);
		var next = new Vector2(Follow(Center.X, start.X, _anchor.X, velocity.X, delta, decay),
			Follow(Center.Y, start.Y, _anchor.Y, velocity.Y, delta, decay));
		Center = start == _anchor && next.DistanceSquaredTo(_anchor) < 0.0001f ? _anchor : next;
		return true;
	}

	private static float Follow(float camera, float start, float end, float velocity, double delta, double decay)
	{
		// Integrate exponential follow along the anchor's path, including time spent stopped at an edge.
		double movingTime = velocity == 0 ? 0 : Math.Clamp(((double)end - start) / velocity, 0, delta);
		double restDecay = movingTime > 0 ? Math.Exp(-FollowRate * (delta - movingTime)) : decay;
		return (float)(end + (camera - start) * decay - velocity / FollowRate * (restDecay - decay));
	}

	internal static bool TryGetZoomPointer(InputEvent input, out Vector2 pointer)
	{
		switch (input)
		{
			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
				pointer = wheel.Position;
				return true;
			case InputEventGesture gesture:
				pointer = gesture.Position;
				return true;
			default:
				pointer = default;
				return false;
		}
	}

	internal bool ZoomAt(InputEvent input, Vector2 pointerOffset, Rect2 bounds)
	{
		// macOS reports precise two-finger scrolling as pan, and pinch as magnify.
		float next = input switch
		{
			InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel =>
				Zoom + (wheel.Factor > 0 ? wheel.Factor : 1f) * (wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1),
			InputEventPanGesture pan when pan.Delta.Y != 0 => Zoom * Mathf.Pow(1.2f, -pan.Delta.Y),
			InputEventMagnifyGesture pinch when pinch.Factor > 0 => Zoom * pinch.Factor,
			_ => Zoom
		};
		next = Mathf.Clamp(next, minZoom, maxZoom);
		if (Mathf.IsEqualApprox(next, Zoom)) return false;
		var center = (Center + pointerOffset * (1f / Zoom - 1f / next)).Clamp(bounds.Position, bounds.End);
		_anchor = (_anchor + center - Center).Clamp(bounds.Position, bounds.End);
		Center = center;
		Zoom = next;
		return true;
	}

	internal void ApplyTo(Camera2D camera)
	{
		camera.Position = Center;
		if (camera.Zoom.X != Zoom) camera.Zoom = Vector2.One * Zoom;
		camera.ForceUpdateScroll();
	}
}
