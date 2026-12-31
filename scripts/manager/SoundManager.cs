#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>Loads the cue catalogue once and plays the committed gameplay events.</summary>
public sealed partial class SoundManager : Node
{
	private const string Directory = "res://assets/sfx/";
	private const int MaxOneShots = 12;
	private const float FadeSeconds = 0.12f;
	internal const float LoopGain = 0.32f;
	private static readonly StringName Start = new("start"), Stop = new("stop"), Pulse = new("pulse");
	private static readonly string[] Extensions = ["ogg", "wav", "mp3"];

	private sealed class Clip(AudioStream stream, bool loops)
	{
		internal readonly AudioStream Stream = stream;
		internal readonly bool Loops = loops;
		internal int ActiveSources;
	}

	private sealed class Voice(Clip clip, AudioStreamPlayer2D player)
	{
		internal readonly Clip Clip = clip;
		internal readonly AudioStreamPlayer2D Player = player;
		internal bool Active;
	}

	private readonly Dictionary<SoundCue, Clip> _clips = new();
	private readonly Dictionary<(SoundCue, Vector2I), Voice> _loops = new();
	private readonly List<(SoundCue, Vector2I)> _finished = new();
	private readonly List<AudioStreamPlayer2D> _worldShots = new();
	private readonly List<AudioStreamPlayer> _uiShots = new();
	private SoundTriggers _triggers = null!;

	// Only independent assets are loaded and listed by the preview console.
	internal static SoundCue? AssetFor(SoundCue cue) => cue switch
	{
		SoundCue.ServiceWork or SoundCue.PanelOpen or SoundCue.ResearchQueued or SoundCue.SaveSuccess => null,
		SoundCue.Mirror or SoundCue.Variant or SoundCue.Configure => SoundCue.Rotate,
		SoundCue.ItemTake => SoundCue.ItemPut,
		SoundCue.LandPurchase => SoundCue.MachinePlace,
		SoundCue.MilestoneComplete => SoundCue.ResearchComplete,
		SoundCue.SaveFailure => SoundCue.Rejected,
		_ => cue,
	};

	public override void _Ready()
	{
		foreach (var cue in Enum.GetValues<SoundCue>())
		{
			if (AssetFor(cue) != cue) continue;
			string stem = Directory + cue.ToString().ToSnakeCase();
			foreach (string ext in Extensions)
			{
				string path = $"{stem}.{ext}";
				if (!ResourceLoader.Exists(path)) continue;
				var stream = ResourceLoader.Load<AudioStream>(path);
				if (stream == null) break;
				bool loops = cue is SoundCue.IndustrialWork or SoundCue.ResearchDataFlow;
				SetLoopMode(stream, loops);
				_clips.Add(cue, new Clip(stream, loops));
				break;
			}
		}
		_triggers = GetNode<SoundTriggers>("/root/SoundTriggers");
		_triggers.PlaybackRequested += OnTrigger;
		SetProcess(false);
	}

	public override void _ExitTree() => _triggers.PlaybackRequested -= OnTrigger;

	// Preview the already loaded, loop-configured asset without emitting a gameplay event.
	internal bool TryGetCue(SoundCue cue, out AudioStream stream, out bool loops)
	{
		if (_clips.TryGetValue(cue, out var clip))
		{
			stream = clip.Stream;
			loops = clip.Loops;
			return true;
		}
		stream = null!;
		loops = false;
		return false;
	}

	private static void SetLoopMode(AudioStream stream, bool loops)
	{
		switch (stream)
		{
			case AudioStreamOggVorbis ogg: ogg.Loop = loops; break;
			case AudioStreamMP3 mp3: mp3.Loop = loops; break;
			case AudioStreamWav wav:
				if (loops && wav.LoopEnd <= wav.LoopBegin)
				{
					wav.LoopBegin = 0;
					wav.LoopEnd = (int)Math.Round(wav.GetLength() * wav.MixRate);
				}
				wav.LoopMode = loops ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled;
				break;
		}
	}

	private void OnTrigger(SoundCue cue, StringName phase, Vector2I cell)
	{
		if (AssetFor(cue) is not { } asset || !_clips.TryGetValue(asset, out var clip)) return;
		if (!clip.Loops)
		{
			if (phase == Pulse) PlayOneShot(clip.Stream, cell);
			return;
		}

		var key = (cue, cell);
		if (!_loops.TryGetValue(key, out var voice))
		{
			if (phase != Start) return;
			var player = NewWorldPlayer();
			player.Position = Center(cell);
			player.Stream = clip.Stream;
			player.VolumeLinear = 0;
			voice = new Voice(clip, player);
			_loops.Add(key, voice);
			player.Play();
		}
		bool active = phase == Start;
		if ((!active && phase != Stop) || active == voice.Active) return;
		voice.Active = active;
		clip.ActiveSources += active ? 1 : -1;
		SetProcess(true);
	}

	// Ramp voices only while the mix changes. Same-cue sources share a fixed gain budget.
	public override void _Process(double delta)
	{
		float step = LoopGain * (float)delta / FadeSeconds;
		bool settling = false;
		foreach (var (key, voice) in _loops)
		{
			float target = voice.Active ? LoopGain / voice.Clip.ActiveSources : 0;
			float gain = Mathf.MoveToward(voice.Player.VolumeLinear, target, step);
			voice.Player.VolumeLinear = gain;
			settling |= gain != target;
			if (!voice.Active && gain == 0) _finished.Add(key);
		}
		foreach (var key in _finished)
		{
			_loops.Remove(key, out var voice);
			voice!.Player.Stop();
			voice.Player.QueueFree();
		}
		_finished.Clear();
		SetProcess(settling);
	}

	private static Vector2 Center(Vector2I cell) => ((Vector2)cell + Vector2.One * 0.5f) * FactoryBoard.CellSize;

	private AudioStreamPlayer2D NewWorldPlayer()
	{
		var player = new AudioStreamPlayer2D { MaxDistance = FactoryBoard.CellSize * 10 };
		AddChild(player);
		return player;
	}

	private void PlayOneShot(AudioStream stream, Vector2I cell)
	{
		if (cell == SoundTriggers.NoCell)
		{
			var player = _uiShots.Find(static p => !p.Playing);
			if (player == null)
			{
				if (_uiShots.Count == MaxOneShots) return;
				player = new AudioStreamPlayer();
				AddChild(player);
				_uiShots.Add(player);
			}
			player.Stream = stream;
			player.Play();
		}
		else
		{
			var player = _worldShots.Find(static p => !p.Playing);
			if (player == null)
			{
				if (_worldShots.Count == MaxOneShots) return;
				player = NewWorldPlayer();
				_worldShots.Add(player);
			}
			player.Position = Center(cell);
			player.Stream = stream;
			player.Play();
		}
	}
}
