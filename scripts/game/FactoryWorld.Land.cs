#nullable enable
using System;
using System.Numerics;
using Godot;

public sealed partial class FactoryWorld
{
	internal const int PlotSize = 5;
	internal const int StartingFloorSize = 3;
	internal const int MaxCoreSize = 9;
	internal const int MapWidth = MaxCoreSize + 2 * (CorridorLength + 2 + 3 * PlotSize);
	internal const int MapHeight = MaxCoreSize + 2 * (CorridorLength + 2 + 2 * PlotSize);
	internal const int CorridorLength = 7;
	internal const int CorridorWidth = 3;
	// Each end cap is a 5x1 bulkhead: three live ports in the middle, one decorative cell on each side.
	internal const int CorridorInterfaceWidth = 5;
	internal const int ShortCorridorLength = 3;
	internal const int CorridorPortsPerEnd = 3;
	// Index is the save bit. Each outer plot opens from its parent, never from a sibling.
	private readonly record struct Plot(Vector2I Center, int Parent, string Name);
	private static readonly Plot[] Plots = CreatePlots();
	private static Plot[] CreatePlots()
	{
		var plots = new Plot[19];
		plots[0] = new(new(MapWidth / 2, MapHeight / 2), -1, "game.center");
		Add(1, 0, Vector2I.Left, "game.west", CorridorLength);
		Add(2, 0, Vector2I.Right, "game.east", CorridorLength);
		Add(4, 1, Vector2I.Left, "game.west");
		Add(7, 2, Vector2I.Right, "game.east");
		Add(11, 4, Vector2I.Left, "game.west");
		Add(12, 7, Vector2I.Right, "game.east");
		Add(9, 0, Vector2I.Up, "game.north", CorridorLength);
		Add(10, 0, Vector2I.Down, "game.south", CorridorLength);
		Add(13, 9, Vector2I.Up, "game.north");
		Add(14, 10, Vector2I.Down, "game.south");
		Add(3, 4, Vector2I.Up, "game.northwest", ShortCorridorLength);
		Add(5, 4, Vector2I.Down, "game.southwest", ShortCorridorLength);
		Add(6, 7, Vector2I.Up, "game.northeast", ShortCorridorLength);
		Add(8, 7, Vector2I.Down, "game.southeast", ShortCorridorLength);
		Add(15, 3, Vector2I.Up, "game.northwest");
		Add(16, 5, Vector2I.Down, "game.southwest");
		Add(17, 6, Vector2I.Up, "game.northeast");
		Add(18, 8, Vector2I.Down, "game.southeast");
		return plots;

		void Add(int id, int parent, Vector2I direction, string name, int length = 0)
		{
			int gap = length == 0 ? 0 : length + 2; // Both port caps are outside the deck.
			int distance = (PlotSide(parent) + PlotSize) / 2 + gap;
			plots[id] = new(plots[parent].Center + direction * distance, parent, name);
		}
	}

	internal readonly record struct Corridor(int PlotA, int PlotB, Vector2I Origin, Vector2I Size)
	{
		internal bool Horizontal => PlotCenter(PlotA).Y == PlotCenter(PlotB).Y;
		internal int Length => (Horizontal ? Size.X : Size.Y) - 2;
		internal Vector2I CapA => Origin + (Horizontal ? Vector2I.Down : Vector2I.Right);
		internal Vector2I CapB => CapA + (Horizontal ? Vector2I.Right : Vector2I.Down) * (Length + 1);
		internal Rect2I InterfaceA => Horizontal
			? new Rect2I(Origin, new Vector2I(1, CorridorInterfaceWidth))
			: new Rect2I(Origin, new Vector2I(CorridorInterfaceWidth, 1));
		internal Rect2I InterfaceB => Horizontal
			? new Rect2I(Origin + new Vector2I(Size.X - 1, 0), new Vector2I(1, CorridorInterfaceWidth))
			: new Rect2I(Origin + new Vector2I(0, Size.Y - 1), new Vector2I(CorridorInterfaceWidth, 1));
	}

	// Endpoints run left-to-right or top-to-bottom, including on the short branches.
	private static readonly Corridor[] Corridors =
	[
		Connect(1, 0), Connect(0, 2), Connect(9, 0), Connect(0, 10),
		Connect(3, 4), Connect(4, 5), Connect(6, 7), Connect(7, 8),
	];

	private static Corridor Connect(int a, int b)
	{
		var along = PlotCenter(a).Y == PlotCenter(b).Y ? Vector2I.Right : Vector2I.Down;
		var across = new Vector2I(along.Y, along.X);
		var start = PlotCenter(a) + along * (PlotSide(a) / 2 + 1);
		var end = PlotCenter(b) - along * (PlotSide(b) / 2);
		return new(a, b, start - across * (CorridorInterfaceWidth / 2), end - start + across * CorridorInterfaceWidth);
	}

	private uint? _purchasedPlots; // null for fixed-size worlds (e.g. blueprint workbenches).
	internal bool HasLandPlots => _purchasedPlots.HasValue;
	internal int PurchasedPlotCount => BitOperations.PopCount(_purchasedPlots.GetValueOrDefault() & ~1u);
	internal int AvailablePlotPurchases => HasLandPlots && ResearchManager.Instance.CoreSize == MaxCoreSize
		? Math.Max(0, ResearchManager.Instance.PlotPurchaseLimit - PurchasedPlotCount) : 0;
	internal Credits NextPlotPrice
	{
		get
		{
			int bought = PurchasedPlotCount;
			if (bought >= PlotCount - 1) return 0;
			Credits price = 5_600;
			for (int i = 0; i < bought; i++) price *= 8;
			return price;
		}
	}
	internal static int PlotCount => Plots.Length;
	internal static int PlotSide(int plot) => plot == 0 ? MaxCoreSize : PlotSize;
	internal static string PlotName(int plot) => Plots[plot].Name;
	internal static Vector2I PlotCenter(int plot) => Plots[plot].Center;
	internal static Vector2I PlotOrigin(int plot) => PlotCenter(plot) - Vector2I.One * (PlotSide(plot) / 2);
	internal static int PlotAt(Vector2I cell)
	{
		for (int plot = 0; plot < PlotCount; plot++)
		{
			var offset = cell - PlotOrigin(plot);
			int side = PlotSide(plot);
			if ((uint)offset.X < side && (uint)offset.Y < side) return plot;
		}
		return -1;
	}
	internal int OuterPlotAt(Vector2I cell) => HasLandPlots ? PlotAt(cell) : -1;
	internal bool OwnsPlot(int plot) => plot >= 0 && plot < PlotCount &&
		(plot == 0 || (_purchasedPlots.GetValueOrDefault() & (1u << plot)) != 0);
	internal bool CanPurchasePlot(int plot) => plot > 0 && plot < PlotCount &&
		!OwnsPlot(plot) && OwnsPlot(Plots[plot].Parent) && AvailablePlotPurchases > 0;

	internal bool TryPurchasePlot(int plot)
	{
		if (!CanPurchasePlot(plot)) return false;
		var price = NextPlotPrice;
		if (Money < price) return false;
		// Economy listeners must see both the new owner and the new balance.
		_purchasedPlots = _purchasedPlots!.Value | (1u << plot);
		EnsureCorridorDevices();
		return TrySpend(price);
	}

	internal static int CorridorCount => Corridors.Length;
	internal static Corridor CorridorAt(int index) => Corridors[index];

	internal int CorridorEndPlot(int index, int end) => end == 0 ? Corridors[index].PlotA : Corridors[index].PlotB;

	// A corridor only becomes a physical solid deck once both plots it links are unlocked.
	internal bool CorridorUnlocked(int index) =>
		OwnsPlot(CorridorEndPlot(index, 0)) && OwnsPlot(CorridorEndPlot(index, 1));

	// Pairs are determined by the map. Restore saved devices in place and fill missing caps on older maps.
	private void EnsureCorridorDevices()
	{
		if (!HasLandPlots) return;
		for (int i = 0; i < Corridors.Length; i++)
		{
			if (!CorridorUnlocked(i)) continue;
			var corridor = Corridors[i];
			var along = corridor.Horizontal ? Vector2I.Right : Vector2I.Down;
			var across = corridor.Horizontal ? Vector2I.Down : Vector2I.Right;
			for (int lane = 0; lane < CorridorPortsPerEnd; lane++)
			{
				var a = DeviceAt(corridor.CapA + across * lane, -along);
				var b = DeviceAt(corridor.CapB + across * lane, along);
				if (a.TransferPartner == null) a.BindTransferPartner(b);
			}
		}

		PlacedBuilding DeviceAt(Vector2I cell, Vector2I facing)
		{
			if (At(cell) is { } existing) return existing;
			var device = new PlacedBuilding(MachineManager.Instance.Create(BuildingKind.CorridorPort), cell, 0, false);
			for (int port = 0; port < device.OutputPorts.Count; port++)
				device.SetOutputEnabled(port, device.OutputPorts[port].Facing == facing);
			AddBuilding(device);
			return device;
		}
	}

	internal bool IsCorridorCell(Vector2I cell) => CorridorIndexAt(cell) >= 0;

	internal int CorridorIndexAt(Vector2I cell)
	{
		for (int i = 0; i < Corridors.Length; i++)
		{
			var c = Corridors[i];
			if ((uint)(cell.X - c.Origin.X) < c.Size.X && (uint)(cell.Y - c.Origin.Y) < c.Size.Y) return i;
		}
		return -1;
	}

	internal bool IsCorridorPort(Vector2I cell, out int corridor, out int end, out int lateral)
	{
		for (int i = 0; i < Corridors.Length; i++)
		{
			var c = Corridors[i];
			int aLateral = c.Horizontal ? cell.Y - c.CapA.Y : cell.X - c.CapA.X;
			int bLateral = c.Horizontal ? cell.Y - c.CapB.Y : cell.X - c.CapB.X;
			bool onA = c.Horizontal ? cell.X == c.CapA.X && (uint)aLateral < CorridorWidth
				: cell.Y == c.CapA.Y && (uint)aLateral < CorridorWidth;
			bool onB = c.Horizontal ? cell.X == c.CapB.X && (uint)bLateral < CorridorWidth
				: cell.Y == c.CapB.Y && (uint)bLateral < CorridorWidth;
			if (onA) { corridor = i; end = 0; lateral = aLateral; return true; }
			if (onB) { corridor = i; end = 1; lateral = bLateral; return true; }
		}
		corridor = end = lateral = -1;
		return false;
	}

	// Returns the matching exit port cell at the opposite end of the same corridor.
	internal bool TryCorridorPartner(Vector2I portCell, out Vector2I partner)
	{
		if (IsCorridorPort(portCell, out int corridor, out int end, out int lateral))
		{
			var c = Corridors[corridor];
			var target = end == 0 ? c.CapB : c.CapA;
			partner = c.Horizontal ? new Vector2I(target.X, target.Y + lateral)
				: new Vector2I(target.X + lateral, target.Y);
			return IsCorridorPort(partner, out int _, out int oppositeEnd, out int oppositeLateral) &&
				oppositeEnd != end && oppositeLateral == lateral;
		}
		partner = default;
		return false;
	}

	internal bool OwnsCell(Vector2I cell) => OwnsCell(cell, ResearchManager.Instance.CoreSize);

	private bool OwnsCell(Vector2I cell, int coreSize)
	{
		if ((uint)cell.X >= Width || (uint)cell.Y >= Height) return false;
		if (!HasLandPlots) return true;
		var offset = cell - PlotCenter(0);
		if (Math.Abs(offset.X) <= coreSize / 2 && Math.Abs(offset.Y) <= coreSize / 2) return true;
		if (_purchasedPlots == 0) return false;
		int plot = PlotAt(cell);
		return plot > 0 && OwnsPlot(plot);
	}

	internal bool OwnsFootprint(Vector2I cell, Vector2I size) => OwnsFootprint(cell, size, ResearchManager.Instance.CoreSize);

	internal bool OwnsFootprint(Vector2I cell, Vector2I size, int coreSize)
	{
		if (cell.X < 0 || cell.Y < 0 || cell.X > Width - size.X || cell.Y > Height - size.Y) return false;
		if (!HasLandPlots) return true;
		for (int y = cell.Y; y < cell.Y + size.Y; y++)
			for (int x = cell.X; x < cell.X + size.X; x++)
				if (!OwnsCell(new(x, y), coreSize)) return false;
		return true;
	}
}
