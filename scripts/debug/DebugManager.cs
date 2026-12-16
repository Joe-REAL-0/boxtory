#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed partial class DebugManager : Node
{
	public static DebugManager? Instance { get; private set; }

	private readonly record struct Command(string Description, Action<IReadOnlyList<string>> Run);
	private readonly SortedDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);
	private readonly GodotLogCapture _log = new();
	private DebugConsole _console = null!;

	public override void _EnterTree()
	{
		ProcessMode = ProcessModeEnum.Always;
		Instance = this;
		OS.AddLogger(_log);
		RegisterCommand("help", "列出命令，或查看指定命令的帮助。", ShowHelp);
		RegisterCommand("clear", "清空控制台日志。", args =>
		{
			if (args.Count == 0) _console.ClearLog();
			else Print(L10n.Text("用法: clear"));
		});
	}

	public override void _Ready()
	{
		_console = GD.Load<PackedScene>("res://scene/prefab/menu/debug_console.tscn").Instantiate<DebugConsole>();
		_console.Log = _log;
		_console.Submit = ExecuteCommand;
		AddChild(_console);
	}

	public override void _ExitTree()
	{
		OS.RemoveLogger(_log);
		_commands.Clear();
		Instance = null;
	}

	/// <summary>Registers a single-word command on the main thread. Names are case-insensitive; duplicates are rejected.</summary>
	public bool RegisterCommand(string name, string description, Action<IReadOnlyList<string>> handler)
	{
		if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description) || handler == null) return false;
		foreach (char c in name)
			if (char.IsWhiteSpace(c)) return false;
		return _commands.TryAdd(name, new Command(description, handler));
	}

	/// <summary>Writes plain text to the in-game log without emitting a duplicate engine message.</summary>
	public void Print(string message) => _log.Append("INFO", message);

	private void ShowHelp(IReadOnlyList<string> args)
	{
		if (args.Count == 0)
		{
			foreach (var (name, command) in _commands) Print($"{name} — {L10n.Text(command.Description)}");
		}
		else if (args.Count != 1) Print(L10n.Text("用法: help [命令]"));
		else if (_commands.TryGetValue(args[0], out var cmd)) Print($"{args[0]} — {L10n.Text(cmd.Description)}");
		else Print(L10n.Format("未知命令: {0}", args[0]));
	}

	private void ExecuteCommand(string line)
	{
		var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
		if (words.Length == 0) return;
		_log.Append(">", line);
		if (!_commands.TryGetValue(words[0], out var command))
		{
			Print(L10n.Format("未知命令: {0}。输入 help 查看命令列表。", words[0]));
			return;
		}
		try { command.Run(new ArraySegment<string>(words, 1, words.Length - 1)); }
		catch (Exception error) { GD.PushError($"{words[0]}: {error}"); }
	}

	public override void _Input(InputEvent input)
	{
		if (input is not InputEventKey key) return;
		if (key.Keycode == Key.F2 || key.PhysicalKeycode == Key.F2)
		{
			GetViewport().SetInputAsHandled();
			if (!key.Pressed || key.Echo) return;
			if (_console.Visible) _console.Close();
			else _console.Open();
		}
		else if (_console.Visible && key is { Keycode: Key.Escape, Pressed: true, Echo: false })
		{
			GetViewport().SetInputAsHandled();
			_console.Close();
		}
	}
}
