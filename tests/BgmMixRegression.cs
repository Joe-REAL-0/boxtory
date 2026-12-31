#if BOXTORY_DEBUG
using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

internal static class BgmMixRegression
{
	private static readonly string[] Tracks =
	[
		"five_by_five.wav", "blueprint_glow.wav", "copper_lines.wav", "quiet_gears.wav",
		"folded_space.wav", "box_in_box.wav", "before_shift.wav",
	];

	internal static async Task CheckConsole(Node test, Action<string> run, Action<Key> press, Func<Task> frame)
	{
		async Task Until(Func<bool> condition, string failure)
		{
			ulong deadline = Time.GetTicksMsec() + 4000;
			while (!condition())
			{
				Check(Time.GetTicksMsec() < deadline, failure);
				await frame();
			}
		}

		var music = test.GetNode<MusicManager>("/root/MusicManager");
		music.SetMenu(false);
		Check(!music.Playing, "Workshop music started without an opening silence");
		music._Process(7);
		Check(!music.Playing, "Opening silence ended too soon");
		music._Process(12);
		Check(music.Playing && music.Stream?.ResourcePath.EndsWith(Tracks[0]) == true && Mathf.IsZeroApprox(music.VolumeLinear), "Workshop did not fade in from silence");
		await Until(() => music.VolumeLinear is > 0.01f and < 0.19f, "Intro skipped the gain ramp");
		music.Seek(5);
		await Until(() => Mathf.IsEqualApprox(music.VolumeLinear, 0.2f), "Intro never reached the selected gain");
		music.Seek((float)music.Stream!.GetLength() - 1.5f);
		await Until(() => music.VolumeLinear is > 0.01f and < 0.15f, "Outro did not fade before the track ended");
		// Playback can end on the audio thread before Finished schedules the gap on the main thread.
		await Until(() => !music.Playing && music.Stream == null, "Automatic soundtrack did not leave a gap after the outro");
		music._Process(9);
		Check(!music.Playing, "The second song cut the silent interval short");
		music._Process(6);
		Check(music.Playing && music.Stream?.ResourcePath.EndsWith(Tracks[1]) == true, "Automatic playlist did not continue after the gap");
		for (int i = 0; i < Tracks.Length; i++)
		{
			run($"/bgm play {i + 1}");
			await Until(() => music.Playing && music.Stream?.ResourcePath.EndsWith(Tracks[i]) == true, $"Track {i + 1} did not start after switching");
			Check(music.Playing && music.Stream is AudioStreamWav && music.Stream.ResourcePath == "res://assets/music/" + Tracks[i],
				$"Track {i + 1} did not select its expected WAV");
		}
		using var song = music.GetStreamPlayback();
		run("/bgm play 8");
		Check(music.GetStreamPlayback() == song, "Invalid music selection changed playback");

		var sounds = test.GetNode<SoundManager>("/root/SoundManager");
		var cell = (Vector2I)(test.GetViewport().GetVisibleRect().GetCenter() / FactoryBoard.CellSize);
		press(Key.Escape);
		SoundTriggers.Loop(SoundCue.IndustrialWork, cell, true);
		try
		{
			var live = sounds.GetChildren().OfType<AudioStreamPlayer2D>().Single(p => p.Stream?.ResourcePath == "res://assets/sfx/industrial_work.wav");
			await Until(() => live.GetPlaybackPosition() > 0, "Gameplay loop never started");
			using var machine = live.GetStreamPlayback();
			press(Key.F2);
			Check(test.GetTree().Paused, "Console did not pause gameplay for mix test");
			run("/sfx play industrial_work research_data_flow research_complete");
			var preview = DebugManager.Instance!.GetNode("SfxPreview");
			AudioStreamPlayer Voice(string id) => preview.GetChildren().OfType<AudioStreamPlayer>().Single(p => p.Playing && p.Stream.ResourcePath == $"res://assets/sfx/{id}.wav");
			var industrial = Voice("industrial_work");
			var dataFlow = Voice("research_data_flow");
			var shot = Voice("research_complete");
			using var first = industrial.GetStreamPlayback();
			using var second = dataFlow.GetStreamPlayback();
			using var pulse = shot.GetStreamPlayback();
			run("/sfx play income unknown_cue"); run("/sfx stop unknown_cue");
			Check(preview.GetChildren().OfType<AudioStreamPlayer>().Count(p => p.Playing) == 3 &&
				industrial.GetStreamPlayback() == first && dataFlow.GetStreamPlayback() == second && shot.GetStreamPlayback() == pulse,
				"Invalid SFX id changed preview voices");
			float m = music.GetPlaybackPosition(), a = industrial.GetPlaybackPosition(), b = dataFlow.GetPlaybackPosition(), c = shot.GetPlaybackPosition();
			await Until(() => music.GetPlaybackPosition() > m && industrial.GetPlaybackPosition() > a && dataFlow.GetPlaybackPosition() > b && shot.GetPlaybackPosition() > c,
				"Music, both preview loops and one-shot did not advance together during pause");
			run("/bgm volume 0");
			Check(Mathf.IsZeroApprox(music.VolumeLinear) && dataFlow.Playing && dataFlow.VolumeLinear > 0, "Music mute affected SFX");
			run("/bgm volume 20");
			run("/sfx play research_data_flow");
			Check(Voice("research_data_flow").GetStreamPlayback() == second, "Replaying an active loop stacked or restarted it");
			run("/sfx stop industrial_work");
			Check(!preview.GetChildren().OfType<AudioStreamPlayer>().Any(p => p.Playing && p.Stream == live.Stream) &&
				dataFlow.GetStreamPlayback() == second && music.GetStreamPlayback() == song, "Targeted stop affected the wrong voices");
			run("/bgm stop");
			await Until(() => !music.Playing, "Stop did not finish fading out");
			Check(!music.Playing && dataFlow.GetStreamPlayback() == second, "Music stop changed the SFX loop");
			run("/bgm play before_shift");
			Check(music.Stream?.ResourcePath == "res://assets/music/before_shift.wav", "Track ID did not select the title track");
			run("/bgm auto");
			await Until(() => !music.Playing, "Auto did not leave silence after the manual override");
			music._Process(19);
			Check(music.Playing && music.Stream?.ResourcePath == "res://assets/music/five_by_five.wav", "Auto did not resume the workshop playlist after the delay");
			run("/sfx stop");
			Check(!preview.GetChildren().OfType<AudioStreamPlayer>().Any(p => p.Playing) && music.Playing, "Global SFX stop failed to isolate preview voices");
			press(Key.Escape);
			float at = live.GetPlaybackPosition();
			await Until(() => live.Playing && live.GetStreamPlayback() == machine && live.GetPlaybackPosition() > at, "Preview stop interrupted the real machine loop");
			SoundTriggers.Loop(SoundCue.IndustrialWork, cell, false);
			await Until(() => !GodotObject.IsInstanceValid(live), "Gameplay loop failed to fade out");
			music.StopMusic();
			await Until(() => !music.Playing, "Final fade did not finish");
			press(Key.F2);
		}
		finally { SoundTriggers.Loop(SoundCue.IndustrialWork, cell, false); }
	}

	private static void Check(bool ok, string failure)
	{
		if (!ok) throw new InvalidOperationException(failure);
	}
}
#endif
