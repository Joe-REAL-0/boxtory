#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

/// <summary>
/// Autoload tutorial coordinator. Listens to gameplay cues (SoundTriggers) and drives the
/// top-right TutorialDialog with multi-segment, play-once tutorial texts.
/// Played state is persisted to its own file so resetting tutorials does not touch settings.
/// </summary>
public sealed partial class TutorialManager : Node
{
	public sealed record TutorialDefinition(string Id, SoundCue? Cue = null);
	internal const string FirstProductionLine = "first_production_line";
	internal const string BackpackUnlocked = "backpack_unlocked";
	internal const string BoxUnlocked = "box_unlocked";
	internal const string ResearchStationUnlocked = "research_unlocked";

	private static readonly TutorialDefinition[] Definitions =
	[
		new(FirstProductionLine),
		new("first_income", SoundCue.Income),
		new("land_purchase", SoundCue.LandPurchase),
		new("box_deploy", SoundCue.BoxDeploy),
		new(BackpackUnlocked),
		new(BoxUnlocked),
		new(ResearchStationUnlocked)
	];

	private sealed class TutorialStateSave
	{
		public List<string> Played { get; set; } = new();
	}

	private static readonly StringName Pulse = new("pulse");
	private static TutorialManager? _instance;
	public static TutorialManager Instance => _instance ??= CreateFallbackInstance();

	private readonly Dictionary<string, TutorialDefinition> _byId = Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
	private readonly Dictionary<SoundCue, TutorialDefinition> _byCue = Definitions.Where(d => d.Cue.HasValue).ToDictionary(d => d.Cue!.Value);
	private readonly HashSet<string> _played = new(StringComparer.Ordinal);
	private readonly Queue<TutorialDefinition> _pending = new();
	private Dictionary<string, string[]>? _segmentKeys;
	private TutorialDefinition? _active;
	private int _segment;
	private TutorialDialog? _dialog;
	private SoundTriggers? _triggers;
	private string _customStatePath = string.Empty;

	/// <summary>Raised when the active tutorial, its segment or the taught set changes.</summary>
	public event Action? StateChanged;

	/// <summary>Allows tests to redirect tutorial state to an isolated file.</summary>
	public string StatePath
	{
		get => string.IsNullOrEmpty(_customStatePath) ? ProjectSettings.GlobalizePath("user://tutorial.json") : _customStatePath;
		set => _customStatePath = value ?? string.Empty;
	}

	public IReadOnlyList<TutorialDefinition> All => Definitions;
	public bool HasActiveTutorial => _active != null;
	public string? ActiveId => _active?.Id;
	public int SegmentIndex => _segment;
	public int SegmentCount => _active is { } active ? GetSegmentKeys(active).Length : 0;
	public string CurrentRawText => _active is { } active && _segment < SegmentCount ? GetSegmentKeys(active)[_segment] : string.Empty;
	public string CurrentText => L10n.Text(CurrentRawText);

	public bool IsPlayed(string id) => _played.Contains(id);

	private string[] GetSegmentKeys(TutorialDefinition definition)
	{
		if (_segmentKeys == null)
		{
			var source = ResourceLoader.Load<Translation>("res://data/localization/zh/tutorial.po");
			var sourceKeys = new HashSet<string>(source.GetMessageList(), StringComparer.Ordinal);
			_segmentKeys = new Dictionary<string, string[]>(StringComparer.Ordinal);
			foreach (var tutorial in Definitions)
			{
				var keys = new List<string>();
				for (int number = 1; ; number++)
				{
					string key = $"tutorial.{tutorial.Id}.{number}";
					if (!sourceKeys.Contains(key)) break;
					keys.Add(key);
				}
				_segmentKeys.Add(tutorial.Id, keys.ToArray());
			}
		}
		return _segmentKeys[definition.Id];
	}

	private static TutorialManager CreateFallbackInstance()
	{
		var fallback = new TutorialManager();
		_instance = fallback;
		return fallback;
	}

	public override void _EnterTree() => _instance = this;

	public override void _Ready()
	{
		LoadState();
		_triggers = GetNodeOrNull<SoundTriggers>("/root/SoundTriggers");
		if (_triggers != null) _triggers.Triggered += OnTriggered;
	}

	public override void _ExitTree()
	{
		if (_triggers != null) _triggers.Triggered -= OnTriggered;
		if (_instance == this) _instance = null;
	}


	internal void Trigger(string id)
	{
		if (!_byId.TryGetValue(id, out var definition)) return;
		if (_played.Contains(id) || _active == definition || _pending.Any(p => p.Id == id)) return;
		_pending.Enqueue(definition);
		TryStartNext();
	}

	internal void RegisterDialog(TutorialDialog dialog)
	{
		_dialog = dialog;
		TryStartNext();
	}

	/// <summary>Called when dialog visibility changes; retries queued tutorials.</summary>
	internal void RefreshVisibility() => TryStartNext();

	internal void UnregisterDialog(TutorialDialog dialog)
	{
		if (_dialog == dialog) _dialog = null;
	}

	private void OnTriggered(StringName cue, StringName phase, Vector2I _)
	{
		if (phase != Pulse || !GameManager.Instance.IsInSession) return;
		if (Enum.TryParse<SoundCue>(cue.ToString(), out var parsed) && _byCue.TryGetValue(parsed, out var definition))
			Trigger(definition.Id);
	}

	internal void Advance()
	{
		if (_active == null) return;
		_segment++;
		if (_segment < SegmentCount)
		{
			StateChanged?.Invoke();
			return;
		}
		string finished = _active.Id;
		_active = null;
		_segment = 0;
		if (_played.Add(finished)) SaveState();
		if (!TryStartNext()) StateChanged?.Invoke();
	}

	/// <summary>Dismisses the active tutorial and anything queued, recording them as played.</summary>
	internal void SkipAll()
	{
		bool changed = false;
		if (_active != null)
		{
			_played.Add(_active.Id);
			_active = null;
			_segment = 0;
			changed = true;
		}
		while (_pending.Count > 0)
		{
			_played.Add(_pending.Dequeue().Id);
			changed = true;
		}
		if (!changed) return;
		SaveState();
		StateChanged?.Invoke();
	}

	/// <summary>Marks every tutorial as unplayed and dismisses whatever is showing.</summary>
	public void ResetAll()
	{
		_played.Clear();
		_pending.Clear();
		_active = null;
		_segment = 0;
		SaveState();
		StateChanged?.Invoke();
	}

	private bool TryStartNext()
	{
		if (_active != null || _pending.Count == 0) return false;
		if (_dialog is not { CanShow: true }) return false;
		_active = _pending.Dequeue();
		_segment = 0;
		StateChanged?.Invoke();
		return true;
	}

	private void SaveState()
	{
		try
		{
			string path = StatePath;
			string? directory = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
			var state = new TutorialStateSave { Played = _played.OrderBy(id => id, StringComparer.Ordinal).ToList() };
			File.WriteAllText(path, JsonSerializer.Serialize(state, SaveManager.JsonOptions));
		}
		catch (Exception ex)
		{
			GD.PushWarning($"Failed to save tutorial state: {ex.Message}");
		}
	}

	private void LoadState()
	{
		_played.Clear();
		try
		{
			string path = StatePath;
			if (!File.Exists(path)) return;
			var state = JsonSerializer.Deserialize<TutorialStateSave>(File.ReadAllText(path), SaveManager.JsonOptions);
			if (state?.Played == null) return;
			foreach (string id in state.Played)
				if (_byId.ContainsKey(id)) _played.Add(id);
		}
		catch (Exception ex)
		{
			GD.PushWarning($"Failed to load tutorial state: {ex.Message}");
		}
	}
}
