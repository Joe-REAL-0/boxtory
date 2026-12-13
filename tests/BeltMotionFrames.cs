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
            // Fixed viewport: window size, DPI scaling and editor embedding cannot change the samples.
            var viewport = new SubViewport { Size = new(1340, 1590), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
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
            for (int tier = 0; tier < 3; tier++)
                SampleMachineExit(viewport, tier + 1, tier, 1, 0.75);
            SampleMachineExit(viewport, 0, 0, 0);
            SampleMachineExit(viewport, 4, 2, 2);
            SampleBlockedMachineExit(viewport);
            var junctionRow = new Vector2I(32, 1440);
            SampleJunctions(viewport, junctionRow);
            SampleFullSplitter(viewport, junctionRow + new Vector2I(780, 0));

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var frame = viewport.GetTexture().GetImage();
            string directory = ProjectSettings.GlobalizePath("res://.godot/belt-animation-audit");
            Directory.CreateDirectory(directory);
            var result = frame.SavePng(Path.Combine(directory, "synchronized-motion.png"));
            if (result != Error.Ok) throw new InvalidOperationException(result.ToString());
            using var ore = FactoryBoard.GetItemTexture(ItemManager.CopperOreId).GetImage();
            using var ingot = FactoryBoard.GetItemTexture(ItemManager.IronIngotId).GetImage();
            foreach (var (origin, oreX, ingotX) in _samples)
            {
                bool preview = origin == previewOrigin;
                CheckSprite(frame, origin, ore, oreX, preview ? null : ingotX, "ore");
                CheckSprite(frame, origin, ingot, ingotX, preview ? oreX : null, "ingot");
            }
            uint tip = ore.GetPixel(13, 8).ToRgba32();
            int previousEdge = -1;
            for (int column = 0; column < 5; column++)
            {
                var origin = MachineExitOrigin(column);
                int edge = -1;
                for (int x = Cell; x < 2 * Cell; x++)
                    if (frame.GetPixel(origin.X + x, origin.Y + Cell / 2).ToRgba32() == tip) edge = x;
                // Hidden on departure; at +1.75 ticks faster belts expose more cargo; at +2 Lv3 reaches A.
                if (column == 0 ? edge != -1 : column > 1 && edge <= previousEdge)
                    throw new InvalidOperationException($"Machine exit frame {column}: ore edge {edge}, previous {previousEdge}");
                previousEdge = edge;
            }
            CheckSprite(frame, MachineExitOrigin(4), ore, 1.5f, null, "arrived ore", startX: SocketEndX);
            foreach (var (origin, oreX) in _dockSamples)
                CheckSprite(frame, origin, ore, oreX, null, "docked ore", startX: SocketEndX, sampleX: oreX <= 1 ? 13 : 8);
            CheckSprite(frame, junctionRow, ore, 0.75f, null, "splitter internal motion");
            CheckSprite(frame, junctionRow + new Vector2I(260, 0), ore, 1.25f, null, "splitter shipment");
            // The same cargo and motion are under the crossing tracks, not on top of their centerline.
            var crossing = junctionRow + new Vector2I(520, 0);
            int cargoX = crossing.X + 3 * Cell / 4, cargoY = crossing.Y + Cell / 2;
            if (frame.GetPixel(cargoX, cargoY) != frame.GetPixel(crossing.X + Cell / 4, cargoY) ||
                frame.GetPixel(cargoX, cargoY - Cell / 8) != frame.GetPixel(junctionRow.X + 3 * Cell / 4, cargoY - Cell / 8))
                throw new InvalidOperationException("Crossing track did not mask the moving ore at the centerline, or hid the entire item.");
            var fullCenter = junctionRow + new Vector2I(780, 0) + new Vector2I(Cell / 2, Cell / 2);
            CheckItemAt(frame, ingot, fullCenter, "splitter center");
            CheckItemAt(frame, ore, fullCenter + new Vector2I(0, -Cell / 2), "rotated and mirrored front outlet");
            CheckItemAt(frame, ore, fullCenter + new Vector2I(-Cell / 2, 0), "rotated and mirrored side outlet");
            CheckItemAt(frame, ore, fullCenter + new Vector2I(Cell / 2, 0), "rotated and mirrored opposite outlet");
            GD.Print($"{_samples.Count} conveyor frames, 5 machine exit frames, {_dockSamples.Count} blocked exit frames and 4 junction frames passed.");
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

    private static void SampleFullSplitter(SubViewport viewport, Vector2I origin)
    {
        var ore = new ItemSaveData { Id = ItemManager.CopperOreId };
        var world = FactoryWorld.Deserialize(new FactoryWorldSaveData { Width = 3, Height = 3, Buildings = [
            new() { Kind = BuildingKind.Splitter, CellX = 1, CellY = 1, Rotation = 1, Mirrored = true,
                InputBuffer = [new() { Id = ItemManager.IronIngotId }], SplitterOutputs = [ore, ore, ore] }] });
        viewport.AddChild(new Label { Position = origin - new Vector2I(0, 29), Text = "Rotated/mirrored splitter: all four slots" });
        viewport.AddChild(new FactoryBoard { World = world, Position = origin - new Vector2I(Cell, Cell), Scale = Vector2.One * ScaleFactor });
    }

    private static void CheckItemAt(Image frame, Image icon, Vector2I center, string slot)
    {
        var bounds = icon.GetUsedRect();
        var middle = bounds.Position + bounds.Size / 2;
        var expected = icon.GetPixel(middle.X, middle.Y).ToRgba32();
        if (frame.GetPixel(center.X, center.Y).ToRgba32() != expected)
            throw new InvalidOperationException($"Expected {slot} to show its item at {center}.");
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

    private static void CheckSprite(Image frame, Vector2I origin, Image icon, float expectedX, float? coveringX, string item, int startX = 0, int sampleX = 8)
    {
        var bounds = icon.GetUsedRect();
        var fill = icon.GetPixel(sampleX, 8).ToRgba32();
        float center = expectedX * Cell;
        float scale = Cell * 0.5f / Math.Max(bounds.Size.X, bounds.Size.Y);
        int sourceY = bounds.Position.Y + bounds.Size.Y / 2;
        int left = bounds.Position.X, right = bounds.End.X;
        while (left < right && icon.GetPixel(left, sourceY).ToRgba32() != fill) left++;
        while (right > left && icon.GetPixel(right - 1, sourceY).ToRgba32() != fill) right--;
        float pivot = bounds.Position.X + bounds.Size.X * 0.5f;
        float leftEdge = center + (left - pivot) * scale, rightEdge = center + (right - pivot) * scale;
        if (coveringX is float other)
        {
            float radius = Cell / 4f;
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
        int clipTolerance = sampleX == 8 ? 1 : 6;
        if (count == 0 || last - first + 1 != count || Math.Abs(first - leftEdge) > clipTolerance || Math.Abs(last + 1 - rightEdge) > 1)
            throw new InvalidOperationException($"Frame at {origin}: expected one {item} at {expectedX} cells; found {count} fill pixels at {first}..{last}.");

        if (last - first + 1 > Cell / 2)
            throw new InvalidOperationException($"Frame at {origin}: {item} is wider than half a tile.");
    }
}
