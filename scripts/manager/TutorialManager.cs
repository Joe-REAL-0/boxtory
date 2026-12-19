#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

internal enum TutorialGoal
{
	Read, PlaceFurnace, InspectFurnace, ChooseIronRecipe, PlaceMarket, PlaceIronSource, EarnIncome,
	OpenResearch, InspectMarket, PlaceBeltOnExpansion, PlaceResearchStation, InspectResearchStation,
	PickUpStock, StoreInBag, SellHeld, OpenBlueprints, SaveBlueprint, PlaceBox, InstallBlueprint, InspectInstalledBox,
	OpenBlueprintLibrary, FavoriteBlueprint, SelectProductionLine, CopyProductionLine, PasteProductionLine
}

/// <summary>
/// Coordinates play-once tutorials. A page advances only on its declared gameplay goal
/// (or an explicit acknowledgement for informational pages).
/// Played state is persisted to its own file so resetting tutorials does not touch settings.
/// </summary>
public sealed partial class TutorialManager : Node
{
	private enum Passage { Whole, BeforeFurnaceInspection, FromFurnaceInspection }
	private sealed record Page(int Paragraph, TutorialGoal[] Goals, Passage Passage = Passage.Whole);
	private sealed class TutorialDefinition(string id, Page[] chinese, Page[]? english = null)
	{
		internal readonly string Id = id;
		internal readonly Page[] Chinese = chinese, English = english ?? chinese;
		internal readonly string[] Keys = Enumerable.Range(1, Math.Max(chinese[^1].Paragraph, (english ?? chinese)[^1].Paragraph))
			.Select(n => $"tutorial.{id}.{n}").ToArray();
	}

	private sealed class Playback(TutorialDefinition definition, Vector2I? focus)
	{
		internal readonly TutorialDefinition Definition = definition;
		internal Vector2I? Focus = focus, Source, Market;
		internal string? BlueprintId;
		internal Page[] Pages = definition.Chinese;
		internal int Segment, Action;
		// Action identity is stable across translations, even when the author teaches them in a different order.
		private uint _actionsDone, _paragraphsRead;
		internal TutorialGoal Goal => Pages[Segment].Goals[Action];
		internal bool Done(TutorialGoal goal) => (_actionsDone & (1u << (int)goal)) != 0;

		internal bool Seek(bool english)
		{
			Pages = english ? Definition.English : Definition.Chinese;
			for (Segment = 0; Segment < Pages.Length; Segment++)
				for (Action = 0; Action < Pages[Segment].Goals.Length; Action++)
					if (Goal == TutorialGoal.Read ? (_paragraphsRead & (1u << Pages[Segment].Paragraph)) == 0 : !Done(Goal))
						return true;
			return false;
		}

		internal void CompleteGoal()
		{
			if (Goal == TutorialGoal.Read) _paragraphsRead |= 1u << Pages[Segment].Paragraph;
			else _actionsDone |= 1u << (int)Goal;
		}
	}

	private static Page PageWith(int paragraph, params TutorialGoal[] goals) => new(paragraph, goals);
	private static Page ReadPage(int paragraph) => PageWith(paragraph, TutorialGoal.Read);
	internal const string FirstProductionLine = "first_production_line";
	internal const string BackpackUnlocked = "backpack_unlocked";
	internal const string BoxUnlocked = "box_unlocked";
	internal const string ResearchStationUnlocked = "research_unlocked";
	internal const string PackingUnlocked = "packing_unlocked";
	internal const string FirstIncome = "first_income";
	internal const string ProductionLineCopy = "production_line_copy";
	internal const string BuildingVariants = "building_variants";

	private static readonly TutorialDefinition[] Definitions =
	[
		new(FirstProductionLine,
			[ReadPage(1), ReadPage(2), new(3, [TutorialGoal.PlaceFurnace], Passage.BeforeFurnaceInspection),
			 new(3, [TutorialGoal.InspectFurnace, TutorialGoal.ChooseIronRecipe], Passage.FromFurnaceInspection),
			 PageWith(4, TutorialGoal.PlaceMarket), PageWith(5, TutorialGoal.PlaceIronSource), PageWith(6, TutorialGoal.EarnIncome), PageWith(7, TutorialGoal.OpenResearch)],
			[ReadPage(1), PageWith(2, TutorialGoal.PlaceIronSource), PageWith(3, TutorialGoal.PlaceFurnace, TutorialGoal.PlaceMarket),
			 PageWith(4, TutorialGoal.InspectFurnace, TutorialGoal.ChooseIronRecipe), PageWith(5, TutorialGoal.EarnIncome), ReadPage(6), PageWith(7, TutorialGoal.OpenResearch)]),
		new(FirstIncome, [ReadPage(1), PageWith(2, TutorialGoal.InspectMarket), ReadPage(3)]),
		new("land_purchase", [ReadPage(1), PageWith(2, TutorialGoal.PlaceBeltOnExpansion)]),
		new("box_deploy", [PageWith(1, TutorialGoal.InspectInstalledBox), ReadPage(2)]),
		new(BackpackUnlocked, [ReadPage(1), PageWith(2, TutorialGoal.PickUpStock, TutorialGoal.StoreInBag), PageWith(3, TutorialGoal.SellHeld)]),
		new(BoxUnlocked, [ReadPage(1), PageWith(2, TutorialGoal.OpenBlueprints, TutorialGoal.OpenBlueprintLibrary),
			PageWith(3, TutorialGoal.FavoriteBlueprint), ReadPage(4), PageWith(5, TutorialGoal.PlaceBox)]),
		new(ResearchStationUnlocked, [PageWith(1, TutorialGoal.PlaceResearchStation), PageWith(2, TutorialGoal.InspectResearchStation), ReadPage(3)]),
		new(PackingUnlocked, [ReadPage(1), ReadPage(2), ReadPage(3), ReadPage(4), ReadPage(5)]),
		new(ProductionLineCopy, [PageWith(1, TutorialGoal.SelectProductionLine), PageWith(2, TutorialGoal.CopyProductionLine),
			PageWith(3, TutorialGoal.PasteProductionLine)]),
		new(BuildingVariants, [ReadPage(1), ReadPage(2)])
	];

	private sealed class TutorialStateSave
	{
		public List<string> Played { get; set; } = new();
	}

	private static readonly StringName Pulse = new("pulse");
	private static readonly StringName IncomeCue = new(nameof(SoundCue.Income)), LandCue = new(nameof(SoundCue.LandPurchase)),
		BoxCue = new(nameof(SoundCue.BoxDeploy));
	private static TutorialManager? _instance;
	public static TutorialManager Instance => _instance ??= CreateFallbackInstance();

	private static readonly Dictionary<string, TutorialDefinition> ById = Definitions.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _played = new(StringComparer.Ordinal);
	private readonly LinkedList<Playback> _pending = new();
	private Playback? _active;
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

	internal IEnumerable<string> Ids => ById.Keys;
	public bool HasActiveTutorial => _active != null;
	public string? ActiveId => _active?.Definition.Id;
	public int SegmentIndex => _active?.Segment ?? 0;
	public int SegmentCount => _active?.Pages.Length ?? 0;
	internal TutorialGoal CurrentGoal => _active?.Goal ?? TutorialGoal.Read;
	internal bool SourceFirst => _active is { Definition.Id: FirstProductionLine } run && run.Pages == run.Definition.English;
	internal Vector2I? SourceCell => _active?.Source;
	internal Vector2I? FocusCell => _active?.Focus;
	internal Vector2I? MarketCell => _active?.Market;
	internal string? BlueprintId => _active?.BlueprintId;
	public string CurrentRawText => _active is { } run ? run.Definition.Keys[run.Pages[run.Segment].Paragraph - 1] : string.Empty;
	public string CurrentText
	{
		get
		{
			string text = L10n.Text(CurrentRawText);
			if (_active is not { } run || run.Pages[run.Segment].Passage == Passage.Whole) return text;
			// The Chinese furnace paragraph contains two instructions. Page at the existing clause
			// boundary; never substitute or normalize the author's words or punctuation.
			int cut = text.IndexOf("之后", StringComparison.Ordinal);
			if (cut <= 0) return text;
			return run.Pages[run.Segment].Passage == Passage.BeforeFurnaceInspection ? text[..cut] : text[cut..];
		}
	}

	private static bool English => TranslationServer.GetLocale().StartsWith("en", StringComparison.OrdinalIgnoreCase) &&
		ResourceLoader.GetCachedRef("res://data/localization/en/tutorial.po") is Translation catalog && TranslationServer.HasTranslation(catalog);
	internal void RefreshLanguage()
	{
		if (_active is not { } run) return;
		bool english = English;
		if (run.Pages != (english ? run.Definition.English : run.Definition.Chinese) && !run.Seek(english)) Finish(run);
	}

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


	internal void Trigger(string id, Vector2I? focus = null)
	{
		if (!ById.TryGetValue(id, out var definition) || _played.Contains(definition.Id) ||
			_active?.Definition == definition || FindPending(definition) != null) return;
		_pending.AddLast(new Playback(definition, focus));
		TryStartNext();
	}

	private LinkedListNode<Playback>? FindPending(TutorialDefinition definition)
	{
		for (var node = _pending.First; node != null; node = node.Next)
			if (node.Value.Definition == definition) return node;
		return null;
	}

#if BOXTORY_DEBUG
	// Restart the requested lesson; suspend unrelated lessons without losing their page or target cell.
	internal bool PlayNow(string id)
	{
		if (!ById.TryGetValue(id, out var definition) || _dialog is not { CanShow: true }) return false;
		var queued = FindPending(definition);
		if (queued != null) _pending.Remove(queued);
		Vector2I? focus = queued?.Value.Focus;
		if (_active is { } interrupted)
		{
			if (interrupted.Definition != definition) _pending.AddFirst(interrupted);
			else focus = interrupted.Focus;
		}
		_active = new Playback(definition, focus);
		_active.Seek(English);
		StateChanged?.Invoke();
		return true;
	}
#endif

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

	private void OnTriggered(StringName cue, StringName phase, Vector2I cell)
	{
		if (phase != Pulse || !GameManager.Instance.IsInSession) return;
		Vector2I? focus = cell == SoundTriggers.NoCell ? null : cell;
		if (cue == LandCue) Trigger("land_purchase", focus);
		else if (cue == BoxCue) Trigger("box_deploy", focus);
		else if (cue == IncomeCue) Trigger("first_income");
	}

	internal void MachineSold(Vector2I cell)
	{
		if (CurrentGoal == TutorialGoal.EarnIncome && MarketCell == cell) Report(TutorialGoal.EarnIncome);
		Trigger("first_income", cell);
	}

	internal void RebindPlacement(TutorialGoal goal, Vector2I cell)
	{
		if (_active is not { Definition.Id: FirstProductionLine } run || !run.Done(goal)) return;
		switch (goal)
		{
			case TutorialGoal.PlaceIronSource: run.Source = cell; break;
			case TutorialGoal.PlaceFurnace: run.Focus = cell; break;
			case TutorialGoal.PlaceMarket: run.Market = cell; break;
		}
	}

	internal void Report(TutorialGoal goal, Vector2I? cell = null, string? blueprintId = null)
	{
		if (_active is not { } run || goal != CurrentGoal) return;
		if (goal == TutorialGoal.PlaceMarket) run.Market = cell;
		else if (goal == TutorialGoal.PlaceIronSource) run.Source = cell;
		else if (goal is TutorialGoal.SaveBlueprint or TutorialGoal.FavoriteBlueprint) run.BlueprintId = blueprintId;
		else if (goal is TutorialGoal.PlaceFurnace or TutorialGoal.InspectFurnace or TutorialGoal.ChooseIronRecipe or TutorialGoal.PlaceBox or TutorialGoal.PlaceResearchStation)
			run.Focus = cell;
		run.CompleteGoal();
		if (run.Seek(run.Pages == run.Definition.English))
		{
			StateChanged?.Invoke();
			return;
		}
		Finish(run);
	}

	private void Finish(Playback run)
	{
		_active = null;
		if (_played.Add(run.Definition.Id)) SaveState();
		if (run.Definition.Id == FirstIncome)
		{
			Trigger(ProductionLineCopy);
			if (_active != null) return;
		}
		if (!TryStartNext()) StateChanged?.Invoke();
	}

	/// <summary>Dismisses the active tutorial and anything queued, recording them as played.</summary>
	internal void SkipAll()
	{
		bool changed = false;
		if (_active != null)
		{
			_played.Add(_active.Definition.Id);
			_active = null;
			changed = true;
		}
		while (_pending.First is { } node)
		{
			_played.Add(node.Value.Definition.Id);
			_pending.RemoveFirst();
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
		SaveState();
		StateChanged?.Invoke();
	}

	internal void EndSession()
	{
		if (_active == null && _pending.Count == 0) return;
		_active = null;
		_pending.Clear();
		StateChanged?.Invoke();
	}

	private bool TryStartNext()
	{
		if (_active != null || _pending.Count == 0) return false;
		if (_dialog is not { CanShow: true }) return false;
		_active = _pending.First!.Value;
		_pending.RemoveFirst();
		if (!_active.Seek(English)) { Finish(_active); return true; }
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
				if (ById.TryGetValue(id, out var definition)) _played.Add(definition.Id);
		}
		catch (Exception ex)
		{
			GD.PushWarning($"Failed to load tutorial state: {ex.Message}");
		}
	}
}
