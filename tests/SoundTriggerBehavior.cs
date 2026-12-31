using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public partial class SoundTriggerBehavior : Node
{
	private readonly List<(string Cue, string Phase, Vector2I Cell)> _heard = [];

	public override async void _Ready()
	{
		var bus = GetNode<SoundTriggers>("/root/SoundTriggers");
		bus.Triggered += Record;
		try
		{
			ResearchManager.Instance.ImportUnlocks(ResearchSystem.AllMachineTechnologies);
			TradeAndWorkspace();
			TransportAndProduction();
			PowerStopsProduction();
			FoldedTransfersStaySilent();
			SameKindOrientation();
			ResearchDataFlow();
			ResearchQueue();
			CheckCatalogue();
			await Playback();
			await WaitForSilence(this);
			GD.Print($"Sound: {bus.Name}.{SoundTriggers.SignalName.Triggered} — gameplay cues, preview silence and stream playback passed.");
			GetTree().Quit();
		}
		catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
		finally { bus.Triggered -= Record; }
	}

	private void Record(StringName cue, StringName phase, Vector2I cell) => _heard.Add((cue.ToString(), phase.ToString(), cell));
	private int Count(SoundCue cue, string phase)
	{
		string name = cue.ToString();
		int count = 0;
		foreach (var e in _heard) if (e.Cue == name && e.Phase == phase) count++;
		return count;
	}
	private static void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }

	// Allow both world and UI one-shots to finish before the audio server shuts down.
	internal static async System.Threading.Tasks.Task WaitForSilence(Node test)
	{
		var sounds = test.GetNode<SoundManager>("/root/SoundManager");
		// Leave time for the full research chime and its reverb after work stops.
		ulong deadline = Time.GetTicksMsec() + 5000;
		while (sounds.GetChildren().Any(node => node is AudioStreamPlayer { Playing: true } or AudioStreamPlayer2D { Playing: true }))
		{
			Require(Time.GetTicksMsec() < deadline, "A workshop voice was still playing after all work stopped");
			await test.ToSignal(test.GetTree(), SceneTree.SignalName.ProcessFrame);
		}
	}

	private void TradeAndWorkspace()
	{
		var world = new FactoryWorld();
		GameManager.Instance.AttachSession(1, "trigger test", 0, world);
		var main = GD.Load<PackedScene>("res://scene/main.tscn").Instantiate<MainScene>();
		main.InitialScene = GD.Load<PackedScene>("res://scene/workbench.tscn");
		AddChild(main);
		var workshop = (Workshop)main.GetNode("SceneContent").GetChild(0);
		workshop.Place((int)BuildingKind.Buyer, Vector2I.Zero);
		workshop.Place((int)BuildingKind.Market, Vector2I.Right);
		Require(Count(SoundCue.MachinePlace, "pulse") == 2, "Single placements did not produce distinct confirmations");
		var buyer = world.At(Vector2I.Zero)!;
		var market = world.At(Vector2I.Right)!;
		var factoryBoard = workshop.GetNode<FactoryBoard>("World/FactoryBoard");
		var floor = factoryBoard.GetNode<TileMapLayer>("Floor");
		_heard.Clear();
		foreach (var target in new[] { buyer, market })
		{
			var point = floor.GetGlobalTransformWithCanvas() * floor.MapToLocal(target.Cell);
			workshop._UnhandledInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true });
			Require(factoryBoard.Inspected == target && _heard.Count == 0, "Clicking a building must inspect it silently");
		}
		int receipts = 0;
		world.FundsGained += (building, amount) => { if (building == market && amount > 0) receipts++; };
		buyer.SetInputSlotFilter(0, ItemManager.CopperOreId);
		var mixer = new SoundManager();
		AddChild(mixer);
		_heard.Clear();
		world.AdvanceTicks(50);
		Require(Count(SoundCue.ServiceWork, "start") == 2 && Count(SoundCue.ServiceWork, "stop") == 0 &&
			_heard.Contains((nameof(SoundCue.ServiceWork), "start", Vector2I.Zero)) &&
			_heard.Contains((nameof(SoundCue.ServiceWork), "start", market.Cell)),
			"Repeated trades must keep both station activity signals active");
		Require(receipts > 1 && Count(SoundCue.Income, "pulse") == receipts &&
			_heard.TrueForAll(e => e.Cue != nameof(SoundCue.Income) || e.Cell == market.Cell),
			"Automatic sales must still publish one income event at the market for tutorial listeners");
		Require(mixer.GetChildCount() == 0, "Station loops and automatic income must be silent");
		_heard.Clear();
		workshop.SetTimePaused(true);
		Require(_heard.Count == 2 && Count(SoundCue.ServiceWork, "stop") == 2, "Pause left voices running or made a one-shot");
		_heard.Clear();
		receipts = 0;
		workshop.SetTimePaused(false);
		world.AdvanceTicks(4);
		Require(_heard.Count == 2 + receipts && Count(SoundCue.ServiceWork, "start") == 2 && Count(SoundCue.Income, "pulse") == receipts,
			"Resume must restart working loops and confirm only fresh sales");
		workshop.ShowWorkspace(WorkspaceKind.Blueprints);
		Require(Count(SoundCue.ServiceWork, "stop") == 2, "Hidden factory loops were not released");
		_heard.Clear();
		receipts = 0;
		world.AdvanceTicks(30); // Factory still trades in the background.
		var board = workshop.GetNode<FactoryBoard>("BlueprintWorkbench/World/FactoryBoard");
		Require(board.World.TryPlace(BuildingKind.Market, new(0, 1), 0) && board.Preview!.TrySetInput(0, ItemManager.IronOreId), "Preview fixture has no working input");
		board.Preview!.AdvanceTicks(80);
		board.Preview.Stop();
		Require(receipts > 0 && _heard.Count == 0, "Background trade or workbench preview leaked audio triggers");
		workshop.ShowWorkspace(WorkspaceKind.Factory);
		world.Inventory.Restore(new() { Hand = new() { ItemId = ItemManager.IronOreId, Count = 3 } });
		Require(world.Inventory.Sell(world, market.Cell) && Count(SoundCue.Income, "pulse") == 1, "Manual sale did not confirm once for the whole stack");
		Require(mixer.GetChildCount() == 1 && mixer.GetChild<AudioStreamPlayer2D>(0).Stream.ResourcePath.EndsWith("/income.wav"),
			"Manual sales at the same market cell must play the income sound");
		mixer.Free();
		workshop.SetMode((int)HudMode.Demolish);
		factoryBoard.GroupSelection = [buyer, world.At(Vector2I.Right)!];
		_heard.Clear();
		workshop._Input(new InputEventKey { Keycode = Key.Delete, Pressed = true });
		Require(world.Buildings.Count == 0 && Count(SoundCue.Income, "pulse") == 1, "Group demolition must confirm its total refund once");
		_heard.Clear();
		workshop._Input(new InputEventKey { Keycode = Key.Z, Pressed = true, CtrlPressed = true });
		Require(world.Buildings.Count == 2 && _heard.Count == 0, "Undo must silently restore the whole group");
		RemoveChild(main);
		main.Free();
		GameManager.Instance.EndSession();
	}

	private void TransportAndProduction()
	{
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
		var smelter = new Vector2I(2, 2);
		Require(world.TryPlace(BuildingKind.CopperSource, Vector2I.Zero, 0) &&
			world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0) && world.TryPlace(BuildingKind.Belt, new(2, 0), 0) &&
			world.TryPlace(BuildingKind.Market, new(3, 0), 0) && world.TryPlace(BuildingKind.Furnace, smelter, 0), "Cannot set up ore line");
		var furnace = world.At(smelter)!;
		Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId) &&
			world.FeedMachine(furnace, ItemManager.Instance.Create(ItemManager.CopperOreId), 3) == 2, "Cannot fill the isolated furnace");
		world.SetSoundMonitoring(true);
		_heard.Clear();
		world.AdvanceTicks(1);
		int firstBatch = furnace.ProcessingDurationTicks;
		world.AdvanceTicks(firstBatch);
		Require(world.FeedMachine(furnace, ItemManager.Instance.Create(ItemManager.CopperOreId), 1) == 1,
			"Cannot replenish the isolated furnace after its first batch");
		world.AdvanceTicks(599 - firstBatch);
		Require(furnace.OutputCount == 2 && furnace.Machine!.IsOutputBlocked, "The isolated furnace did not block on its full output");
		Require(world.Earned > 0 && _heard.TrueForAll(e => e.Cue is nameof(SoundCue.IndustrialWork) or nameof(SoundCue.ServiceWork) or nameof(SoundCue.Income)),
			"Ore must reach the market without a sound for dispensing, moving or arriving");
		Require(Count(SoundCue.ServiceWork, "start") == 1 && Count(SoundCue.ServiceWork, "stop") == 1,
			"A regularly supplied market must not restart its activity signal for each item");
		Require(_heard.Contains((nameof(SoundCue.IndustrialWork), "start", smelter)) && _heard.Contains((nameof(SoundCue.IndustrialWork), "stop", smelter)),
			"Working smelter did not stop after its output blocked");
		world.SetSoundMonitoring(false);
	}

	private void PowerStopsProduction()
	{
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000 });
		Require(world.TryPlace(BuildingKind.Belt, Vector2I.Zero, 0) &&
			world.TryPlace(BuildingKind.Market, Vector2I.Right, 0) &&
			world.TryPlace(BuildingKind.Furnace, new(2, 2), 0), "Cannot build power sound fixture");
		var belt = world.At(Vector2I.Zero)!;
		var furnace = world.At(new(2, 2))!;
		var ore = ItemManager.Instance.Create(ItemManager.CopperOreId);
		Require(furnace.TrySelectRecipe(RecipeManager.CopperSmeltingId) && world.FeedMachine(furnace, ore, 1) == 1 &&
			world.FeedMachine(belt, ore, 1) == 1, "Cannot prime power sound fixture");
		world.SetSoundMonitoring(true);
		_heard.Clear();
		world.AdvanceTicks(belt.Definition.HalfTransferTicks + 1);
		Require(world.Serialize().InFlightDeliveries.Count == 1 && _heard.Count == 1 && Count(SoundCue.IndustrialWork, "start") == 1,
			"Only the furnace should start a loop while cargo is in flight");
		world.SetBuildingPower(belt, false);
		world.SetBuildingPower(furnace, false);
		Require(_heard.Count == 2 && Count(SoundCue.IndustrialWork, "stop") == 1, "Power-off should stop only the furnace loop");
		_heard.Clear();
		world.AdvanceTicks(100);
		world.SetSoundMonitoring(false);
		world.SetSoundMonitoring(true);
		Require(_heard.Count == 0, "Returning to the stopped line must be silent");
		world.SetBuildingPower(belt, true);
		world.SetBuildingPower(furnace, true);
		world.AdvanceTicks(1);
		Require(_heard.Count == 1 && Count(SoundCue.IndustrialWork, "start") == 1, "Restoring power should make only the furnace audible");
		world.SetSoundMonitoring(false);
	}

	private void FoldedTransfersStaySilent()
	{
		var layout = new FactoryWorld(3, 3, freeBuild: true);
		Require(layout.TryPlace(BuildingKind.Unpacker, new(0, 1), 0) &&
			layout.TryPlace(BuildingKind.Belt, new(1, 1), 0) &&
			layout.TryPlace(BuildingKind.Furnace, new(2, 1), 0) &&
			layout.At(new(2, 1))!.TrySelectRecipe(RecipeManager.CopperSmeltingId), "Cannot build folded sound fixture");
		var compiled = BlueprintCompiler.Compile(layout, 1, null);
		Require(compiled.Ok, compiled.Message);
		var blueprint = new BoxBlueprint { Id = "power-folded-sound", Level = 1, Compiled = compiled.Compiled };
		var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Money = 1000, Inventory = ResearchSystem.EngineBag(1) });
		Require(world.TryPlace(BuildingKind.BoxLv1, Vector2I.One, 0), "Cannot place folded sound box");
		var box = world.At(Vector2I.One)!;
		Require(world.AssignBoxBlueprint(box, blueprint) &&
			box.Box!.Devices["0,1"].Machine!.Accept(ItemManager.Instance.Create(ItemManager.CopperOreId, 1)), "Cannot prime folded sound box");
		world.SetSoundMonitoring(true);
		_heard.Clear();
		for (int i = 0; i < 400 && world.Serialize().InFlightDeliveries.Count == 0; i++) world.AdvanceTicks(1);
		var cargo = world.Serialize().InFlightDeliveries;
		Require(cargo.Count > 0 && cargo[0].ProcessTransfer && _heard.TrueForAll(e => e.Cue == nameof(SoundCue.IndustrialWork)),
			"Processing inside a box may be audible, but dispatching its folded shipment must not be");
		world.SetBuildingPower(box, false);
		_heard.Clear();
		world.AdvanceTicks(100);
		world.SetSoundMonitoring(false);
		world.SetSoundMonitoring(true);
		Require(_heard.Count == 0, "Returning to a stopped box must be silent");
		world.SetBuildingPower(box, true);
		Require(_heard.Count == 0, "Resuming a folded shipment must be silent");
		world.SetSoundMonitoring(false);
	}

	private void SameKindOrientation()
	{
		var world = new FactoryWorld();
		Require(world.TryPlace(BuildingKind.Buyer, Vector2I.Zero, 0), "Cannot seed an orientable building");
		_heard.Clear();
		Require(world.EditPlace(new BlueprintBuildingData { Kind = BuildingKind.Buyer, Rotation = 1 }, Vector2I.Zero) &&
			world.At(Vector2I.Zero)?.Rotation == 1,
			"A same-kind placement must reach the orientation branch instead of being rejected as occupied");
		Require(Count(SoundCue.Rotate, "pulse") == 1 && Count(SoundCue.Rejected, "pulse") == 0,
			"Rotating an existing building must confirm rather than reject");
	}

	private void ResearchDataFlow()
	{
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(ResearchSystem.StationTechnologies);
		var world = new FactoryWorld();
		GameManager.Instance.AttachSession(1, "data flow cue test", 0, world);
		try
		{
			var lab = ResearchSystem.BuildStation(world, Vector2I.Right);
			world.SetSoundMonitoring(true);
			_heard.Clear();
			world.AdvanceTicks(20);
			Require(_heard.Count == 0, "An empty lab must be silent");
			research.ApplyData(research.StoredDataCapacity - 8);
			Require(world.FeedMachine(lab, ItemManager.Instance.Create(ItemManager.CopperOreId), 1) == 1, "Cannot feed research sample");
			world.AdvanceTicks(40);
			var start = (nameof(SoundCue.ResearchDataFlow), "start", lab.Cell);
			var stop = (nameof(SoundCue.ResearchDataFlow), "stop", lab.Cell);
			Require(lab.Machine!.StudyPausedForStorage && _heard.Count == 2 && _heard[0] == start && _heard[1] == stop,
				"Sample analysis must run one data loop, not a motor, and fall silent at full storage");
			_heard.Clear();
			research.ImportQueue(null, 0);
			world.AdvanceTicks(100);
			Require(lab.InputCount == 0 && _heard.Count == 2 && _heard[0] == start && _heard[1] == stop,
				"Resumed analysis must restart the data loop once and stop when the sample is consumed");
		}
		finally { world.SetSoundMonitoring(false); GameManager.Instance.EndSession(); }
	}

	private void ResearchQueue()
	{
		_heard.Clear();
		var research = ResearchManager.Instance;
		research.Reset();
		research.ImportUnlocks(ResearchSystem.StationTechnologies);
		var world = new FactoryWorld();
		GameManager.Instance.AttachSession(1, "research cue test", 0, world);
		ResearchSystem.BuildStation(world, Vector2I.Zero);
		int required = ResearchManager.GetNode("M08").RequiredData;
		research.ApplyData(required);
		Require(research.TryEnqueue("M08") && !research.TryEnqueue("M08"), "Cannot queue the same study twice");
		Require(_heard.Count == 1 && _heard[0].Cue == nameof(SoundCue.ResearchQueued),
			"Only a committed enqueue should trigger so far");
		world.AdvanceTicks(required);
		Require(research.IsUnlocked(ResearchManager.GetNode("M08")) && _heard.Count == 2 && _heard[1].Cue == nameof(SoundCue.ResearchComplete),
			"Only the committed enqueue and unlock should trigger, in that order");
		GameManager.Instance.EndSession();
	}

	private void CheckCatalogue()
	{
		var mixer = new SoundManager();
		AddChild(mixer);
		int assets = 0, loops = 0;
		foreach (var cue in Enum.GetValues<SoundCue>())
		{
			if (!mixer.TryGetCue(cue, out var stream, out bool loop)) continue;
			assets++;
			Require(stream.GetLength() > 0 && loop == (cue is SoundCue.IndustrialWork or SoundCue.ResearchDataFlow),
				$"Invalid sound or loop mode for {cue}");
			if (loop) loops++;
		}
		Require(assets == 11 && loops == 2, "Expected two workshop loops and nine one-shots");
		foreach (var cue in new[] { SoundCue.PanelOpen, SoundCue.ResearchQueued, SoundCue.SaveSuccess })
			SoundTriggers.Pulse(cue);
		Require(mixer.GetChildCount() == 0, "Muted UI events created a player");

		void CheckShared(SoundCue cue, SoundCue source)
		{
			int before = mixer.GetChildCount();
			SoundTriggers.Pulse(cue);
			Require(mixer.GetChildCount() == before + 1 && mixer.TryGetCue(source, out var expected, out _) &&
				mixer.GetChild<AudioStreamPlayer>(-1).Stream == expected, $"{cue} did not reuse {source}");
		}
		CheckShared(SoundCue.Mirror, SoundCue.Rotate);
		CheckShared(SoundCue.Variant, SoundCue.Rotate);
		CheckShared(SoundCue.Configure, SoundCue.Rotate);
		CheckShared(SoundCue.ItemTake, SoundCue.ItemPut);
		CheckShared(SoundCue.LandPurchase, SoundCue.MachinePlace);
		CheckShared(SoundCue.MilestoneComplete, SoundCue.ResearchComplete);
		CheckShared(SoundCue.SaveFailure, SoundCue.Rejected);
		mixer.Free();
	}

	private async System.Threading.Tasks.Task Playback()
	{
		// Real PCM streams in the Godot resource cache; no source assets or user saves are written.
		var pcm = new byte[2000];
		for (int i = 0; i < pcm.Length; i++) pcm[i] = unchecked((byte)(sbyte)(8 * Math.Sin(i * 0.2)));
		AudioStreamWav Sample(string name)
		{
			var wav = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format8Bits, MixRate = 8000, Data = pcm };
			wav.TakeOverPath($"res://assets/sfx/{name}.ogg");
			return wav;
		}
		var work = Sample("industrial_work");
		var income = Sample("income");
		var mixer = new SoundManager();
		AddChild(mixer);
		SoundTriggers.Loop(SoundCue.IndustrialWork, Vector2I.Right, true);
		var voice = mixer.GetChild<AudioStreamPlayer2D>(0);
		mixer._Process(0.5);
		Require(voice.Playing && voice.Stream == work && voice.VolumeLinear > 0 && work.LoopMode == AudioStreamWav.LoopModeEnum.Forward,
			"Start did not play and fade in the registered loop");
		SoundTriggers.Loop(SoundCue.IndustrialWork, Vector2I.Right, true);
		SoundTriggers.Pulse(SoundCue.Income);
		var shot = mixer.GetChild<AudioStreamPlayer>(1);
		Require(shot.Playing && shot.Stream == income && income.LoopMode == AudioStreamWav.LoopModeEnum.Disabled, "Income must play once independently of the existing loop");
		SoundTriggers.Loop(SoundCue.IndustrialWork, Vector2I.Right, false);
		mixer._Process(0.5);
		Require(!voice.Playing && shot.Playing, "Stopping the loop must not cut off an independent one-shot");
		await ToSignal(shot, AudioStreamPlayer.SignalName.Finished);
		Require(!shot.Playing, "The one-shot did not finish on its own");
		mixer.QueueFree();
	}
}
