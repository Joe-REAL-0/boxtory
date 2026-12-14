#nullable enable
using System;

/// <summary>Stable art IDs, ordered left to right and then top to bottom.</summary>
public readonly record struct BlueprintMosaic(string? TopLeft, string? TopRight, string? BottomLeft, string? BottomRight)
{
	internal string? At(int quadrant) => quadrant switch
	{
		0 => TopLeft, 1 => TopRight, 2 => BottomLeft, 3 => BottomRight,
		_ => throw new ArgumentOutOfRangeException(nameof(quadrant))
	};

	internal BlueprintMosaic With(int quadrant, string? id) => quadrant switch
	{
		0 => this with { TopLeft = id }, 1 => this with { TopRight = id },
		2 => this with { BottomLeft = id }, 3 => this with { BottomRight = id },
		_ => throw new ArgumentOutOfRangeException(nameof(quadrant))
	};
}
