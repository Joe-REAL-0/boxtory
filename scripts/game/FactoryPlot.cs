#nullable enable
using Godot;

/// <summary>
/// Blueprint worktable framing around FactoryBoard: hard outer bezel, grid ticks,
/// corner calibration brackets, and A–E / 01–05 coordinate rulers.
/// </summary>
public partial class FactoryPlot : Node2D
{
	public int BoardWidth { get; private set; } = FactoryWorld.DefaultWidth;
	public int BoardHeight { get; private set; } = FactoryWorld.DefaultHeight;

	public void SetBoardSize(int width, int height)
	{
		if (BoardWidth == width && BoardHeight == height) return;
		BoardWidth = width;
		BoardHeight = height;
		QueueRedraw();
	}

	public override void _Draw()
	{
		const int cell = FactoryBoard.CellSize;
		int width = BoardWidth * cell;
		int height = BoardHeight * cell;
		var boardRect = new Rect2(0, 0, width, height);
		var frame = boardRect.Grow(6);

		// Hard outer shadow & recessed worktable bezel
		DrawRect(frame.Grow(2), StyleManager.Instance.OutlineHard);
		DrawRect(frame, StyleManager.Instance.SurfaceRecessed);
		DrawRect(frame, StyleManager.Instance.BorderStruct, false, 1f);
		DrawRect(boardRect.Grow(1), StyleManager.Instance.OutlineHard, false, 1f);

		// Corner calibration brackets on the outer blueprint frame
		StyleManager.Instance.DrawCornerBrackets(this, frame.Grow(1), StyleManager.Instance.SignalCyan, 12f, 2f);

		// Blueprint coordinate ticks & labels: Columns A..E (top), Rows 01..05 (left)
		var font = StyleManager.Instance.MonoBoldFont;
		int fontSize = StyleManager.Instance.SizeMicroTag;

		for (int col = 0; col < BoardWidth; col++)
		{
			float centerX = col * cell + cell * 0.5f;
			// Precision tick mark on top bezel
			DrawLine(new Vector2(centerX, frame.Position.Y - 4), new Vector2(centerX, frame.Position.Y), StyleManager.Instance.BoardGridLine, 1f);
			string colLabel = ((char)('A' + col)).ToString();
			DrawString(
				font,
				new Vector2(col * cell, frame.Position.Y - 10),
				colLabel,
				HorizontalAlignment.Center,
				cell,
				fontSize,
				StyleManager.Instance.InkMuted);
		}

		for (int row = 0; row < BoardHeight; row++)
		{
			float centerY = row * cell + cell * 0.5f;
			// Precision tick mark on left bezel
			DrawLine(new Vector2(frame.Position.X - 4, centerY), new Vector2(frame.Position.X, centerY), StyleManager.Instance.BoardGridLine, 1f);
			string rowLabel = (row + 1).ToString("00");
			DrawString(
				font,
				new Vector2(frame.Position.X - 28, centerY + 4),
				rowLabel,
				HorizontalAlignment.Right,
				20,
				fontSize,
				StyleManager.Instance.InkMuted);
		}
	}
}
