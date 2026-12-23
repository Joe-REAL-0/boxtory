#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Godot;

/// <summary>
/// Maps fixed interior blueprint I/O ports (spaced every other cell on a (2n+1)x(2n+1) grid)
/// to the exterior n x n factory box perimeter ports.
/// </summary>
public static class BoxGeometry
{
	public static int InteriorSize(int level) => level * 2 + 1;
	public static int ExteriorSize(int level) => level;
	internal static int MaxNestingDepth(int level) => level switch { 1 => 2, 2 => 5, _ => 0 };

	// The interior is (2 * level + 1) cells across on both axes.
	internal static Vector2I MapCoordinate(Vector2I cell, int level) => FactoryWorld.MapCoordinate(cell, new(level, level));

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
		string dir = side switch { 0 => "game.port.left", 1 => "game.port.up", 2 => "game.port.right", _ => "game.port.down" };
		string label = L10n.Text(dir);
		return level == 1 ? label : $"{label}{slot + 1}";

	}
}

public sealed class BlueprintBuildingData : IJsonOnDeserialized
{
	public BuildingKind Kind { get; set; }
	public int X { get; set; }
	public int Y { get; set; }
	public int Rotation { get; set; }
	public int Variant { get; set; }
	public bool Mirrored { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool PoweredOff { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? SelectedRecipeId { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? UploadTargetSlot { get; set; }
	public string?[]? InputSlotFilters { get; set; }
	internal bool HasLegacyUploaderSlots => Kind == BuildingKind.Uploader && InputSlotFilters is [FoldingEngines.Level1Id, FoldingEngines.Level2Id];
	internal bool HasLegacySaleFilter => Kind == BuildingKind.Market && InputSlotFilters is [not null];
	public string? PurchaseItemId { get; set; }
	// Legacy blueprints stored the buyer's purchase choice in its virtual input slot.
	[JsonInclude, JsonPropertyName("InputSlotAcceptedItemIds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string[][]? LegacyInputSlotLists { get => null; set => _legacyFirstItem = value is [{ Length: > 0 } first, ..] ? first[0] : null; }
	private string? _legacyFirstItem;
	internal string? BuyerItem => InputSlotFilters is [var filter, ..] ? filter : PurchaseItemId ?? _legacyFirstItem;
	void IJsonOnDeserialized.OnDeserialized()
	{
		if (Kind == BuildingKind.Buyer && InputSlotFilters == null && BuyerItem is { } item) InputSlotFilters = [item];
		_legacyFirstItem = null;
	}
	public string?[]? WarehouseFilters { get; set; }
	public bool WarehouseFiltersUseWorldDirections { get; set; }
	public int? PriorityOutputPort { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int DisabledOutputMask { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public string?[]? SplitterFilters { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string[]?[]? SplitterAllowlists { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool LogisticsInputOnly { get; set; }
	public string? BlueprintId { get; set; }
	internal BoxBlueprint? StampBlueprint { get; private set; }

	internal static BlueprintBuildingData Snapshot(PlacedBuilding building) => new()
	{
		Kind = building.Kind,
		X = building.Cell.X,
		Y = building.Cell.Y,
		Rotation = building.Rotation,
		Variant = building.Definition.Variant,
		Mirrored = building.Mirrored,
		PoweredOff = !building.PoweredOn,
		SelectedRecipeId = building.SelectedRecipeId,
		UploadTargetSlot = building.Machine?.UploadTargetSlot,
		InputSlotFilters = building.SerializeInputSlotFilters(),
		WarehouseFilters = building.Kind == BuildingKind.Warehouse
			? Enumerable.Range(0, building.OutputPorts.Count).Select(building.GetOutputFilter).ToArray() : null,
		WarehouseFiltersUseWorldDirections = building.Kind == BuildingKind.Warehouse,
		PriorityOutputPort = building.Kind == BuildingKind.Splitter ? building.PriorityOutputPort : null,
		DisabledOutputMask = building.Kind is BuildingKind.Splitter or BuildingKind.Warehouse
			? Enumerable.Range(0, building.OutputPorts.Count).Aggregate(0, (mask, port) => building.IsOutputEnabled(port) ? mask : mask | (1 << port)) : 0,
		SplitterAllowlists = building.Kind == BuildingKind.Splitter && Enumerable.Range(0, building.OutputPorts.Count).Any(port => building.GetOutputAllowlist(port) != null)
			? Enumerable.Range(0, building.OutputPorts.Count).Select(port => building.GetOutputAllowlist(port)?.ToArray()).ToArray() : null,
		LogisticsInputOnly = building.LogisticsInputOnly,
		BlueprintId = building.BlueprintId,
		StampBlueprint = building.Blueprint,
	};

	internal BlueprintBuildingData Copy()
	{
		var copy = (BlueprintBuildingData)MemberwiseClone();
		copy.InputSlotFilters = InputSlotFilters?.ToArray();
		copy.WarehouseFilters = WarehouseFilters?.ToArray();
		copy.SplitterFilters = SplitterFilters?.ToArray();
		copy.SplitterAllowlists = SplitterAllowlists?.Select(ids => ids?.ToArray()).ToArray();
		return copy;
	}

	internal bool MatchesPlacement(PlacedBuilding building, Vector2I cell)
	{
		if (building.Cell != cell || building.Kind != Kind || building.Definition.Variant != Variant ||
			building.Rotation != Rotation || building.Mirrored != Mirrored || building.BlueprintId != BlueprintId ||
			building.PoweredOn == PoweredOff ||
			building.SelectedRecipeId != SelectedRecipeId || building.Machine?.UploadTargetSlot != UploadTargetSlot)
			return false;
		if (Kind == BuildingKind.Splitter && building.PriorityOutputPort != PriorityOutputPort) return false;
		if (Kind == BuildingKind.Belt && building.LogisticsInputOnly != LogisticsInputOnly) return false;
		if (Kind is BuildingKind.Splitter or BuildingKind.Warehouse)
			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				if (building.IsOutputEnabled(port) != ((DisabledOutputMask & (1 << port)) == 0)) return false;
				if (Kind != BuildingKind.Splitter) continue;
				var actual = building.GetOutputAllowlist(port);
				var expected = SplitterAllowlist(port);
				if (actual == null || expected == null)
				{
					if (actual != expected) return false;
				}
				else if (actual.Count != expected.Count || expected.Any(id => !actual.Contains(id))) return false;
			}
		if (Kind == BuildingKind.Warehouse)
		{
			for (int port = 0; port < building.OutputPorts.Count; port++)
			{
				int direction = WarehouseFiltersUseWorldDirections ? port : MachineManager.RestoreWarehouseDirection(port, Rotation, Mirrored);
				var filter = WarehouseFilters != null && port < WarehouseFilters.Length ? WarehouseFilters[port] : null;
				if (building.GetOutputFilter(direction) != filter) return false;
			}
		}
		if (Kind != BuildingKind.Market && InputSlotFilters is { } filters && building.Machine is { } machine)
		{
			if (filters.Length != machine.InputSlotCount && !(Kind == BuildingKind.Buyer && filters.Length == 1)) return false;
			for (int slot = 0; slot < filters.Length; slot++)
				if (building.GetInputSlotFilter(slot) != filters[slot]) return false;
		}
		else if (Kind == BuildingKind.Buyer && building.GetInputSlotFilter(0) != BuyerItem) return false;
		return true;
	}


	internal PlacedBuilding Instantiate()
	{
		var building = new PlacedBuilding(MachineManager.Instance.Create(Kind, Variant), new Vector2I(X, Y), Rotation, Mirrored, insideBox: true);
		Configure(building);
		return building;
	}

	private IReadOnlyList<string>? SplitterAllowlist(int port) =>
		SplitterAllowlists != null && port < SplitterAllowlists.Length ? SplitterAllowlists[port] :
		SplitterFilters != null && port < SplitterFilters.Length && SplitterFilters[port] is string legacy ? [legacy] : null;

	internal void Configure(PlacedBuilding building)
	{
		building.SetLayoutPower(PoweredOff);
		if (SelectedRecipeId != null) building.RestoreRecipeSelection(SelectedRecipeId);
		building.RestoreInputSlotFilters(InputSlotFilters, Kind == BuildingKind.Buyer ? BuyerItem : null);
		building.RestoreUploadTargetSlot(UploadTargetSlot);
		if (Kind == BuildingKind.Warehouse && WarehouseFilters != null)
			for (int port = 0; port < System.Math.Min(building.OutputPorts.Count, WarehouseFilters.Length); port++)
				building.SetOutputFilter(WarehouseFiltersUseWorldDirections ? port :
					MachineManager.RestoreWarehouseDirection(port, Rotation, Mirrored), WarehouseFilters[port]);
		if (Kind is BuildingKind.Splitter or BuildingKind.Warehouse)
			for (int port = 0; port < building.OutputPorts.Count; port++)
				building.SetOutputEnabled(port, (DisabledOutputMask & (1 << port)) == 0);
		if (Kind == BuildingKind.Splitter)
		{
			building.PriorityOutputPort = PriorityOutputPort;
			for (int port = 0; port < building.OutputPorts.Count; port++)
				building.SetOutputAllowlist(port, SplitterAllowlist(port));
		}
		if (Kind == BuildingKind.Belt) building.LogisticsInputOnly = LogisticsInputOnly;
	}
}

/// <summary>Maps one exterior port to its native input or output, with the permitted boundary items.</summary>
public sealed class MachinePortBinding
{
	public int PortIndex { get; set; }
	public CompiledEndpoint Endpoint { get; set; }
	public List<string> ResourceIds { get; set; } = new();
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool ExplicitAdmission { get; set; }
}

public sealed record CompiledDevice(string Id, BlueprintBuildingData Layout);
public readonly record struct CompiledEndpoint(string DeviceId, int Port);

/// <summary>A physical hop. Null means unrestricted; an empty resource list means a blocked box boundary.</summary>
public sealed record CompiledEdge(CompiledEndpoint From, CompiledEndpoint To, IReadOnlyList<string>? ResourceIds = null);

public readonly record struct CoreLink(string FromCoreId, string ToCoreId, string ResourceId);

public sealed record CompiledCore(string Id, List<string> StageIds)
{
	public bool HasInternalSupply { get; init; }
}

public sealed record CoreBoundaryRoute(int PortIndex, string ResourceId, string CoreId, string StageId, int SlotIndex, IReadOnlyList<CompiledEdge> Edges)
{
	public int TransportUnits => Edges.Count;
	[System.Text.Json.Serialization.JsonIgnore]
	internal int DelayTicks { get; init; }
}

public sealed class CompiledBoxData : IJsonOnDeserialized
{
	public const int CurrentVersion = 1;
	// DTO collections remain the save format and revision source. Published compiled definitions
	// are replaced on recompilation; runtime routing uses this shared, nonserialized snapshot only.
	private BlueprintTransportGraph? _transportGraph;
	private int? _packerCount;
	private int? _researchLabCount;
	[JsonIgnore]
	internal BlueprintTransportGraph TransportGraph => _transportGraph ??= new(this);
	public int Version { get; set; }
	public string Revision { get; set; } = "";
	internal string? LegacyUploaderRevision { get; set; }
	// A catalog-only recompile may change routes without changing the saved equipment/layout.
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string? PreBackpackUploadRevision { get; set; }
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string? PreTargetedUploadRevision { get; set; }
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string? PreWildcardStudyRevision { get; set; }
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string? PreCargoDriveRevision { get; set; }
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string? PreAutoSaleRevision { get; set; }
	public List<CompiledDevice> Devices { get; set; } = new();
	public List<CompiledEdge> Edges { get; set; } = new();
	public List<CompiledCore> Cores { get; set; } = new();
	public List<CoreLink> CoreLinks { get; set; } = new();
	public List<CoreBoundaryRoute> EntryRoutes { get; set; } = new();
	public List<CoreBoundaryRoute> ExitRoutes { get; set; } = new();
	public List<int> ActiveInputPorts { get; set; } = new();
	public List<int> ActiveOutputPorts { get; set; } = new();
	public List<MachinePortBinding> Inputs { get; set; } = new();
	public List<MachinePortBinding> Outputs { get; set; } = new();
	public int ConnectedBuildingCount { get; set; }
	public int TotalBuildingCount { get; set; }
	// Counts loaded child boxes along the longest branch; the blueprint itself is not a nesting step.
	[JsonIgnore]
	public int NestingDepth { get; internal set; }
	public Credits InstallationCost { get; set; }
	public int ChildLevel1Engines { get; set; }
	public int ChildLevel2Engines { get; set; }
	[JsonIgnore]
	internal int PackerCount => _packerCount ??= Devices.Count(device => device.Layout.Kind == BuildingKind.Packer);
	[JsonIgnore]
	internal int ResearchLabCount => _researchLabCount ??= Devices.Count(device => device.Layout.Kind == BuildingKind.ResearchLab);
	[JsonIgnore]
	internal bool RequiresInstallationParts => PackerCount > 0 || ResearchLabCount > 0;
	[JsonIgnore]
	internal EngineStock ChildEngines => new(ChildLevel1Engines, ChildLevel2Engines);
	[JsonIgnore]
	internal InstallationParts InstallationParts => new(ChildEngines, PackerCount, ResearchLabCount);
	[JsonIgnore]
	public string Summary
	{
		get
		{
			if (Version == 0) return L10n.Format("game.buildings_placed_blueprint_unavailable", TotalBuildingCount);
			string summary = L10n.Format("game.connected_inlets_outlets_cores_install",
				ConnectedBuildingCount, TotalBuildingCount, Inputs.Count, Outputs.Count, Cores.Count, InstallationCost);
			return InstallationParts.IsEmpty ? summary : summary + "\n" + WorkshopHud.PartsCostText(InstallationParts);
		}
	}

	void IJsonOnDeserialized.OnDeserialized()
	{
		// A save's prototypes may not be installed yet while its blueprints are decoded.
		var layouts = new Dictionary<string, BlueprintBuildingData>(Devices.Count, StringComparer.Ordinal);
		foreach (var device in Devices)
		{
			layouts.Add(device.Id, device.Layout);
			// Standalone installed definitions may have no library layout. Each slash is a box boundary.
			NestingDepth = Math.Max(NestingDepth, device.Id.AsSpan().Count('/'));
		}
		RestoreDelays(EntryRoutes, input: true);
		RestoreDelays(ExitRoutes, input: false);

		void RestoreDelays(List<CoreBoundaryRoute> routes, bool input)
		{
			for (int i = 0; i < routes.Count; i++)
			{
				int delay = 0;
				if (input && routes[i].Edges.Count > 0)
				{
					var first = layouts[routes[i].Edges[0].From.DeviceId];
					if (BuildingDefinition.IsTransportKind(first.Kind)) delay += BuildingDefinition.HalfTransferTicksFor(first.Kind, first.Variant);
				}
				foreach (var edge in routes[i].Edges)
				{
					var from = layouts[edge.From.DeviceId];
					var to = layouts[edge.To.DeviceId];
					delay += BuildingDefinition.TravelTicksBetween(from.Kind, from.Variant, to.Kind, to.Variant);
					var transport = input ? from : to;
					if (BuildingDefinition.IsTransportKind(transport.Kind)) delay += BuildingDefinition.HalfTransferTicksFor(transport.Kind, transport.Variant);
				}
				routes[i] = routes[i] with { DelayTicks = delay };
			}
		}
	}
}

public sealed class BoxBlueprint
{
	public string Id { get; set; } = "";
	public string Name { get; set; } = "";
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal string? FolderId { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public BlueprintMosaic Mosaic { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool IsFavorite { get; set; }
	[JsonIgnore]
	internal BuildingKind BoxKind => Level == 2 ? BuildingKind.BoxLv2 : BuildingKind.BoxLv1;
	/// <summary>Localized display name; built-in blueprints store a translation key in Name.</summary>
	[JsonIgnore]
	internal string DisplayName => L10n.Text(Name);
	[JsonIgnore]
	internal bool CanInstall => Level is 1 or 2 && Compiled.Version == CompiledBoxData.CurrentVersion &&
		Compiled.NestingDepth <= BoxGeometry.MaxNestingDepth(Level) && Compiled.ActiveInputPorts.Count + Compiled.ActiveOutputPorts.Count > 0;
	public int Level { get; set; } = 1; // 1 => 3x3 -> 1x1; 2 => 5x5 -> 2x2
	public List<BlueprintBuildingData> Buildings { get; set; } = new();

	// Compiled IDs keep their top-left indices. Each component is displayed in its own box's frame.
	internal string DeviceLocation(ReadOnlySpan<char> id, Func<string, BoxBlueprint?>? resolve) => Format(id, Level, this, resolve);

	private static string Format(ReadOnlySpan<char> id, int level, BoxBlueprint? layout, Func<string, BoxBlueprint?>? resolve)
	{
		int slash = id.IndexOf('/');
		var head = slash < 0 ? id : id[..slash];
		int comma = head.IndexOf(',');
		if (comma < 0 || !int.TryParse(head[..comma], out int x) || !int.TryParse(head[(comma + 1)..], out int y))
			return L10n.Text("game.unknown_location");
		string position = BoxGeometry.MapCoordinate(new(x, y), level).ToString();
		if (slash < 0) return position;
		if (layout != null)
			foreach (var box in layout.Buildings)
				if (box.X == x && box.Y == y && box.Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2)
				{
					var tail = id[(slash + 1)..];
					var child = tail.Contains('/') && box.BlueprintId is { } key ? resolve?.Invoke(key) ?? box.StampBlueprint : null;
					return position + "/" + Format(tail, box.Kind == BuildingKind.BoxLv1 ? 1 : 2, child, resolve);
				}
		// A standalone compiled box can outlive its nested layout. Do not guess its grid size.
		return L10n.Format("game.inside_box", position);
	}

	/// <summary>Explicit accepted resource IDs by interior input boundary index; absent indexes use inference.</summary>
	public Dictionary<int, string[]> AdmissionOverrides { get; set; } = new();
	public CompiledBoxData Compiled { get; set; } = new();
	// Other save slots can still reference this engine-era revision after the shared library is resaved.
	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	internal CompiledBoxData? LegacyUploaderDefinition { get; set; }
}
