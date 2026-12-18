#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;

public sealed partial class DebugManager
{
	private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
	private readonly List<DebugCommandLine.Word> _words = new();
	private readonly List<DebugCompletion> _matches = new();
	private readonly record struct CatalogName(string Id, string Source, string Display, string Label);
	private readonly List<CatalogName> _items = new(), _nodes = new();
	private long _nameRevision = -1;
	private string? _nameLocale;

	private IReadOnlyList<CatalogName> CatalogNames(bool research)
	{
		string locale = TranslationServer.GetLocale();
		if (_nameRevision != PrototypeCatalog.Revision || _nameLocale != locale)
		{
			_items.Clear();
			_nodes.Clear();
			static CatalogName Entry(string id, string key, Translation chinese)
			{
				string display = L10n.Text(key);
				string source = chinese.GetMessage(key).ToString();
				return new(id, source.Length == 0 ? key : source, display, $"{id} · {display}");
			}
			var itemText = ResourceLoader.Load<Translation>("res://data/localization/zh/item.po");
			var researchText = ResourceLoader.Load<Translation>("res://data/localization/zh/research.po");
			foreach (string id in ItemManager.Instance.ItemIds) _items.Add(Entry(id, ItemManager.Instance.GetDisplayName(id), itemText));
			foreach (var node in ResearchManager.Instance.Definitions) _nodes.Add(Entry(node.Id, node.Name, researchText));
			_nameRevision = PrototypeCatalog.Revision;
			_nameLocale = locale;
		}
		return research ? _nodes : _items;
	}

	private bool TryResolveCatalogId(string value, bool research, out string id)
	{
		id = string.Empty;
		bool ambiguous = false;
		foreach (var entry in CatalogNames(research))
		{
			if (entry.Id.Equals(value, IgnoreCase)) { id = entry.Id; return true; }
			if (!entry.Source.Equals(value, IgnoreCase) && !entry.Display.Equals(value, IgnoreCase)) continue;
			ambiguous |= id.Length != 0;
			id = entry.Id;
		}
		if (!ambiguous && id.Length != 0) return true;
		Print(L10n.Format(ambiguous ? "ui.ambiguous_name_use_the_internal_id" : research ? "ui.unknown_research_node" : "ui.unknown_item", value));
		return false;
	}

	private static string JoinArgs(IReadOnlyList<string> args, int start, int count)
	{
		if (count == 1) return args[start];
		var name = new System.Text.StringBuilder(args[start]);
		for (int i = 1; i < count; i++) name.Append(' ').Append(args[start + i]);
		return name.ToString();
	}

	private IReadOnlyList<DebugCompletion> GetCompletions(string line, int caret)
	{
		_matches.Clear();
		if (line.Length == 0) return _matches;
		DebugCommandLine.Split(line, _words); // An open quote is expected while editing.
		int index = 0;
		while (index < _words.Count && _words[index].End < caret) index++;
		bool atWord = index < _words.Count && _words[index].Start <= caret;
		int start = atWord ? _words[index].Start : caret;
		int end = atWord ? _words[index].End : caret;
		Argument argument = Argument.Command;
		if (index > 0)
		{
			if (!_commands.TryGetValue(CommandName(_words[0].Value(line)), out var command)) return _matches;
			// A display name can span several unquoted words; leave /item's final numeric quantity alone.
			if (index >= 2 && command.Suggestions is [_, Argument.Item or Argument.ResearchNode])
			{
				argument = command.Suggestions[1];
				int last = _words.Count - 1;
				// If the caret sits in a missing name before a quantity, insert rather than replace it.
				if (argument == Argument.Item && (last > 2 || last == 2 && !atWord) &&
					int.TryParse(_words[last].Value(line), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) last--;
				if (index > last + 1 || index > last && atWord) return _matches;
				if (last >= 2 && caret >= _words[2].Start)
				{
					start = _words[2].Start;
					end = Math.Max(end, _words[last].End);
				}
			}
			else if (index > 2 && command.Suggestions is [_, Argument.SfxCue] && _words[1].Value(line).Equals("play", IgnoreCase))
				argument = Argument.SfxCue;
			else if (index > command.Suggestions.Length) return _matches;
			else argument = command.Suggestions[index - 1];
		}
		string prefix = DebugCommandLine.Decode(line.AsSpan(start, caret - start));
		void Add(string value, string label)
		{
			string token = DebugCommandLine.Quote(value);
			_matches.Add(new(label, token, start, end));
		}
		void Suggest(string value)
		{
			if (value.StartsWith(prefix, IgnoreCase)) Add(value, value);
		}
		switch (argument)
		{
			case Argument.Command:
				bool slash = index == 0 || prefix.StartsWith('/');
				prefix = CommandName(prefix);
				foreach (string name in _commands.Keys)
					if (name.StartsWith(prefix, IgnoreCase)) Add(slash ? "/" + name : name, "/" + name);
				break;
			case Argument.Resource: Suggest("credit"); Suggest("data"); break;
			case Argument.ResearchAction: Suggest("lock"); Suggest("unlock"); break;
			case Argument.Tutorial:
				foreach (string id in TutorialManager.Instance.Ids) Suggest(id);
				break;
			case Argument.BgmAction: Suggest("list"); Suggest("play"); Suggest("stop"); Suggest("auto"); Suggest("volume"); break;
			case Argument.BgmTrack:
				if (!_words[1].Value(line).Equals("play", IgnoreCase)) break;
				for (int i = 1; i <= MusicManager.TrackCount; i++)
				{
					string number = i.ToString(CultureInfo.InvariantCulture);
					string id = MusicManager.TrackId(i);
					if (number.StartsWith(prefix, IgnoreCase)) Add(number, BgmLabel(i));
					else if (id.StartsWith(prefix, IgnoreCase) || L10n.Text(MusicManager.TitleKey(i)).StartsWith(prefix, IgnoreCase))
						Add(id, BgmLabel(i));
				}
				break;
			case Argument.SfxAction: Suggest("list"); Suggest("play"); Suggest("stop"); break;
			case Argument.SfxCue:
				string action = _words[1].Value(line);
				if (!action.Equals("play", IgnoreCase) && !action.Equals("stop", IgnoreCase)) break;
				foreach (var (id, cue) in SfxCues)
					if (id.StartsWith(prefix, IgnoreCase) && _sounds.TryGetCue(cue, out _, out _))
						Add(id, SfxLabel(id));
				break;
			case Argument.Slot:
				int slots = GameManager.Instance.ActiveWorld?.Inventory.SlotCount ?? 0;
				for (int i = 1; i <= slots; i++) Suggest(i.ToString(CultureInfo.InvariantCulture));
				break;
			case Argument.Item:
			case Argument.ResearchNode:
				foreach (var entry in CatalogNames(argument == Argument.ResearchNode))
					if (entry.Id.StartsWith(prefix, IgnoreCase) || entry.Source.StartsWith(prefix, IgnoreCase) || entry.Display.StartsWith(prefix, IgnoreCase))
						Add(entry.Id, entry.Label); // IDs stay unambiguous across locales and duplicate display names.
				break;
		}
		return _matches;
	}
}
