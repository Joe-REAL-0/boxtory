#nullable enable
using System;
using Godot;

public enum SoundCue
{
	IndustrialWork, ServiceWork,
	MachinePlace, BeltPlace, GhostPlace, BoxDeploy, Rotate, Mirror, Variant, Rejected,
	ItemTake, ItemPut, Income, LandPurchase, PanelOpen, Configure,
	ResearchQueued, ResearchComplete, MilestoneComplete, SaveSuccess, SaveFailure, ResearchDataFlow
}

/// <summary>Published gameplay cues, independent of audio assets, volume and playback.</summary>
public sealed partial class SoundTriggers : Node
{
	[Signal] public delegate void TriggeredEventHandler(StringName cue, StringName phase, Vector2I cell);

	// Factory cells are zero-based. Global/UI actions do not have a source cell.
	public static readonly Vector2I NoCell = new(-1, -1);
	private static readonly StringName[] CueNames = Array.ConvertAll(Enum.GetNames<SoundCue>(), name => new StringName(name));
	private static readonly StringName OneShot = new("pulse"), Start = new("start"), Stop = new("stop");
	private static SoundTriggers? _instance;

	public override void _Ready()
	{
		if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--trace-sound") >= 0)
			Triggered += (cue, phase, cell) => GD.Print($"[sound] {cue} {phase} {cell}");
	}

	public override void _EnterTree() => _instance = this;
	public override void _ExitTree() => _instance = null;

	internal static void Pulse(SoundCue cue, Vector2I? cell = null) => Emit(cue, OneShot, cell ?? NoCell);
	internal static void Loop(SoundCue cue, Vector2I cell, bool active) => Emit(cue, active ? Start : Stop, cell);
	internal static StringName NameOf(SoundCue cue) => CueNames[(int)cue];

	private static void Emit(SoundCue cue, StringName phase, Vector2I cell) =>
		_instance?.EmitSignal(SignalName.Triggered, NameOf(cue), phase, cell);
}
