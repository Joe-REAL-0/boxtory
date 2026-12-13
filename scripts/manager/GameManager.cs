#nullable enable
using System;
using Godot;

/// <summary>User-configurable runtime preferences persisted alongside save data.</summary>
public sealed class GameSettingsData
{
	public double MasterVolume { get; set; } = 0.8;
	public bool Fullscreen { get; set; }
	public bool AutoSaveOnExit { get; set; } = true;
	public bool ShowProductionLights { get; set; } = true;

	internal bool ShowsProductionLight(PlacedBuilding building) => ShowProductionLights &&
		(building.Definition.RequiresRecipeSelection || !building.ProcessingCores.IsEmpty);
}

/// <summary>
/// Global game state singleton managing economy (funds &amp; cumulative earnings),
/// total playtime, active save slot, and runtime settings.
/// </summary>
public partial class GameManager : Node
{
	public const int DefaultStartingFunds = 100;

	private static GameManager? _instance;
	public static GameManager Instance => _instance ??= CreateFallbackInstance();

	public event Action<int, int>? EconomyChanged;
	public event Action<long>? PlayTimeChanged;
	public event Action<bool>? PauseChanged;
	public event Action? SettingsChanged;

	private int _funds = DefaultStartingFunds;
	private int _totalEarned;
	private long _playTimeTicks;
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

	public void AdvancePlayTime(int ticks)
	{
		if (ticks <= 0 || _isPaused) return;
		_playTimeTicks = checked(_playTimeTicks + ticks);
		PlayTimeChanged?.Invoke(_playTimeTicks);
	}

	public static string FormatPlayTime(long totalTicks) => $"{totalTicks} 刻";

	internal void SetSaveIdentity(int slotIndex, string saveName)
	{
		_currentSaveSlot = Math.Clamp(slotIndex, 1, SaveManager.MaxSlots);
		CurrentSaveName = saveName ?? $"存档 {_currentSaveSlot:00}";
	}

	internal void AttachSession(int slotIndex, string saveName, long playTimeTicks, FactoryWorld world)
	{
		ActiveWorld?.BindToGameManager(false);
		SetSaveIdentity(slotIndex, saveName);
		_playTimeTicks = Math.Max(0, playTimeTicks);
		IsPaused = false;
		_isInSession = true;
		ActiveWorld = world;
		world.BindToGameManager(true);
		PlayTimeChanged?.Invoke(_playTimeTicks);
	}

	public void EndSession()
	{
		IsPaused = false;
		_isInSession = false;
		ActiveWorld?.BindToGameManager(false);
		ActiveWorld = null;
	}

	public bool OpenMainMenu()
	{
		if (ActiveWorld != null && !SaveManager.Instance.SaveCurrentGame()) return false;
		var menuScene = GD.Load<PackedScene>("res://scene/main_menu.tscn");
		EndSession();
		PrototypeCatalog.ResetToResources();
		SceneManager.Instance.SwitchScene(menuScene);
		return true;
	}

	public void LaunchSessionInWorkshop()
	{
		var workbenchScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		SceneManager.Instance.SwitchScene(workbenchScene);
	}

	public void ApplySettings(GameSettingsData updated, bool persist = true)
	{
		Settings = updated;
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
