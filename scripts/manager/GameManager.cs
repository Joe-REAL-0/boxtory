#nullable enable
using System;
using Godot;

/// <summary>User-configurable runtime preferences persisted alongside save data.</summary>
public sealed class GameSettingsData
{
	public double TickDurationSeconds { get; set; } = GameManager.DefaultTickDurationSeconds;
	public double TravelDurationSeconds { get; set; } = GameManager.DefaultTravelDurationSeconds;
	public double MasterVolume { get; set; } = 0.8;
	public bool Fullscreen { get; set; }
	public bool AutoSaveOnExit { get; set; } = true;
}

/// <summary>
/// Global game state singleton managing economy (funds &amp; cumulative earnings),
/// total playtime, tick/travel timing, active save slot, and runtime settings.
/// </summary>
public partial class GameManager : Node
{
	public const int DefaultStartingFunds = 100;
	public const double DefaultTickDurationSeconds = 0.65;
	public const double DefaultTravelDurationSeconds = 0.45;
	public const double MinTickDurationSeconds = 0.15;
	public const double MaxTickDurationSeconds = 3.0;
	public const double DefaultSimulationSpeed = 1.0;

	private static GameManager? _instance;
	public static GameManager Instance => _instance ??= CreateFallbackInstance();

	public event Action<int, int>? EconomyChanged;
	public event Action<double>? PlayTimeChanged;
	public event Action<double>? TickDurationChanged;
	public event Action<bool>? PauseChanged;
	public event Action? SettingsChanged;

	private int _funds = DefaultStartingFunds;
	private int _totalEarned;
	private double _playTimeSeconds;
	private double _tickDurationSeconds = DefaultTickDurationSeconds;
	private double _travelDurationSeconds = DefaultTravelDurationSeconds;
	private double _simulationSpeed = DefaultSimulationSpeed;
	private bool _isPaused;
	private bool _isInSession;
	private int _currentSaveSlot = 1;
	private string _currentSaveName = "存档 01";

	public int StartingFunds { get; set; } = DefaultStartingFunds;
	public int BoardWidth => ActiveWorld?.Width ?? FactoryWorld.DefaultWidth;
	public int BoardHeight => ActiveWorld?.Height ?? FactoryWorld.DefaultHeight;

	public int Funds
	{
		get => _funds;
		private set
		{
			if (_funds == value) return;
			_funds = value;
			EconomyChanged?.Invoke(_funds, _totalEarned);
		}
	}

	public int TotalEarned
	{
		get => _totalEarned;
		private set
		{
			if (_totalEarned == value) return;
			_totalEarned = value;
			EconomyChanged?.Invoke(_funds, _totalEarned);
		}
	}

	public double PlayTimeSeconds => _playTimeSeconds;

	public double TickDurationSeconds
	{
		get => _tickDurationSeconds;
		set
		{
			double clamped = Math.Clamp(value, MinTickDurationSeconds, MaxTickDurationSeconds);
			if (Math.Abs(_tickDurationSeconds - clamped) < 1e-6) return;
			_tickDurationSeconds = clamped;
			_travelDurationSeconds = Math.Round(clamped * (DefaultTravelDurationSeconds / DefaultTickDurationSeconds), 3);
			Settings.TickDurationSeconds = _tickDurationSeconds;
			Settings.TravelDurationSeconds = _travelDurationSeconds;
			TickDurationChanged?.Invoke(_tickDurationSeconds);
		}
	}

	public double TravelDurationSeconds
	{
		get => _travelDurationSeconds;
		set
		{
			double clamped = Math.Clamp(value, 0.05, Math.Max(0.05, _tickDurationSeconds));
			if (Math.Abs(_travelDurationSeconds - clamped) < 1e-6) return;
			_travelDurationSeconds = clamped;
			Settings.TravelDurationSeconds = _travelDurationSeconds;
		}
	}

	public double SimulationSpeed
	{
		get => _simulationSpeed;
		set => _simulationSpeed = Math.Clamp(value, 0.25, 4.0);
	}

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
		get => _currentSaveName;
		set => _currentSaveName = string.IsNullOrWhiteSpace(value) ? $"存档 {_currentSaveSlot:00}" : value.Trim();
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
		LoadSettingsFromDisk();
	}

	public override void _ExitTree()
	{
		if (_instance == this) _instance = null;
	}

	public void SetEconomyState(int funds, int totalEarned)
	{
		bool changed = _funds != funds || _totalEarned != totalEarned;
		_funds = funds;
		_totalEarned = totalEarned;
		if (changed) EconomyChanged?.Invoke(_funds, _totalEarned);
	}

	public bool TrySpendFunds(int amount)
	{
		if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
		if (_funds < amount) return false;
		Funds -= amount;
		return true;
	}

	public void AddFunds(int amount, bool countAsEarned = false)
	{
		if (amount == 0) return;
		bool changed = false;
		if (amount != 0)
		{
			_funds += amount;
			changed = true;
		}
		if (countAsEarned && amount > 0)
		{
			_totalEarned += amount;
			changed = true;
		}
		if (changed) EconomyChanged?.Invoke(_funds, _totalEarned);
	}

	public void AdvancePlayTime(double deltaSeconds)
	{
		if (deltaSeconds <= 0 || _isPaused) return;
		_playTimeSeconds += deltaSeconds;
		PlayTimeChanged?.Invoke(_playTimeSeconds);
	}

	public void SetPlayTimeSeconds(double seconds)
	{
		_playTimeSeconds = Math.Max(0.0, seconds);
		PlayTimeChanged?.Invoke(_playTimeSeconds);
	}

	public static string FormatPlayTime(double totalSeconds)
	{
		int whole = Math.Max(0, (int)Math.Floor(totalSeconds));
		int hours = whole / 3600;
		int minutes = (whole % 3600) / 60;
		int seconds = whole % 60;
		return hours > 0 ? $"{hours:00}:{minutes:00}:{seconds:00}" : $"{minutes:00}:{seconds:00}";
	}

	public FactoryWorld StartNewSession(int slotIndex, string? saveName = null)
	{
		_currentSaveSlot = Math.Clamp(slotIndex, 1, SaveManager.MaxSlots);
		CurrentSaveName = saveName ?? $"存档 {_currentSaveSlot:00}";
		_playTimeSeconds = 0.0;
		IsPaused = false;
		_isInSession = true;
		SetEconomyState(StartingFunds, 0);

		var world = new FactoryWorld(bindToGameManager: true);
		ActiveWorld = world;
		return world;
	}

	public void AttachLoadedSession(int slotIndex, string saveName, double playTimeSeconds, FactoryWorld world)
	{
		_currentSaveSlot = Math.Clamp(slotIndex, 1, SaveManager.MaxSlots);
		CurrentSaveName = saveName;
		_playTimeSeconds = Math.Max(0.0, playTimeSeconds);
		IsPaused = false;
		_isInSession = true;
		ActiveWorld = world;
		world.BindToGameManager(true);
		SetEconomyState(world.Money, world.Earned);
		PlayTimeChanged?.Invoke(_playTimeSeconds);
	}

	public void EndSession()
	{
		IsPaused = false;
		_isInSession = false;
		ActiveWorld = null;
	}

	public void OpenMainMenu()
	{
		EndSession();
		var menuScene = GD.Load<PackedScene>("res://scene/main_menu.tscn");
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
		TickDurationSeconds = updated.TickDurationSeconds;
		if (Math.Abs(updated.TravelDurationSeconds - _travelDurationSeconds) > 1e-6 && updated.TravelDurationSeconds > 0)
			TravelDurationSeconds = updated.TravelDurationSeconds;

		ApplyAudioAndWindowSettings();
		SettingsChanged?.Invoke();

		if (persist)
			SaveSettingsToDisk();
	}

	private void ApplyAudioAndWindowSettings()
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

		if (IsInsideTree() && DisplayServer.GetName() != "headless")
		{
			var targetMode = Settings.Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed;
			if (DisplayServer.WindowGetMode() != targetMode)
				DisplayServer.WindowSetMode(targetMode);
		}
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
		try
		{
			string globalPath = ProjectSettings.GlobalizePath(SettingsPath);
			if (!System.IO.File.Exists(globalPath))
			{
				ApplyAudioAndWindowSettings();
				return;
			}
			string json = System.IO.File.ReadAllText(globalPath);
			var loaded = System.Text.Json.JsonSerializer.Deserialize<GameSettingsData>(json, SaveManager.JsonOptions);
			if (loaded != null)
				ApplySettings(loaded, persist: false);
		}
		catch (Exception ex)
		{
			GD.PushWarning($"Failed to load settings: {ex.Message}");
		}
	}
}
