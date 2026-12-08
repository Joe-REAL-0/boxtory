#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// Scans a blueprint's interior FactoryWorld, finds all connected production subgraphs,
/// and compiles them into a static black-box recipe table (CompiledBoxData) mapped to
/// the box's fixed boundary I/O ports. Supports nested boxes with cycle detection.
/// </summary>
public static class BlueprintCompiler
{
	private const double BaseProcessingSeconds = 2.0;
	private const double TransportHopSeconds = 0.45;
	private const double InternalTickSeconds = 0.65;

	public sealed record CompileResult(bool Ok, string Message, CompiledBoxData Compiled);

	private sealed record PortConnection(PlacedBuilding From, int FromPort, PlacedBuilding To, int ToPort);

	private sealed record TraceState(
		int InputPortIndex,
		string? InputItemId,
		string CurrentItemId,
		double DurationSeconds,
		int PurchaseCost,
		int MaxBatchCount,
		HashSet<PlacedBuilding> Visited
	);

	public static CompileResult Compile(
		FactoryWorld world,
		int boxLevel,
		Func<string, BoxBlueprint?> blueprintResolver,
		string? selfBlueprintId = null)
	{
		int expectedSize = BoxGeometry.InteriorSize(boxLevel);
		if (world.Width != expectedSize || world.Height != expectedSize)
			return new(false, $"蓝图尺寸不匹配：期望 {expectedSize}×{expectedSize}", new CompiledBoxData());

		if (world.Buildings.Count == 0)
			return new(false, "蓝图为空，请先放置建筑。", new CompiledBoxData());

		// Check nested blueprint cycles before tracing.
		foreach (var b in world.Buildings)
		{
			if (!b.Definition.IsBox || string.IsNullOrEmpty(b.BlueprintId)) continue;
			if (HasCycle(b.BlueprintId, selfBlueprintId, blueprintResolver, new HashSet<string>(StringComparer.Ordinal)))
				return new(false, "检测到循环嵌套蓝图，无法保存。", new CompiledBoxData());
		}

		var interiorPorts = BoxGeometry.InteriorPorts(boxLevel);
		var inputEntries = new List<(int PortIndex, PlacedBuilding Building, int BuildingInputPort)>();
		var outputExits = new Dictionary<(PlacedBuilding Building, int OutputPort), int>();

		// 1. Identify buildings connected to fixed interior boundary ports.
		for (int portIdx = 0; portIdx < interiorPorts.Length; portIdx++)
		{
			var boundaryPort = interiorPorts[portIdx];
			var b = world.At(boundaryPort.Cell);
			if (b == null) continue;

			// Boundary input: building has an active input port facing out through this boundary port.
			for (int ip = 0; ip < b.InputPorts.Count; ip++)
			{
				if (b.InputPorts[ip] == boundaryPort && b.IsInputPortActive(ip))
					inputEntries.Add((portIdx, b, ip));
			}

			// Boundary output: building has an active output port facing out through this boundary port.
			for (int op = 0; op < b.OutputPorts.Count; op++)
			{
				if (b.OutputPorts[op] == boundaryPort && b.IsOutputPortActive(op))
					outputExits[(b, op)] = portIdx;
			}
		}

		// 2. Build directed adjacency between buildings inside the blueprint.
		var outgoing = new Dictionary<PlacedBuilding, List<PortConnection>>();
		var undirected = new Dictionary<PlacedBuilding, List<PlacedBuilding>>();
		foreach (var b in world.Buildings)
		{
			outgoing[b] = new List<PortConnection>();
			undirected[b] = new List<PlacedBuilding>();
		}

		foreach (var sender in world.Buildings)
		{
			for (int op = 0; op < sender.OutputPorts.Count; op++)
			{
				if (!sender.IsOutputPortActive(op)) continue;
				var outPort = sender.OutputPorts[op];
				var opp = outPort.Opposite;
				var receiver = world.At(opp.Cell);
				if (receiver == null || receiver == sender) continue;

				for (int ip = 0; ip < receiver.InputPorts.Count; ip++)
				{
					if (!receiver.IsInputPortActive(ip)) continue;
					if (receiver.InputPorts[ip] != opp) continue;
					outgoing[sender].Add(new PortConnection(sender, op, receiver, ip));
					undirected[sender].Add(receiver);
					undirected[receiver].Add(sender);
					break;
				}
			}
		}

		// 3. Collect all connected buildings participating in valid paths.
		var routes = new List<CompiledBoxRoute>();
		var activeInputs = new SortedSet<int>();
		var activeOutputs = new SortedSet<int>();
		var connectedBuildings = new HashSet<PlacedBuilding>();

		// 3a. Trace from exterior boundary inputs.
		foreach (var (portIdx, entryBuilding, entryInputPort) in inputEntries)
		{
			var accepted = GetAcceptedItemIds(entryBuilding, entryInputPort);
			foreach (var itemId in accepted)
			{
				var initial = new TraceState(
					InputPortIndex: portIdx,
					InputItemId: itemId,
					CurrentItemId: itemId,
					DurationSeconds: 0.0,
					PurchaseCost: 0,
					MaxBatchCount: 0,
					Visited: new HashSet<PlacedBuilding> { entryBuilding });
				TraceBuilding(entryBuilding, entryInputPort, initial, outgoing, outputExits, routes, connectedBuildings);
			}
		}

		// 3b. Trace from internal generators (Resource Sources, Buyers, or self-generating nested Boxes).
		foreach (var b in world.Buildings)
		{
			if (b.Definition.SourceItemId is string srcItem)
			{
				var initial = new TraceState(
					InputPortIndex: -1,
					InputItemId: null,
					CurrentItemId: srcItem,
					DurationSeconds: InternalTickSeconds,
					PurchaseCost: 0,
					MaxBatchCount: PlacedBuilding.ResourceBoxCapacity,
					Visited: new HashSet<PlacedBuilding> { b });
				TraceFromOutput(b, 0, initial, outgoing, outputExits, routes, connectedBuildings);
			}
			else if (b.Kind == BuildingKind.Buyer && !string.IsNullOrEmpty(b.PurchaseItemId))
			{
				var itemInfo = ItemManager.Instance.GetInfo(b.PurchaseItemId);
				var initial = new TraceState(
					InputPortIndex: -1,
					InputItemId: null,
					CurrentItemId: itemInfo.Id,
					DurationSeconds: InternalTickSeconds,
					PurchaseCost: itemInfo.Value,
					MaxBatchCount: 0,
					Visited: new HashSet<PlacedBuilding> { b });
				TraceFromOutput(b, 0, initial, outgoing, outputExits, routes, connectedBuildings);
			}
			else if (b.Definition.IsBox && b.CompiledBox != null)
			{
				foreach (var nestedRoute in b.CompiledBox.Routes)
				{
					if (nestedRoute.InputPortIndex != -1) continue;
					if (nestedRoute.OutputPortIndex == -1 && nestedRoute.SaleIncome > 0)
					{
						// Self-contained income generator inside nested box.
						connectedBuildings.Add(b);
						routes.Add(new CompiledBoxRoute
						{
							InputPortIndex = -1,
							InputItemId = null,
							OutputPortIndex = -1,
							OutputItemId = null,
							DurationSeconds = Math.Max(InternalTickSeconds, nestedRoute.DurationSeconds),
							PurchaseCost = nestedRoute.PurchaseCost,
							SaleIncome = nestedRoute.SaleIncome,
							MaxBatchCount = nestedRoute.MaxBatchCount
						});
					}
					else if (nestedRoute.OutputPortIndex >= 0 && nestedRoute.OutputItemId != null)
					{
						var initial = new TraceState(
							InputPortIndex: -1,
							InputItemId: null,
							CurrentItemId: nestedRoute.OutputItemId,
							DurationSeconds: Math.Max(InternalTickSeconds, nestedRoute.DurationSeconds),
							PurchaseCost: nestedRoute.PurchaseCost,
							MaxBatchCount: nestedRoute.MaxBatchCount,
							Visited: new HashSet<PlacedBuilding> { b });
						TraceFromOutput(b, nestedRoute.OutputPortIndex, initial, outgoing, outputExits, routes, connectedBuildings);
					}
				}
			}
		}

		// Deduplicate routes with identical (InputPort, InputItem, OutputPort, OutputItem) keeping the fastest valid path.
		var deduped = DeduplicateRoutes(routes);

		// Also include any building directly connected (undirected) to a traced route building so the scan count reflects the integrated network.
		ExpandConnectedNetwork(connectedBuildings, undirected);

		foreach (var r in deduped)
		{
			if (r.InputPortIndex >= 0) activeInputs.Add(r.InputPortIndex);
			if (r.OutputPortIndex >= 0) activeOutputs.Add(r.OutputPortIndex);
		}

		var compiled = new CompiledBoxData
		{
			ActiveInputPorts = activeInputs.ToList(),
			ActiveOutputPorts = activeOutputs.ToList(),
			Routes = deduped,
			ConnectedBuildingCount = connectedBuildings.Count,
			TotalBuildingCount = world.Buildings.Count,
			Summary = BuildSummary(boxLevel, deduped, connectedBuildings.Count, world.Buildings.Count)
		};

		if (deduped.Count == 0)
			return new(false, "未扫描到有效连通生产线（请确认入口/资源箱已连通至出口或出售站）。", compiled);

		return new(true, $"扫描成功：{compiled.Summary}", compiled);
	}

	private static IEnumerable<string> GetAcceptedItemIds(PlacedBuilding b, int inputPort)
	{
		if (b.Definition.IsBox)
		{
			if (b.CompiledBox == null) yield break;
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var r in b.CompiledBox.Routes)
			{
				if (r.InputPortIndex == inputPort && r.InputItemId != null && seen.Add(r.InputItemId))
					yield return r.InputItemId;
			}
			yield break;
		}

		foreach (var id in ItemManager.Instance.ItemIds)
		{
			if (b.Definition.Accepts(ItemManager.Instance.GetInfo(id)))
				yield return id;
		}
	}

	private static void TraceBuilding(
		PlacedBuilding building,
		int inputPort,
		TraceState state,
		Dictionary<PlacedBuilding, List<PortConnection>> outgoing,
		Dictionary<(PlacedBuilding, int), int> outputExits,
		List<CompiledBoxRoute> routes,
		HashSet<PlacedBuilding> connected)
	{
		var item = ItemManager.Instance.GetInfo(state.CurrentItemId);

		// 1. Market: sells the item internally and terminates this route.
		if (building.Kind == BuildingKind.Market)
		{
			foreach (var v in state.Visited) connected.Add(v);
			routes.Add(new CompiledBoxRoute
			{
				InputPortIndex = state.InputPortIndex,
				InputItemId = state.InputItemId,
				OutputPortIndex = -1,
				OutputItemId = null,
				DurationSeconds = Math.Max(InternalTickSeconds, state.DurationSeconds + InternalTickSeconds),
				PurchaseCost = state.PurchaseCost,
				SaleIncome = item.Value,
				MaxBatchCount = state.MaxBatchCount
			});
			return;
		}

		// 2. Processing Machine (Cutter, Furnace, FurnaceMkII).
		if (building.Definition.ProcessingLevel is int level)
		{
			if (!building.Definition.Accepts(item)) return;
			string productId = building.Definition.ProductFor(item.Id);
			double procTime = BaseProcessingSeconds * Math.Max(1, item.ProcessingDifficulty - level);
			var next = state with
			{
				CurrentItemId = productId,
				DurationSeconds = state.DurationSeconds + procTime
			};
			TraceFromOutput(building, 0, next, outgoing, outputExits, routes, connected);
			return;
		}

		// 3. Crossing: input port i strictly routes to output port i.
		if (building.Kind == BuildingKind.Crossing)
		{
			var next = state with { DurationSeconds = state.DurationSeconds + TransportHopSeconds };
			TraceFromOutput(building, inputPort, next, outgoing, outputExits, routes, connected);
			return;
		}

		// 4. Belt / Splitter: routes to all output ports (Belt has 1, Splitter has 3).
		if (building.Kind is BuildingKind.Belt or BuildingKind.Splitter)
		{
			var next = state with { DurationSeconds = state.DurationSeconds + TransportHopSeconds };
			for (int op = 0; op < building.OutputPorts.Count; op++)
				TraceFromOutput(building, op, next, outgoing, outputExits, routes, connected);
			return;
		}

		// 5. Warehouse: passes item out only on ports whose output filter matches CurrentItemId.
		if (building.Kind == BuildingKind.Warehouse)
		{
			var next = state with { DurationSeconds = state.DurationSeconds + InternalTickSeconds };
			for (int op = 0; op < building.OutputPorts.Count; op++)
			{
				if (building.GetOutputFilter(op) == state.CurrentItemId)
					TraceFromOutput(building, op, next, outgoing, outputExits, routes, connected);
			}
			return;
		}

		// 6. Nested Factory Box: follow its compiled routes matching (inputPort, CurrentItemId).
		if (building.Definition.IsBox && building.CompiledBox != null)
		{
			foreach (var nested in building.CompiledBox.Routes)
			{
				if (nested.InputPortIndex != inputPort || nested.InputItemId != state.CurrentItemId) continue;

				int combinedBatch = CombineBatchLimits(state.MaxBatchCount, nested.MaxBatchCount);
				if (nested.OutputPortIndex == -1)
				{
					foreach (var v in state.Visited) connected.Add(v);
					routes.Add(new CompiledBoxRoute
					{
						InputPortIndex = state.InputPortIndex,
						InputItemId = state.InputItemId,
						OutputPortIndex = -1,
						OutputItemId = null,
						DurationSeconds = Math.Max(InternalTickSeconds, state.DurationSeconds + nested.DurationSeconds),
						PurchaseCost = state.PurchaseCost + nested.PurchaseCost,
						SaleIncome = nested.SaleIncome,
						MaxBatchCount = combinedBatch
					});
				}
				else if (nested.OutputItemId != null)
				{
					var next = state with
					{
						CurrentItemId = nested.OutputItemId,
						DurationSeconds = state.DurationSeconds + nested.DurationSeconds,
						PurchaseCost = state.PurchaseCost + nested.PurchaseCost,
						MaxBatchCount = combinedBatch
					};
					TraceFromOutput(building, nested.OutputPortIndex, next, outgoing, outputExits, routes, connected);
				}
			}
		}
	}

	private static void TraceFromOutput(
		PlacedBuilding building,
		int outputPort,
		TraceState state,
		Dictionary<PlacedBuilding, List<PortConnection>> outgoing,
		Dictionary<(PlacedBuilding, int), int> outputExits,
		List<CompiledBoxRoute> routes,
		HashSet<PlacedBuilding> connected)
	{
		// Check if this output port exits through a fixed interior boundary port.
		if (outputExits.TryGetValue((building, outputPort), out int exitPortIndex))
		{
			// Ignore trivial self-loop on the exact same port index with no transformation.
			if (state.InputPortIndex != exitPortIndex || state.InputItemId != state.CurrentItemId)
			{
				foreach (var v in state.Visited) connected.Add(v);
				routes.Add(new CompiledBoxRoute
				{
					InputPortIndex = state.InputPortIndex,
					InputItemId = state.InputItemId,
					OutputPortIndex = exitPortIndex,
					OutputItemId = state.CurrentItemId,
					DurationSeconds = Math.Max(TransportHopSeconds, state.DurationSeconds),
					PurchaseCost = state.PurchaseCost,
					SaleIncome = 0,
					MaxBatchCount = state.MaxBatchCount
				});
			}
		}

		// Continue tracing into downstream buildings connected to this output port.
		if (!outgoing.TryGetValue(building, out var edges)) return;
		foreach (var edge in edges)
		{
			if (edge.FromPort != outputPort) continue;
			if (state.Visited.Contains(edge.To)) continue;

			var visitedCopy = new HashSet<PlacedBuilding>(state.Visited) { edge.To };
			var next = state with { Visited = visitedCopy };
			TraceBuilding(edge.To, edge.ToPort, next, outgoing, outputExits, routes, connected);
		}
	}

	private static int CombineBatchLimits(int a, int b)
	{
		if (a == 0) return b;
		if (b == 0) return a;
		return Math.Min(a, b);
	}

	private static List<CompiledBoxRoute> DeduplicateRoutes(List<CompiledBoxRoute> raw)
	{
		var best = new Dictionary<(int, string?, int, string?), CompiledBoxRoute>();
		foreach (var r in raw)
		{
			var key = (r.InputPortIndex, r.InputItemId, r.OutputPortIndex, r.OutputItemId);
			if (!best.TryGetValue(key, out var existing) || r.DurationSeconds < existing.DurationSeconds)
				best[key] = r;
		}
		return best.Values
			.OrderBy(r => r.InputPortIndex)
			.ThenBy(r => r.OutputPortIndex)
			.ThenBy(r => r.InputItemId, StringComparer.Ordinal)
			.ThenBy(r => r.OutputItemId, StringComparer.Ordinal)
			.ToList();
	}

	private static void ExpandConnectedNetwork(
		HashSet<PlacedBuilding> connected,
		Dictionary<PlacedBuilding, List<PlacedBuilding>> undirected)
	{
		var queue = new Queue<PlacedBuilding>(connected);
		while (queue.TryDequeue(out var cur))
		{
			if (!undirected.TryGetValue(cur, out var neighbors)) continue;
			foreach (var n in neighbors)
			{
				if (connected.Add(n)) queue.Enqueue(n);
			}
		}
	}

	private static bool HasCycle(
		string blueprintId,
		string? targetId,
		Func<string, BoxBlueprint?> resolver,
		HashSet<string> stack)
	{
		if (targetId != null && string.Equals(blueprintId, targetId, StringComparison.Ordinal))
			return true;
		if (!stack.Add(blueprintId)) return true;

		var bp = resolver(blueprintId);
		if (bp != null)
		{
			foreach (var b in bp.Buildings)
			{
				if (b.Kind is BuildingKind.BoxLv1 or BuildingKind.BoxLv2 && !string.IsNullOrEmpty(b.BlueprintId))
				{
					if (HasCycle(b.BlueprintId, targetId, resolver, stack))
						return true;
				}
			}
		}

		stack.Remove(blueprintId);
		return false;
	}

	private static string BuildSummary(int level, List<CompiledBoxRoute> routes, int connected, int total)
	{
		if (routes.Count == 0) return $"已放置 {total} 个建筑，无有效连通产线";
		var parts = new List<string>();
		foreach (var r in routes.Take(3))
		{
			string src = r.InputPortIndex >= 0
				? $"{BoxGeometry.PortLabel(level, r.InputPortIndex)}:{ItemManager.Instance.GetInfo(r.InputItemId!).Name}"
				: (r.PurchaseCost > 0 ? $"采购¥{r.PurchaseCost}" : "内置资源");
			string dst = r.OutputPortIndex >= 0
				? $"{BoxGeometry.PortLabel(level, r.OutputPortIndex)}:{ItemManager.Instance.GetInfo(r.OutputItemId!).Name}"
				: $"出售+¥{r.SaleIncome}";
			parts.Add($"{src}→{dst}({r.DurationSeconds:0.0}s)");
		}
		if (routes.Count > 3) parts.Add($"等 {routes.Count} 条产线");
		return $"连通 {connected}/{total} 建筑 · {string.Join(" / ", parts)}";
	}
}
