#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Godot;

public partial class BeltMotionFrames : Node
{
    private readonly List<(Vector2I Origin, float Wood, float Plank)> _samples = new();
    private readonly List<(Vector2I Origin, float Wood)> _dockSamples = new();
    private const int ScaleFactor = 2, Cell = FactoryBoard.CellSize * ScaleFactor;
    // The machinery layer covers the source cell. Its 3-atlas-pixel socket lip extends onto the belt.
    private const int SocketEndX = Cell + (3 * Cell + 31) / 32;

    public override async void _Ready()
    {
        try
        {
            // Fixed viewport: window size, DPI scaling and editor embedding cannot change the samples.
            var viewport = new SubViewport { Size = new(1340, 1400), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(viewport);
            AddChild(new TextureRect { Texture = viewport.GetTexture(), Size = viewport.Size });
            for (int tier = 0; tier < 3; tier++)
            {
                var world = StockedBelt(tier, tier, ItemManager.WoodId, ItemManager.PlankId);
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
                var world = StockedBelt(0, 0, ItemManager.PlankId, null);
                ExtendBelt(world, 0);
                world.AdvanceTicks(1 + world.At(Vector2I.Zero)!.Definition.HalfTransferTicks / 2);
                var saved = world.Serialize();
                saved.Buildings[0].BeltInputs[port] = new() { Id = ItemManager.WoodId };
                Sample(viewport, FactoryWorld.Deserialize(saved), port, 3, $"Input {port} + moving A", 0, 0.5f, 0.75f);
            }
            var previewOrigin = new Vector2I(812, 556);
            SamplePreview(viewport, previewOrigin);
            for (int tier = 0; tier < 3; tier++)
                SampleMachineExit(viewport, tier + 1, tier, 3, 0.75);
            SampleMachineExit(viewport, 0, 0, 0);
            SampleMachineExit(viewport, 4, 2, 4);
            SampleBlockedMachineExit(viewport);

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var frame = viewport.GetTexture().GetImage();
            string directory = ProjectSettings.GlobalizePath("res://.godot/belt-animation-audit");
            Directory.CreateDirectory(directory);
            var result = frame.SavePng(Path.Combine(directory, "synchronized-motion.png"));
            if (result != Error.Ok) throw new InvalidOperationException(result.ToString());
            using var wood = FactoryBoard.GetItemTexture(ItemManager.WoodId).GetImage();
            using var plank = FactoryBoard.GetItemTexture(ItemManager.PlankId).GetImage();
            foreach (var (origin, woodX, plankX) in _samples)
            {
                bool preview = origin == previewOrigin;
                CheckSprite(frame, origin, wood, woodX, preview ? null : plankX, "wood");
                CheckSprite(frame, origin, plank, plankX, preview ? woodX : null, "plank");
            }
            uint fill = wood.GetPixel(8, 8).ToRgba32();
            int previousEdge = -1;
            for (int column = 0; column < 5; column++)
            {
                var origin = MachineExitOrigin(column);
                int edge = -1;
                for (int x = SocketEndX; x < 2 * Cell; x++)
                    if (frame.GetPixel(origin.X + x, origin.Y + Cell / 2).ToRgba32() == fill) edge = x;
                // Hidden on departure; at +3.75 ticks faster belts expose more cargo; at +4 Lv3 reaches A.
                if (column == 0 ? edge != -1 : column > 1 && edge <= previousEdge)
                    throw new InvalidOperationException($"Machine exit frame {column}: wood edge {edge}, previous {previousEdge}");
                previousEdge = edge;
            }
            CheckSprite(frame, MachineExitOrigin(4), wood, 1.5f, null, "arrived wood", startX: SocketEndX);
            foreach (var (origin, woodX) in _dockSamples)
                CheckSprite(frame, origin, wood, woodX, null, "docked wood", startX: SocketEndX);
            GD.Print($"{_samples.Count} conveyor frames, 5 machine exit frames and {_dockSamples.Count} blocked exit frames passed.");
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
        double fraction, float wood, float plank, bool pause = false)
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
        _samples.Add((origin, wood, plank));
    }

    private static Vector2I MachineExitOrigin(int column) => new(32 + column * 260, 726);

    private static void SampleMachineExit(SubViewport viewport, int column, int tier, int elapsed, double fraction = 0)
    {
        var world = new FactoryWorld(2, 1, freeBuild: true);
        if (!world.TryPlace(BuildingKind.Source, Vector2I.Zero, 0) ||
            !world.TryPlace(BuildingKind.Belt, Vector2I.Right, 0, variant: tier))
            throw new InvalidOperationException("Could not connect the resource box to its belt.");
        world.AdvanceTicks(world.At(Vector2I.Zero)!.Definition.Recipes[0].DurationTicks + elapsed);
        var origin = MachineExitOrigin(column);
        viewport.AddChild(new Label { Text = $"Lv{tier + 1}: machine exit +{elapsed + fraction} ticks", Position = origin - new Vector2I(0, 29) });
        var board = new FactoryBoard { World = world, Position = origin, Scale = Vector2.One * ScaleFactor };
        viewport.AddChild(board);
        board.UpdateItemAnimation(fraction);
    }

    private void SampleBlockedMachineExit(SubViewport viewport)
    {
        // Only one wood can leave the source. The differently colored A and B make any
        // second visible wood sprite distinguishable from the receiver's own cargo.
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData
        {
            Width = 3, Height = 1, Buildings = [
                new() { Kind = BuildingKind.Source, RemainingStock = 1 },
                new() { Kind = BuildingKind.Belt, CellX = 1, BeltMotionVersion = BuildingSaveData.CurrentBeltMotionVersion,
                    BeltInputs = [new() { Id = ItemManager.PlankId }], BeltOutputs = [new() { Id = ItemManager.PlankId }] }],
        });
        int half = world.At(Vector2I.Right)!.Definition.HalfTransferTicks;
        void Capture(string caption, float woodX, double fraction = 0)
        {
            int index = _dockSamples.Count;
            var origin = new Vector2I(32 + index % 3 * 420, 896 + index / 3 * 170);
            viewport.AddChild(new Label { Text = caption, Position = origin - new Vector2I(0, 29) });
            var board = new FactoryBoard { World = FactoryWorld.Deserialize(world.Serialize()), Position = origin, Scale = Vector2.One * ScaleFactor };
            viewport.AddChild(board);
            board.UpdateItemAnimation(fraction);
            _dockSamples.Add((origin, woodX));
        }
        void Unblock()
        {
            if (!world.TryPlace(BuildingKind.Belt, new(2, 0), 0)) throw new InvalidOperationException("Could not unblock the loaded belt.");
            world.AdvanceTicks(1);
        }

        world.AdvanceTicks(world.At(Vector2I.Zero)!.Definition.Recipes[0].DurationTicks);
        Capture("Dock starts behind source", 0.5f);
        int approachTicks = half / 2 - 2;
        world.AdvanceTicks(approachTicks);
        Capture("Dock emerging", 0.5f + (approachTicks + 0.75f) / half, 0.75);
        var approaching = world.Serialize();
        world.AdvanceTicks(half / 2 - approachTicks);
        Capture("Dock at boundary", 1);
        world.AdvanceTicks(half);
        Capture("Dock still blocked", 1, 0.75);
        Unblock();
        Capture("Dispatch from boundary", 1);
        world.AdvanceTicks(half / 2);
        Capture("Dock shipment at half speed", 1 + 0.5f * (half / 2 + 0.75f) / half, 0.75);
        world.AdvanceTicks(half - half / 2);
        Capture("Shipment arrives at belt A", 1.5f);

        world = FactoryWorld.Deserialize(approaching);
        Unblock();
        float departure = 0.5f + (approachTicks + 1f) / half;
        Capture("Early release without a jump", departure);
        world.AdvanceTicks(half);
        Capture("Early shipment arrives on time", 1.5f);
    }

    private void SamplePreview(SubViewport viewport, Vector2I origin)
    {
        var world = new FactoryWorld(3, 3, freeBuild: true);
        if (!world.TryPlace(BuildingKind.Belt, new(0, 1), 0)) throw new InvalidOperationException("Preview belt placement failed.");
        var preview = new BlueprintPreview(world, 1);
        if (!preview.TrySetInput(0, ItemManager.WoodId)) throw new InvalidOperationException("Preview inlet not connected.");
        preview.AdvanceTicks(1); // wood is in the feeder's world shipment
        if (!preview.TrySetInput(0, ItemManager.PlankId)) throw new InvalidOperationException("Preview inlet could not switch stock.");
        preview.AdvanceTicks(30); // both shipments are halfway through their current half-cell
        viewport.AddChild(new Label { Text = "Preview feeder + interior A", Position = origin - new Vector2I(0, 29) });
        var crop = new Control { Position = origin, Size = new(2 * Cell, Cell), ClipContents = true };
        viewport.AddChild(crop);
        crop.AddChild(new FactoryBoard { World = world, Preview = preview, Position = new(Cell / 2, -Cell), Scale = Vector2.One * ScaleFactor });
        _samples.Add((origin, 1.25f, 0.75f));
    }

    private static void CheckSprite(Image frame, Vector2I origin, Image icon, float expectedX, float? coveringX, string item, int startX = 0)
    {
        var fill = icon.GetPixel(8, 8).ToRgba32();
        var outline = icon.GetPixel(2, 8).ToRgba32();
        float center = expectedX * Cell;
        const float radius = Cell / 4f;
        // Eight of the twelve visible source pixels are fill on the center row.
        float fillRadius = radius * 8f / 12f;
        float leftEdge = center - fillRadius, rightEdge = center + fillRadius;
        if (coveringX is float other)
        {
            float coveringCenter = other * Cell;
            if (coveringCenter > center) rightEdge = Math.Min(rightEdge, coveringCenter - radius);
            else leftEdge = Math.Max(leftEdge, coveringCenter + radius);
        }
        // In machine-exit frames the socket hides part of the item even after it clears the source cell.
        leftEdge = Math.Max(startX, leftEdge);

        int first = -1, last = -1, count = 0;
        for (int x = startX; x < 2 * Cell; x++)
        {
            if (frame.GetPixel(origin.X + x, origin.Y + Cell / 2).ToRgba32() != fill) continue;
            if (first < 0) first = x;
            last = x;
            count++;
        }
        if (rightEdge <= startX && count == 0) return; // Entire expected sprite is behind the machine.
        if (count == 0 || last - first + 1 != count || Math.Abs(first - leftEdge) > 1 || Math.Abs(last + 1 - rightEdge) > 1)
            throw new InvalidOperationException($"Frame at {origin}: expected one {item} at {expectedX} cells; found {count} fill pixels at {first}..{last}.");

        int column = origin.X + (first + last) / 2;
        int top = origin.Y + Cell / 4, bottom = origin.Y + Cell * 3 / 4;
        if (frame.GetPixel(column, top).ToRgba32() != outline || frame.GetPixel(column, bottom - 1).ToRgba32() != outline ||
            frame.GetPixel(column, top - 1).ToRgba32() == outline || frame.GetPixel(column, bottom).ToRgba32() == outline)
            throw new InvalidOperationException($"Frame at {origin}: {item} silhouette must be exactly half a tile tall.");
    }
}
