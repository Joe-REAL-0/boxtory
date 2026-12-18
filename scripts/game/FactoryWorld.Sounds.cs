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
		else _sounds ??= new(this);
	}

	private sealed class WorldSounds(FactoryWorld world)
	{
		private const int IdleGrace = BuildingManager.TicksPerSecond / 5;
		// Even a saturated level-one belt delivers in spaced batches. Do not retrigger trade noise per item.
		private const int ServiceIdleGrace = BuildingManager.TravelTicks;
		private readonly record struct Source(SoundCue Cue, Vector2I Cell);
		private readonly Dictionary<Source, long> _active = new();

		internal void Production(PlacedBuilding owner, ProcessingStage stage)
		{
			var cue = stage.Definition.Kind switch
			{
				BuildingKind.ResearchLab => SoundCue.ResearchDataFlow,
				BuildingKind.Buyer or BuildingKind.Market or BuildingKind.Uploader => SoundCue.ServiceWork,
				_ => SoundCue.IndustrialWork,
			};
			var source = new Source(cue, owner.Cell);
			if (_active.TryAdd(source, world.CurrentTick)) SoundTriggers.Loop(cue, owner.Cell, true);
			else _active[source] = world.CurrentTick;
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
		}
	}
}
