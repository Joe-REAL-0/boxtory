#nullable enable
using System;
using Godot;

/// <summary>User-configurable runtime preferences persisted alongside save data.</summary>
public sealed class GameSettingsData
{
	public string Locale { get; set; } = L10n.Chinese;
	public double MasterVolume { get; set; } = 0.8;
	public bool Fullscreen { get; set; }
	public int WindowWidth { get; set; } = 1080;
	public int WindowHeight { get; set; } = 720;
	public int AutoSaveIntervalMinutes { get; set; } = 1;
	public bool ShowProductionLights { get; set; } = true;

	internal static readonly Vector2I[] WindowSizes =
	[
		new(800, 600), new(960, 640), new(1080, 720), new(1280, 720), new(1366, 768),
		new(1600, 900), new(1920, 1080), new(2560, 1440), new(3840, 2160)
	];

	internal bool ShowsProductionLight(PlacedBuilding building) => ShowProductionLights &&
		(building.Definition.RequiresRecipeSelection || !building.ProcessingCores.IsEmpty);
}

/// <summary>Playback chosen for the next workshop session entry.</summary>
public enum SessionIntroKind { None, Loaded, New }

/// <summary>
/// Global game state singleton managing economy (funds &amp; cumulative earnings),
/// total playtime, active save slot, and runtime settings.
/// </summary>
public partial class GameManager : Node
{
	public const int DefaultStartingFunds = FactoryWorld.StartingMoney;

	private static GameManager? _instance;
	private bool _windowModePending;
	private Timer _autosaveTimer = null!;
	public static GameManager Instance => _instance ??= CreateFallbackInstance();

	public event Action<Credits, Credits>? EconomyChanged;
	public event Action<long>? PlayTimeChanged;
	public event Action<bool>? PauseChanged;
	public event Action? SettingsChanged;

	private Credits _funds = DefaultStartingFunds;
	private Credits _totalEarned;
	private long _playTimeTicks;
	private bool _isPaused;
	private bool _isInSession;
	private int _currentSaveSlot = 1;
	private string _currentSaveName = string.Empty;


	internal SessionIntroKind PendingSessionIntro { get; set; } = SessionIntroKind.None;
	public Credits StartingFunds { get; set; } = DefaultStartingFunds;
	public int BoardWidth => ActiveWorld?.Width ?? FactoryWorld.DefaultWidth;
	public int BoardHeight => ActiveWorld?.Height ?? FactoryWorld.DefaultHeight;

	public Credits Funds => _funds;
	public Credits TotalEarned => _totalEarned;

	public long PlayTimeTicks => _playTimeTicks;

	public bool IsPaused
	{
		get => _isPaused;
		set
		{
			if (_isPaused == value) return;
			_isPaused = value;
			PauseChanged?.Invoke(_isPaused);
		}
	}

	public bool IsInSession => _isInSession;
	public int CurrentSaveSlot => _currentSaveSlot;
	public string CurrentSaveName
	{
		get => _currentSaveName.Length == 0 ? DefaultSaveName(_currentSaveSlot) : _currentSaveName;
		set => _currentSaveName = value?.Trim() ?? string.Empty;
	}

	public FactoryWorld? ActiveWorld { get; private set; }
	public GameSettingsData Settings { get; private set; } = new();

	private static GameManager CreateFallbackInstance()
	{
		var fallback = new GameManager();
		_instance = fallback;
		return fallback;
	}

	public override void _EnterTree() => _instance = this;

	public override void _Ready()
	{
		_autosaveTimer = new Timer { Name = "AutosaveTimer", IgnoreTimeScale = true, ProcessMode = ProcessModeEnum.Always };
		AddChild(_autosaveTimer);
		_autosaveTimer.Timeout += OnAutosaveTimeout;
		GetTree().AutoAcceptQuit = false;
		GetTree().Root.CloseRequested += QuitGame;
		LoadSettingsFromDisk();
	}

	public override void _ExitTree()
	{
		GetTree().Root.CloseRequested -= QuitGame;
		if (_windowModePending) StopWaitingForWindowMode(GetTree().Root);
		if (_instance == this) _instance = null;
	}

	internal void SetEconomyState(Credits funds, Credits totalEarned)
	{
		bool changed = _funds != funds || _totalEarned != totalEarned;
		_funds = funds;
		_totalEarned = totalEarned;
		if (changed) EconomyChanged?.Invoke(_funds, _totalEarned);
	}


	public void AdvancePlayTime(int ticks)
	{
		if (ticks <= 0 || _isPaused) return;
		_playTimeTicks = checked(_playTimeTicks + ticks);
		PlayTimeChanged?.Invoke(_playTimeTicks);
	}

	public static string FormatPlayTime(long totalTicks)
	{
		long seconds = totalTicks / BuildingManager.TicksPerSecond;
		return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
	}

	internal static string FormatDuration(int ticks, int? maxTicks = null) => maxTicks is int max && max != ticks
		? L10n.Format("ui.s_1fd448", ticks * BuildingManager.TickSeconds, max * BuildingManager.TickSeconds)
		: L10n.Format("ui.s", ticks * BuildingManager.TickSeconds);

	internal static string DefaultSaveName(int slot) => L10n.Format("ui.save", slot);

	internal void SetSaveIdentity(int slotIndex, string saveName)
	{
		_currentSaveSlot = Math.Clamp(slotIndex, 1, SaveManager.MaxSlots);
		CurrentSaveName = saveName;
	}

	internal void AttachSession(int slotIndex, string saveName, long playTimeTicks, FactoryWorld world)
	{
		if (ActiveWorld != world) TutorialManager.Instance.EndSession();
		ActiveWorld?.BindToGameManager(false);
		SetSaveIdentity(slotIndex, saveName);
		_playTimeTicks = Math.Max(0, playTimeTicks);
		IsPaused = false;
		_isInSession = true;
		ActiveWorld = world;
		world.BindToGameManager(true);
		RestartAutosaveTimer();
		PlayTimeChanged?.Invoke(_playTimeTicks);
	}

	internal SessionIntroKind ConsumeSessionIntro()
	{
		var intro = PendingSessionIntro;
		PendingSessionIntro = SessionIntroKind.None;
		return intro;
	}

	public void EndSession()
	{
		_autosaveTimer.Stop();
		IsPaused = false;
		_isInSession = false;
		PendingSessionIntro = SessionIntroKind.None;
		TutorialManager.Instance.EndSession();
		ActiveWorld?.BindToGameManager(false);
		ActiveWorld = null;
	}

	private void RestartAutosaveTimer() => _autosaveTimer.Start(Settings.AutoSaveIntervalMinutes * 60.0);
	private void OnAutosaveTimeout() => SaveManager.Instance.AutosaveCurrentGame();

	internal void QuitGame()
	{
		if (ActiveWorld != null && !SaveManager.Instance.SaveCurrentGame())
		{
			OS.Alert(L10n.Text("ui.save_failed_check_disk_space_and_write_permissions"), L10n.Text("ui.quit_game"));
			return;
		}
		_autosaveTimer.Stop();
		GetTree().Quit();
	}

	public bool OpenMainMenu()
	{
		if (ActiveWorld != null && !SaveManager.Instance.SaveCurrentGame()) return false;
		ReturnToMainMenu();
		return true;
	}

	private void ReturnToMainMenu()
	{
		var menuScene = GD.Load<PackedScene>("res://scene/main_menu.tscn");
		EndSession();
		PrototypeCatalog.ResetToResources();
		SceneManager.Instance.SwitchScene(menuScene);
	}

	public void LaunchSessionInWorkshop()
	{
		var workbenchScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		SceneManager.Instance.SwitchScene(workbenchScene);
	}

	public void ApplySettings(GameSettingsData updated, bool persist = true)
	{
		Settings = updated;
		Settings.Locale = updated.Locale == L10n.English ? L10n.English : L10n.Chinese;
		Settings.AutoSaveIntervalMinutes = Math.Clamp(Settings.AutoSaveIntervalMinutes, 1, 60);
		if (IsInSession && _autosaveTimer.WaitTime != Settings.AutoSaveIntervalMinutes * 60.0) RestartAutosaveTimer();
		if (TranslationServer.GetLocale() != Settings.Locale)
			TranslationServer.SetLocale(Settings.Locale);
		ApplyAudioSettings();
		ApplyWindowSettings();
		SettingsChanged?.Invoke();

		if (persist)
			SaveSettingsToDisk();
	}

	private void ApplyAudioSettings()
	{
		Settings.MasterVolume = Math.Clamp(Settings.MasterVolume, 0.0, 1.0);
		int masterBus = AudioServer.GetBusIndex("Master");
		if (masterBus >= 0)
		{
			bool mute = Settings.MasterVolume <= 0.001;
			AudioServer.SetBusMute(masterBus, mute);
			if (!mute)
				AudioServer.SetBusVolumeDb(masterBus, (float)Mathf.LinearToDb((float)Settings.MasterVolume));
		}
	}

	private void ApplyWindowSettings()
	{
		var requested = new Vector2I(Settings.WindowWidth, Settings.WindowHeight);
		if (Array.IndexOf(GameSettingsData.WindowSizes, requested) < 0)
		{
			requested = new Vector2I(1080, 720);
			Settings.WindowWidth = requested.X;
			Settings.WindowHeight = requested.Y;
		}
		if (!IsInsideTree() || DisplayServer.GetName() == "headless") return;

		var window = GetTree().Root;
		var mode = Settings.Fullscreen ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
		if (window.Mode != mode)
		{
			if (!_windowModePending)
			{
				_windowModePending = true;
				window.SizeChanged += QueueWindowModeFinish;
				window.TitlebarChanged += QueueWindowModeFinish;
			}
			window.Mode = mode;
			Callable.From(FinishWindowModeChange).CallDeferred();
		}
		else if (!_windowModePending && !Settings.Fullscreen) ApplyWindowSize(window, requested);
	}

	private void QueueWindowModeFinish() => Callable.From(FinishWindowModeChange).CallDeferred();

	private void FinishWindowModeChange()
	{
		if (!_windowModePending || !IsInsideTree()) return;
		var window = GetTree().Root;
		var mode = Settings.Fullscreen ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
		// Native fullscreen transitions can restore the old window frame asynchronously.
		if (window.Mode != mode)
		{
			Callable.From(RequestWindowMode).CallDeferred();
			return;
		}
		StopWaitingForWindowMode(window);
		if (!Settings.Fullscreen) ApplyWindowSize(window, new Vector2I(Settings.WindowWidth, Settings.WindowHeight));
	}

	private void RequestWindowMode()
	{
		if (!_windowModePending || !IsInsideTree()) return;
		var window = GetTree().Root;
		var mode = Settings.Fullscreen ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
		if (window.Mode != mode) window.Mode = mode;
		if (window.Mode == mode) FinishWindowModeChange();
	}

	private void StopWaitingForWindowMode(Window window)
	{
		_windowModePending = false;
		window.SizeChanged -= QueueWindowModeFinish;
		window.TitlebarChanged -= QueueWindowModeFinish;
	}

	private static void ApplyWindowSize(Window window, Vector2I requested)
	{
		var workArea = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
		var frame = window.GetSizeWithDecorations() - window.Size;
		var available = (workArea.Size - frame).Max(1);
		float scale = Math.Min(1f, Math.Min((float)available.X / requested.X, (float)available.Y / requested.Y));
		var size = new Vector2I((int)(requested.X * scale), (int)(requested.Y * scale)).Max(1);
		if (window.Size == size) return;
		var inset = window.Position - window.GetPositionWithDecorations();
		var position = window.Position.Clamp(workArea.Position + inset, workArea.End - frame - size + inset);
		window.Size = size;
		if (window.Position != position) window.Position = position;
	}

	private const string SettingsPath = "user://settings.json";

	public void SaveSettingsToDisk()
	{
		try
		{
			string globalPath = ProjectSettings.GlobalizePath(SettingsPath);
			string? dir = System.IO.Path.GetDirectoryName(globalPath);
			if (!string.IsNullOrEmpty(dir))
				System.IO.Directory.CreateDirectory(dir);
			string json = System.Text.Json.JsonSerializer.Serialize(Settings, SaveManager.JsonOptions);
			System.IO.File.WriteAllText(globalPath, json);
		}
		catch (Exception ex)
		{
			GD.PushWarning($"Failed to save settings: {ex.Message}");
		}
	}

	public void LoadSettingsFromDisk()
	{
		var settings = new GameSettingsData();
		try
		{
			string globalPath = ProjectSettings.GlobalizePath(SettingsPath);
			if (System.IO.File.Exists(globalPath))
			{
				string json = System.IO.File.ReadAllText(globalPath);
				settings = System.Text.Json.JsonSerializer.Deserialize<GameSettingsData>(json, SaveManager.JsonOptions) ?? settings;
			}
		}
		catch (Exception ex)
		{
			GD.PushWarning($"Failed to load settings: {ex.Message}");
		}
		ApplySettings(settings, persist: false);
	}
}
