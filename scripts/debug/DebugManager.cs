#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed partial class DebugManager : Node
{
	public static DebugManager? Instance { get; private set; }

	private enum Argument { Command, Resource, Slot, Item, ResearchAction, ResearchNode, Tutorial, BgmAction, BgmTrack, SfxAction, SfxCue }
	private readonly record struct Command(string Description, Action<IReadOnlyList<string>> Run, Argument[] Suggestions);
	private readonly SortedDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);
	private readonly GodotLogCapture _log = new();
	private DebugConsole _console = null!;

	public override void _EnterTree()
	{
		ProcessMode = ProcessModeEnum.Always;
		Instance = this;
		TranslationServer.AddTranslation(GD.Load<Translation>("res://data/localization/zh/debug.po"));
		TranslationServer.AddTranslation(GD.Load<Translation>("res://data/localization/en/debug.po"));
		OS.AddLogger(_log);
		RegisterCommand("help", "ui.list_commands_or_show_help_for_a_command", ShowHelp, Argument.Command);
		RegisterCommand("clear", "ui.clear_the_console_log", args =>
		{
			if (args.Count == 0) _console.ClearLog();
			else Print(L10n.Text("ui.usage_clear"));
		});
		RegisterCommand("resource", "ui.resource_credit_data_amount_set_the_current_credit_balance_or_stored_res", SetResource, Argument.Resource);
		RegisterCommand("item", "ui.item_bag_slot_item_id_amount_add_items_to_a_specific_backpack_slot", AddItem, Argument.Slot, Argument.Item);
		RegisterCommand("research", "ui.research_lock_unlock_node_id_jump_to_just_before_or_after_the_target_res", SetResearch, Argument.ResearchAction, Argument.ResearchNode);
		RegisterCommand("tutorial", "ui.debug_tutorial_help", PlayTutorial, Argument.Tutorial);
		RegisterCommand("logs", "ui.logs_replay_recently_captured_godot_log_messages", ShowLogs);
		RegisterCommand("bgm", "ui.bgm_help", PreviewMusic, Argument.BgmAction, Argument.BgmTrack);
		RegisterCommand("sfx", "ui.sfx_help", PreviewSfx, Argument.SfxAction, Argument.SfxCue);
	}

	public override void _Ready()
	{
		_console = GD.Load<PackedScene>("res://scene/prefab/menu/debug_console.tscn").Instantiate<DebugConsole>();
		_console.Log = _log;
		_console.Submit = ExecuteCommand;
		_console.Complete = GetCompletions;
		AddChild(_console);
		_sounds = GetNode<SoundManager>("/root/SoundManager");
		_sfxPreview = new Node { Name = "SfxPreview" };
		AddChild(_sfxPreview);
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
		else if (args.Count != 1) Print(L10n.Text("ui.usage_help_command"));
		else if (_commands.TryGetValue(CommandName(args[0]), out var cmd)) Print(HelpText(CommandName(args[0]), cmd));
		else Print(L10n.Format("ui.unknown_command", args[0]));
	}

	private static string HelpText(string name, Command command) => command.Description.StartsWith('/')
		? L10n.Text(command.Description) : $"/{name} — {L10n.Text(command.Description)}";

	private static string CommandName(string name) => name.StartsWith('/') ? name[1..] : name;

	private bool TryGetWorld(out FactoryWorld world)
	{
		world = GameManager.Instance.ActiveWorld!;
		if (world != null) return true;
		Print(L10n.Text("ui.start_a_workshop_session_first"));
		return false;
	}

	private void SetResearch(IReadOnlyList<string> args)
	{
		bool unlock = args.Count > 0 && args[0].Equals("unlock", StringComparison.OrdinalIgnoreCase);
		if (args.Count < 2 || !unlock && !args[0].Equals("lock", StringComparison.OrdinalIgnoreCase))
		{
			Print(L10n.Text("ui.usage_research_lock_unlock_node_id"));
			return;
		}
		if (!TryGetWorld(out _) || !TryResolveCatalogId(JoinArgs(args, 1, args.Count - 1), research: true, out string id)) return;
		if (ResearchManager.Instance.TrySetDebugResearchColumn(id, unlock, out string error))
			Print(L10n.Format(unlock ? "ui.unlocked_through_the_column_containing_inclusive" : "ui.relocked_the_column_containing_and_all_later_columns", id));
		else Print(error);
	}

	private void PlayTutorial(IReadOnlyList<string> args)
	{
		if (args.Count != 1) { Print(L10n.Text("ui.debug_tutorial_help")); return; }
		if (!TryGetWorld(out _)) return;
		var tutorials = TutorialManager.Instance;
		if (!tutorials.PlayNow(args[0]))
		{
			Print(L10n.Format("ui.debug_tutorial_unavailable", args[0], string.Join(", ", tutorials.Ids)));
			return;
		}
		_console.Close(); // Restore gameplay input so the highlighted target is immediately actionable.
	}

	private void ShowLogs(IReadOnlyList<string> args)
	{
		if (args.Count != 0) Print(L10n.Text("ui.usage_logs"));
		else if (!_log.ReplayEngineLog()) Print(L10n.Text("ui.no_godot_log_messages_captured_yet"));
	}

	private void ExecuteCommand(string line)
	{
		bool valid = DebugCommandLine.Split(line, _words);
		if (_words.Count == 0) return;
		_log.Append(">", line);
		if (!valid) { Print(L10n.Text("ui.unclosed_double_quote")); return; }
		string name = CommandName(_words[0].Value(line));
		if (!_commands.TryGetValue(name, out var command))
		{
			Print(L10n.Format("ui.unknown_command_type_help_for_a_list_of_commands", name));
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
		else if (!_console.Visible && key is { Pressed: true, Echo: false } &&
			(key.Keycode == Key.Slash || key.PhysicalKeycode == Key.Slash) &&
			!key.CtrlPressed && !key.AltPressed && !key.MetaPressed)
		{
			GetViewport().SetInputAsHandled();
			_console.Open("/");
		}
		else if (_console.Visible && key is { Keycode: Key.Escape, Pressed: true, Echo: false })
		{
			GetViewport().SetInputAsHandled();
			_console.Close();
		}
	}
}
