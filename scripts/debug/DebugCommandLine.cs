#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

internal readonly record struct DebugCompletion(string Label, string Token, int Start, int End)
{
	internal string Insert(string line, out int caret)
	{
		bool addSpace = End == line.Length || !char.IsWhiteSpace(line[End]);
		caret = Start + Token.Length + 1;
		return string.Concat(line.AsSpan(0, Start), Token, addSpace ? " " : "", line.AsSpan(End));
	}
}

internal static class DebugCommandLine
{
	internal readonly record struct Word(int Start, int End)
	{
		internal string Value(string line) => Decode(line.AsSpan(Start, End - Start));
	}

	// Keep source spans: completion replaces the argument at the caret, not the rest of the line.
	internal static bool Split(string line, List<Word> words)
	{
		words.Clear();
		bool quoted = false;
		for (int i = 0; i < line.Length;)
		{
			if (char.IsWhiteSpace(line[i])) { i++; continue; }
			int start = i;
			for (; i < line.Length; i++)
			{
				char c = line[i];
				if (c == '"') quoted = !quoted;
				else if (!quoted && char.IsWhiteSpace(c)) break;
				else if (quoted && c == '\\' && i + 1 < line.Length && line[i + 1] is '"' or '\\') i++;
			}
			words.Add(new(start, i));
		}
		return !quoted;
	}

	internal static string Decode(ReadOnlySpan<char> text)
	{
		if (!text.Contains('"')) return text.ToString();
		var result = new StringBuilder(text.Length);
		bool quoted = false;
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (c == '"') { quoted = !quoted; continue; }
			if (quoted && c == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\') c = text[++i];
			result.Append(c);
		}
		return result.ToString();
	}

	internal static string Quote(string value)
	{
		foreach (char c in value)
			if (char.IsWhiteSpace(c) || c == '"') return '"' + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + '"';
		return value;
	}
}
