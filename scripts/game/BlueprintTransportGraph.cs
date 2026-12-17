#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

internal sealed record BlueprintTransportPort(int PortIndex, CompiledEndpoint Endpoint,
	IReadOnlyList<string> ResourceIds, bool ExplicitAdmission);

internal sealed record BlueprintProcessRoute(CompiledEndpoint From, CompiledEndpoint To,
	IReadOnlyList<string> BeltIds, IReadOnlyList<string>? ResourceIds, int TravelTicks);

/// <summary>
/// Immutable, sparse transport matrix compiled from the saved blueprint DTO. Boundary/core cells
/// carry typed routes; native outlet/inlet cells carry the actual physical hops used by dispatch.
/// Device-local movement (including crossing lanes and splitter arbitration) stays with the device.
/// </summary>
internal sealed class BlueprintTransportGraph
{
	private readonly record struct BoundaryPort(int Port, bool Input);
	private readonly record struct CoreColumn(string CoreId, bool Input);
	private readonly record struct RouteCell(int Port, string CoreId, bool Input);
	private readonly Dictionary<BoundaryPort, BlueprintTransportPort> _ports = new();
	private readonly Dictionary<BoundaryPort, IReadOnlyList<CoreBoundaryRoute>> _portRoutes = new();
	private readonly Dictionary<CoreColumn, IReadOnlyList<CoreBoundaryRoute>> _coreRoutes = new();
	private readonly Dictionary<RouteCell, IReadOnlyList<CoreBoundaryRoute>> _routeMatrix = new();

	internal IReadOnlyList<BlueprintTransportPort> Inputs { get; }
	internal IReadOnlyList<BlueprintTransportPort> Outputs { get; }
	internal IReadOnlyList<CoreBoundaryRoute> EntryRoutes { get; }
	internal IReadOnlyList<CoreBoundaryRoute> ExitRoutes { get; }
	internal IReadOnlyList<BlueprintProcessRoute> ProcessRoutes { get; }
	// One physical link per native outlet. Endpoints retain native port numbers, never core IDs,
	// so pooled processing cores cannot merge crossing lanes or bypass intervening storage.
	internal IReadOnlyDictionary<CompiledEndpoint, CompiledEdge> OutgoingHops { get; }

	internal BlueprintTransportGraph(CompiledBoxData definition)
	{
		var hops = new Dictionary<CompiledEndpoint, CompiledEdge>(definition.Edges.Count);
		foreach (var edge in definition.Edges)
			hops.Add(edge.From, new(edge.From, edge.To,
				edge.ResourceIds == null ? null : Array.AsReadOnly(edge.ResourceIds.ToArray())));
		OutgoingHops = new ReadOnlyDictionary<CompiledEndpoint, CompiledEdge>(hops);
		Inputs = BindPorts(definition.Inputs, definition.ActiveInputPorts, input: true);
		Outputs = BindPorts(definition.Outputs, definition.ActiveOutputPorts, input: false);
		EntryRoutes = IndexRoutes(definition.EntryRoutes, input: true);
		ExitRoutes = IndexRoutes(definition.ExitRoutes, input: false);
		ProcessRoutes = BuildProcessRoutes(definition);
	}

	internal BlueprintTransportPort? Port(int port, bool input) => _ports.GetValueOrDefault(new(port, input));

	internal IReadOnlyList<CoreBoundaryRoute> RoutesForPort(int port, bool input) =>
		_portRoutes.GetValueOrDefault(new(port, input)) ?? Array.Empty<CoreBoundaryRoute>();

	internal IReadOnlyList<CoreBoundaryRoute> RoutesForCore(string coreId, bool input) =>
		_coreRoutes.GetValueOrDefault(new(coreId, input)) ?? Array.Empty<CoreBoundaryRoute>();

	internal IReadOnlyList<CoreBoundaryRoute> RoutesBetween(int port, string coreId, bool input) =>
		_routeMatrix.GetValueOrDefault(new(port, coreId, input)) ?? Array.Empty<CoreBoundaryRoute>();

	private IReadOnlyList<BlueprintTransportPort> BindPorts(List<MachinePortBinding> bindings, List<int> active, bool input)
	{
		var ports = new List<BlueprintTransportPort>(bindings.Count);
		foreach (var binding in bindings)
		{
			if (!active.Contains(binding.PortIndex)) continue;
			var port = new BlueprintTransportPort(binding.PortIndex, binding.Endpoint,
				Array.AsReadOnly(binding.ResourceIds.ToArray()), binding.ExplicitAdmission);
			_ports.Add(new(port.PortIndex, input), port);
			ports.Add(port);
		}
		return ports.AsReadOnly();
	}

	private IReadOnlyList<BlueprintProcessRoute> BuildProcessRoutes(CompiledBoxData definition)
	{
		var stages = definition.Cores.SelectMany(core => core.StageIds).ToHashSet(StringComparer.Ordinal);
		if (stages.Count < 2) return Array.Empty<BlueprintProcessRoute>();
		var layouts = definition.Devices.ToDictionary(device => device.Id, device => device.Layout, StringComparer.Ordinal);

		// A belt can receive on multiple native ports. Even a side inlet or boundary outlet
		// makes the belt shared: its buffering and arbitration must remain physical.
		var shared = Inputs.Concat(Outputs).Select(port => port.Endpoint.DeviceId).ToHashSet(StringComparer.Ordinal);
		var fed = new HashSet<string>(StringComparer.Ordinal);
		foreach (var hop in OutgoingHops.Values)
			if (!fed.Add(hop.To.DeviceId)) shared.Add(hop.To.DeviceId);

		var routes = new List<BlueprintProcessRoute>();
		foreach (var first in OutgoingHops.Values.Where(edge => stages.Contains(edge.From.DeviceId))
			.OrderBy(edge => edge.From.DeviceId, StringComparer.Ordinal).ThenBy(edge => edge.From.Port))
		{
			List<string>? belts = null;
			HashSet<string>? allowed = null;
			int travel = 0;
			var edge = first;
			while (true)
			{
				var from = layouts[edge.From.DeviceId];
				var to = layouts[edge.To.DeviceId];
				if (edge.ResourceIds != null)
				{
					if (allowed == null) allowed = edge.ResourceIds.ToHashSet(StringComparer.Ordinal);
					else allowed.IntersectWith(edge.ResourceIds);
					if (allowed.Count == 0) break;
				}
				travel += BuildingDefinition.TravelTicksBetween(from.Kind, from.Variant, to.Kind, to.Variant);
				if (stages.Contains(edge.To.DeviceId))
				{
					if (edge.To.DeviceId != first.From.DeviceId)
						routes.Add(new(first.From, edge.To,
							belts == null ? Array.Empty<string>() : belts.AsReadOnly(),
							allowed == null ? null : Array.AsReadOnly(allowed.Order(StringComparer.Ordinal).ToArray()), travel));
					break;
				}
				// A reachable belt cycle would have a second incoming edge at its entry belt.
				if (to.Kind != BuildingKind.Belt || to.PoweredOff || shared.Contains(edge.To.DeviceId) ||
					to.LogisticsInputOnly && !BuildingDefinition.IsTransportKind(from.Kind) ||
					!OutgoingHops.TryGetValue(new(edge.To.DeviceId, 0), out var next)) break;
				(belts ??= new()).Add(edge.To.DeviceId);
				travel += BuildingDefinition.HalfTransferTicksFor(to.Kind, to.Variant);
				edge = next;
			}
		}
		return routes.AsReadOnly();
	}

	private IReadOnlyList<CoreBoundaryRoute> IndexRoutes(List<CoreBoundaryRoute> source, bool input)
	{
		var routes = new CoreBoundaryRoute[source.Count];
		for (int i = 0; i < routes.Length; i++)
		{
			var route = source[i];
			var path = new CompiledEdge[route.Edges.Count];
			for (int j = 0; j < path.Length; j++) path[j] = OutgoingHops[route.Edges[j].From];
			routes[i] = route with { Edges = Array.AsReadOnly(path) };
		}
		foreach (var row in routes.GroupBy(route => route.PortIndex))
			_portRoutes.Add(new(row.Key, input), Array.AsReadOnly(row.ToArray()));
		foreach (var column in routes.GroupBy(route => route.CoreId))
			_coreRoutes.Add(new(column.Key, input), Array.AsReadOnly(column.ToArray()));
		foreach (var cell in routes.GroupBy(route => new RouteCell(route.PortIndex, route.CoreId, input)))
			_routeMatrix.Add(cell.Key, Array.AsReadOnly(cell.ToArray()));
		return Array.AsReadOnly(routes);
	}
}
