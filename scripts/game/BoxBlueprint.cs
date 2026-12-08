#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// Maps fixed interior blueprint I/O ports (spaced every other cell on a (2n+1)x(2n+1) grid)
/// to the exterior n x n factory box perimeter ports.
/// </summary>
public static class BoxGeometry
{
	public static int InteriorSize(int level) => level * 2 + 1;
	public static int ExteriorSize(int level) => level;

	/// <summary>
	/// Returns all 4*n exterior perimeter ports in deterministic side order:
	/// Left (top-to-bottom), Up (left-to-right), Right (top-to-bottom), Down (left-to-right).
	/// Index matches InteriorPorts(n).
	/// </summary>
	public static BuildingPort[] ExteriorPorts(int n)
	{
		var ports = new BuildingPort[n * 4];
		int idx = 0;
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(0, i), Vector2I.Left);
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(i, 0), Vector2I.Up);
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(n - 1, i), Vector2I.Right);
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(i, n - 1), Vector2I.Down);
		return ports;
	}

	/// <summary>
	/// Returns all 4*n interior boundary port cells on a (2n+1)x(2n+1) blueprint grid.
	/// On each side, ports sit at odd coordinates 1, 3, ..., 2n-1 (spaced by 1 cell).
	/// Facing points OUT of the interior grid (same direction as the corresponding exterior port).
	/// </summary>
	public static BuildingPort[] InteriorPorts(int n)
	{
		int size = InteriorSize(n);
		var ports = new BuildingPort[n * 4];
		int idx = 0;
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(0, 2 * i + 1), Vector2I.Left);
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(2 * i + 1, 0), Vector2I.Up);
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(size - 1, 2 * i + 1), Vector2I.Right);
		for (int i = 0; i < n; i++) ports[idx++] = new BuildingPort(new Vector2I(2 * i + 1, size - 1), Vector2I.Down);
		return ports;
	}

	public static string PortLabel(int level, int portIndex)
	{
		int side = portIndex / level;
		int slot = portIndex % level;
		string dir = side switch { 0 => "左", 1 => "上", 2 => "右", _ => "下" };
		return level == 1 ? dir : $"{dir}{slot + 1}";
	}
}

public sealed class BlueprintBuildingData
{
	public BuildingKind Kind { get; set; }
	public int X { get; set; }
	public int Y { get; set; }
	public int Rotation { get; set; }
	public int Variant { get; set; }
	public bool Mirrored { get; set; }
	public string? PurchaseItemId { get; set; }
	public string?[]? WarehouseFilters { get; set; }
	public int? PriorityOutputPort { get; set; }
	public string? BlueprintId { get; set; }
}

/// <summary>
/// One compiled static route/recipe extracted from a connected interior production graph.
/// - InputPortIndex >= 0: consumes InputItemId from that exterior port.
/// - InputPortIndex == -1: self-generated internally (e.g. Buyer or Resource Source inside the box).
/// - OutputPortIndex >= 0: emits OutputItemId to that exterior port.
/// - OutputPortIndex == -1: sold internally by a Market (generates SaleIncome).
/// </summary>
public sealed class CompiledBoxRoute
{
	public int InputPortIndex { get; set; } = -1;
	public string? InputItemId { get; set; }
	public int OutputPortIndex { get; set; } = -1;
	public string? OutputItemId { get; set; }
	public double DurationSeconds { get; set; }
	public int PurchaseCost { get; set; }
	public int SaleIncome { get; set; }
	public int MaxBatchCount { get; set; } // 0 = unlimited; >0 for finite internal resource sources
}

public sealed class CompiledBoxData
{
	public List<int> ActiveInputPorts { get; set; } = new();
	public List<int> ActiveOutputPorts { get; set; } = new();
	public List<CompiledBoxRoute> Routes { get; set; } = new();
	public int ConnectedBuildingCount { get; set; }
	public int TotalBuildingCount { get; set; }
	public string Summary { get; set; } = "";
}

public sealed class BoxBlueprint
{
	public string Id { get; set; } = "";
	public string Name { get; set; } = "";
	public int Level { get; set; } = 1; // 1 => 3x3 -> 1x1; 2 => 5x5 -> 2x2
	public List<BlueprintBuildingData> Buildings { get; set; } = new();
	public CompiledBoxData Compiled { get; set; } = new();
}
