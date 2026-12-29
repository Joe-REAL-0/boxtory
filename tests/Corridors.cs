using System;
using System.Linq;
using Godot;

public partial class Corridors : Node
{
	public override void _Ready()
	{
		TranslationServer.SetLocale(L10n.Chinese);
		try
		{
			ResearchManager.Instance.ImportUnlocks([.. ResearchSystem.AllMachineTechnologies, "T00", "T01", "T02"]);
			TestGeometryAndPartners();
			TestInstantTransfers();
			TestSwitchesAndRestore();
			TestLateralIsolationAndSimultaneousFlow();
			GD.Print("Corridors: geometry, port partners, non-buildable cells and same-tick transfers passed.");
			GetTree().Quit();
		}
		catch (Exception error)
		{
			GD.PushError(error.ToString());
			GetTree().Quit(1);
		}
	}

	private static void Require(bool condition, string message)
	{
		if (!condition) throw new InvalidOperationException(message);
	}

	private static FactoryWorld CreateExpandedWorld()
	{
		var data = new FactoryWorldSaveData
		{
			Width = FactoryWorld.MapWidth,
			Height = FactoryWorld.MapHeight,
			Money = 10_000_000,
			PurchasedPlots = (1u << FactoryWorld.PlotCount) - 1,
		};
		return FactoryWorld.Deserialize(data);
	}

	private static bool HoldsItem(PlacedBuilding belt) =>
		belt.BeltMovingItem != null ||
		Enumerable.Range(0, belt.BeltInputSlots.Count).Any(i => belt.BeltInputSlots[i] != null);

	private static void TestGeometryAndPartners()
	{
		var world = CreateExpandedWorld();
		Require(FactoryWorld.CorridorCount == 8, $"Expected one corridor per adjacent region pair, got {FactoryWorld.CorridorCount}");
		for (int plot = 0; plot < FactoryWorld.PlotCount; plot++)
		{
			var origin = FactoryWorld.PlotOrigin(plot);
			for (int other = plot + 1; other < FactoryWorld.PlotCount; other++)
			{
				var otherOrigin = FactoryWorld.PlotOrigin(other);
				bool overlaps = new Rect2I(origin, Vector2I.One * FactoryWorld.PlotSide(plot))
					.Intersects(new Rect2I(otherOrigin, Vector2I.One * FactoryWorld.PlotSide(other)));
				Require(!overlaps, $"Plots {plot} and {other} overlap");
			}
		}
		int portCells = 0;
		for (int i = 0; i < FactoryWorld.CorridorCount; i++)
		{
			var corridor = FactoryWorld.CorridorAt(i);
			int span = i < 4 ? 9 : 5;
			Require(corridor.Size.X == (corridor.Horizontal ? span : FactoryWorld.CorridorInterfaceWidth) &&
				corridor.Size.Y == (corridor.Horizontal ? FactoryWorld.CorridorInterfaceWidth : span),
				$"Corridor {i} has wrong footprint {corridor.Size}");
			var interfaceSize = corridor.Horizontal
				? new Vector2I(1, FactoryWorld.CorridorInterfaceWidth)
				: new Vector2I(FactoryWorld.CorridorInterfaceWidth, 1);
			Require(corridor.InterfaceA.Size == interfaceSize && corridor.InterfaceB.Size == interfaceSize,
				$"Corridor {i} interfaces must be 5x1 bulkheads");
			for (int x = corridor.Origin.X; x < corridor.Origin.X + corridor.Size.X; x++)
				for (int y = corridor.Origin.Y; y < corridor.Origin.Y + corridor.Size.Y; y++)
					Require(FactoryWorld.PlotAt(new Vector2I(x, y)) == -1, $"Corridor {i} overlaps a plot at ({x},{y})");
			for (int lateral = 0; lateral < FactoryWorld.CorridorPortsPerEnd; lateral++)
			{
				var capA = corridor.Horizontal ? new Vector2I(corridor.CapA.X, corridor.CapA.Y + lateral) : new Vector2I(corridor.CapA.X + lateral, corridor.CapA.Y);
				var capB = corridor.Horizontal ? new Vector2I(corridor.CapB.X, corridor.CapB.Y + lateral) : new Vector2I(corridor.CapB.X + lateral, corridor.CapB.Y);
				Require(world.IsCorridorPort(capA, out int aIndex, out int aEnd, out int aLateral) &&
					aIndex == i && aEnd == 0 && aLateral == lateral, $"Corridor {i} cap A lateral {lateral} is not a port");
				Require(world.IsCorridorPort(capB, out int bIndex, out int bEnd, out int bLateral) &&
					bIndex == i && bEnd == 1 && bLateral == lateral, $"Corridor {i} cap B lateral {lateral} is not a port");
				Require(world.TryCorridorPartner(capA, out var partnerA) && partnerA == capB &&
					world.TryCorridorPartner(capB, out var partnerB) && partnerB == capA,
					$"Corridor {i} lateral {lateral} does not pair the two ends");
				var a = world.At(capA)!;
				var b = world.At(capB)!;
				Require(a.TransferPartner == b && b.TransferPartner == a, "Physical devices paired across lanes");
				foreach (var device in new[] { a, b })
				{
					Require(device.Kind == BuildingKind.CorridorPort && device.Definition.IsTransport && device.Size == Vector2I.One &&
						device.InputPorts.Count == 4 && device.InputPorts.SequenceEqual(device.OutputPorts), "Expected four bidirectional faces");
					for (int port = 0; port < 4; port++)
					{
						bool inward = FactoryWorld.PlotAt(device.OutputPorts[port].Opposite.Cell) >= 0;
						Require(device.IsInputPortActive(port) == inward && device.IsOutputEnabled(port) == inward,
							$"Wrong initial switch at {device.Cell}, face {port}");
					}
				}
				portCells += 2;
			}
			Require((corridor.CapB - corridor.CapA).Length() == corridor.Length + 1, $"Corridor {i} has wrong span");
		}
		Require(portCells == FactoryWorld.CorridorCount * FactoryWorld.CorridorPortsPerEnd * 2, "Unexpected port count");

		for (int i = 0; i < FactoryWorld.CorridorCount; i++)
		{
			var corridor = FactoryWorld.CorridorAt(i);
			for (int x = corridor.Origin.X; x < corridor.Origin.X + corridor.Size.X; x++)
				for (int y = corridor.Origin.Y; y < corridor.Origin.Y + corridor.Size.Y; y++)
				{
					var cell = new Vector2I(x, y);
					Require(world.IsCorridorCell(cell) && !world.OwnsCell(cell) && !world.CanPlace(BuildingKind.Belt, cell, 0),
						$"Corridor cell {cell} is buildable");
				}
		}

		int[][] expectedEnds =
		[
			[1, 0], [0, 2],
			[9, 0], [0, 10],
			[3, 4], [4, 5],
			[6, 7], [7, 8],
		];
		for (int i = 0; i < FactoryWorld.CorridorCount; i++)
			Require(world.CorridorEndPlot(i, 0) == expectedEnds[i][0] && world.CorridorEndPlot(i, 1) == expectedEnds[i][1],
				$"Corridor {i} connects plots {world.CorridorEndPlot(i, 0)} and {world.CorridorEndPlot(i, 1)}");

		var partial = FactoryWorld.Deserialize(new FactoryWorldSaveData
		{
			Width = FactoryWorld.MapWidth,
			Height = FactoryWorld.MapHeight,
			Money = 10_000_000,
			PurchasedPlots = 1u << 9,
		});
		Require(partial.CorridorUnlocked(2), "Corridor with both ends unlocked should render as a deck");
		Require(partial.Buildings.Count == 6 && !partial.TryRemove(FactoryWorld.CorridorAt(2).CapA), "Expected six fixed devices");
		for (int i = 0; i < FactoryWorld.CorridorCount; i++)
			if (i != 2) Require(!partial.CorridorUnlocked(i), $"Corridor {i} should stay hidden while an endpoint plot is locked");
	}

	private static void TestInstantTransfers()
	{
		var world = CreateExpandedWorld();
		var west = FactoryWorld.CorridorAt(0).CapA + Vector2I.Down + Vector2I.Left;
		var east = FactoryWorld.CorridorAt(0).CapB + Vector2I.Down + Vector2I.Right;
		Require(world.TryPlace(BuildingKind.CopperSource, west, 0), "Could not place source in west plot");
		Require(world.TryPlace(BuildingKind.Belt, east, 0), "Could not place belt in centre-west plot");
		var source = world.At(west)!;
		var belt = world.At(east)!;
		int before = source.RemainingStock;
		world.AdvanceTicks(1);
		Require(source.RemainingStock == before - 1, "Corridor did not dispatch from the source on the first tick");
		Require(!world.TryGetDelivery(source, 0, out _, out _) && !world.TryGetDelivery(source, 1, out _, out _) &&
			!world.TryGetDelivery(source, 2, out _, out _) && !world.TryGetDelivery(source, 3, out _, out _),
			"Instant corridor cargo lingered in flight");
		var exit = world.At(east + Vector2I.Left)!;
		Require(exit.GetOutputSlot(0).Item?.Id == source.Definition.SourceItemId, "Cargo did not enter the paired slot in the same tick");
		world.AdvanceTicks(1);
		Require(HoldsItem(belt) && exit.OutputCount == 1 && source.RemainingStock == before - 2,
			"The output did not dispatch and refill on the next tick");
		Require(world.CorridorFlowMask(0) == 1, $"Expected corridor 0 arrow to point A->B, got mask {world.CorridorFlowMask(0)}");
		Require(world.CorridorLaneFlowMask(0, 1) == 1 && world.CorridorLaneFlowMask(0, 0) == 0 &&
			world.CorridorLaneFlowMask(0, 2) == 0, "Only the connected middle lane should carry a flow arrow");
		Require(belt.BeltIntakeOffset(world.CurrentTick, 0) == 0.5f, "Instant arrival skipped the belt edge");
		world.AdvanceTicks(5);
		var restored = FactoryWorld.Deserialize(world.Serialize());
		belt = restored.At(belt.Cell)!;
		Require(belt.BeltIntakeOffset(restored.CurrentTick, 0) == 0.25f && belt.BeltMovingItem == null,
			"Reload lost the receiving belt's half-cell progress");
		restored.SetBuildingPower(belt, false);
		restored.AdvanceTicks(7);
		Require(belt.BeltIntakeOffset(restored.CurrentTick, 0.5) == 0.25f, "Unpowered belt advanced intake");
		restored.SetBuildingPower(belt, true);
		restored.AdvanceTicks(5);
		Require(belt.BeltMovingItem?.Id == source.Definition.SourceItemId && restored.BeltAVisualOffset(belt, 0) == 0,
			"The intake did not hand off at the belt center after ten powered ticks");
	}

	private static void TestSwitchesAndRestore()
	{
		var world = CreateExpandedWorld();
		var west = FactoryWorld.CorridorAt(0).CapA + Vector2I.Down + Vector2I.Left;
		var east = FactoryWorld.CorridorAt(0).CapB + Vector2I.Down + Vector2I.Right;
		Require(world.TryPlace(BuildingKind.CopperSource, west, 0), "Could not place switch test source");
		var source = world.At(west)!;
		var a = world.At(west + Vector2I.Right)!;
		var b = a.TransferPartner!;
		int before = source.RemainingStock;
		a.SetOutputEnabled(0, false);
		world.AdvanceTicks(1);
		Require(source.RemainingStock == before && b.OutputCount == 0, "Closed face accepted cargo");
		a.SetOutputEnabled(0, true);
		b.SetOutputEnabled(2, false);
		world.AdvanceTicks(3);
		Require(source.RemainingStock == before - 1 && b.OutputCount == 1, "Full slot did not block the upstream source");
		var loaded = FactoryWorld.Deserialize(world.Serialize());
		var exit = loaded.At(b.Cell)!;
		Require(exit.TransferPartner == loaded.At(a.Cell) && !exit.IsOutputEnabled(2) && !exit.IsInputPortActive(2) &&
			exit.GetOutputSlot(0).Item?.Id == source.Definition.SourceItemId, "Reload lost pairing, cargo or switch");
		Require(loaded.TryPlace(BuildingKind.Belt, east, 0), "Could not place switch test belt");
		var belt = loaded.At(east)!;
		loaded.AdvanceTicks(1);
		Require(!HoldsItem(belt), "Closed face dispatched cargo");
		exit.SetOutputEnabled(2, true);
		loaded.AdvanceTicks(1);
		Require(HoldsItem(belt) && exit.OutputCount == 1, "Reopening did not release and refill the output");
	}

	private static void TestLateralIsolationAndSimultaneousFlow()
	{
		// The two directions of a single pair reserve independent output slots.
		var upper = FactoryWorld.CorridorAt(4).CapA + Vector2I.Right;
		var lower = FactoryWorld.CorridorAt(4).CapB + Vector2I.Right;
		var vertical = CreateExpandedWorld();
		Require(vertical.TryPlace(BuildingKind.CopperSource, upper + Vector2I.Up, 0) &&
			vertical.TryPlace(BuildingKind.IronSource, lower + Vector2I.Down, 0), "Could not supply both ends of the vertical lane");
		vertical.AdvanceTicks(1);
		Require(vertical.At(upper)!.GetOutputSlot(0).Item?.Id == ItemManager.IronOreId &&
			vertical.At(lower)!.GetOutputSlot(0).Item?.Id == ItemManager.CopperOreId,
			"Simultaneous input to one pair lost or overwrote cargo");

		// Wrong lateral port: source exits at lateral 1, receiver listens on lateral 0.
		var isolated = CreateExpandedWorld();
		var west = FactoryWorld.CorridorAt(0).CapA + Vector2I.Down + Vector2I.Left;
		var east = FactoryWorld.CorridorAt(0).CapB + Vector2I.Down + Vector2I.Right;
		Require(isolated.TryPlace(BuildingKind.CopperSource, west, 0), "Could not place isolated source");
		Require(isolated.TryPlace(BuildingKind.Belt, east + Vector2I.Up, 0), "Could not place isolated belt");
		var isolatedSource = isolated.At(west)!;
		var isolatedBelt = isolated.At(east + Vector2I.Up)!;
		int before = isolatedSource.RemainingStock;
		isolated.AdvanceTicks(2);
		Require(!HoldsItem(isolatedBelt) && isolatedSource.RemainingStock == before - 1 && isolated.At(east + Vector2I.Left)!.OutputCount == 1,
			"Cargo must wait in its own lane when only an adjacent lane has a receiver");
		Require(isolated.CorridorFlowMask(0) == 0, "Unconnected corridor should not display a flow arrow");
		Require(isolated.CorridorLaneFlowMask(0, 0) == 0 && isolated.CorridorLaneFlowMask(0, 1) == 0 &&
			isolated.CorridorLaneFlowMask(0, 2) == 0, "Mismatched lateral ports must not light any lane arrow");

		// Both directions at once on the same corridor footprint.
		var both = CreateExpandedWorld();
		Require(both.TryPlace(BuildingKind.CopperSource, west + Vector2I.Up, 0), "Could not place eastbound source");
		Require(both.TryPlace(BuildingKind.Belt, east + Vector2I.Up, 0), "Could not place eastbound belt");
		Require(both.TryPlace(BuildingKind.IronSource, east, 2), "Could not place westbound source");
		Require(both.TryPlace(BuildingKind.Belt, west, 2), "Could not place westbound belt");
		var eastSource = both.At(west + Vector2I.Up)!;
		var eastBelt = both.At(east + Vector2I.Up)!;
		var westSource = both.At(east)!;
		var westBelt = both.At(west)!;
		// Both belts also touch the local ore source on a side input.
		eastBelt.LogisticsInputOnly = westBelt.LogisticsInputOnly = true;
		int eastBefore = eastSource.RemainingStock, westBefore = westSource.RemainingStock;
		both.AdvanceTicks(1);
		Require(eastSource.RemainingStock == eastBefore - 1 && westSource.RemainingStock == westBefore - 1 &&
			both.At(east + Vector2I.Left + Vector2I.Up)!.GetOutputSlot(0).Item?.Id == eastSource.Definition.SourceItemId &&
			both.At(west + Vector2I.Right)!.GetOutputSlot(0).Item?.Id == westSource.Definition.SourceItemId,
			"Opposite directions did not reach their paired slots in the same tick");
		both.AdvanceTicks(1);
		Require(HoldsItem(eastBelt) && HoldsItem(westBelt), "Opposite directions blocked each other");
		Require(both.CorridorFlowMask(0) == 3, $"Expected bidirectional corridor arrow mask 3, got {both.CorridorFlowMask(0)}");
		Require(both.CorridorLaneFlowMask(0, 0) == 1 && both.CorridorLaneFlowMask(0, 1) == 2 &&
			both.CorridorLaneFlowMask(0, 2) == 0, "Each lane must report its own direction independently");
	}
}
