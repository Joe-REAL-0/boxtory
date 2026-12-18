#nullable enable
using System;
using Godot;

/// <summary>One persistent soundtrack player for menus, workshop tabs and console overrides.</summary>
public sealed partial class MusicManager : AudioStreamPlayer
{
	private readonly record struct Track(string Id, string Title);
	// Stable console numbering: the six workshop tracks are followed by the menu theme.
	private static readonly Track[] Tracks =
	[
		new("five_by_five", "ui.bgm_track_opening"),
		new("blueprint_glow", "ui.bgm_track_puzzle"),
		new("copper_lines", "ui.bgm_track_factory"),
		new("quiet_gears", "ui.bgm_track_drumless"),
		new("folded_space", "ui.bgm_track_ambient"),
		new("box_in_box", "ui.bgm_track_chamber"),
		new("before_shift", "ui.bgm_track_title"),
	];
	internal static MusicManager Instance { get; private set; } = null!;
	internal static int TrackCount => Tracks.Length;
	internal static string TitleKey(int number) => Tracks[number - 1].Title;
	internal static string TrackId(int number) => Tracks[number - 1].Id;

	private const float FadeInSeconds = 2f, FadeOutSeconds = 3f, SwitchFadeSeconds = 0.75f;
	private enum Phase { Silent, Waiting, PlayingTrack, Switching }
	private Phase _phase;
	private bool? _menu;
	private bool _automatic = true;
	private int _current;
	private int _next;
	private AudioStream? _selectedStream;
	private double _wait, _length;
	private float _level, _musicVolume = 0.2f;

	public override void _EnterTree() => Instance = this;

	public override void _Ready()
	{
		ProcessMode = ProcessModeEnum.Always;
		VolumeLinear = 0;
		SetProcess(false);
		Finished += OnTrackFinished;
	}

	public override void _ExitTree()
	{
		Finished -= OnTrackFinished;
		Instance = null!;
	}

	internal void SetMenu(bool menu)
	{
		if (_menu == menu) return;
		_menu = menu;
		if (_automatic) QueueAutomaticStart();
	}

	internal bool SelectTrack(int number)
	{
		if (number < 1 || number > TrackCount) return false;
		var stream = number == _current ? Stream : LoadTrack(number);
		if (stream == null) return false;
		_automatic = false;
		Queue(number, 0, stream);
		return true;
	}

	internal void StopMusic()
	{
		_automatic = false;
		Queue(0, 0);
	}

	internal void ResumeAutomatic()
	{
		if (_automatic) return;
		_automatic = true;
		QueueAutomaticStart();
	}

	internal void SetMusicVolume(float volume)
	{
		_musicVolume = Mathf.Clamp(volume, 0f, 1f);
		VolumeLinear = _musicVolume * _level;
	}

	private void QueueAutomaticStart() => Queue(_menu.HasValue ? (_menu.Value ? TrackCount : 1) : 0, Random.Shared.Next(8, 19));

	// Only the latest request survives a fade or a silent interval.
	private void Queue(int number, double wait, AudioStream? selected = null)
	{
		_next = number;
		_wait = wait;
		_selectedStream = selected;
		if (Playing && _level > 0) _phase = Phase.Switching;
		else EnterGap();
	}

	private void EnterGap()
	{
		Stop();
		Stream = null;
		_current = 0;
		SetLevel(0);
		SetProcess(_next != 0);
		if (_next == 0) _phase = Phase.Silent;
		else if (_wait > 0) _phase = Phase.Waiting;
		else StartQueuedTrack();
	}

	private static AudioStream? LoadTrack(int number) =>
		ResourceLoader.Load<AudioStream>("res://assets/music/" + TrackId(number) + ".wav");

	private void StartQueuedTrack()
	{
		var stream = _selectedStream ?? LoadTrack(_next);
		_selectedStream = null;
		if (stream == null) { _next = 0; EnterGap(); return; }
		_current = _next;
		_next = 0;
		_length = stream.GetLength();
		Stream = stream;
		_phase = Phase.PlayingTrack;
		Play();
	}

	public override void _Process(double delta)
	{
		switch (_phase)
		{
			case Phase.Waiting:
				_wait -= delta;
				if (_wait <= 0) StartQueuedTrack();
				break;
			case Phase.PlayingTrack:
				// Use the audio clock: frame stalls and seeks must not shift the outro.
				double position = GetPlaybackPosition();
				SetLevel((float)Math.Clamp(Math.Min(position / FadeInSeconds, (_length - position) / FadeOutSeconds), 0, 1));
				break;
			case Phase.Switching:
				SetLevel(Mathf.MoveToward(_level, 0, (float)delta / SwitchFadeSeconds));
				if (_level == 0) EnterGap();
				break;
		}
	}

	private void SetLevel(float level)
	{
		if (level == _level) return;
		_level = level;
		VolumeLinear = _musicVolume * level;
	}

	private void OnTrackFinished()
	{
		if (_phase == Phase.Switching) { EnterGap(); return; }
		if (_phase != Phase.PlayingTrack) return;
		if (!_automatic) { SetLevel(0); Play(); return; }
		_next = _menu == true ? TrackCount : _current % (TrackCount - 1) + 1;
		_wait = Random.Shared.Next(10, 16);
		EnterGap();
	}
}
