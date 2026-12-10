#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

/// <summary>Compiles physical blueprint connections into native devices, cores, and boundary bindings.</summary>
public static class BlueprintCompiler
{
	public sealed record CompileResult(bool Ok, string Message, CompiledBoxData Compiled);

	private readonly record struct MappedPort(CompiledEndpoint Endpoint, List<string>? ResourceIds);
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

		public void AddDevice(string id, PlacedBuilding building)
		{
			Buildings.Add(id, building);
			Devices.Add(new(id, BlueprintBuildingData.Snapshot(building)));
		}

		public void AddNative(string id, PlacedBuilding building)
		{
			AddDevice(id, building);
			for (int i = 0; i < building.InputPorts.Count; i++) Inputs.Add(building.InputPorts[i], new(new(id, i), null));
			for (int i = 0; i < building.OutputPorts.Count; i++) Outputs.Add(building.OutputPorts[i], new(new(id, i), null));
		}

		public void AddChild(string id, PlacedBuilding box, CompiledBoxData child, Dictionary<string, PlacedBuilding> buildings)
		{
			string prefix = id + "/";
			foreach (var device in child.Devices) AddDevice(prefix + device.Id, buildings[device.Id]);
			foreach (var edge in child.Edges)
				Edges.Add(new(Prefix(edge.From), Prefix(edge.To), edge.ResourceIds == null ? null : new(edge.ResourceIds)));
			foreach (var core in child.Cores)
				ChildCores.Add(new(prefix + core.Id, core.StageIds.Select(stage => prefix + stage).ToList()));
			// Port index is in the child's untransformed order. Port geometry on the box is already transformed.
			foreach (var binding in child.Inputs)
				Inputs.Add(box.InputPorts[binding.PortIndex], new(Prefix(binding.Endpoint), binding.ResourceIds));
			foreach (var binding in child.Outputs)
				Outputs.Add(box.OutputPorts[binding.PortIndex], new(Prefix(binding.Endpoint), binding.ResourceIds));

			CompiledEndpoint Prefix(CompiledEndpoint endpoint) => new(prefix + endpoint.DeviceId, endpoint.Port);
		}

		public void ConnectPorts()
		{
			foreach (var (geometry, output) in Outputs)
			{
				if (!Inputs.TryGetValue(geometry.Opposite, out var input)) continue;
				var ids = output.ResourceIds ?? input.ResourceIds;
				Edges.Add(new(output.Endpoint, input.Endpoint, ids == null ? null : ids
					.Where(id => output.ResourceIds == null || input.ResourceIds == null || input.ResourceIds.Contains(id))
					.ToList()));
			}
		}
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
						if (!option.Enabled) continue;
						var step = AddStep(id, ItemResources(option.Inputs), ItemResources(option.Outputs));
						for (int input = 0; input < building.InputPorts.Count; input++) Bind(Inputs, step, input, step.Inputs);
						for (int output = 0; output < building.OutputPorts.Count; output++) Bind(Outputs, step, output, step.Outputs);
					}
				}
				else if (building.Definition.SourceItemId is string supply)
				{
					var step = AddStep(id, Array.Empty<string>(), new[] { supply }, isSupply: true);
					Bind(Outputs, step, 0, step.Outputs);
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
		string? selfBlueprintId = null)
	{
		int expectedSize = BoxGeometry.InteriorSize(boxLevel);
		if (boxLevel is not (1 or 2)) return Fail($"不支持 Lv.{boxLevel} 蓝图。", world.Buildings.Count);
		if (world.Width != expectedSize || world.Height != expectedSize)
			return Fail($"蓝图尺寸不匹配：期望 {expectedSize}×{expectedSize}。", world.Buildings.Count);
		if (world.Buildings.Count == 0) return Fail("蓝图为空，请先放置建筑。", 0);

		var graph = new LayoutGraph();
		int installationCost = 0;
		var checkedReferences = new HashSet<string>(StringComparer.Ordinal);
		// Preserve placement order for same-tick arbitration, while IDs depend only on positions.
		foreach (var building in world.Buildings)
		{
			installationCost += building.Definition.PlacementPrice;
			string id = string.Create(CultureInfo.InvariantCulture, $"{building.Cell.X},{building.Cell.Y}");
			if (!building.Definition.IsBox)
			{
				graph.AddNative(id, building);
				continue;
			}
			if (building.Blueprint is not { } child)
				return Fail($"盒子 ({id}) 未绑定有效蓝图。", world.Buildings.Count);

			string? error = CheckChildReferences(child, blueprintResolver, selfBlueprintId,
				new HashSet<string>(StringComparer.Ordinal), checkedReferences, blueprintResolver?.Invoke(child.Id) != null);
			if (error != null) return Fail($"盒子 ({id})：{error}", world.Buildings.Count);
			if (child.Level != building.Definition.BoxLevel || !TryLoadChild(child, out var devices))
				return Fail($"盒子 ({id}) 的子蓝图「{child.Name}」没有有效的编译产线，请检查并重新保存子蓝图。", world.Buildings.Count);
			graph.AddChild(id, building, child.Compiled, devices);
			installationCost += child.Compiled.InstallationCost;
		}
		graph.ConnectPorts();

		var itemIds = ItemManager.Instance.ItemIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
		var flow = new AvailabilityGraph(graph, itemIds);
		var boundary = BoxGeometry.InteriorPorts(boxLevel);
		var candidatesIn = CollectBoundaryPorts(boundary, graph.Inputs, flow.Inputs, itemIds);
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
				bool useful = !processingInputs.Contains(input.Index) ||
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
			if (processingOutputs.Contains(output.Index) &&
				!upstream.Any(step => graph.Buildings[step.DeviceId].Machine != null || step.IsSupply)) continue;
			activeOutputSet.Add(output);
			exitAvailable.UnionWith(upstream);
		}
		var activeOutputs = candidatesOut.Where(activeOutputSet.Contains).ToList();

		int total = world.Buildings.Count;
		if (activeInputs.Count == 0 && activeOutputs.Count == 0)
			return Fail(DescribeBoundaryFailure(world, boxLevel, boundary, graph, candidatesIn, candidatesOut), total);

		var inputs = ToBindings(activeInputs);
		var outputs = ToBindings(activeOutputs);
		var cores = BuildCores(graph, flow, inputs, outputs);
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
			EntryRoutes = BuildEntryRoutes(graph, flow.Inputs, inputs, stageCores),
			ExitRoutes = BuildExitRoutes(graph, flow.Outputs, activeOutputs, stageCores, exitAvailable),
			Inputs = inputs,
			Outputs = outputs,
			ActiveInputPorts = inputs.Select(binding => binding.PortIndex).ToList(),
			ActiveOutputPorts = outputs.Select(binding => binding.PortIndex).ToList(),
			ConnectedBuildingCount = connected,
			TotalBuildingCount = total,
			InstallationCost = installationCost,
			Summary = $"连通 {connected}/{total} 建筑 · {inputs.Count} 入口 / {outputs.Count} 出口 · {cores.Count} 加工核心 · 安装 ¥{installationCost}",
		};
		compiled.Revision = ComputeRevision(compiled);
		return new(true, $"扫描成功：{compiled.Summary}", compiled);
	}

	private static CompileResult Fail(string message, int total) => new(false, message, new()
	{
		TotalBuildingCount = total,
		Summary = $"已放置 {total} 个建筑，无有效连通产线",
	});

	private static string? CheckChildReferences(BoxBlueprint child, Func<string, BoxBlueprint?>? resolver,
		string? selfId, HashSet<string> stack, HashSet<string> validated, bool checkMissing)
	{
		if (child.Id == selfId || !stack.Add(child.Id)) return "检测到循环嵌套蓝图，无法保存。";
		if (!validated.Contains(child.Id))
		{
			foreach (var building in child.Buildings)
			{
				if (building.Kind is not (BuildingKind.BoxLv1 or BuildingKind.BoxLv2)) continue;
				string? id = building.BlueprintId;
				if (id != null && (id == selfId || stack.Contains(id))) return "检测到循环嵌套蓝图，无法保存。";
				var next = string.IsNullOrEmpty(id) ? null : resolver?.Invoke(id);
				if (next == null)
				{
					// A directly assigned graph can stand alone if it already contains this nested placement.
					string prefix = string.Create(CultureInfo.InvariantCulture, $"{building.X},{building.Y}/");
					if (checkMissing || string.IsNullOrEmpty(id) || !child.Compiled.Devices.Any(device => device.Id.StartsWith(prefix, StringComparison.Ordinal)))
						return $"子蓝图「{child.Name}」中 ({building.X},{building.Y}) 引用的蓝图「{id ?? "未绑定"}」不存在。";
					continue;
				}
				if (next.Id != id) return $"子蓝图「{child.Name}」中的引用「{id}」返回了不匹配的蓝图标识。";
				if (CheckChildReferences(next, resolver, selfId, stack, validated, checkMissing: true) is string error) return error;
				if (next.Level != (building.Kind == BuildingKind.BoxLv1 ? 1 : 2) ||
					next.Compiled.Version != CompiledBoxData.CurrentVersion)
					return $"子蓝图「{child.Name}」中 ({building.X},{building.Y}) 的蓝图「{next.Name}」未有效编译或与盒子等级不符。";
			}
			if (checkMissing) validated.Add(child.Id);
		}
		stack.Remove(child.Id);
		return null;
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
				(uint)device.Layout.Variant >= BuildingCatalog.VariantCount(device.Layout.Kind, freeBuild: true) ||
				device.Layout.Kind == BuildingKind.Splitter && device.Layout.PriorityOutputPort is int priority &&
					(uint)priority >= BuildingCatalog.Get(BuildingKind.Splitter).OutputPorts.Count ||
				!devices.TryAdd(device.Id, device.Layout.Instantiate())) return false;
		}

		var inputs = new HashSet<CompiledEndpoint>();
		var outputs = new HashSet<CompiledEndpoint>();
		foreach (var edge in compiled.Edges)
			if (!ValidEndpoint(devices, edge.From, false) || !ValidEndpoint(devices, edge.To, true) ||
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
				binding.ResourceIds.Count == 0 || binding.ResourceIds.Any(id => !ItemManager.Instance.TryGetInfo(id, out _))) return false;
		return activePorts.Count == indexes.Count && indexes.SetEquals(activePorts);
	}

	private static bool ValidEndpoint(Dictionary<string, PlacedBuilding> devices, CompiledEndpoint endpoint, bool input) =>
		!string.IsNullOrEmpty(endpoint.DeviceId) && devices.TryGetValue(endpoint.DeviceId, out var building) &&
		(uint)endpoint.Port < (input ? building.InputPorts.Count : building.OutputPorts.Count);

	private static bool CanTransit(PlacedBuilding building, int input, int output, string item) => building.Kind switch
	{
		BuildingKind.Belt or BuildingKind.Splitter => true,
		BuildingKind.Crossing => input == output,
		BuildingKind.Warehouse => building.GetOutputFilter(output) == item,
		_ => false,
	};

	private static List<BoundaryResource> CollectBoundaryPorts(BuildingPort[] boundary, Dictionary<BuildingPort, MappedPort> geometry,
		Dictionary<ResourcePort, List<Step>> flow, string[] itemIds)
	{
		var result = new List<BoundaryResource>();
		for (int i = 0; i < boundary.Length; i++)
		{
			if (!geometry.TryGetValue(boundary[i], out var port)) continue;
			foreach (string item in itemIds)
			{
				var key = new ResourcePort(port.Endpoint, item);
				if ((port.ResourceIds == null || port.ResourceIds.Contains(item)) && flow.TryGetValue(key, out var steps))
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
			foreach (string item in input.ResourceIds) Visit(input.PortIndex, item, input.Endpoint);
		return routes;

		void Visit(int port, string item, CompiledEndpoint endpoint)
		{
			var building = graph.Buildings[endpoint.DeviceId];
			if (building.Machine is { } stage)
			{
				int slot = stage.InputSlotFor(item);
				if (slot >= 0 && admissibleInputs.ContainsKey(new(endpoint, item)))
					routes.Add(new(port, item, stageCores[endpoint.DeviceId], endpoint.DeviceId, slot, new List<CompiledEdge>(path)));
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
				Visit(port, item, edge.To);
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
		foreach (var output in outputs) Visit(output.Index, output.Port.ResourceId, output.Port.Endpoint);
		return routes;

		// Walk backwards from the exposed outlet, but store edges in shipment order.
		void Visit(int port, string item, CompiledEndpoint endpoint)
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
					routes.Add(new(port, item, stageCores[endpoint.DeviceId], endpoint.DeviceId, slot, edges));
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
				Visit(port, item, edge.From);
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
			if (building == null) reason = "空位";
			else
			{
				var details = new List<string>();
				if (graph.Inputs.ContainsKey(port)) details.Add(inputs.Any(input => input.Index == i)
					? "入口未通向可运行的出售站、研究站或其他出口" : "入口无可接收物品");
				if (graph.Outputs.ContainsKey(port)) details.Add(outputs.Any(output => output.Index == i)
					? "出口缺少可达供料或配方原料" : "出口未配置可供货的物品");
				reason = details.Count != 0 ? string.Join("、", details) : building.Definition.IsBox
					? "子蓝图未开放这一侧端口" : "没有朝向边界的端口";
			}
			reasons.Add($"{BoxGeometry.PortLabel(level, i)} ({port.Cell.X},{port.Cell.Y})：{reason}");
		}
		return $"未扫描到有效连通产线。{string.Join("；", reasons)}。";
	}

	// Exit routes are a derived readout: adding them must not invalidate running box instances.
	private static string ComputeRevision(CompiledBoxData data, IReadOnlyList<CoreBoundaryRoute>? entryRoutes = null,
		bool legacyPurchaseSelection = false)
	{
		var payload = JsonSerializer.SerializeToNode(new
		{
			data.Version, data.Devices, data.Edges, data.Inputs, data.Outputs, data.Cores, EntryRoutes = entryRoutes ?? data.EntryRoutes,
		})!;
		if (legacyPurchaseSelection)
			foreach (var device in payload["Devices"]!.AsArray())
			{
				var layout = device!["Layout"]!.AsObject();
				var selection = layout["InputSlotAcceptedItemIds"];
				if (layout["Kind"]!.GetValue<int>() == (int)BuildingKind.Buyer &&
					selection is System.Text.Json.Nodes.JsonArray slots && slots.Count != 0 &&
					slots[0] is System.Text.Json.Nodes.JsonArray items && items.Count > 1) return "";
				layout.Remove("InputSlotAcceptedItemIds");
				if (selection is System.Text.Json.Nodes.JsonArray accepted && accepted.Count != 0 &&
					accepted[0] is System.Text.Json.Nodes.JsonArray selected && selected.Count == 1 &&
					device["Layout"]!["Kind"]!.GetValue<int>() == (int)BuildingKind.Buyer)
					layout["PurchaseItemId"] = selected[0]!.DeepClone();
			}
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
	}

	// Authenticate historical selection and furnace-slot hashes before restoring saved devices and shipments.
	internal static bool MatchesPreviousRevision(CompiledBoxData data, string revision)
	{
		if (ComputeRevision(data, legacyPurchaseSelection: true) == revision) return true;
		var furnaces = data.Devices.Where(d => d.Layout.Kind is BuildingKind.Furnace or BuildingKind.FurnaceMkII)
			.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
		CoreBoundaryRoute[]? previous = null;
		for (int i = 0; i < data.EntryRoutes.Count; i++)
		{
			var route = data.EntryRoutes[i];
			if (route.SlotIndex != 0 || route.ResourceId != ItemManager.IronOreId || !furnaces.Contains(route.StageId)) continue;
			previous ??= data.EntryRoutes.ToArray();
			previous[i] = route with { SlotIndex = 1 };
		}
		return previous != null && (ComputeRevision(data, previous) == revision ||
			ComputeRevision(data, previous, legacyPurchaseSelection: true) == revision);
	}
}
