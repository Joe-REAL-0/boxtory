#nullable enable
using System.Collections.Generic;
using System.Globalization;

public sealed partial class DebugManager
{
	private void PreviewMusic(IReadOnlyList<string> args)
	{
		if (args.Count == 1 && args[0].Equals("list", IgnoreCase))
		{
			for (int i = 1; i <= MusicManager.TrackCount; i++) Print(BgmLabel(i));
		}
		else if (args.Count == 1 && args[0].Equals("stop", IgnoreCase))
		{
			MusicManager.Instance.StopMusic();
			Print(L10n.Text("ui.bgm_stopped"));
		}
		else if (args.Count == 1 && args[0].Equals("auto", IgnoreCase))
		{
			MusicManager.Instance.ResumeAutomatic();
			Print(L10n.Text("ui.bgm_automatic"));
		}
		else if (args.Count == 2 && args[0].Equals("play", IgnoreCase))
		{
			int number = ResolveTrack(args[1]);
			if (number < 1 || number > MusicManager.TrackCount)
			{
				Print(L10n.Format("ui.bgm_invalid_track", MusicManager.TrackCount));
				return;
			}
			string title = L10n.Text(MusicManager.TitleKey(number));
			if (!MusicManager.Instance.SelectTrack(number)) { Print(L10n.Format("ui.bgm_load_failed", title)); return; }
			Print(L10n.Format("ui.bgm_playing", number, title));
		}
		else if (args.Count == 2 && args[0].Equals("volume", IgnoreCase))
		{
			if (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int percent) || percent is < 0 or > 100)
			{
				Print(L10n.Text("ui.bgm_invalid_volume"));
				return;
			}
			MusicManager.Instance.SetMusicVolume(percent / 100f);
			Print(L10n.Format("ui.bgm_volume_set", percent));
		}
		else Print(L10n.Text("ui.bgm_help"));
	}

	private static int ResolveTrack(string value)
	{
		if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return number;
		for (int i = 1; i <= MusicManager.TrackCount; i++)
			if (value.Equals(MusicManager.TrackId(i), IgnoreCase)) return i;
		return 0;
	}

	private static string BgmLabel(int number) => $"{number} · {MusicManager.TrackId(number)} · {L10n.Text(MusicManager.TitleKey(number))}";
}
