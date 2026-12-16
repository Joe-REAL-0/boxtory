using System;
using Godot;

internal sealed partial class ProcessTickBar : Control
{
	private const int BlockHeight = 6, Gap = 1, MinimumPitch = 4;
	private int _elapsed, _duration;
	// Packing can multiply a job into thousands of ticks; cap only the visual representation.
	private int DisplayTicks => Math.Min(_duration, 120);
	private int Columns => Math.Min(DisplayTicks, Math.Max(1, (int)(Size.X + Gap) / MinimumPitch));

	public override void _Ready() => Resized += Relayout;

	internal void SetProgress(int elapsed, int duration)
	{
		_elapsed = elapsed;
		if (_duration == duration) QueueRedraw();
		else
		{
			_duration = duration;
			Relayout();
		}
	}

	private void Relayout()
	{
		// Before the parent assigns a width, reserve a single row.
		int rows = DisplayTicks > 0 && Size.X > 0 ? 1 + (DisplayTicks - 1) / Columns : 1;
		CustomMinimumSize = new Vector2(0, rows * (float)(BlockHeight + Gap) - Gap);
		QueueRedraw();
	}

	public override void _Draw()
	{
		if (_duration == 0 || Size.X <= 0) return;
		int columns = Columns;
		float pitch = (Size.X + Gap) / columns;
		var style = StyleManager.Instance;
		for (int i = 0; i < DisplayTicks; i++)
		{
			int col = i % columns;
			float x = Mathf.Floor(col * pitch);
			float width = Mathf.Floor((col + 1) * pitch) - Gap - x;
			var block = new Rect2(x, i / columns * (float)(BlockHeight + Gap), width, BlockHeight);
			bool complete = (long)i * _duration < (long)_elapsed * DisplayTicks;
			DrawRect(block, complete ? style.SignalCyan : style.SurfaceRecessed);
			DrawRect(new Rect2(block.Position.X, block.End.Y - 1, width, 1), complete ? style.SignalCyanBacking : style.BorderStruct);
		}
	}
}
