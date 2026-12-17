#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed partial class DebugManager : Node
{
	public static DebugManager? Instance { get; private set; }

	private enum Argument { Command, Resource, Slot, Item, ResearchAction, ResearchNode }
	private readonly record struct Command(string Description, Action<IReadOnlyList<string>> Run, Argument[] Suggestions);
	private readonly SortedDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);
	private readonly GodotLogCapture _log = new();
	private DebugConsole _console = null!;

	public override void _EnterTree()
	{
		ProcessMode = ProcessModeEnum.Always;
		Instance = this;
		OS.AddLogger(_log);
		RegisterCommand("help", "列出命令，或查看指定命令的帮助。", ShowHelp, Argument.Command);
		RegisterCommand("clear", "清空控制台日志。", args =>
		{
			if (args.Count == 0) _console.ClearLog();
			else Print(L10n.Text("用法: clear"));
		});
		RegisterCommand("resource", "/resource <credit|data> <amount>：设置当前信用点或研究数据。", SetResource, Argument.Resource);
		RegisterCommand("item", "/item <bag-slot> <item-id> <amount>：向指定背包槽位添加物品。", AddItem, Argument.Slot, Argument.Item);
		RegisterCommand("research", "/research <lock|unlock> <node-id>：跳转到科研图中目标列之前或之后。", SetResearch, Argument.ResearchAction, Argument.ResearchNode);
		RegisterCommand("logs", "/logs：输出最近捕获的 Godot 日志。", ShowLogs);
	}

	public override void _Ready()
	{
		_console = GD.Load<PackedScene>("res://scene/prefab/menu/debug_console.tscn").Instantiate<DebugConsole>();
		_console.Log = _log;
		_console.Submit = ExecuteCommand;
		_console.Complete = GetCompletions;
		AddChild(_console);
	}

	public override void _ExitTree()
	{
		OS.RemoveLogger(_log);
		_commands.Clear();
		Instance = null;
	}

	/// <summary>Registers a single-word command on the main thread. Names are case-insensitive; duplicates are rejected.</summary>
	public bool RegisterCommand(string name, string description, Action<IReadOnlyList<string>> handler) =>
		RegisterCommand(name, description, handler, []);

	private bool RegisterCommand(string name, string description, Action<IReadOnlyList<string>> handler, params Argument[] suggestions)
	{
		if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description) || handler == null) return false;
		name = CommandName(name);
		if (name.Length == 0 || name[0] == '/') return false;
		foreach (char c in name)
			if (char.IsWhiteSpace(c) || c == '"') return false;
		return _commands.TryAdd(name, new Command(description, handler, suggestions));
	}

	/// <summary>Writes plain text to the in-game log without emitting a duplicate engine message.</summary>
	public void Print(string message) => _log.Append("INFO", message);

	private void ShowHelp(IReadOnlyList<string> args)
	{
		if (args.Count == 0)
		{
			foreach (var (name, command) in _commands) Print(HelpText(name, command));
		}
		else if (args.Count != 1) Print(L10n.Text("用法: help [命令]"));
		else if (_commands.TryGetValue(CommandName(args[0]), out var cmd)) Print(HelpText(CommandName(args[0]), cmd));
		else Print(L10n.Format("未知命令: {0}", args[0]));
	}

	private static string HelpText(string name, Command command) => command.Description.StartsWith('/')
		? L10n.Text(command.Description) : $"/{name} — {L10n.Text(command.Description)}";

	private static string CommandName(string name) => name.StartsWith('/') ? name[1..] : name;

	private bool TryGetWorld(out FactoryWorld world)
	{
		world = GameManager.Instance.ActiveWorld!;
		if (world != null) return true;
		Print(L10n.Text("请先进入车间。"));
		return false;
	}

	private void SetResearch(IReadOnlyList<string> args)
	{
		bool unlock = args.Count > 0 && args[0].Equals("unlock", StringComparison.OrdinalIgnoreCase);
		if (args.Count < 2 || !unlock && !args[0].Equals("lock", StringComparison.OrdinalIgnoreCase))
		{
			Print(L10n.Text("用法: /research <lock|unlock> <node-id>"));
			return;
		}
		if (!TryGetWorld(out _) || !TryResolveCatalogId(JoinArgs(args, 1, args.Count - 1), research: true, out string id)) return;
		if (ResearchManager.Instance.TrySetDebugResearchColumn(id, unlock, out string error))
			Print(L10n.Format(unlock ? "已解锁至 {0} 所在列（含本列）。" : "已从 {0} 所在列起重新锁定。", id));
		else Print(error);
	}

	private void ShowLogs(IReadOnlyList<string> args)
	{
		if (args.Count != 0) Print(L10n.Text("用法: /logs"));
		else if (!_log.ReplayEngineLog()) Print(L10n.Text("尚未捕获 Godot 日志。"));
	}

	private void ExecuteCommand(string line)
	{
		bool valid = DebugCommandLine.Split(line, _words);
		if (_words.Count == 0) return;
		_log.Append(">", line);
		if (!valid) { Print(L10n.Text("双引号未闭合。")); return; }
		string name = CommandName(_words[0].Value(line));
		if (!_commands.TryGetValue(name, out var command))
		{
			Print(L10n.Format("未知命令: {0}。输入 help 查看命令列表。", name));
			return;
		}
		var args = new string[_words.Count - 1];
		for (int i = 0; i < args.Length; i++) args[i] = _words[i + 1].Value(line);
		try { command.Run(args); }
		catch (Exception error) { GD.PushError($"/{name}: {error}"); }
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
