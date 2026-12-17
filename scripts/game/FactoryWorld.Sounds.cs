#nullable enable
using System.Collections.Generic;
using Godot;

public sealed partial class FactoryWorld
{
	private WorldSounds? _sounds;

	// Only the live workshop opts in. Loading a save, running a benchmark and previewing
	// a blueprint can all advance an otherwise identical scheduler without emitting cues.
	internal void SetSoundMonitoring(bool enabled)
	{
		if (!enabled || FreeBuild || _preview != null)
		{
			var previous = _sounds;
			_sounds = null;
			previous?.StopAll();
		}
		else if (_sounds == null)
		{
			_sounds = new(this);
			if (!_topologyDirty) _sounds.RebuildRoutes();
		}
	}

	private sealed class WorldSounds(FactoryWorld world)
	{
		private const int IdleGrace = BuildingManager.TicksPerSecond / 5;
		// Even a saturated level-one belt delivers in spaced batches. Do not retrigger trade noise per item.
		private const int ServiceIdleGrace = BuildingManager.TravelTicks;
		private const int ContactInterval = 2 * BuildingManager.TicksPerSecond;
		private readonly record struct Source(SoundCue Cue, Vector2I Cell);
		private readonly Dictionary<Source, long> _active = new();
		private readonly Dictionary<Source, long> _lastContact = new();
		private readonly Dictionary<PlacedBuilding, Vector2I> _routes = new();
		private readonly HashSet<Vector2I> _anchors = new();
		private readonly List<PlacedBuilding> _component = new();

		private Vector2I Cell(PlacedBuilding device) => world.SavedAddress(device).Cell;

		private void Hold(SoundCue cue, Vector2I cell, long throughTick)
		{
			var source = new Source(cue, cell);
			if (_active.TryGetValue(source, out long previous))
			{
				if (throughTick > previous) _active[source] = throughTick;
				return;
			}
			_active.Add(source, throughTick);
			SoundTriggers.Loop(cue, cell, true);
		}

		internal void Production(PlacedBuilding owner, ProcessingStage stage) =>
			Hold(stage.Definition.Kind is BuildingKind.Buyer or BuildingKind.Market or BuildingKind.Uploader
				? SoundCue.ServiceWork : SoundCue.IndustrialWork, owner.Cell, world.CurrentTick);

		internal void Motion(PlacedBuilding device)
		{
			if (_routes.TryGetValue(device, out var anchor)) Hold(SoundCue.ConveyorMotion, anchor, world.CurrentTick);
		}

		internal void DeliveryMotion(PlacedBuilding sender, PlacedBuilding receiver)
		{
			// Two transport endpoints share a route. A machine-to-machine shipment has no rollers.
			if (sender.Definition.IsTransport) Motion(sender);
			else if (receiver.Definition.IsTransport) Motion(receiver);
		}

		internal void FoldedMotion(PlacedBuilding owner, long arrival) => Hold(SoundCue.ConveyorMotion, owner.Cell, arrival);

		internal void Contact(SoundCue cue, PlacedBuilding device)
		{
			var source = new Source(cue, Cell(device));
			int interval = cue == SoundCue.SplitterSwitch ? IdleGrace : ContactInterval;
			if (_lastContact.TryGetValue(source, out long last) && world.CurrentTick - last < interval) return;
			_lastContact[source] = world.CurrentTick;
			SoundTriggers.Pulse(cue, source.Cell);
		}

		internal void EndTick()
		{
			foreach (var (source, last) in _active)
				if (world.CurrentTick - last > (source.Cue == SoundCue.ServiceWork ? ServiceIdleGrace : IdleGrace)) Stop(source);
		}

		private void Stop(Source source)
		{
			if (_active.Remove(source)) SoundTriggers.Loop(source.Cue, source.Cell, false);
		}

		internal void StopAll()
		{
			foreach (var source in _active.Keys) Stop(source);
		}

		internal void Forget(PlacedBuilding owner)
		{
			foreach (var source in _active.Keys)
				if (source.Cell == owner.Cell) Stop(source);
			foreach (var source in _lastContact.Keys)
				if (source.Cell == owner.Cell) _lastContact.Remove(source);
		}

		// Use actual port links rather than tile adjacency. Prefer an enclosing box as the
		// source for its route; otherwise use the top-left cell for a stable shared loop.
		internal void RebuildRoutes()
		{
			_routes.Clear();
			_anchors.Clear();
			foreach (var seed in world._buildingManager.TransportOrder)
			{
				if (!_routes.TryAdd(seed, default)) continue;
				_component.Clear();
				_component.Add(seed);
				Vector2I anchor = Cell(seed);
				bool boxAnchor = false;
				for (int i = 0; i < _component.Count; i++)
				{
					var device = _component[i];
					bool inBox = world._owners.TryGetValue(device, out var address);
					var cell = inBox ? address.Owner.Cell : device.Cell;
					if (inBox && !boxAnchor || inBox == boxAnchor && (cell.Y < anchor.Y || cell.Y == anchor.Y && cell.X < anchor.X))
					{
						anchor = cell;
						boxAnchor = inBox;
					}
					for (int port = 0; port < device.InputPorts.Count; port++)
						if (world._incoming.TryGetValue(new(device, port), out var upstream)) Visit(upstream.Outlet.Sender);
					for (int port = 0; port < device.OutputPorts.Count; port++)
						if (world._outgoing.TryGetValue(new(device, port), out var downstream)) Visit(downstream.Inlet.Receiver);
				}
				foreach (var device in _component) _routes[device] = anchor;
				_anchors.Add(anchor);
			}
			_component.Clear();

			// A resumed/loaded box may already own shipments on a folded belt route.
			foreach (var (cargo, _) in world._processCargo.UnorderedItems)
				if (cargo.Owner.PoweredOn && world._outgoing.TryGetValue(cargo.Outlet, out var link) && link.FoldedBelts)
				{
					_anchors.Add(cargo.Owner.Cell);
					FoldedMotion(cargo.Owner, cargo.Delivery.ArrivalTick);
				}
			foreach (var source in _active.Keys)
				if (source.Cue == SoundCue.ConveyorMotion && !_anchors.Contains(source.Cell)) Stop(source);
			foreach (var (outlet, shipment) in world._inFlight)
				if (!shipment.HeldTicks.HasValue && shipment.ArrivalTick > world.CurrentTick) DeliveryMotion(outlet.Sender, shipment.Inlet.Receiver);

			void Visit(PlacedBuilding device)
			{
				if (device.Definition.IsTransport && _routes.TryAdd(device, default)) _component.Add(device);
			}
		}
	}
}
