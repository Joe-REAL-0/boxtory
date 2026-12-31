#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public partial class MosaicFrames : Node
{
	public override async void _Ready()
	{
		try
		{
			var viewport = new SubViewport { Size = new(512, 256), TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
			AddChild(viewport);
			AddChild(new TextureRect { Texture = viewport.GetTexture(), Size = viewport.Size });
			var editor = BlueprintMosaicEditor.Create();
			viewport.AddChild(editor);
			var mosaic = new BlueprintMosaic("red", "blue", "green", "yellow");
			editor.Mosaic = mosaic;
			var previews = new Control { TextureFilter = CanvasItem.TextureFilterEnum.Nearest };
			viewport.AddChild(previews);
			var machines = new List<MosaicArt.Tile>();
			foreach (var tile in MosaicArt.Tiles.Values)
				if (tile.Machine != null) machines.Add(tile);
			previews.Draw += () =>
			{
				MosaicArt.Draw(previews, new Rect2(70, 0, 32, 32), mosaic);
				MosaicArt.Draw(previews, new Rect2(110, 0, 32, 32), new BlueprintMosaic("red", null, null, null));
				MosaicArt.Draw(previews, new Rect2(150, 0, 32, 32), new BlueprintMosaic("red", "blue", null, null));
				MosaicArt.Draw(previews, new Rect2(190, 0, 32, 32), new BlueprintMosaic("red", "blue", "green", null));
				for (int i = 0; i < machines.Count; i++) machines[i].Draw(previews, MachineRect(i));
			};
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
			using var frame = viewport.GetTexture().GetImage();
			CheckMosaic(frame, Vector2I.Zero, 60);
			CheckMosaic(frame, new(70, 0), 32);
			CheckPixel(frame, 110 + 4, 4, 0xef555cffu);
			CheckPixel(frame, 110 + 27, 27, 0xef555cffu);
			CheckPixel(frame, 150 + 8, 8, 0xef555cffu);
			CheckPixel(frame, 150 + 24, 24, 0x5a93faffu);
			CheckPixel(frame, 190 + 16, 8, 0xef555cffu);
			CheckPixel(frame, 190 + 8, 24, 0x5a93faffu);
			CheckPixel(frame, 190 + 24, 24, 0x60cc72ffu);
			for (int i = 0; i < machines.Count; i++)
			{
				using var icon = frame.GetRegion((Rect2I)MachineRect(i));
				if (!icon.GetUsedRect().HasArea()) throw new InvalidOperationException($"Invisible machine: {machines[i].Name}");
			}
			GD.Print($"Mosaic frames passed: editor and preview seamless at every pixel; rendered {machines.Count} machine variants.");
			GetTree().Quit();
		}
		catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
	}

	private static Rect2 MachineRect(int i) => new(i % 10 * 42, 76 + i / 10 * 42, 32, 32);

	private static void CheckPixel(Image image, int x, int y, uint expected)
	{
		uint actual = image.GetPixel(x, y).ToRgba32();
		if (actual != expected) throw new InvalidOperationException($"Mosaic pixel ({x},{y}): {actual:x8}, expected {expected:x8}");
	}

	private static void CheckMosaic(Image image, Vector2I origin, int size)
	{
		int half = size / 2;
		for (int y = 0; y < size; y++)
			for (int x = 0; x < size; x++)
			{
				uint expected = y < half ? (x < half ? 0xef555cffu : 0x5a93faffu) : (x < half ? 0x60cc72ffu : 0xf7d24fffu);
				uint actual = image.GetPixel(origin.X + x, origin.Y + y).ToRgba32();
				if (actual != expected) throw new InvalidOperationException($"Mosaic {size} at ({x},{y}): {actual:x8}, expected {expected:x8}");
			}
	}
}
