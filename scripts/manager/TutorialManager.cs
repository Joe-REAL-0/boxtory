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
	public sealed record TutorialDefinition(string Id, SoundCue Cue, string[] Segments);

	// Source strings are Chinese and localized through L10n at display time.
	private static readonly TutorialDefinition[] Definitions =
	[
		new("place_machine", SoundCue.MachinePlace,
		[
			"你放置了第一台生产机器。",
			"点击机器打开详情面板，在顶部选择配方；没有选好配方的机器不会开始生产。",
			"生产所需的原料可以通过传送带或背包送入机器。"
		]),
		new("place_belt", SoundCue.BeltPlace,
		[
			"你放置了第一条传送带。",
			"传送带沿箭头方向运送物品，按 R 旋转、按 F 镜像。",
			"传送带两端可以对接机器，也可以彼此串接。"
		]),
		new("first_income", SoundCue.Income,
		[
			"你获得了第一笔收入。",
			"成品被采购站等设施收购后会自动结算入账。",
			"画面左上角显示当前信用点和每秒净收入。"
		]),
		new("research_queued", SoundCue.ResearchQueued,
		[
			"你把第一项研究加入了科研队列。",
			"科研消耗研究数据，库存不足时会改用信用点。",
			"可以在科研页查看进度或调整队列顺序。"
		]),
		new("research_complete", SoundCue.ResearchComplete,
		[
			"一项科研完成了，新的机器或功能已经解锁。",
			"在科研页可以继续规划下一项研究。"
		]),
		new("milestone_complete", SoundCue.MilestoneComplete,
		[
			"主线里程碑完成，新的阶段已经开放。",
			"继续完成后续里程碑可以解锁更高级的机器与科技。"
		]),
		new("land_purchase", SoundCue.LandPurchase,
		[
			"你购买了新的地块。",
			"可以在新地块上继续扩建工厂。"
		]),
		new("box_deploy", SoundCue.BoxDeploy,
		[
			"蓝图形装箱已部署。",
			"装箱内的机器会按蓝图自动协同工作。"
		]),
		new("item_take", SoundCue.ItemTake,
		[
			"物品已放入背包。",
			"背包里的物品可以用于建造，也可以出售换取信用点。"
		]),
		new("save_success", SoundCue.SaveSuccess,
		[
			"游戏已保存。",
			"可以在暂停菜单的存档管理中切换或新建槽位。"
		])
	];

	private sealed class TutorialStateSave
	{
		public List<string> Played { get; set; } = new();
	}

	private static readonly StringName Pulse = new("pulse");
	private static TutorialManager? _instance;
	public static TutorialManager Instance => _instance ??= CreateFallbackInstance();

	private readonly Dictionary<string, TutorialDefinition> _byId = Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
	private readonly Dictionary<SoundCue, TutorialDefinition> _byCue = Definitions.ToDictionary(d => d.Cue);
	private readonly HashSet<string> _played = new(StringComparer.Ordinal);
	private readonly Queue<TutorialDefinition> _pending = new();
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
	public int SegmentCount => _active?.Segments.Length ?? 0;
	public string CurrentRawText => _active is { } active && _segment < active.Segments.Length ? active.Segments[_segment] : string.Empty;
	public string CurrentText => L10n.Text(CurrentRawText);

	public bool IsPlayed(string id) => _played.Contains(id);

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
		if (_segment < _active.Segments.Length)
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
