using System;
using Godot;

internal static class DebugMode
{
	internal static bool Enabled { get; } =
		Array.IndexOf(OS.GetCmdlineUserArgs(), "--debug-mode") >= 0;
}
