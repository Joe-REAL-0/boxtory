#nullable enable
using System;
using Godot;

/// <summary>User-configurable runtime preferences persisted alongside save data.</summary>
public sealed class GameSettingsData
{
	public string Locale { get; set; } = L10n.Chinese;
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
	public const int DefaultStartingFunds = FactoryWorld.StartingMoney;

	private static GameManager? _instance;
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
	private bool _continuingWithDebt;
	private int _currentSaveSlot = 1;
	private string _currentSaveName = string.Empty;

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
	public bool IsEmergencyLoanPending => ActiveWorld?.ShouldOfferEmergencyLoan == true;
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
		LoadSettingsFromDisk();
	}

	public override void _ExitTree()
	{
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

	// Continuing acknowledges this episode, not every future recovery decision or a reloaded save.
	internal bool NeedsBankruptcyDecision()
	{
		if (ActiveWorld is not { } world)
		{
			_continuingWithDebt = false;
			return false;
		}
		if (!world.HasEmergencyLoan || world.CanFundStarterLine) _continuingWithDebt = false;
		return !_continuingWithDebt && world.NeedsBankruptcyProtection;
	}

	internal void ContinueWithDebt() => _continuingWithDebt = true;

	internal void SetSaveIdentity(int slotIndex, string saveName)
	{
		_currentSaveSlot = Math.Clamp(slotIndex, 1, SaveManager.MaxSlots);
		CurrentSaveName = saveName;
	}

	internal void AttachSession(int slotIndex, string saveName, long playTimeTicks, FactoryWorld world)
	{
		ActiveWorld?.BindToGameManager(false);
		SetSaveIdentity(slotIndex, saveName);
		_continuingWithDebt = false;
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
		_continuingWithDebt = false;
		ActiveWorld?.BindToGameManager(false);
		ActiveWorld = null;
	}

	public bool OpenMainMenu()
	{
		if (NeedsBankruptcyDecision() || IsEmergencyLoanPending || ActiveWorld != null && !SaveManager.Instance.SaveCurrentGame()) return false;
		ReturnToMainMenu();
		return true;
	}


	internal bool TrySaveAndReturnIndebtedSession(FactoryWorld expectedWorld, int expectedSlot)
	{
		if (!ReferenceEquals(ActiveWorld, expectedWorld) || CurrentSaveSlot != expectedSlot ||
			!expectedWorld.HasEmergencyLoan || !NeedsBankruptcyDecision() || !SaveManager.Instance.SaveCurrentGame()) return false;
		ReturnToMainMenu();
		return true;
	}
	public bool TryDeclineEmergencyLoan(FactoryWorld expectedWorld)
	{
		if (!ReferenceEquals(ActiveWorld, expectedWorld) || !IsEmergencyLoanPending || expectedWorld.HasEmergencyLoan) return false;
		if (!SaveManager.Instance.DeleteSave(CurrentSaveSlot)) return false;
		ReturnToMainMenu(); // Do not autosave the slot we just deleted.
		return true;
	}

	internal bool TryRestartIndebtedSession(FactoryWorld expectedWorld, int expectedSlot)
	{
		if (!ReferenceEquals(ActiveWorld, expectedWorld) || CurrentSaveSlot != expectedSlot ||
			!expectedWorld.HasEmergencyLoan || !NeedsBankruptcyDecision()) return false;
		if (!SaveManager.Instance.TryStartNewSavedSession(expectedSlot, CurrentSaveName)) return false;
		LaunchSessionInWorkshop();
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
		if (TranslationServer.GetLocale() != Settings.Locale)
			TranslationServer.SetLocale(Settings.Locale);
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
