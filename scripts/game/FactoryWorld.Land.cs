#nullable enable
using System;
using System.Numerics;
using Godot;

public sealed partial class FactoryWorld
{
	internal const int PlotSize = 5;
	internal const int StartingFloorSize = 3;
	internal const int MapSize = 3 * PlotSize;
	// The central floor grows within its plot. Each bit records one purchased outer plot.
	private static readonly Vector2I[] Ring = [new(1, 0), new(2, 0), new(2, 1), new(2, 2), new(1, 2), new(0, 2), new(0, 1), new(0, 0)];
	private static readonly int[] PlotByLocation = [7, 0, 1, 6, -1, 2, 5, 4, 3];
	internal static readonly string[] PlotNames = ["game.north", "game.northeast", "game.east", "game.southeast", "game.south", "game.southwest", "game.west", "game.northwest"];
	private static readonly long[] PlotPrices = [5_600, 44_800, 358_400, 2_867_200, 22_937_600, 183_500_800, 1_468_006_400, 11_744_051_200];
	private byte? _purchasedPlots; // null for fixed-size worlds (e.g. blueprint workbenches).
	internal bool HasLandPlots => _purchasedPlots.HasValue;
	internal int PurchasedPlotCount => BitOperations.PopCount((uint)_purchasedPlots.GetValueOrDefault());
	internal int AvailablePlotPurchases => HasLandPlots
		? Math.Max(0, ResearchManager.Instance.UnlockedLandPairs * ResearchManager.PlotPurchasesPerGrant - PurchasedPlotCount) : 0;
	internal Credits NextPlotPrice => PurchasedPlotCount < Ring.Length ? PlotPrices[PurchasedPlotCount] : 0;
	internal static Vector2I PlotOrigin(int plot) => Ring[plot] * PlotSize;
	internal int OuterPlotAt(Vector2I cell) => HasLandPlots && (uint)cell.X < MapSize && (uint)cell.Y < MapSize
		? PlotByLocation[cell.Y / PlotSize * 3 + cell.X / PlotSize] : -1;
	internal bool OwnsPlot(int plot) => (uint)plot < Ring.Length && (_purchasedPlots.GetValueOrDefault() & (1 << plot)) != 0;
	internal bool CanPurchasePlot(int plot) => HasLandPlots && (uint)plot < Ring.Length && !OwnsPlot(plot) &&
		AvailablePlotPurchases > 0;

	internal bool TryPurchasePlot(int plot)
	{
		if (!CanPurchasePlot(plot) || Money < NextPlotPrice) return false;
		var price = NextPlotPrice;
		// Economy listeners must see both the new owner and the new balance.
		_purchasedPlots = (byte)(_purchasedPlots!.Value | (1 << plot));
		return TrySpend(price);
	}

	internal bool OwnsCell(Vector2I cell) => OwnsCell(cell, ResearchManager.Instance.CentralPlotExpanded);

	private bool OwnsCell(Vector2I cell, bool expanded)
	{
		if ((uint)cell.X >= Width || (uint)cell.Y >= Height) return false;
		if (!HasLandPlots) return true;
		int plot = OuterPlotAt(cell);
		if (plot >= 0) return OwnsPlot(plot);
		const int start = (MapSize - StartingFloorSize) / 2;
		return expanded || (uint)(cell.X - start) < StartingFloorSize && (uint)(cell.Y - start) < StartingFloorSize;
	}

	private bool OwnsFootprint(Vector2I cell, Vector2I size) => OwnsFootprint(cell, size, ResearchManager.Instance.CentralPlotExpanded);

	internal bool OwnsFootprint(Vector2I cell, Vector2I size, bool expanded)
	{
		if (cell.X < 0 || cell.Y < 0 || cell.X > Width - size.X || cell.Y > Height - size.Y) return false;
		if (!HasLandPlots) return true;
		for (int y = cell.Y; y < cell.Y + size.Y; y++)
			for (int x = cell.X; x < cell.X + size.X; x++)
				if (!OwnsCell(new(x, y), expanded)) return false;
		return true;
	}
}
