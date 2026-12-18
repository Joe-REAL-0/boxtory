using System;
using System.Globalization;
using Godot;

internal static class L10n
{
	internal const string Chinese = "zh_CN";
	internal const string English = "en";

	// Inputs are stable message IDs. Literal and player-authored strings pass through.
	internal static string Text(string id)
	{
		if (id.Length == 0) return id;
		using var key = new StringName(id);
		using var translation = TranslationServer.Translate(key);
		return translation.ToString();
	}

	internal static string Format(string id, params ReadOnlySpan<object?> args) =>
		string.Format(CultureInfo.InvariantCulture, Text(id), args);
}
