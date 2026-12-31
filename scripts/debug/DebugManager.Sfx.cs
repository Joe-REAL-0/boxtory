#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed partial class DebugManager
{
	private const int MaxPreviewShots = 32;
	private static readonly SortedDictionary<string, SoundCue> SfxCues = BuildSfxIds();
	private readonly List<(SoundCue Cue, AudioStream Stream, bool Loops)> _requestedCues = new();
	private readonly Dictionary<SoundCue, AudioStreamPlayer> _previewLoops = new();
	private readonly List<(SoundCue Cue, AudioStreamPlayer Voice)> _previewShots = new();
	private SoundManager _sounds = null!;
	private Node _sfxPreview = null!;

	private static SortedDictionary<string, SoundCue> BuildSfxIds()
	{
		var ids = new SortedDictionary<string, SoundCue>(StringComparer.OrdinalIgnoreCase);
		foreach (var cue in Enum.GetValues<SoundCue>())
			if (SoundManager.AssetFor(cue) == cue) ids.Add(cue.ToString().ToSnakeCase(), cue);
		return ids;
	}

	private static string SfxLabel(string id) => $"{id} · {L10n.Text("ui.sfx_cue_" + id)}";

	private void PreviewSfx(IReadOnlyList<string> args)
	{
		if (args.Count == 1 && args[0].Equals("list", IgnoreCase))
		{
			foreach (var (id, cue) in SfxCues)
				if (_sounds.TryGetCue(cue, out _, out bool loops))
					Print($"{SfxLabel(id)} · {L10n.Text(loops ? "ui.sfx_loop" : "ui.sfx_one_shot")}");
		}
		else if (args.Count >= 2 && args[0].Equals("play", IgnoreCase)) PlayPreviewCues(args);
		else if (args.Count is 1 or 2 && args[0].Equals("stop", IgnoreCase))
		{
			if (args.Count == 1)
			{
				foreach (var voice in _previewLoops.Values) RemovePreviewVoice(voice);
				_previewLoops.Clear();
				foreach (var shot in _previewShots) RemovePreviewVoice(shot.Voice);
				_previewShots.Clear();
				Print(L10n.Text("ui.sfx_stopped_all"));
			}
			else if (SfxCues.TryGetValue(args[1], out var cue))
			{
				if (_previewLoops.Remove(cue, out var loop)) RemovePreviewVoice(loop);
				for (int i = _previewShots.Count - 1; i >= 0; i--)
				{
					if (_previewShots[i].Cue != cue) continue;
					RemovePreviewVoice(_previewShots[i].Voice);
					_previewShots.RemoveAt(i);
				}
				Print(L10n.Format("ui.sfx_stopped", args[1]));
			}
			else Print(L10n.Format("ui.sfx_unknown", args[1]));
		}
		else Print(L10n.Text("ui.sfx_help"));
	}

	private void PlayPreviewCues(IReadOnlyList<string> args)
	{
		_requestedCues.Clear();
		int shots = _previewShots.Count;
		for (int i = 1; i < args.Count; i++)
		{
			if (!SfxCues.TryGetValue(args[i], out var cue)) { Print(L10n.Format("ui.sfx_unknown", args[i])); return; }
			if (!_sounds.TryGetCue(cue, out var stream, out bool loops)) { Print(L10n.Format("ui.sfx_missing", args[i])); return; }
			if (!loops && ++shots > MaxPreviewShots) { Print(L10n.Format("ui.sfx_capacity", MaxPreviewShots)); return; }
			_requestedCues.Add((cue, stream, loops));
		}

		foreach (var (cue, stream, loops) in _requestedCues)
		{
			if (loops && _previewLoops.ContainsKey(cue)) continue;
			var voice = new AudioStreamPlayer { Stream = stream, VolumeLinear = loops ? SoundManager.LoopGain : 1f };
			_sfxPreview.AddChild(voice);
			if (loops) _previewLoops.Add(cue, voice);
			else
			{
				_previewShots.Add((cue, voice));
				voice.Finished += () =>
				{
					if (_previewShots.Remove((cue, voice))) RemovePreviewVoice(voice);
				};
			}
			voice.Play();
		}
		Print(L10n.Format("ui.sfx_playing", JoinArgs(args, 1, args.Count - 1)));
	}

	private void RemovePreviewVoice(AudioStreamPlayer voice)
	{
		voice.Stop();
		_sfxPreview.RemoveChild(voice);
		voice.QueueFree();
	}
}
