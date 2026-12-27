#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Godot;

/// <summary>Compiles physical blueprint connections into native devices, cores, and boundary bindings.</summary>
public static class BlueprintCompiler
{
	public sealed record CompileResult(bool Ok, string Message, CompiledBoxData Compiled, IReadOnlyList<BlueprintDiagnostic> Diagnostics)
	{
		internal (Credits Cost, InstallationParts Parts) InstallationQuote { get; init; }
	}

	private readonly record struct MappedPort(CompiledEndpoint Endpoint, IReadOnlyList<string>? ResourceIds, bool HasRoutingPolicy = false, bool ExplicitAdmission = false);
	private readonly record struct ResourcePort(CompiledEndpoint Endpoint, string ResourceId);
	private sealed record BoundaryResource(int Index, ResourcePort Port, List<Step> Steps);
	private readonly record struct Link(Step Step, string ResourceId);

	// Availability is separate from the runtime graph. A recipe needs all its ingredients;
	// a transit step represents one admissible item movement through a native device.
	private sealed class Step(string deviceId, string[] inputs, string[] outputs, bool isSupply)
	{
		public string DeviceId { get; } = deviceId;
		public string[] Inputs { get; } = inputs;
		public string[] Outputs { get; } = outputs;
		public bool IsSupply { get; } = isSupply;
		public List<Link> Next { get; } = new();
		public List<Link> Previous { get; } = new();
	}

	private sealed class LayoutGraph
	{
		public List<CompiledDevice> Devices { get; } = new();
		public List<CompiledEdge> Edges { get; } = new();
		public List<CompiledCore> ChildCores { get; } = new();
		public Dictionary<string, PlacedBuilding> Buildings { get; } = new(StringComparer.Ordinal);
		public Dictionary<BuildingPort, MappedPort> Inputs { get; } = new();
		public Dictionary<BuildingPort, MappedPort> Outputs { get; } = new();
		// Standalone legacy belts may expose either end. Don't apply that fallback
		// across a configured junction or physically denied sender.
		private readonly HashSet<BuildingPort> _closedOutputs = new();
		private readonly HashSet<CompiledEndpoint> _restrictedOutlets = new();
		private readonly HashSet<CompiledEndpoint> _restrictedInlets = new();

		public void AddDevice(string id, PlacedBuilding building)
		{
			Buildings.Add(id, building);
			Devices.Add(new(id, BlueprintBuildingData.Snapshot(building)));
		}

		public void AddNative(string id, PlacedBuilding building)
		{
			AddDevice(id, building);
			for (int i = 0; i < building.InputPorts.Count; i++) Inputs.Add(building.InputPorts[i], new(new(id, i), null));
			for (int i = 0; i < building.OutputPorts.Count; i++)
			{
				var endpoint = new CompiledEndpoint(id, i);
				// Boundary ports can acquire a connection when the compiled box is installed.
				if (!building.IsOutputConfigured(i))
				{
					_closedOutputs.Add(building.OutputPorts[i]);
					_restrictedOutlets.Add(endpoint);
					continue;
				}
				var allowlist = building.Kind == BuildingKind.Splitter ? building.GetOutputAllowlist(i) : null;
				Outputs.Add(building.OutputPorts[i], new(endpoint, allowlist?.ToList(), allowlist != null));
				if (allowlist != null) _restrictedOutlets.Add(endpoint);
			}
		}

		public void AddChild(string id, PlacedBuilding box, CompiledBoxData child, Dictionary<string, PlacedBuilding> buildings)
		{
			string prefix = id + "/";
			bool configured = child.Devices.Any(device => device.Layout.DisabledOutputMask != 0 ||
				device.Layout.SplitterFilters != null || device.Layout.SplitterAllowlists != null || device.Layout.LogisticsInputOnly);
			foreach (var device in child.Devices)
			{
				var leaf = buildings[device.Id];
				if (!box.PoweredOn) leaf.SetLayoutPower(off: true);
				AddDevice(prefix + device.Id, leaf);
			}
			foreach (var edge in child.TransportGraph.OutgoingHops.Values)
				Edges.Add(new(Prefix(edge.From), Prefix(edge.To), edge.ResourceIds));
			foreach (var core in child.Cores)
				ChildCores.Add(new(prefix + core.Id, core.StageIds.Select(stage => prefix + stage).ToList()));
			// Port index is in the child's untransformed order. Port geometry on the box is already transformed.
			foreach (var binding in child.TransportGraph.Inputs)
				Inputs.Add(box.InputPorts[binding.PortIndex], new(Prefix(binding.Endpoint), binding.ResourceIds,
					configured || binding.ExplicitAdmission, binding.ExplicitAdmission));
			foreach (var binding in child.TransportGraph.Outputs)
				Outputs.Add(box.OutputPorts[binding.PortIndex], new(Prefix(binding.Endpoint), binding.ResourceIds, configured));

			CompiledEndpoint Prefix(CompiledEndpoint endpoint) => new(prefix + endpoint.DeviceId, endpoint.Port);
		}

		public void ConnectPorts()
		{
			foreach (var geometry in _closedOutputs)
				if (Inputs.TryGetValue(geometry.Opposite, out var denied)) _restrictedInlets.Add(denied.Endpoint);
			foreach (var (geometry, output) in Outputs)
			{
				if (!Inputs.TryGetValue(geometry.Opposite, out var input)) continue;
				if (!AcceptsSender(Buildings[input.Endpoint.DeviceId], Buildings[output.Endpoint.DeviceId]))
				{
					_restrictedOutlets.Add(output.Endpoint);
					_restrictedInlets.Add(input.Endpoint);
					continue;
				}
				// A nested binding can also restrict transit into an otherwise plain belt.
				if (output.HasRoutingPolicy && output.ResourceIds!.Count != ItemManager.Instance.ItemIds.Count) _restrictedInlets.Add(input.Endpoint);
				if (input.HasRoutingPolicy && input.ResourceIds!.Count != ItemManager.Instance.ItemIds.Count) _restrictedOutlets.Add(output.Endpoint);
				var ids = output.ResourceIds ?? input.ResourceIds;
				Edges.Add(new(output.Endpoint, input.Endpoint, ids == null ? null : ids
					.Where(id => output.ResourceIds == null || input.ResourceIds == null || input.ResourceIds.Contains(id))
					.ToList()));
			}
		}

		public HashSet<CompiledEndpoint> PolicyLimitedLanes(bool forward)
		{
			var pending = new Stack<CompiledEndpoint>(forward ? _restrictedInlets : _restrictedOutlets);
			var reached = new HashSet<CompiledEndpoint>();
			if (pending.Count == 0) return reached;
			var connections = Edges.ToLookup(edge => Lane(forward ? edge.From : edge.To));
			while (pending.TryPop(out var port))
			{
				var building = Buildings[port.DeviceId];
				if (!building.Definition.IsTransport && building.Kind != BuildingKind.Warehouse) continue;
				var lane = Lane(port);
				if (!reached.Add(lane)) continue;
				foreach (var edge in connections[lane]) pending.Push(forward ? edge.To : edge.From);
			}
			return reached;
		}

		public CompiledEndpoint Lane(CompiledEndpoint port) => TransitState(Buildings[port.DeviceId], port);
	}

	private sealed class AvailabilityGraph
	{
		public List<Step> Steps { get; } = new();
		public Dictionary<ResourcePort, List<Step>> Inputs { get; } = new();
		public Dictionary<ResourcePort, List<Step>> Outputs { get; } = new();

		public AvailabilityGraph(LayoutGraph graph, string[] itemIds)
		{
			foreach (var (id, building) in graph.Buildings)
			{
				if (building.Machine is { } machine)
				{
					foreach (var option in machine.Recipes)
					{
						bool upload = building.Kind == BuildingKind.Uploader;
						if (!upload && !option.Enabled) continue;
						if (upload || option.IsStudy)
						{
							// Each accepted wildcard item is a complete input, not one of many required ingredients.
							foreach (var claim in option.Inputs)
							{
								string item = claim.Item.Id;
								if (machine.InputSlotFor(item) < 0) continue;
								var arrival = AddStep(id, [item], []);
								for (int port = 0; port < building.InputPorts.Count; port++) Bind(Inputs, arrival, port, arrival.Inputs);
							}
							continue;
						}
						if (building.Kind == BuildingKind.Buyer)
						{
							var products = option.Recipe.Outputs.Where(output => output.ResourceId != RecipeManager.FundsId &&
								output.ResourceId != RecipeManager.ResearchDataId).Select(output => output.ResourceId).ToArray();
							var purchase = AddStep(id, Array.Empty<string>(), products, isSupply: true);
							for (int output = 0; output < building.OutputPorts.Count; output++) Bind(Outputs, purchase, output, products);
							continue;
						}
						var step = AddStep(id, ItemResources(option.Inputs), ItemResources(option.Outputs));
						for (int input = 0; input < building.InputPorts.Count; input++) Bind(Inputs, step, input, step.Inputs);
						for (int output = 0; output < building.OutputPorts.Count; output++) Bind(Outputs, step, output, step.Outputs);
					}
				}
				else if (building.Definition.SourceItemId is string supply)
				{
					var step = AddStep(id, Array.Empty<string>(), new[] { supply }, isSupply: true);
					for (int output = 0; output < building.OutputPorts.Count; output++) Bind(Outputs, step, output, step.Outputs);
				}
				else if (building.Definition.IsTransport || building.Kind == BuildingKind.Warehouse)
				{
					for (int input = 0; input < building.InputPorts.Count; input++)
						foreach (string item in itemIds)
						{
							var resource = new[] { item };
							var step = AddStep(id, resource, resource);
							Bind(Inputs, step, input, resource);
							for (int output = 0; output < building.OutputPorts.Count; output++)
								if (CanTransit(building, input, output, item)) Bind(Outputs, step, output, resource);
						}
				}
			}

			foreach (var edge in graph.Edges)
				foreach (string item in edge.ResourceIds ?? (IReadOnlyList<string>)itemIds)
				{
					if (!Outputs.TryGetValue(new(edge.From, item), out var senders) ||
						!Inputs.TryGetValue(new(edge.To, item), out var receivers)) continue;
					foreach (var sender in senders)
						foreach (var receiver in receivers)
						{
							sender.Next.Add(new(receiver, item));
							receiver.Previous.Add(new(sender, item));
						}
				}
		}

		private Step AddStep(string id, string[] inputs, string[] outputs, bool isSupply = false)
		{
			var step = new Step(id, inputs, outputs, isSupply);
			Steps.Add(step);
			return step;
		}

		private static void Bind(Dictionary<ResourcePort, List<Step>> ports, Step step, int index, string[] resources)
		{
			foreach (string resource in resources)
			{
				var key = new ResourcePort(new(step.DeviceId, index), resource);
				if (!ports.TryGetValue(key, out var matches)) ports.Add(key, matches = new());
				matches.Add(step);
			}
		}

		private static string[] ItemResources(ProcessOption.Claim[] claims) =>
			Array.ConvertAll(claims, claim => claim.Item.Id);
	}

	public static CompileResult Compile(FactoryWorld world, int boxLevel, Func<string, BoxBlueprint?>? blueprintResolver,
		string? selfBlueprintId = null, IReadOnlyDictionary<int, string[]>? admissionOverrides = null)
	{
		var diagnostics = new List<BlueprintDiagnostic>();
		var context = new BlueprintDiagnosticContext(world, boxLevel, blueprintResolver);
		var compiled = Scan(world, boxLevel, blueprintResolver, selfBlueprintId, admissionOverrides, diagnostics, context, out var quote, out int nestingDepth);
		context.Compiled = compiled;
		diagnostics.AddRange(BlueprintDiagnostics.Evaluate(context));
		var error = diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == BlueprintDiagnosticSeverity.Error);
		if (error == null) return new(true, L10n.Format("game.blueprint_ready", compiled!.Summary), compiled, diagnostics) { InstallationQuote = quote };
		return new(false, error.Message, new()
		{
			TotalBuildingCount = world.Buildings.Count,
			NestingDepth = nestingDepth,
		}, diagnostics) { InstallationQuote = quote };
	}

	private static CompiledBoxData? Scan(FactoryWorld world, int boxLevel, Func<string, BoxBlueprint?>? blueprintResolver,
		string? selfBlueprintId, IReadOnlyDictionary<int, string[]>? admissionOverrides, List<BlueprintDiagnostic> diagnostics, BlueprintDiagnosticContext context,
		out (Credits Cost, InstallationParts Parts) quote, out int nestingDepth)
	{
		quote = default;
		nestingDepth = 0;
		int expectedSize = BoxGeometry.InteriorSize(boxLevel);
		if (boxLevel is not (1 or 2)) return Fail(L10n.Format("game.lv_blueprints_are_not_supported", boxLevel));
		if (world.Width != expectedSize || world.Height != expectedSize)
			return Fail(L10n.Format("game.blueprint_size_mismatch_expected", expectedSize));
		if (world.Buildings.Count == 0) return Fail(L10n.Text("game.blueprint_is_empty_place_a_building_first"));

		var graph = new LayoutGraph();
		var checkedReferences = new HashSet<string>(StringComparer.Ordinal);
		// Preserve placement order for same-tick arbitration, while IDs depend only on positions.
		foreach (var building in world.Buildings)
		{
			var childDefinition = building.Blueprint?.Compiled;
			quote.Cost += building.Definition.PlacementPrice + (childDefinition?.InstallationCost ?? 0);
			quote.Parts += FactoryWorld.ConstructionParts(building.Definition, childDefinition);
			string id = string.Create(CultureInfo.InvariantCulture, $"{building.Cell.X},{building.Cell.Y}");
			if (!building.Definition.IsBox)
			{
				if (building.Definition.RequiresRecipeSelection && building.SelectedRecipeId == null)
				{
					Fail(L10n.Format("game.choose_a_recipe_for_the_at", world.MapCoordinate(building.Cell), building.Definition.Name), building.Cell);
					continue;
				}
				graph.AddNative(id, building);
				continue;
			}
			if (building.Blueprint is not { } child)
			{
				Fail(L10n.Format("game.no_usable_blueprint_at_choose_one_for_the_box", world.MapCoordinate(building.Cell)), building.Cell);
				continue;
			}
			int before = diagnostics.Count;
			int depth = child.Compiled.NestingDepth + 1;
			nestingDepth = Math.Max(nestingDepth, depth);
			if (depth > BoxGeometry.MaxNestingDepth(boxLevel))
			{
				Fail(L10n.Format("game.nesting_depth_exceeded", child.DisplayName, depth, boxLevel, BoxGeometry.MaxNestingDepth(boxLevel)), building.Cell);
				continue;
			}
			string location = world.MapCoordinate(building.Cell).ToString();
			CheckChildReferences(child, location, building.Cell, blueprintResolver, selfBlueprintId,
				new HashSet<string>(StringComparer.Ordinal), checkedReferences, blueprintResolver?.Invoke(child.Id) != null, diagnostics);
			if (before != diagnostics.Count) continue;
			if (child.Level != building.Definition.BoxLevel || !TryLoadChild(child, out var devices))
			{
				Fail(child.Level != building.Definition.BoxLevel
					? L10n.Format("game.box_at_needs_lv_is_lv", location, building.Definition.BoxLevel, child.DisplayName, child.Level)
					: L10n.Format("game.box_at_cannot_use_open_and_save_that_blueprint_again", location, child.DisplayName), building.Cell);
				continue;
			}
			graph.AddChild(id, building, child.Compiled, devices);
		}
		graph.ConnectPorts();

		var itemIds = ItemManager.Instance.ItemIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
		var flow = new AvailabilityGraph(graph, itemIds);
		var boundary = BoxGeometry.InteriorPorts(boxLevel);
		var candidatesIn = CollectBoundaryPorts(boundary, graph.Inputs, flow.Inputs, itemIds, admissionOverrides);
		var candidatesOut = CollectBoundaryPorts(boundary, graph.Outputs, flow.Outputs, itemIds);
		var sinks = flow.Steps.Where(step => step.Outputs.Length == 0 && step.Inputs.Length != 0).ToArray();
		var activeInputs = candidatesIn;
		var internalAvailability = FindAvailableSteps(flow.Steps, Array.Empty<BoundaryResource>());
		var pendingOutputs = new HashSet<BoundaryResource>(candidatesOut);
		var reachedOutputs = new HashSet<BoundaryResource>();
		var allSteps = flow.Steps.ToHashSet();
		var processingInputs = candidatesIn.Where(input => Reach(input.Steps, allSteps, forward: true)
			.Any(step => graph.Buildings[step.DeviceId].Machine != null || sinks.Contains(step)))
			.Select(input => input.Index).ToHashSet();
		var processingOutputs = candidatesOut.Where(output => Reach(output.Steps, allSteps, forward: false)
			.Any(step => graph.Buildings[step.DeviceId].Machine != null || step.IsSupply))
			.Select(output => output.Index).ToHashSet();
		HashSet<Step> available;
		var limitedInlets = graph.PolicyLimitedLanes(forward: false);
		var limitedOutlets = graph.PolicyLimitedLanes(forward: true);
		// Processing paths retain their resource restrictions. An exposed transport or
		// storage endpoint also remains usable when its line has no processing stage.
		do
		{
			reachedOutputs.Clear();
			available = FindAvailableSteps(flow.Steps, activeInputs);
			var effectiveInputs = new List<BoundaryResource>();
			foreach (var input in activeInputs)
			{
				var topology = Reach(input.Steps, allSteps, forward: true);
				bool useful = !processingInputs.Contains(input.Index) && !limitedInlets.Contains(graph.Lane(input.Port.Endpoint)) ||
					topology.Any(step => graph.Buildings[step.DeviceId].Machine != null || sinks.Contains(step));
				var reached = Reach(input.Steps, available, forward: true);
				foreach (var output in candidatesOut)
				{
					if ((input.Index == output.Index && input.Port.ResourceId == output.Port.ResourceId) ||
						!output.Steps.Any(reached.Contains)) continue;
					reachedOutputs.Add(output);
					useful = true;
				}
				if (useful) effectiveInputs.Add(input);
			}
			if (effectiveInputs.Count == activeInputs.Count)
			{
				activeInputs = effectiveInputs;
				break;
			}
			activeInputs = effectiveInputs;
		} while (true);

		var activeOutputSet = new HashSet<BoundaryResource>(reachedOutputs);
		activeOutputSet.UnionWith(candidatesOut.Where(port => port.Steps.Any(internalAvailability.Contains)));
		pendingOutputs.ExceptWith(activeOutputSet);
		// Scan exits left by the forward pass, including exposed transport and storage.
		var exitAvailable = new HashSet<Step>(available);
		foreach (var output in pendingOutputs)
		{
			var upstream = Reach(output.Steps, allSteps, forward: false);
			if ((processingOutputs.Contains(output.Index) || limitedOutlets.Contains(graph.Lane(output.Port.Endpoint))) &&
				!upstream.Any(step => graph.Buildings[step.DeviceId].Machine != null || step.IsSupply)) continue;
			activeOutputSet.Add(output);
			exitAvailable.UnionWith(upstream);
		}
		var activeOutputs = candidatesOut.Where(activeOutputSet.Contains).ToList();

		int total = world.Buildings.Count;
		var inputs = ToBindings(activeInputs);
		// A valid boundary can admit cargo even if the interior has no route to consume it.
		for (int i = 0; i < boundary.Length; i++)
		{
			if (!graph.Inputs.TryGetValue(boundary[i], out var port)) continue;
			List<string> ids;
			if (admissionOverrides != null && admissionOverrides.TryGetValue(i, out var configured))
				ids = itemIds.Where(configured.Contains).ToList();
			else if (port.ExplicitAdmission) ids = new(port.ResourceIds!);
			else continue;
			var binding = inputs.Find(b => b.PortIndex == i);
			if (binding == null) inputs.Add(binding = new() { PortIndex = i, Endpoint = port.Endpoint });
			binding.ResourceIds = ids;
			binding.ExplicitAdmission = true;
		}
		inputs.Sort((a, b) => a.PortIndex.CompareTo(b.PortIndex));
		var outputs = ToBindings(activeOutputs);
		if (inputs.Count == 0 && outputs.Count == 0 && diagnostics.Count == 0)
			Fail(DescribeBoundaryFailure(world, boxLevel, boundary, graph, candidatesIn, candidatesOut), boundary.Select(port => port.Cell).ToArray());
		var cores = BuildCores(graph, flow, inputs, outputs);
		if (cores.Count > 1) context.LogisticsConflicts = FindLogisticsConflicts(graph, flow, activeInputs, activeOutputs, available, context);
		if (diagnostics.Count != 0) return null;
		var stageCores = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var core in cores)
			foreach (string stage in core.StageIds) stageCores.Add(stage, core.Id);
		var reachedFromSupply = Reach(flow.Steps.Where(step => step.IsSupply), available, forward: true);
		var internallyFed = flow.Steps.Where(step => step.Previous.Any(link => reachedFromSupply.Contains(link.Step)))
			.Select(step => step.DeviceId).ToHashSet(StringComparer.Ordinal);
		for (int i = 0; i < cores.Count; i++)
			if (cores[i].StageIds.Any(internallyFed.Contains)) cores[i] = cores[i] with { HasInternalSupply = true };

		int connected = CountConnectedBuildings(activeInputs, activeOutputs, allSteps);
		var compiled = new CompiledBoxData
		{
			Version = CompiledBoxData.CurrentVersion,
			Devices = graph.Devices,
			Edges = graph.Edges,
			Cores = cores,
			CoreLinks = cores.Count > 1 ? BuildCoreLinks(flow, stageCores) : new(),
			EntryRoutes = BuildEntryRoutes(graph, flow.Inputs, inputs, stageCores),
			ExitRoutes = BuildExitRoutes(graph, flow.Outputs, activeOutputs, stageCores, exitAvailable),
			Inputs = inputs,
			Outputs = outputs,
			ActiveInputPorts = inputs.Select(binding => binding.PortIndex).ToList(),
			ActiveOutputPorts = outputs.Select(binding => binding.PortIndex).ToList(),
			ConnectedBuildingCount = connected,
			TotalBuildingCount = total,
			NestingDepth = nestingDepth,
			InstallationCost = quote.Cost,
			ChildLevel1Engines = quote.Parts.Engines.Level1,
			ChildLevel2Engines = quote.Parts.Engines.Level2,
		};
		compiled.Revision = ComputeRevision(compiled);
		return compiled;

		CompiledBoxData? Fail(string message, params Vector2I[] cells)
		{
			diagnostics.Add(new(BlueprintDiagnosticSeverity.Error, message) { Cells = cells });
			return null;
		}
	}

	// Successful core routes alone cannot reveal a jam: wrong cargo diverted onto the furnace
	// belt never forms a valid route *to* that furnace. Trace both actual cargo arrivals
	// and item-specific drains, stopping at every recipe (which changes the cargo).
	private static IEnumerable<LogisticsConflict> FindLogisticsConflicts(LayoutGraph graph, AvailabilityGraph flow,
		List<BoundaryResource> inputs, List<BoundaryResource> outputs, HashSet<Step> available, BlueprintDiagnosticContext context)
	{
		var origins = new Dictionary<Step, List<(string Label, Vector2I Cell)>>();
		int level = context.BoxLevel;
		var ports = BoxGeometry.InteriorPorts(level);
		foreach (var inlet in inputs.GroupBy(input => input.Index))
			Trace(inlet.SelectMany(input => input.Steps), forward: true, step =>
				Add(origins, step, (BoxGeometry.PortLabel(level, inlet.Key), ports[inlet.Key].Cell)));
		foreach (var producer in available.Where(step => !IsTransit(step) && step.Outputs.Length != 0).GroupBy(step => step.DeviceId))
		{
			var origin = (Location(producer.Key), BoardCell(producer.Key));
			Trace(producer.SelectMany(step => step.Next.Select(link => link.Step)), forward: true, step => Add(origins, step, origin));
		}

		var targets = new Dictionary<Step, List<string>>();
		foreach (var stage in flow.Steps.Where(step => !IsTransit(step) && step.Inputs.Length != 0).GroupBy(step => step.DeviceId))
			Trace(stage.SelectMany(step => step.Previous.Select(link => link.Step)), forward: false, step =>
				Add(targets, step, stage.Key));
		var drains = new HashSet<Step>(targets.Keys);
		Trace(outputs.SelectMany(output => output.Steps).Concat(flow.Steps.Where(step => graph.Buildings[step.DeviceId].Kind == BuildingKind.Warehouse)),
			forward: false, step => drains.Add(step));

		// A belt's three inlets share its output, but each crossing lane is independent.
		var incoming = flow.Inputs.Where(pair => graph.Buildings[pair.Key.Endpoint.DeviceId].Definition.IsTransport)
			.GroupBy(pair => TransitState(graph.Buildings[pair.Key.Endpoint.DeviceId], pair.Key.Endpoint));
		foreach (var lane in incoming)
		{
			var blocked = new SortedSet<string>(StringComparer.Ordinal);
			var blockedOrigins = new SortedSet<string>(StringComparer.Ordinal);
			var originCells = new HashSet<Vector2I>();
			var consumers = new SortedSet<string>(StringComparer.Ordinal);
			var usedInputs = new HashSet<int>();
			bool atDivergence = false;
			foreach (var (resourcePort, steps) in lane)
				foreach (var step in steps)
				{
					if (!origins.TryGetValue(step, out var feeds)) continue;
					usedInputs.Add(resourcePort.Endpoint.Port);
					if (targets.TryGetValue(step, out var stages)) consumers.UnionWith(stages);
					if (drains.Contains(step)) continue;
					blocked.Add(L10n.Text(ItemManager.Instance.GetInfo(resourcePort.ResourceId).Name));
					foreach (var feed in feeds)
					{
						blockedOrigins.Add(feed.Label);
						originCells.Add(feed.Cell);
					}
					// The first unsafe hop after a viable branch is actionable. Don't report
					// every downstream belt in a straight line for the same diverted item.
					atDivergence |= step.Previous.Any(link => drains.Contains(link.Step) && origins.ContainsKey(link.Step));
				}
			if (blocked.Count == 0 || consumers.Count == 0 || usedInputs.Count < 2 && !atDivergence) continue;
			string location = Location(lane.Key.DeviceId);
			if (lane.Key.Port >= 0) location = L10n.Format("game.lane", location, lane.Key.Port + 1);
			yield return new(location, string.Join(L10n.Text("game.text_611e05"), blockedOrigins), string.Join(L10n.Text("game.text_611e05"), blocked),
				string.Join(L10n.Text("game.text_611e05"), consumers.Select(Location)),
				consumers.Select(BoardCell).Concat(originCells).Prepend(BoardCell(lane.Key.DeviceId)).Distinct().ToArray());
		}

		string Location(string id)
		{
			var cell = BoardCell(id);
			string position = context.World.MapCoordinate(cell).ToString();
			int slash = id.IndexOf('/');
			return slash < 0 ? position : position + "/" + context.World.At(cell)!.Blueprint!.DeviceLocation(id.AsSpan(slash + 1), context.BlueprintResolver);
		}

		// The first component of a compiled device ID is always the placement on this board.
		static Vector2I BoardCell(string id)
		{
			int slash = id.IndexOf('/');
			var root = id.AsSpan(0, slash < 0 ? id.Length : slash);
			int comma = root.IndexOf(',');
			return new(int.Parse(root[..comma], CultureInfo.InvariantCulture), int.Parse(root[(comma + 1)..], CultureInfo.InvariantCulture));
		}

		bool IsTransit(Step step) => graph.Buildings[step.DeviceId].Definition.IsTransport || graph.Buildings[step.DeviceId].Kind == BuildingKind.Warehouse;

		void Trace(IEnumerable<Step> roots, bool forward, Action<Step> visit)
		{
			var seen = new HashSet<Step>();
			var queue = new Stack<Step>(roots);
			while (queue.TryPop(out var step))
			{
				if (!IsTransit(step) || !seen.Add(step)) continue;
				visit(step);
				foreach (var link in forward ? step.Next : step.Previous) queue.Push(link.Step);
			}
		}

		static void Add<T>(Dictionary<Step, List<T>> map, Step step, T value)
		{
			if (!map.TryGetValue(step, out var list)) map.Add(step, list = new());
			list.Add(value);
		}
	}

	private static void CheckChildReferences(BoxBlueprint child, string location, Vector2I boardCell, Func<string, BoxBlueprint?>? resolver,
		string? selfId, HashSet<string> stack, HashSet<string> validated, bool checkMissing, List<BlueprintDiagnostic> diagnostics)
	{
		if (child.Id == selfId || !stack.Add(child.Id))
		{
			Error(location, L10n.Format("game.cannot_contain_itself_choose_a_different_blueprint_for_the_box", child.DisplayName));
			return;
		}
		if (!validated.Contains(child.Id))
		{
			int before = diagnostics.Count;
			foreach (var building in child.Buildings)
			{
				var definition = MachineManager.Instance.GetInfo(building.Kind, building.Variant);
				if (!definition.IsBox && (!definition.RequiresRecipeSelection || building.SelectedRecipeId != null)) continue;
				string path = $"{location}/{BoxGeometry.MapCoordinate(new(building.X, building.Y), child.Level)}";
				if (definition.RequiresRecipeSelection)
				{
					Error(path, L10n.Format("game.choose_a_recipe_for", definition.Name));
					continue;
				}
				string? id = building.BlueprintId;
				if (id != null && (id == selfId || stack.Contains(id)))
				{
					Error(path, L10n.Text("game.this_box_uses_an_enclosing_blueprint_choose_a_different_one"));
					continue;
				}
				var next = string.IsNullOrEmpty(id) ? null : resolver?.Invoke(id);
				if (next == null)
				{
					// A directly assigned graph can stand alone if it already contains this nested placement.
					string prefix = string.Create(CultureInfo.InvariantCulture, $"{building.X},{building.Y}/");
					if (checkMissing || string.IsNullOrEmpty(id) || !child.Compiled.Devices.Any(device => device.Id.StartsWith(prefix, StringComparison.Ordinal)))
						Error(path, string.IsNullOrEmpty(id) ? L10n.Text("game.choose_a_blueprint_for_the_box") : L10n.Text("game.the_selected_blueprint_no_longer_exists_choose_another"));
					continue;
				}
				if (next.Id != id) Error(path, L10n.Text("game.box_blueprint_no_longer_matches_the_selection_select_it_again"));
				else if (next.Level != (building.Kind == BuildingKind.BoxLv1 ? 1 : 2) || next.Compiled.Version != CompiledBoxData.CurrentVersion)
					Error(path, next.Level != definition.BoxLevel
						? L10n.Format("game.box_needs_lv_is_lv", definition.BoxLevel, next.DisplayName, next.Level)
						: L10n.Format("game.is_unusable_open_and_save_it_again", next.DisplayName));
				else CheckChildReferences(next, path, boardCell, resolver, selfId, stack, validated, checkMissing: true, diagnostics);
			}
			if (checkMissing && diagnostics.Count == before) validated.Add(child.Id);
		}
		stack.Remove(child.Id);

		void Error(string path, string message) => diagnostics.Add(new(BlueprintDiagnosticSeverity.Error, L10n.Format("game.text_8ecc3d", path, message)) { Cells = [boardCell] });
	}

	private static bool TryLoadChild(BoxBlueprint child, out Dictionary<string, PlacedBuilding> devices)
	{
		devices = new(StringComparer.Ordinal);
		var compiled = child.Compiled;
		if (compiled.Version != CompiledBoxData.CurrentVersion || compiled.Devices.Count == 0 ||
			compiled.Inputs.Count + compiled.Outputs.Count == 0) return false;

		foreach (var device in compiled.Devices)
		{
			if (string.IsNullOrEmpty(device.Id) || !Enum.IsDefined(device.Layout.Kind) ||
				device.Layout.Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2 || device.Layout.BlueprintId != null ||
				(uint)device.Layout.Variant >= MachineManager.Instance.VariantCount(device.Layout.Kind) ||
				device.Layout.Kind == BuildingKind.Splitter && device.Layout.PriorityOutputPort is int priority &&
					(uint)priority >= MachineManager.Instance.GetInfo(BuildingKind.Splitter).OutputPorts.Count ||
				!PlacedBuilding.IsValidUploadTarget(device.Layout.Kind, device.Layout.UploadTargetSlot) ||
				!ValidTransportSettings(device.Layout) ||
				!devices.TryAdd(device.Id, device.Layout.Instantiate())) return false;
		}

		var inputs = new HashSet<CompiledEndpoint>();
		var outputs = new HashSet<CompiledEndpoint>();
		foreach (var edge in compiled.Edges)
			if (!ValidEndpoint(devices, edge.From, false) || !ValidEndpoint(devices, edge.To, true) ||
				!AcceptsSender(devices[edge.To.DeviceId], devices[edge.From.DeviceId]) ||
				!AllowsOutputItems(devices[edge.From.DeviceId], edge.From.Port, edge.ResourceIds) ||
				!outputs.Add(edge.From) || !inputs.Add(edge.To) ||
				edge.ResourceIds != null && edge.ResourceIds.Any(id => !ItemManager.Instance.TryGetInfo(id, out _))) return false;

		var coreIds = new HashSet<string>(StringComparer.Ordinal);
		var stageIds = new HashSet<string>(StringComparer.Ordinal);
		foreach (var core in compiled.Cores)
		{
			if (string.IsNullOrEmpty(core.Id) || !coreIds.Add(core.Id) || core.StageIds.Count == 0) return false;
			var recipes = new HashSet<string>(StringComparer.Ordinal);
			foreach (string id in core.StageIds)
			{
				if (!stageIds.Add(id) || !devices.TryGetValue(id, out var building) || building.Machine is not { } stage)
					return false;
				foreach (var option in stage.Recipes)
					if (option.Enabled && !recipes.Add(option.Recipe.Id)) return false;
			}
		}
		return stageIds.Count == devices.Values.Count(building => building.Machine != null) &&
			ValidBindings(devices, compiled.Inputs, compiled.ActiveInputPorts, inputs, child.Level, true) &&
			ValidBindings(devices, compiled.Outputs, compiled.ActiveOutputPorts, outputs, child.Level, false);
	}

	private static bool ValidBindings(Dictionary<string, PlacedBuilding> devices, List<MachinePortBinding> bindings,
		List<int> activePorts, HashSet<CompiledEndpoint> connected, int level, bool input)
	{
		var indexes = new HashSet<int>();
		foreach (var binding in bindings)
			if ((uint)binding.PortIndex >= 4 * level || !indexes.Add(binding.PortIndex) ||
				!ValidEndpoint(devices, binding.Endpoint, input) || !connected.Add(binding.Endpoint) ||
				!input && !AllowsOutputItems(devices[binding.Endpoint.DeviceId], binding.Endpoint.Port, binding.ResourceIds) ||
				!input && binding.ResourceIds.Count == 0 || binding.ResourceIds.Any(id => !ItemManager.Instance.TryGetInfo(id, out _))) return false;
		return activePorts.Count == indexes.Count && indexes.SetEquals(activePorts);
	}

	private static bool ValidEndpoint(Dictionary<string, PlacedBuilding> devices, CompiledEndpoint endpoint, bool input) =>
		!string.IsNullOrEmpty(endpoint.DeviceId) && devices.TryGetValue(endpoint.DeviceId, out var building) &&
		(uint)endpoint.Port < (input ? building.InputPorts.Count : building.OutputPorts.Count) && (input || building.IsOutputConfigured(endpoint.Port));

	private static bool ValidTransportSettings(BlueprintBuildingData layout)
	{
		if (layout.LogisticsInputOnly && layout.Kind != BuildingKind.Belt) return false;
		if (layout.Kind is not (BuildingKind.Splitter or BuildingKind.Warehouse))
			return layout.DisabledOutputMask == 0 && layout.SplitterFilters == null && layout.SplitterAllowlists == null;
		int count = MachineManager.Instance.GetInfo(layout.Kind).OutputPorts.Count;
		if ((layout.DisabledOutputMask >> count) != 0) return false;
		if (layout.Kind == BuildingKind.Warehouse) return layout.SplitterFilters == null && layout.SplitterAllowlists == null;
		return (layout.SplitterFilters == null || layout.SplitterFilters.Length == count &&
			layout.SplitterFilters.All(id => id == null || ItemManager.Instance.TryGetInfo(id, out _))) &&
			(layout.SplitterAllowlists == null || layout.SplitterAllowlists.Length == count &&
				layout.SplitterAllowlists.All(items => items == null || items.All(id => ItemManager.Instance.TryGetInfo(id, out _))));
	}

	private static bool AcceptsSender(PlacedBuilding receiver, PlacedBuilding sender) =>
		!receiver.LogisticsInputOnly || sender.Definition.IsTransport;

	private static bool AllowsOutputItems(PlacedBuilding sender, int port, IReadOnlyList<string>? items) =>
		sender.Kind != BuildingKind.Splitter || sender.GetOutputAllowlist(port) is not { } allowlist ||
		items != null && items.All(allowlist.Contains);

	private static bool CanTransit(PlacedBuilding building, int input, int output, string item) => building.Kind switch
	{
		BuildingKind.Belt => true,
		BuildingKind.Splitter => building.IsOutputEnabled(output) && building.AllowsOutputItem(output, item),
		BuildingKind.Crossing => input == output,
		BuildingKind.Warehouse => building.IsOutputEnabled(output) && building.GetOutputFilter(output) == item,
		_ => false,
	};

	private static List<BoundaryResource> CollectBoundaryPorts(BuildingPort[] boundary, Dictionary<BuildingPort, MappedPort> geometry,
		Dictionary<ResourcePort, List<Step>> flow, string[] itemIds, IReadOnlyDictionary<int, string[]>? admissionOverrides = null)
	{
		var result = new List<BoundaryResource>();
		for (int i = 0; i < boundary.Length; i++)
		{
			if (!geometry.TryGetValue(boundary[i], out var port)) continue;
			string[]? configured = null;
			admissionOverrides?.TryGetValue(i, out configured);
			foreach (string item in itemIds)
			{
				var key = new ResourcePort(port.Endpoint, item);
				if (flow.TryGetValue(key, out var steps) && (configured != null
					? configured.Contains(item) : port.ResourceIds == null || port.ResourceIds.Contains(item)))
					result.Add(new(i, key, steps));
			}
		}
		return result;
	}

	private static List<MachinePortBinding> ToBindings(IEnumerable<BoundaryResource> ports) => ports.GroupBy(port => port.Index)
		.Select(group => new MachinePortBinding
		{
			PortIndex = group.Key,
			Endpoint = group.First().Port.Endpoint,
			ResourceIds = group.Select(port => port.Port.ResourceId).ToList(),
		}).ToList();

	// Reach a fixed point from actual sources or exposed inlets. Empty loops cannot bootstrap themselves.
	private static HashSet<Step> FindAvailableSteps(List<Step> steps, IReadOnlyList<BoundaryResource> inputs)
	{
		var exterior = new HashSet<Link>();
		foreach (var input in inputs)
			foreach (var step in input.Steps) exterior.Add(new(step, input.Port.ResourceId));
		var available = new HashSet<Step>();
		bool changed;
		do
		{
			changed = false;
			foreach (var step in steps)
			{
				if (available.Contains(step)) continue;
				if (step.Inputs.All(resource => exterior.Contains(new(step, resource)) ||
					step.Previous.Any(link => link.ResourceId == resource && available.Contains(link.Step))))
					changed |= available.Add(step);
			}
		} while (changed);
		return available;
	}

	private static HashSet<Step> Reach(IEnumerable<Step> roots, HashSet<Step> available, bool forward)
	{
		var reached = new HashSet<Step>();
		var pending = new Stack<Step>(roots);
		while (pending.TryPop(out var step))
		{
			if (!available.Contains(step) || !reached.Add(step)) continue;
			foreach (var link in forward ? step.Next : step.Previous) pending.Push(link.Step);
		}
		return reached;
	}

	private static int CountConnectedBuildings(List<BoundaryResource> inputs, List<BoundaryResource> outputs, HashSet<Step> steps)
	{
		var reachable = Reach(inputs.SelectMany(port => port.Steps), steps, forward: true);
		reachable.UnionWith(Reach(outputs.SelectMany(port => port.Steps), steps, forward: false));
		return reachable.Select(step => TopLevelId(step.DeviceId)).Distinct(StringComparer.Ordinal).Count();

		static string TopLevelId(string id)
		{
			int delimiter = id.IndexOf('/');
			return delimiter < 0 ? id : id[..delimiter];
		}
	}

	// Follow one cargo through logistics, stopping at the first processing stage. A missing
	// second ingredient prevents that stage from running, not the first ingredient from arriving.
	private static List<CoreLink> BuildCoreLinks(AvailabilityGraph flow, Dictionary<string, string> stageCores)
	{
		var links = new HashSet<CoreLink>();
		var visited = new HashSet<Step>(); // Each transit step is specific to one inlet and item.
		var pending = new Stack<Link>();
		foreach (var source in flow.Steps.Where(step => step.Next.Count != 0 && stageCores.ContainsKey(step.DeviceId))
			.GroupBy(step => stageCores[step.DeviceId], StringComparer.Ordinal))
		{
			visited.Clear();
			foreach (var producer in source)
				foreach (var hop in producer.Next) pending.Push(hop);
			while (pending.TryPop(out var hop))
			{
				if (stageCores.TryGetValue(hop.Step.DeviceId, out var target))
				{
					if (target != source.Key) links.Add(new(source.Key, target, hop.ResourceId));
				}
				else if (visited.Add(hop.Step))
					foreach (var next in hop.Step.Next) pending.Push(next);
			}
		}
		return links.OrderBy(link => link.FromCoreId, StringComparer.Ordinal).ThenBy(link => link.ToCoreId, StringComparer.Ordinal)
			.ThenBy(link => link.ResourceId, StringComparer.Ordinal).ToList();
	}

	private sealed class CoreNode
	{
		public int Inputs { get; set; }
		public int Outputs { get; set; }
		public CompiledEdge? Next { get; set; }
	}

	private static List<CompiledCore> BuildCores(LayoutGraph graph, AvailabilityGraph flow,
		List<MachinePortBinding> inputs, List<MachinePortBinding> outputs)
	{
		var nodes = new Dictionary<CompiledEndpoint, CoreNode>();
		var nativeStageIds = graph.Buildings.Where(pair => pair.Value.Machine != null && !pair.Key.Contains('/'))
			.Select(pair => pair.Key).OrderBy(id => id, StringComparer.Ordinal).ToArray();
		foreach (var edge in graph.Edges)
		{
			var from = GetNode(edge.From);
			if (edge.ResourceIds is { Count: 0 }) continue;
			from.Outputs++;
			from.Next = edge;
			GetNode(edge.To).Inputs++;
		}
		foreach (var input in inputs) GetNode(input.Endpoint).Inputs++;
		foreach (var output in outputs) GetNode(output.Endpoint).Outputs++;

		var nextStage = new Dictionary<string, string>(StringComparer.Ordinal);
		var previousStage = new HashSet<string>(StringComparer.Ordinal);
		foreach (string id in nativeStageIds)
		{
			var found = Follow(id);
			if (found == null) continue;
			nextStage.Add(id, found);
			previousStage.Add(found);
		}

		var cores = new List<CompiledCore>(graph.ChildCores);
		var assigned = new HashSet<string>(StringComparer.Ordinal);
		foreach (string id in nativeStageIds)
			if (!previousStage.Contains(id)) AddChain(id);
		// A closed component with no head is not a serial chain.
		foreach (string id in nativeStageIds)
			if (assigned.Add(id)) cores.Add(new(id, new() { id }));
		cores.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
		return cores;

		CoreNode GetNode(CompiledEndpoint port)
		{
			var key = TransitState(graph.Buildings[port.DeviceId], port);
			if (!nodes.TryGetValue(key, out var node)) nodes.Add(key, node = new());
			return node;
		}

		string? Follow(string id)
		{
			var visited = new HashSet<CoreNode>();
			var items = graph.Buildings[id].Machine!.Recipes.Where(option => option.Enabled).SelectMany(option => option.Outputs)
				.Select(output => output.Item.Id).ToHashSet(StringComparer.Ordinal);
			int input = -1;
			var node = GetNode(new(id, 0));
			while (node.Outputs == 1 && node.Next is { } edge && visited.Add(node))
			{
				if (edge.ResourceIds != null) items.IntersectWith(edge.ResourceIds);
				if (input >= 0)
					items.RemoveWhere(item => !CanTransit(graph.Buildings[edge.From.DeviceId], input, edge.From.Port, item));
				if (items.Count == 0) break;
				var to = edge.To;
				node = GetNode(to);
				if (node.Inputs != 1 || visited.Contains(node)) break;
				var building = graph.Buildings[to.DeviceId];
				if (building.Machine != null)
					return !to.DeviceId.Contains('/') && items.Any(item => flow.Inputs.ContainsKey(new(to, item))) ? to.DeviceId : null;
				if (!building.Definition.IsTransport) break;
				input = to.Port;
			}
			return null;
		}

		void AddChain(string id)
		{
			var recipes = new HashSet<string>(StringComparer.Ordinal);
			var chain = new List<string>();
			string? stageId = id;
			while (stageId != null && assigned.Add(stageId))
			{
				var stageRecipes = graph.Buildings[stageId].Machine!.Recipes;
				if (stageRecipes.Any(option => option.Enabled && recipes.Contains(option.Recipe.Id))) FinishCore();
				chain.Add(stageId);
				foreach (var option in stageRecipes)
					if (option.Enabled) recipes.Add(option.Recipe.Id);
				nextStage.TryGetValue(stageId, out stageId);
			}
			FinishCore();

			void FinishCore()
			{
				if (chain.Count == 0) return;
				cores.Add(new(chain[0], chain));
				chain = new();
				recipes.Clear();
			}
		}
	}

	private static CompiledEndpoint TransitState(PlacedBuilding building, CompiledEndpoint port) =>
		building.Kind == BuildingKind.Crossing ? port : port with { Port = -1 };

	private static List<CoreBoundaryRoute> BuildEntryRoutes(LayoutGraph graph, Dictionary<ResourcePort, List<Step>> admissibleInputs,
		List<MachinePortBinding> inputs, Dictionary<string, string> stageCores)
	{
		var edges = graph.Edges.ToDictionary(edge => edge.From);
		var routes = new List<CoreBoundaryRoute>();
		var visited = new HashSet<CompiledEndpoint>();
		var path = new List<CompiledEdge>();
		foreach (var input in inputs)
			foreach (string item in input.ResourceIds)
			{
				var first = graph.Buildings[input.Endpoint.DeviceId].Definition;
				Visit(input.PortIndex, item, input.Endpoint, first.IsTransport ? first.HalfTransferTicks : 0);
			}
		return routes;

		void Visit(int port, string item, CompiledEndpoint endpoint, int delayTicks)
		{
			var building = graph.Buildings[endpoint.DeviceId];
			if (building.Machine is { } stage)
			{
				int slot = stage.InputSlotFor(item);
				if (slot >= 0 && admissibleInputs.ContainsKey(new(endpoint, item)))
					routes.Add(new(port, item, stageCores[endpoint.DeviceId], endpoint.DeviceId, slot, new List<CompiledEdge>(path)) { DelayTicks = delayTicks });
				return;
			}
			var state = TransitState(building, endpoint);
			if (!visited.Add(state)) return;
			for (int output = 0; output < building.OutputPorts.Count; output++)
			{
				if (!CanTransit(building, endpoint.Port, output, item) ||
					!edges.TryGetValue(new(endpoint.DeviceId, output), out var edge) ||
					edge.ResourceIds != null && !edge.ResourceIds.Contains(item)) continue;
				path.Add(edge);
				int internalTicks = building.Definition.IsTransport ? building.Definition.HalfTransferTicks : 0;
				Visit(port, item, edge.To, delayTicks + building.Definition.TravelTicksTo(graph.Buildings[edge.To.DeviceId].Definition) + internalTicks);
				path.RemoveAt(path.Count - 1);
			}
			visited.Remove(state);
		}
	}

	private static List<CoreBoundaryRoute> BuildExitRoutes(LayoutGraph graph, Dictionary<ResourcePort, List<Step>> admissibleOutputs,
		List<BoundaryResource> outputs, Dictionary<string, string> stageCores, HashSet<Step> available)
	{
		var incoming = graph.Edges.ToDictionary(edge => edge.To);
		var routes = new List<CoreBoundaryRoute>();
		var visited = new HashSet<CompiledEndpoint>();
		var path = new List<CompiledEdge>();
		foreach (var output in outputs) Visit(output.Index, output.Port.ResourceId, output.Port.Endpoint, 0);
		return routes;

		// Walk backwards from the exposed outlet, but store edges in shipment order.
		void Visit(int port, string item, CompiledEndpoint endpoint, int delayTicks)
		{
			var building = graph.Buildings[endpoint.DeviceId];
			if (building.Machine is { } stage)
			{
				if (!admissibleOutputs.TryGetValue(new(endpoint, item), out var producers) || !producers.Any(available.Contains)) return;
				int slot = stage.OutputSlotFor(item);
				if (slot >= 0)
				{
					var edges = new CompiledEdge[path.Count];
					for (int j = 0; j < edges.Length; j++) edges[j] = path[edges.Length - 1 - j];
					routes.Add(new(port, item, stageCores[endpoint.DeviceId], endpoint.DeviceId, slot, edges) { DelayTicks = delayTicks });
				}
				return;
			}
			var state = TransitState(building, endpoint);
			if (!visited.Add(state)) return;
			for (int input = 0; input < building.InputPorts.Count; input++)
			{
				if (!CanTransit(building, input, endpoint.Port, item) ||
					!incoming.TryGetValue(new(endpoint.DeviceId, input), out var edge) ||
					edge.ResourceIds != null && !edge.ResourceIds.Contains(item)) continue;
				path.Add(edge);
				var from = graph.Buildings[edge.From.DeviceId];
				var destination = graph.Buildings[edge.To.DeviceId];
				int delay = from.Definition.TravelTicksTo(destination.Definition);
				if (destination.Definition.IsTransport) delay += destination.Definition.HalfTransferTicks;
				Visit(port, item, edge.From, delayTicks + delay);
				path.RemoveAt(path.Count - 1);
			}
			visited.Remove(state);
		}
	}

	private static string DescribeBoundaryFailure(FactoryWorld world, int level, BuildingPort[] boundary, LayoutGraph graph,
		List<BoundaryResource> inputs, List<BoundaryResource> outputs)
	{
		var reasons = new List<string>();
		for (int i = 0; i < boundary.Length; i++)
		{
			var port = boundary[i];
			var building = world.At(port.Cell);
			string reason;
			if (building == null) reason = L10n.Text("game.empty_cell");
			else
			{
				var details = new List<string>();
				if (graph.Inputs.ContainsKey(port)) details.Add(inputs.Any(input => input.Index == i)
					? L10n.Text("game.inlet_does_not_reach_a_working_seller_research_station_or_outlet") : L10n.Text("game.inlet_accepts_no_items"));
				if (graph.Outputs.ContainsKey(port)) details.Add(outputs.Any(output => output.Index == i)
					? L10n.Text("game.line_lacks_a_supply_source_or_recipe_ingredients") : L10n.Text("game.outlet_has_nothing_to_supply"));
				reason = details.Count != 0 ? string.Join(L10n.Text("game.text_611e05"), details) : building.Definition.IsBox
					? L10n.Text("game.nested_blueprint_has_no_open_port_on_this_side") : L10n.Text("game.no_port_faces_the_boundary");
			}
			reasons.Add(L10n.Format("game.text", BoxGeometry.PortLabel(level, i), world.MapCoordinate(port.Cell), reason));
		}
		return L10n.Format("game.no_connected_line_check_the_boundary_ports", string.Join(L10n.Text("game.text_207da6"), reasons));
	}

	private enum CatalogEra { Current, BeforeCargoDrive, BeforeIris, BeforeEngines }

	// Exit routes are a derived readout: adding them must not invalidate running box instances.
	private static string ComputeRevision(CompiledBoxData data, bool previousSlotLists = false, bool legacyPurchaseSelection = false,
		CatalogEra era = CatalogEra.Current, bool copperPlateCatalog = false)
	{
		var payload = JsonSerializer.SerializeToNode(new
		{
			data.Version, data.Devices, data.Edges, data.Inputs, data.Outputs, data.Cores, data.EntryRoutes,
		})!;
		// Keep the original revision for semantically identical old singleton filters, including property order.
		foreach (var device in payload["Devices"]!.AsArray())
		{
			var layout = device!["Layout"]!.AsObject();
			if (layout["SplitterAllowlists"] is not System.Text.Json.Nodes.JsonArray lists ||
				lists.Any(list => list != null && list.AsArray().Count != 1)) continue;
			var filters = new System.Text.Json.Nodes.JsonArray();
			foreach (var list in lists) filters.Add(list?[0]?.DeepClone());
			int index = layout.IndexOf("SplitterAllowlists");
			layout.Remove("SplitterAllowlists");
			layout.Insert(index, "SplitterFilters", filters);
		}
		if (previousSlotLists || legacyPurchaseSelection)
			foreach (var device in payload["Devices"]!.AsArray())
			{
				var layout = device!["Layout"]!.AsObject();
				if (layout["SelectedRecipeId"] != null) return ""; // Old boxes never pinned production recipes.
				int index = layout.IndexOf("InputSlotFilters");
				var filters = layout["InputSlotFilters"] as System.Text.Json.Nodes.JsonArray;
				layout.Remove("InputSlotFilters");
				if (previousSlotLists)
				{
					var lists = filters == null ? null : new System.Text.Json.Nodes.JsonArray();
					if (filters != null) foreach (var id in filters)
						lists!.Add(id == null ? new System.Text.Json.Nodes.JsonArray() : new System.Text.Json.Nodes.JsonArray(id.DeepClone()));
					layout.Insert(index, "InputSlotAcceptedItemIds", lists);
				}
				else if (filters is { Count: > 0 } && layout["Kind"]!.GetValue<int>() == (int)BuildingKind.Buyer)
					layout["PurchaseItemId"] = filters[0]?.DeepClone();
			}
		if (era != CatalogEra.Current) RemoveNewResources(payload, era);

		var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
		if (!copperPlateCatalog) return Convert.ToHexString(SHA256.HashData(bytes));
		// v19 hashed the same ordered graph with copper_plate in its item and sale IDs.
		// Hash the replacement tokens directly: no second graph or expanded JSON buffer.
		ReadOnlySpan<byte> remaining = bytes;
		ReadOnlySpan<byte> suffix = "copper_wire\""u8;
		int at = remaining.IndexOf(suffix);
		if (at < 0) return Convert.ToHexString(SHA256.HashData(bytes));
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		do
		{
			bool isId = remaining[..at].EndsWith("\""u8) || remaining[..at].EndsWith("\"sale:"u8);
			hash.AppendData(remaining[..at]);
			hash.AppendData(isId ? "copper_plate\""u8 : suffix);
			remaining = remaining[(at + suffix.Length)..];
			at = remaining.IndexOf(suffix);
		} while (at >= 0);
		hash.AppendData(remaining);
		return Convert.ToHexString(hash.GetHashAndReset());
	}

	// Widening a transport lane to accept new resources does not change the saved legacy cargo.
	private static void RemoveNewResources(System.Text.Json.Nodes.JsonNode payload, CatalogEra era)
	{
		foreach (var name in new[] { "Inputs", "Outputs" })
			foreach (var port in payload[name]!.AsArray()) RemoveIds(port!["ResourceIds"]);
		foreach (var edge in payload["Edges"]!.AsArray()) RemoveIds(edge!["ResourceIds"]);
		var routes = payload["EntryRoutes"]!.AsArray();
		for (int i = routes.Count - 1; i >= 0; i--)
		{
			var route = routes[i]!;
			if (IsNewResource(route["ResourceId"])) routes.RemoveAt(i);
			else foreach (var edge in route["Edges"]!.AsArray()) RemoveIds(edge!["ResourceIds"]);
		}

		void RemoveIds(System.Text.Json.Nodes.JsonNode? ids)
		{
			if (ids == null) return;
			var list = ids.AsArray();
			for (int i = list.Count - 1; i >= 0; i--)
				if (IsNewResource(list[i])) list.RemoveAt(i);
		}

		bool IsNewResource(System.Text.Json.Nodes.JsonNode? id) => id?.GetValue<string>() switch
		{
			"opposed_crystal_core" or InstallationParts.SmallEngineId => true,
            "engine_housing" => era is CatalogEra.BeforeIris or CatalogEra.BeforeEngines,
			FoldingEngines.Level1Id or FoldingEngines.Level2Id or "industrial_diamond" or "array_tuner" => era == CatalogEra.BeforeEngines,
			_ => false,
		};
	}

	internal static void UpgradeInstalledUploader(CompiledBoxData data)
	{
		var graph = new LayoutGraph();
		foreach (var device in data.Devices)
		{
			if (device.Layout.HasLegacyUploaderSlots) device.Layout.InputSlotFilters = [null, null];
			graph.Buildings.Add(device.Id, device.Layout.Instantiate());
		}
		graph.Edges.AddRange(data.Edges); // Retain installed restrictions, especially at nested boundaries.
		var items = ItemManager.Instance.ItemIds.Order(StringComparer.Ordinal).ToArray();
		var flow = new AvailabilityGraph(graph, items);
		var cores = data.Cores.SelectMany(core => core.StageIds.Select(id => (id, core.Id))).ToDictionary(p => p.id, p => p.Id);
		// Only widen implicit admission where the new cargo can actually reach an uploader.
		var candidates = data.Inputs.Select(p => new MachinePortBinding { PortIndex = p.PortIndex, Endpoint = p.Endpoint,
			ResourceIds = p.ExplicitAdmission ? p.ResourceIds : items.ToList() }).ToList();
		var routes = BuildEntryRoutes(graph, flow.Inputs, candidates, cores);
		foreach (var port in data.Inputs)
		{
			if (port.ExplicitAdmission) continue;
			var allowed = port.ResourceIds.ToHashSet(StringComparer.Ordinal);
			foreach (var route in routes)
				if (route.PortIndex == port.PortIndex && graph.Buildings[route.StageId].Kind == BuildingKind.Uploader) allowed.Add(route.ResourceId);
			port.ResourceIds = items.Where(allowed.Contains).ToList();
		}
		data.EntryRoutes = routes.Where(route => data.Inputs.Exists(p => p.PortIndex == route.PortIndex && p.ResourceIds.Contains(route.ResourceId))).ToList();
		data.Revision = ComputeRevision(data);
	}

	// Reuse an old uploader instance only if its saved layout still matches the
	// rebuilt library graph. Implicit cargo admission may widen, not move or narrow a link.
	internal static void PreserveUploaderRevision(CompiledBoxData old, CompiledBoxData current)
	{
		if (old.Version != CompiledBoxData.CurrentVersion || old.Version != current.Version ||
			old.Devices.Count != current.Devices.Count || old.Edges.Count != current.Edges.Count ||
			!old.Devices.Any(d => d.Layout.HasLegacyUploaderSlots) ||
			(old.Revision != ComputeRevision(old) && old.Revision != ComputeRevision(old, copperPlateCatalog: true))) return;
		for (int i = 0; i < old.Devices.Count; i++)
		{
			var previous = old.Devices[i];
			var next = current.Devices[i];
			if (previous.Id != next.Id) return;
			var layout = previous.Layout.Copy();
			if (layout.HasLegacyUploaderSlots) layout.InputSlotFilters = [null, null];
			if (JsonSerializer.Serialize(layout) != JsonSerializer.Serialize(next.Layout)) return;
		}
		for (int i = 0; i < old.Edges.Count; i++)
		{
			var before = old.Edges[i];
			var after = current.Edges[i];
			if (before.From != after.From || before.To != after.To || after.ResourceIds != null &&
				(before.ResourceIds == null || before.ResourceIds.Any(id => !after.ResourceIds.Contains(id)))) return;
		}
		if (PortsCompatible(old.Inputs, current.Inputs) && PortsCompatible(old.Outputs, current.Outputs))
			current.LegacyUploaderRevision = old.Revision;

		static bool PortsCompatible(List<MachinePortBinding> before, List<MachinePortBinding> after)
		{
			foreach (var port in before)
			{
				var next = after.Find(p => p.PortIndex == port.PortIndex);
				if (next == null || next.Endpoint != port.Endpoint || next.ExplicitAdmission != port.ExplicitAdmission ||
					(port.ExplicitAdmission ? !next.ResourceIds.SequenceEqual(port.ResourceIds) : port.ResourceIds.Any(id => !next.ResourceIds.Contains(id)))) return false;
			}
			return after.All(port => !port.ExplicitAdmission || before.Exists(p => p.PortIndex == port.PortIndex));
		}
	}

	internal static bool MatchesPreviousRevision(CompiledBoxData data, string revision) =>
		!string.IsNullOrEmpty(revision) && (data.LegacyUploaderRevision == revision || data.PreTargetedUploadRevision == revision ||
		data.PreBackpackUploadRevision == revision || data.PreWildcardStudyRevision == revision || data.PreCargoDriveRevision == revision ||
		data.PreAutoSaleRevision == revision ||
		ComputeRevision(data, copperPlateCatalog: true) == revision ||
		ComputeRevision(data, era: CatalogEra.BeforeCargoDrive, copperPlateCatalog: true) == revision ||
		ComputeRevision(data, era: CatalogEra.BeforeCargoDrive) == revision ||
		ComputeRevision(data, era: CatalogEra.BeforeIris) == revision || ComputeRevision(data, era: CatalogEra.BeforeEngines) == revision ||
		ComputeRevision(data, previousSlotLists: true) == revision || ComputeRevision(data, legacyPurchaseSelection: true) == revision ||
		ComputeRevision(data, previousSlotLists: true, era: CatalogEra.BeforeCargoDrive) == revision ||
		ComputeRevision(data, legacyPurchaseSelection: true, era: CatalogEra.BeforeCargoDrive) == revision ||
		ComputeRevision(data, previousSlotLists: true, era: CatalogEra.BeforeIris) == revision ||
		ComputeRevision(data, legacyPurchaseSelection: true, era: CatalogEra.BeforeIris) == revision ||
		ComputeRevision(data, previousSlotLists: true, era: CatalogEra.BeforeEngines) == revision ||
		ComputeRevision(data, legacyPurchaseSelection: true, era: CatalogEra.BeforeEngines) == revision);
}
