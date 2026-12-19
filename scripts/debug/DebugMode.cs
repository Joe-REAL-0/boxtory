using System;
using Godot;

internal static class DebugMode
{
	// Artist preview exports carry the "boxtory-debug-mode" custom feature so the
	// build opens with every debug rule active without needing command-line arguments.
	internal static bool Enabled { get; } =
		Array.IndexOf(OS.GetCmdlineUserArgs(), "--debug-mode") >= 0 ||
		OS.HasFeature("boxtory-debug-mode");
}
