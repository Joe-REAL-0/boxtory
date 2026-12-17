#nullable enable
using System.Collections.Generic;
using Godot;

internal sealed partial class BoxRouteEdge : Control
{
	private const float HitSlop = 4;
	private const float CrossingGap = 5;
	[Export] public Color RouteColor { get; set; }
	private readonly Vector2[] _points = new Vector2[6];
	private int _pointCount;
	private bool _hovered;
	private bool _active;
	private readonly List<(int Segment, float Y)> _crossings = new();
	internal Control From { get; private set; } = null!;
	internal Control To { get; private set; } = null!;
	internal System.ReadOnlySpan<Vector2> Points => new(_points, 0, _pointCount);
	internal float FromDock { get; set; }
	internal float ToDock { get; set; }
	internal bool Active { set { _active = value; QueueRedraw(); } }
	internal void Bind(Control from, Control to)
	{
		From = from;
		To = to;
		MouseEntered += () => { _hovered = true; QueueRedraw(); };
		MouseExited += () => { _hovered = false; QueueRedraw(); };
	}
	internal void Relayout(Vector2 size, float fromLaneX, float toLaneX, float? bypassY)
	{
		Size = size;
		_crossings.Clear();
		_pointCount = 0;
		AddPoint(new(From.Position.X + From.Size.X, FromDock));
		AddPoint(new(fromLaneX, FromDock));
		if (bypassY is float y)
		{
			AddPoint(new(fromLaneX, y));
			AddPoint(new(toLaneX, y));
			AddPoint(new(toLaneX, ToDock));
		}
		else AddPoint(new(fromLaneX, ToDock));
		AddPoint(new(To.Position.X, ToDock));
		QueueRedraw();
	}
	private void AddPoint(Vector2 point)
	{
		if (_pointCount > 0 && _points[_pointCount - 1] == point) return;
		if (_pointCount >= 2)
		{
			var a = _points[_pointCount - 2];
			var b = _points[_pointCount - 1];
			if ((a.Y == b.Y && b.Y == point.Y) || (a.X == b.X && b.X == point.X))
			{
				if (a == point) _pointCount--;
				else _points[_pointCount - 1] = point;
				return;
			}
		}
		_points[_pointCount++] = point;
	}
	internal void SeparateCrossings(List<BoxRouteEdge> edges)
	{
		_crossings.Clear();
		for (int segment = 1; segment < _pointCount; segment++)
		{
			var start = _points[segment - 1]; var end = _points[segment];
			if (start.X != end.X) continue;
			float low = Mathf.Min(start.Y, end.Y), high = Mathf.Max(start.Y, end.Y);
			foreach (var other in edges)
			{
				if (other == this) continue;
				for (int i = 1; i < other._pointCount; i++)
				{
					var a = other._points[i - 1]; var b = other._points[i];
					if (a.Y != b.Y || a.Y <= low || a.Y >= high || start.X <= a.X || start.X >= b.X) continue;
					_crossings.Add((segment, a.Y));
				}
			}
		}
		_crossings.Sort();
		QueueRedraw();
	}
	public override bool _HasPoint(Vector2 point)
	{
		for (int i = 1; i < _pointCount; i++)
		{
			var a = _points[i - 1]; var b = _points[i];
			if (!new Rect2(a.Min(b), (a - b).Abs()).Grow(HitSlop).HasPoint(point)) continue;
			bool inGap = false;
			foreach (var (segment, y) in _crossings)
			{
				if (segment < i) continue;
				if (segment > i || y >= point.Y + CrossingGap) break;
				if (y > point.Y - CrossingGap) { inGap = true; break; }
			}
			if (!inGap) return true;
		}
		return false;
	}
	public override void _Draw()
	{
		if (_pointCount == 0) return;
		float width = _hovered || _active ? 4 : 2;
		var color = _hovered || _active ? RouteColor.Lightened(0.35f) : RouteColor;
		int crossingIndex = 0;
		for (int i = 1; i < _pointCount; i++)
		{
			var a = _points[i - 1]; var b = _points[i];
			if (crossingIndex == _crossings.Count || _crossings[crossingIndex].Segment != i)
			{
				DrawLine(a, b, color, width);
				continue;
			}
			// Break the vertical stroke so crossing routes do not appear joined.
			float x = a.X, cursor = Mathf.Min(a.Y, b.Y), endY = Mathf.Max(a.Y, b.Y);
			do
			{
				float y = _crossings[crossingIndex++].Y;
				if (y - CrossingGap > cursor) DrawLine(new(x, cursor), new(x, y - CrossingGap), color, width);
				cursor = Mathf.Max(cursor, y + CrossingGap);
			}
			while (crossingIndex < _crossings.Count && _crossings[crossingIndex].Segment == i);
			if (cursor < endY) DrawLine(new(x, cursor), new(x, endY), color, width);
		}
		var end = _points[_pointCount - 1];
		var start = _points[0];
		DrawRect(new Rect2(start - new Vector2(1, 2), new Vector2(4, 4)), color);
		DrawLine(end + new Vector2(-5, -4), end, color, width);
		DrawLine(end + new Vector2(-5, 4), end, color, width);
	}
}
