#nullable enable
using System;
using System.Collections.Generic;

/// <summary>Per-world simulation clock and building schedule, including devices inside boxes.</summary>
public sealed class BuildingManager
{
	public const int TicksPerSecond = 20;
	public const double TickSeconds = 1.0 / TicksPerSecond;
	public const int TravelTicks = TicksPerSecond;

	private readonly List<PlacedBuilding> _production = new();
	private readonly List<PlacedBuilding> _belts = new();
	private readonly HashSet<PlacedBuilding> _visited = new();
	internal List<PlacedBuilding> ProductionBuildings => _production;
	internal List<PlacedBuilding> TransportOrder => _belts;
	public long CurrentTick { get; internal set; }

	// Input connections change only on topology edits. Cache the order instead of
	// walking the same graph twenty times per second. Each shared lane appears once.
	internal void Rebuild(FactoryWorld world, List<PlacedBuilding> devices)
	{
		_production.Clear();
		_belts.Clear();
		_visited.Clear();
		foreach (var device in devices)
		{
			if (device.Definition.IsTransport) continue;
			_production.Add(device);
			RecordInputs(device);
		}
		WalkUpstream(0);
		// Dead ends should still accept cargo. Seed them before closed transport loops.
		int start = _belts.Count;
		foreach (var device in devices)
			if (device.Definition.IsTransport && !world.HasConnectedOutput(device)) Record(device);
		WalkUpstream(start);
		foreach (var device in devices)
		{
			if (!device.Definition.IsTransport || _visited.Contains(device)) continue;
			start = _belts.Count;
			Record(device);
			WalkUpstream(start);
		}

		void Record(PlacedBuilding belt) { if (_visited.Add(belt)) _belts.Add(belt); }
		void RecordInputs(PlacedBuilding receiver)
		{
			for (int port = 0; port < receiver.InputPorts.Count; port++)
				if (world.UpstreamTransport(receiver, port) is { } belt) Record(belt);
		}
		void WalkUpstream(int startIndex)
		{
			for (int i = startIndex; i < _belts.Count; i++) RecordInputs(_belts[i]);
		}
	}

	internal bool AdvanceTicks(FactoryWorld world, int ticks)
	{
		if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
		bool changed = false;
		for (int i = 0; i < ticks; i++)
		{
			CurrentTick = checked(CurrentTick + 1);
			changed |= world.SettleArrivals();
			var research = ResearchManager.Instance;
			int unlocks = research.UnlockCount;
			bool queued = research.Queue.Count != 0;
			bool sourceDue = CurrentTick % RecipeManager.SourceSupplyTicks == 0;
			foreach (var building in _production)
			{
				if (building.Machine is { } machine)
				{
					bool wasProducing = machine.IsProducing;
					changed |= machine.AdvanceTicks(1, queued);
					changed |= wasProducing != machine.IsProducing;
					world.CollectIncome(machine.DrainFunds());
				}
				else
				{
					bool wasProducing = building.IsProducing;
					int income = building.Process(sourceDue);
					world.CollectIncome(income);
					changed |= income != 0 || wasProducing != building.IsProducing;
				}
			}
			if (unlocks != research.UnlockCount) world.RefreshUnlockedTopology();
			changed |= world.RunPurchases();
			changed |= world.StartMachines();
			changed |= world.ScheduleDeliveries();
		}
		return changed;
	}
}
