#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Godot;

public partial class BeltMotionFrames : Node
{
    private readonly List<(Vector2I Origin, float Ore, float Ingot)> _samples = new();
    private readonly List<(Vector2I Origin, float Ore)> _dockSamples = new();
    private const int ScaleFactor = 2, Cell = FactoryBoard.CellSize * ScaleFactor;
    // The port overlay covers the first three atlas pixels of the adjacent cell.
    private const int SocketEndX = Cell + (3 * Cell + 31) / 32;

    public override async void _Ready()
    {
        try
        {
            ResearchManager.Instance.ImportUnlocks([.. ResearchSystem.AllMachineTechnologies, "T00", "T01", "T02"]);
            for (int tier = 1; tier < 3; tier++) MachineManager.Instance.SetUnlocked(BuildingKind.Belt, tier, true);
            // Fixed viewport: window size, DPI scaling and editor embedding cannot change the samples.
            var viewport = new SubViewport { Size = new(1340, 2070), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(viewport);
            AddChild(new TextureRect { Texture = viewport.GetTexture(), Size = viewport.Size });
            for (int tier = 0; tier < 3; tier++)
            {
                var world = StockedBelt(tier, tier, ItemManager.CopperOreId, ItemManager.IronIngotId);
                int half = world.At(Vector2I.Zero)!.Definition.HalfTransferTicks;
                Sample(viewport, world, 0, tier, $"Lv{tier + 1}: waiting at A/B", 0, 0.5f, 1);
                ExtendBelt(world, tier);
                world.AdvanceTicks(1);
                Sample(viewport, world, 1, tier, "Depart on the same tick", 0, 0.5f, 1);
                world.AdvanceTicks(half / 2);
                float offset = 0.5f * (half / 2 + 0.75f) / half;
                Sample(viewport, world, 2, tier, "Fractional frame, paused", 0.75, 0.5f + offset, 1 + offset, pause: true);
                world.AdvanceTicks(half - half / 2);
                Sample(viewport, world, 3, tier, $"Arrived after {half} ticks", 0, 1, 1.5f);
                // At this same simulation tick both sprites must interpolate past their handoff positions.
                float handoffOffset = 0.5f * 0.75f / half;
                Sample(viewport, world, 4, tier, "Moving through handoff", 0.75, 1 + handoffOffset, 1.5f + handoffOffset);
            }

            // While A travels, a new item may already occupy any of the three inputs.
            // Snapshot that state explicitly so the render test doesn't depend on routing order.
            for (int port = 0; port < 3; port++)
            {
                var world = StockedBelt(0, 0, ItemManager.IronIngotId, null);
                ExtendBelt(world, 0);
                world.AdvanceTicks(1 + world.At(Vector2I.Zero)!.Definition.HalfTransferTicks / 2);
                var saved = world.Serialize();
                saved.Buildings[0].BeltInputs[port] = new() { Id = ItemManager.CopperOreId };
                Sample(viewport, FactoryWorld.Deserialize(saved), port, 3, $"Input {port} + moving A", 0, 0.5f, 0.75f);
            }
            var previewOrigin = new Vector2I(812, 556);
            SamplePreview(viewport, previewOrigin);
            SampleMachineExit(viewport, 1, 0, 5, 0.25);
            SampleMachineExit(viewport, 2, 1, 3, 0.25);
            SampleMachineExit(viewport, 3, 2, 1, 0.75);
            SampleMachineExit(viewport, 0, 0, 0);
            SampleMachineExit(viewport, 4, 2, 2);
            SampleBlockedMachineExit(viewport);
            var junctionRow = new Vector2I(32, 1440);
            SampleJunctions(viewport, junctionRow);
            SampleFullSplitter(viewport, junctionRow + new Vector2I(780, 0));
            var intakeRow = junctionRow + new Vector2I(0, 120);
            SampleJunctionIntakes(viewport, intakeRow);
            var controls = intakeRow + new Vector2I(520, 0);
            EmptyJunction(0, BuildingKind.Splitter);
            EmptyJunction(1, BuildingKind.Splitter, rotation: 1, mirrored: true);
            EmptyJunction(2, BuildingKind.Crossing);
            EmptyJunction(3, BuildingKind.Crossing, variant: 1);
            EmptyJunction(4, BuildingKind.Crossing, variant: 2, rotation: 1, mirrored: true);

            void EmptyJunction(int column, BuildingKind kind, int variant = 0, int rotation = 0, bool mirrored = false)
            {
                var empty = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 1, Height = 1, Buildings = [
                    new() { Kind = kind, Variant = variant, Rotation = rotation, Mirrored = mirrored }] });
                viewport.AddChild(new FactoryBoard { World = empty, Position = controls + Vector2I.Right * Cell * column, Scale = Vector2.One * ScaleFactor });
            }
            SampleCornerCrossing(viewport, new(32, 1650), variant: 1, rotation: 0, mirrored: false);
            SampleCornerCrossing(viewport, new(700, 1650), variant: 2, rotation: 1, mirrored: true);
            SampleFurnaceOutput(viewport);
            var corridor = FactoryWorld.CorridorAt(0);
            var ports = new SubViewport { Size = corridor.Size * Cell, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(ports);
            var land = FactoryWorld.Deserialize(new FactoryWorldSaveData
            {
                Width = FactoryWorld.MapWidth, Height = FactoryWorld.MapHeight,
                Money = 10_000_000,
                PurchasedPlots = (1u << FactoryWorld.PlotCount) - 1,
            });
            var cap = corridor.CapA;
            var cargo = ItemManager.Instance.Create(ItemManager.CopperOreId);
            if (land.At(cap)!.PutStock(StockArea.Output, 0, cargo, 1, land.CurrentTick) != 1)
                throw new InvalidOperationException("Could not load the teleporter.");
            // Show both flow directions and an idle track in the corridor capture.
            var middle = corridor.CapA + Vector2I.Down;
            var opposite = corridor.CapB + Vector2I.Down;
            if (!land.TryPlace(BuildingKind.CopperSource, middle + Vector2I.Left, 0) ||
                !land.TryPlace(BuildingKind.Belt, opposite + Vector2I.Right, 0) ||
                !land.TryPlace(BuildingKind.IronSource, opposite + Vector2I.Down + Vector2I.Right, 2) ||
                !land.TryPlace(BuildingKind.Belt, middle + Vector2I.Down + Vector2I.Left, 2))
                throw new InvalidOperationException("Could not connect corridor lanes.");
            land.AdvanceTicks(1);
            ports.AddChild(new FactoryBoard { World = land, Position = -corridor.Origin * Cell, Scale = Vector2.One * ScaleFactor });

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var deck = ports.GetTexture().GetImage();
            var loaded = (cap - corridor.Origin) * Cell;
            CheckHousing(deck, loaded, (corridor.CapB - corridor.Origin) * Cell);
            using var housing = MachineManager.Instance.MachineArt(BuildingKind.CorridorPort).GetImage();
            if (housing.GetSize() != new Vector2I(32, 32))
                throw new InvalidOperationException("Teleporter art must be a single 32×32 tile.");
            for (int y = 0; y < Cell; y++)
            for (int x = 0; x < Cell; x++)
            {
                var pixel = new Vector2I(x, y);
                if (deck.GetPixelv(loaded + pixel).ToRgba32() != housing.GetPixelv(pixel / ScaleFactor).ToRgba32())
                    throw new InvalidOperationException($"Teleporter tile mismatch at {pixel}.");
            }
            using var frame = viewport.GetTexture().GetImage();
            string directory = ProjectSettings.GlobalizePath("res://.godot/belt-animation-audit");
            Directory.CreateDirectory(directory);
            var result = frame.SavePng(Path.Combine(directory, "synchronized-motion.png"));
            if (result != Error.Ok) throw new InvalidOperationException(result.ToString());
            result = deck.SavePng(Path.Combine(directory, "corridor.png"));
            if (result != Error.Ok) throw new InvalidOperationException(result.ToString());
            using var ore = FactoryBoard.GetItemTexture(ItemManager.CopperOreId).GetImage();
            using var ingot = FactoryBoard.GetItemTexture(ItemManager.IronIngotId).GetImage();
            foreach (var (origin, oreX, ingotX) in _samples)
            {
                bool preview = origin == previewOrigin;
                CheckSprite(frame, origin, ore, ingot, oreX, preview ? null : ingotX, "ore");
                CheckSprite(frame, origin, ingot, ore, ingotX, preview ? oreX : null, "ingot");
            }
            // One half-cell in 10, 5 or 2 ticks, measured from the shared edge.
            float[] exits = [1, 1 + 5.25f / 20, 1 + 3.25f / 10, 1 + 1.75f / 4, 1.5f];
            for (int column = 0; column < exits.Length; column++)
                CheckSprite(frame, MachineExitOrigin(column), ore, ingot, exits[column], null, "machine exit", startX: SocketEndX);
            foreach (var (origin, oreX) in _dockSamples)
                CheckSprite(frame, origin, ore, ingot, oreX, null, "docked ore", startX: SocketEndX);
            CheckSprite(frame, FurnaceOrigin(0), ingot, ore, 0.5f, null, "unfinished ingot", startX: SocketEndX);
            for (int column = 2; column <= 6; column++)
                CheckHousing(frame, FurnaceOrigin(column), FurnaceOrigin(1));
            CheckSprite(frame, FurnaceOrigin(1), ingot, ore, 1, null, "first dispatch", startX: SocketEndX);
            CheckSprite(frame, FurnaceOrigin(2), ingot, ore, 1.25f, null, "first shipment", startX: SocketEndX);
            // The first ingot is still on the far end of the belt. Compare only the outlet:
            // at 95% the second ingot is one world pixel short of the dispatch position.
            CheckFurnaceOutlet(frame, ingot, 3, 0.75f);
            CheckFurnaceOutlet(frame, ingot, 4, 0.975f);
            CheckSprite(frame, FurnaceOrigin(5), ingot, ore, 1, null, "second dispatch", startX: SocketEndX);
            CheckSprite(frame, FurnaceOrigin(6), ingot, ore, 1.25f, null, "second shipment", startX: SocketEndX);
            CheckHousing(frame, junctionRow, controls);
            CheckSprite(frame, junctionRow + new Vector2I(260, 0), ore, ingot, 1.25f, null, "splitter shipment");
            CheckHousing(frame, intakeRow, controls);
            CheckHousing(frame, intakeRow + new Vector2I(260 + Cell, 0), intakeRow + new Vector2I(980 + Cell, 0));
            CheckHousing(frame, junctionRow + new Vector2I(520, 0), controls + Vector2I.Right * (2 * Cell));
            var full = junctionRow + new Vector2I(780, 0);
            CheckHousing(frame, full, controls + Vector2I.Right * Cell);
            // Staged items straddle the outlets: only the parts outside the housing remain visible.
            foreach (var direction in new[] { Vector2I.Up, Vector2I.Left, Vector2I.Right })
            {
                var edge = full + Vector2I.One * (Cell / 2) + direction * (Cell / 2);
                var probe = direction * 2;
                var expected = ore.GetPixelv(Vector2I.One * 8 + probe);
                if (expected.A != 1 || frame.GetPixelv(edge + probe * ScaleFactor) != expected)
                    throw new InvalidOperationException($"Missing exposed splitter cargo at {edge}.");
            }
            for (int column = 0; column < 3; column++)
            {
                var offset = new Vector2I(column * 196 + Cell, 30 + Cell);
                CheckHousing(frame, new Vector2I(32, 1650) + offset, controls + Vector2I.Right * (3 * Cell));
                CheckHousing(frame, new Vector2I(700, 1650) + offset, controls + Vector2I.Right * (4 * Cell));
            }
            GD.Print($"{_samples.Count} conveyor frames, 7 furnace frames, 5 machine exit frames, {_dockSamples.Count} blocked exit frames and 12 junction frames passed.");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private static FactoryWorld StockedBelt(int tier, int port, string input, string? output)
    {
        var inputs = new ItemSaveData?[3];
        inputs[port] = new() { Id = input };
        return FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Width = 2, Height = 1, Buildings = [
                new() { Kind = BuildingKind.Belt, Variant = tier, BeltMotionVersion = BuildingSaveData.CurrentBeltMotionVersion,
                    BeltInputs = inputs, BeltOutputs = [output == null ? null : new() { Id = output }] }],
        });
    }

    private static void ExtendBelt(FactoryWorld world, int tier)
    {
        if (!world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0, variant: tier))
            throw new InvalidOperationException($"Could not extend Lv{tier + 1} belt.");
    }

    private void Sample(SubViewport viewport, FactoryWorld world, int column, int row, string caption,
        double fraction, float ore, float ingot, bool pause = false)
    {
        var origin = new Vector2I(32 + column * 260, 46 + row * 170);
        viewport.AddChild(new Label { Text = caption, Position = origin - new Vector2I(0, 29) });
        var board = new FactoryBoard { World = FactoryWorld.Deserialize(world.Serialize()), Position = origin, Scale = Vector2.One * ScaleFactor };
        viewport.AddChild(board);
        board.UpdateItemAnimation(fraction);
        if (pause)
        {
            board.UpdateItemAnimation(null); // freeze the render time without rounding to a tick
            board.UpdateItemAnimation(0.1);  // resuming before the next tick must not rewind it
        }
        _samples.Add((origin, ore, ingot));
    }

    private static void CheckFurnaceOutlet(Image frame, Image ingot, int column, float center)
    {
        int left = Mathf.RoundToInt(center * FactoryBoard.CellSize) - 8;
        for (int x = SocketEndX / ScaleFactor; x < FactoryBoard.CellSize + 8; x++)
        for (int y = 0; y < 16; y++)
        {
            var pixel = new Vector2I(x, y + 8) * ScaleFactor;
            var background = frame.GetPixelv(FurnaceOrigin(0) + pixel);
            var expected = x - left < 16 ? background.Blend(ingot.GetPixel(x - left, y)) : background;
            if (frame.GetPixelv(FurnaceOrigin(column) + pixel).ToRgba32() != expected.ToRgba32())
                throw new InvalidOperationException($"Ingot at {center} cells: wrong outlet pixel {pixel}.");
        }
    }

    private static Vector2I FurnaceOrigin(int column) => new(32 + column * 185, 1960);

    private static void SampleFurnaceOutput(SubViewport viewport)
    {
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 2, Height = 1, Money = 1000 });
        if (!world.TryPlace(BuildingKind.Furnace, Vector2I.Zero, 0) || !world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0) ||
            world.At(Vector2I.Zero) is not { } furnace || !furnace.TrySelectRecipe(RecipeManager.IronSmeltingId) ||
            world.FeedMachine(furnace, ItemManager.Instance.Create(ItemManager.IronOreId), 1) != 1)
            throw new InvalidOperationException("Could not prime the furnace.");
        world.AdvanceTicks(1);
        world.AdvanceTicks(furnace.ProcessingDurationTicks - 1);
        (int Ticks, string Caption)[] samples = [(0, "Before completion"), (1, "First dispatch"), (5, "Belt +5 ticks"),
            (5, "Refill at 50%"), (9, "Cooldown 95%"), (1, "Second dispatch"), (5, "Belt +5 ticks")];
        for (int i = 0; i < samples.Length; i++)
        {
            world.AdvanceTicks(samples[i].Ticks);
            if (i == 3 && world.PutStock(new(furnace, furnace, StockArea.Output, 0), ItemManager.Instance.Create(ItemManager.IronIngotId), 1) != 1)
                throw new InvalidOperationException("Could not refill the cooling furnace outlet.");
            var origin = FurnaceOrigin(i);
            viewport.AddChild(new Label { Text = samples[i].Caption, Position = origin - new Vector2I(0, 29) });
            viewport.AddChild(new FactoryBoard { World = FactoryWorld.Deserialize(world.Serialize()), Position = origin, Scale = Vector2.One * ScaleFactor });
        }
    }

    private static Vector2I MachineExitOrigin(int column) => new(32 + column * 260, 726);

    private static void SampleMachineExit(SubViewport viewport, int column, int tier, int elapsed, double fraction = 0)
    {
        var world = new FactoryWorld(2, 1, freeBuild: true);
        if (!world.TryPlace(BuildingKind.CopperSource, Vector2I.Zero, 0) ||
            !world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0, variant: tier))
            throw new InvalidOperationException("Could not connect the resource box to its belt.");
        world.AdvanceTicks(1 + elapsed);
        var origin = MachineExitOrigin(column);
        viewport.AddChild(new Label { Text = $"Lv{tier + 1}: machine exit +{elapsed + fraction} ticks", Position = origin - new Vector2I(0, 29) });
        var board = new FactoryBoard { World = world, Position = origin, Scale = Vector2.One * ScaleFactor };
        viewport.AddChild(board);
        board.UpdateItemAnimation(fraction);
    }

    private void SampleBlockedMachineExit(SubViewport viewport)
    {
        // Only one ore can leave the source. The differently colored A and B make any
        // second visible ore sprite distinguishable from the receiver's own cargo.
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Width = 3, Height = 1, Buildings = [
                new() { Kind = BuildingKind.CopperSource, RemainingStock = 1 },
                new() { Kind = BuildingKind.Belt, CellX = 1, BeltMotionVersion = BuildingSaveData.CurrentBeltMotionVersion,
                    BeltInputs = [new() { Id = ItemManager.IronIngotId }], BeltOutputs = [new() { Id = ItemManager.IronIngotId }] }],
        });
        int half = world.At(Vector2I.Right)!.Definition.HalfTransferTicks;
        void Capture(string caption, float oreX, double fraction = 0)
        {
            int index = _dockSamples.Count;
            var origin = new Vector2I(32 + index % 3 * 420, 896 + index / 3 * 170);
            viewport.AddChild(new Label { Text = caption, Position = origin - new Vector2I(0, 29) });
            var board = new FactoryBoard { World = FactoryWorld.Deserialize(world.Serialize()), Position = origin, Scale = Vector2.One * ScaleFactor };
            viewport.AddChild(board);
            board.UpdateItemAnimation(fraction);
            _dockSamples.Add((origin, oreX));
        }
        void Unblock()
        {
            if (!world.TryPlace(BuildingKind.Belt, new(2, 0), 0)) throw new InvalidOperationException("Could not unblock the loaded belt.");
            world.AdvanceTicks(1);
        }

        world.AdvanceTicks(1);
        Capture("Blocked at boundary", 1);
        var blocked = world.Serialize();
        world.AdvanceTicks(half);
        Capture("Dock still blocked", 1, 0.75);
        Unblock();
        Capture("Dispatch from boundary", 1);
        world.AdvanceTicks(half / 2);
        Capture("Resumed at belt speed", 1 + 0.5f * (half / 2 + 0.75f) / half, 0.75);
        world.AdvanceTicks(half - half / 2);
        Capture("Shipment arrives at belt A", 1.5f);

        world = FactoryWorld.Deserialize(blocked);
        Unblock();
        Capture("Early release without a jump", 1);
        world.AdvanceTicks(half);
        Capture("Early shipment arrives on time", 1.5f);
    }

    private static void SampleJunctions(SubViewport viewport, Vector2I origin)
    {
        var ore = new ItemSaveData { Id = ItemManager.CopperOreId };
        foreach (var kind in new[] { BuildingKind.Splitter, BuildingKind.Crossing })
        {
            var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 2, Height = 1, Buildings = [
                new() { Kind = kind, InputBuffer = kind == BuildingKind.Splitter ? [ore] : [],
                    CrossingInputs = kind == BuildingKind.Crossing ? [ore, null] : [] },
                new() { Kind = BuildingKind.Belt, CellX = 1 }] });
            int half = world.At(Vector2I.Zero)!.Definition.HalfTransferTicks;
            world.AdvanceTicks(1 + half / 2);
            Capture(kind == BuildingKind.Splitter ? 0 : 2, kind + " internal motion");
            if (kind == BuildingKind.Splitter) { world.AdvanceTicks(half); Capture(1, "Splitter shipment"); }

            void Capture(int column, string caption)
            {
                var position = origin + new Vector2I(column * 260, 0);
                viewport.AddChild(new Label { Position = position - new Vector2I(0, 29), Text = caption });
                viewport.AddChild(new FactoryBoard { World = FactoryWorld.Deserialize(world.Serialize()), Position = position, Scale = Vector2.One * ScaleFactor });
            }
        }
    }

    private static void SampleCornerCrossing(SubViewport viewport, Vector2I origin, int variant, int rotation, bool mirrored)
    {
        var cell = Vector2I.One;
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 3, Height = 3, Buildings = [
            new() { Kind = BuildingKind.Crossing, CellX = 1, CellY = 1, Variant = variant, Rotation = rotation, Mirrored = mirrored }] });
        var crossing = world.At(cell)!;
        var beltDirection = -crossing.InputPorts[0].Facing;
        var supply = world.Serialize();
        supply.Buildings.Add(new() { Kind = BuildingKind.Belt, CellX = cell.X - beltDirection.X, CellY = cell.Y - beltDirection.Y,
            Rotation = Array.IndexOf(new[] { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up }, beltDirection),
            BeltMotionVersion = BuildingSaveData.CurrentBeltMotionVersion, BeltOutputs = [new() { Id = ItemManager.CopperOreId }] });
        world = FactoryWorld.Deserialize(supply);
        crossing = world.At(cell)!;
        world.AdvanceTicks(1); // Lane A starts at the shared belt edge. Start lane B by hand at the same tick.
        if (world.PutStock(new(crossing, crossing, StockArea.Input, 1), ItemManager.Instance.Create(ItemManager.IronIngotId), 1) != 1)
            throw new InvalidOperationException("Could not fill crossing lane B.");
        world.AdvanceTicks(8);
        Capture(0, "Intake bend");
        world.AdvanceTicks(2);
        Capture(1, "Lane midpoint");
        world.AdvanceTicks(2);
        Capture(2, "Exit bend");

        void Capture(int column, string caption)
        {
            var position = origin + new Vector2I(column * 196, 0);
            viewport.AddChild(new Label { Position = position, Text = $"Route {variant + 1}: {caption}" });
            position.Y += 30;
            viewport.AddChild(new FactoryBoard { World = FactoryWorld.Deserialize(world.Serialize()), Position = position, Scale = Vector2.One * ScaleFactor });
        }
    }

    private static void CheckHousing(Image frame, Vector2I loaded, Vector2I empty)
    {
        for (int y = 0; y < Cell; y++)
        for (int x = 0; x < Cell; x++)
        {
            var pixel = new Vector2I(x, y);
            if (frame.GetPixelv(loaded + pixel) != frame.GetPixelv(empty + pixel))
                throw new InvalidOperationException($"Cargo visible over building housing at {loaded + pixel}.");
        }
    }

    private static void SampleJunctionIntakes(SubViewport viewport, Vector2I origin)
    {
        var hand = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 1, Height = 1,
            Buildings = [new() { Kind = BuildingKind.Splitter }] });
        var splitter = hand.At(Vector2I.Zero)!;
        if (hand.FeedMachine(splitter, ItemManager.Instance.Create(ItemManager.CopperOreId), 1) != 1)
            throw new InvalidOperationException("Failed to hand-feed the splitter.");
        int half = splitter.Definition.HalfTransferTicks;
        hand.AdvanceTicks(half / 2);
        viewport.AddChild(new FactoryBoard { World = hand, Position = origin, Scale = Vector2.One * ScaleFactor });

        var feed = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 2, Height = 1, Buildings = [
            new() { Kind = BuildingKind.Warehouse, InputSlots = [new() { ItemId = ItemManager.CopperOreId, Count = 1 }],
                OutputFilters = [null, ItemManager.CopperOreId, null, null], OutputSlots = new BufferSlotSaveData?[4] },
            new() { Kind = BuildingKind.Splitter, CellX = 1 }] });
        viewport.AddChild(new FactoryBoard { World = FactoryWorld.Deserialize(feed.Serialize()), Position = origin + new Vector2I(980, 0), Scale = Vector2.One * ScaleFactor });
        feed.AdvanceTicks(1 + half / 2);
        viewport.AddChild(new FactoryBoard { World = feed, Position = origin + new Vector2I(260, 0), Scale = Vector2.One * ScaleFactor });
    }

    private static void SampleFullSplitter(SubViewport viewport, Vector2I origin)
    {
        var ore = new ItemSaveData { Id = ItemManager.CopperOreId };
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 3, Height = 3, Buildings = [
            new() { Kind = BuildingKind.Splitter, CellX = 1, CellY = 1, Rotation = 1, Mirrored = true,
                InputBuffer = [new() { Id = ItemManager.IronIngotId }], SplitterOutputs = [ore, ore, ore] }] });
        viewport.AddChild(new Label { Position = origin - new Vector2I(0, 29), Text = "Rotated/mirrored splitter: all four slots" });
        viewport.AddChild(new FactoryBoard { World = world, Position = origin - new Vector2I(Cell, Cell), Scale = Vector2.One * ScaleFactor });
    }

    private void SamplePreview(SubViewport viewport, Vector2I origin)
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        if (!world.TryPlace(BuildingKind.Belt, new(0, 1), 0)) throw new InvalidOperationException("Preview belt placement failed.");
        var preview = new BlueprintPreview(world, 1);
        if (!preview.TrySetInput(0, ItemManager.CopperOreId)) throw new InvalidOperationException("Preview inlet not connected.");
        preview.AdvanceTicks(1); // ore is in the feeder's world shipment
        if (!preview.TrySetInput(0, ItemManager.IronIngotId)) throw new InvalidOperationException("Preview inlet could not switch stock.");
        preview.AdvanceTicks(15); // both shipments are halfway through their current half-cell
        viewport.AddChild(new Label { Text = "Preview feeder + interior A", Position = origin - new Vector2I(0, 29) });
        var crop = new Control { Position = origin, Size = new(2 * Cell, Cell), ClipContents = true };
        viewport.AddChild(crop);
        crop.AddChild(new FactoryBoard { World = world, Preview = preview, Position = new(Cell / 2, -Cell), Scale = Vector2.One * ScaleFactor });
        _samples.Add((origin, 1.25f, 0.75f));
    }

    private static HashSet<uint> DistinctColors(Image icon, Image other)
    {
        var colors = new HashSet<uint>();
        for (int y = 0; y < icon.GetHeight(); y++)
        for (int x = 0; x < icon.GetWidth(); x++)
            if (icon.GetPixel(x, y) is { A: > 0 } pixel) colors.Add(pixel.ToRgba32());
        for (int y = 0; y < other.GetHeight(); y++)
        for (int x = 0; x < other.GetWidth(); x++)
            colors.Remove(other.GetPixel(x, y).ToRgba32());
        return colors;
    }

    private static void CheckSprite(Image frame, Vector2I origin, Image icon, Image other,
        float expectedX, float? coveringX, string item, int startX = 0)
    {
        var colors = DistinctColors(icon, other);
        var expected = new HashSet<Vector2I>();
        int left = Mathf.RoundToInt(expectedX * FactoryBoard.CellSize - 8) * ScaleFactor;
        int top = Cell / 4;
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            if (!colors.Contains(icon.GetPixel(x, y).ToRgba32())) continue;
            int px = left + x * ScaleFactor, py = top + y * ScaleFactor;
            if (px + ScaleFactor <= startX) continue;
            if (coveringX is float cover)
            {
                int coverLeft = Mathf.RoundToInt(cover * FactoryBoard.CellSize - 8) * ScaleFactor;
                int cx = (px - coverLeft) / ScaleFactor;
                if (px >= coverLeft && cx < 16 && other.GetPixel(cx, y).A > 0) continue;
            }
            expected.Add(new Vector2I(Math.Max(startX, px), py));
        }
        int matches = 0;
        foreach (var position in expected)
            if (colors.Contains(frame.GetPixelv(origin + position).ToRgba32())) matches++;
        if (expected.Count == 0)
        {
            for (int x = startX; x < 2 * Cell; x++)
            for (int y = top; y < 3 * Cell / 4; y++)
                if (colors.Contains(frame.GetPixel(origin.X + x, origin.Y + y).ToRgba32()))
                    throw new InvalidOperationException($"Frame at {origin}: {item} was visible before clearing the machine.");
        }
        else if (matches * 4 < expected.Count * 3)
            throw new InvalidOperationException($"Frame at {origin}: expected {item} at {expectedX} cells; matched {matches}/{expected.Count} cargo pixels.");
    }
}
