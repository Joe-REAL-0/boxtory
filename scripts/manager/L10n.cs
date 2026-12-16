using System;
using System.Globalization;
using Godot;

internal static class L10n
{
	internal const string Chinese = "zh_CN";
	internal const string English = "en";

	// Chinese source text is also the fallback for missing catalog entries.
	internal static string Text(string source, StringName? context = null)
	{
		if (source.Length == 0) return source;
		using var key = new StringName(source);
		using var translation = TranslationServer.Translate(key, context);
		return translation.ToString();
	}

	internal static string Format(string source, params ReadOnlySpan<object?> args) =>
		string.Format(CultureInfo.InvariantCulture, Text(source), args);
}
