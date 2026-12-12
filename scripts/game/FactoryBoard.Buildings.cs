#nullable enable
using System.Collections.Generic;
using Godot;

public partial class FactoryBoard
{
	private static Image? _beltPixels;
	private static Image BeltPixels => _beltPixels ??= (_beltAtlas ??= LoadBeltAtlas()).GetImage();
	private static Color BaseMetal => BeltPixels.GetPixel(2, 48);
	private static Color BaseOutline => BeltPixels.GetPixel(0, 48);
	private static Texture2D? _metalBase;
	private readonly Dictionary<Vector2I, bool> _portOccupants = new();
	private readonly Dictionary<BuildingPort, PortVisual> _portVisuals = new();
	private readonly record struct PortVisual(int Order, bool Input, bool Output, bool Preview);

	private static Texture2D CreateMetalBase()
	{
		// Use only the conveyor's dark outline and muted metal colors; omit its yellow and white details.
		using var image = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
		image.Fill(BaseMetal);
		for (int y = 0; y < 32; y++)
			for (int x = 0; x < 32; x++)
				if (System.Math.Min(System.Math.Min(x, 31 - x), System.Math.Min(y, 31 - y)) == 0)
					image.SetPixel(x, y, BaseOutline);
		return ImageTexture.CreateFromImage(image);
	}

	private static void DrawMetalBase(CanvasItem canvas, Vector2 center, Vector2I size, int rotation, bool mirrored, float scale)
	{
		canvas.DrawSetTransform(center, (rotation & 3) * Mathf.Pi / 2, new Vector2(mirrored ? -scale : scale, scale));
		var origin = (Vector2)size * -16;
		for (int y = 0; y < size.Y; y++)
			for (int x = 0; x < size.X; x++)
				canvas.DrawTextureRect(_metalBase ??= CreateMetalBase(), new Rect2(origin + new Vector2(x, y) * 32, new Vector2(32, 32)), false);
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}

	private void PreparePortVisuals()
	{
		_portOccupants.Clear();
		_portVisuals.Clear();
		if (_world == null) return;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			AddPortBuilding(building.Definition, building.Cell, building.Rotation, building.Mirrored, i, false, building);
		}
		if (DeleteMode || SelectionBox != null || _hover == Outside) return;
		if (PlacementGroup is { Count: > 0 } group)
		{
			if (!_world.CanEditPlace(group, _hover)) return;
			for (int i = 0; i < group.Count; i++)
			{
				var layout = group[i];
                AddPortBuilding(MachineManager.Instance.Create(layout.Kind, layout.Variant), _hover + new Vector2I(layout.X, layout.Y),
					layout.Rotation, layout.Mirrored, _world.Buildings.Count + i, true, blueprint: layout.StampBlueprint);
			}
		}
		else if (_selected is { } kind && _world.CanPlace(kind, _hover, _rotation, _variant))
            AddPortBuilding(MachineManager.Instance.Create(kind, _variant), _hover, _rotation, _mirrored, _world.Buildings.Count, true);
	}

	private void AddPortBuilding(BuildingDefinition definition, Vector2I cell, int rotation, bool mirrored,
		int order, bool preview, PlacedBuilding? placed = null, BoxBlueprint? blueprint = null)
	{
		var size = definition.RotatedSize(rotation);
		for (int y = 0; y < size.Y; y++)
			for (int x = 0; x < size.X; x++) _portOccupants[cell + new Vector2I(x, y)] = definition.IsTransport;
		// Logistics remains a continuous track; only production-side sockets cover it.
		if (definition.IsTransport) return;
		for (int side = 0; side < 2; side++)
		{
			bool input = side == 0;
			var ports = input ? definition.InputPorts : definition.OutputPorts;
			for (int i = 0; i < ports.Count; i++)
			{
				if (definition.IsBox)
				{
					bool active = placed != null ? (input ? placed.IsInputPortActive(i) : placed.IsOutputPortActive(i)) :
						(input ? blueprint?.Compiled.ActiveInputPorts.Contains(i) : blueprint?.Compiled.ActiveOutputPorts.Contains(i)) == true;
					if (!active) continue;
				}
				var port = definition.Kind == BuildingKind.Warehouse ? new BuildingPort(cell, ports[i].Facing) :
					ports[i].InWorld(cell, definition.Size, rotation, mirrored);
				bool alsoInput = !input && _portVisuals.TryGetValue(port, out var existing) && existing.Input;
				_portVisuals[port] = new(order, input || alsoInput, !input, preview);
			}
		}
	}

	private void DrawBuildingPorts()
	{
		PreparePortVisuals();
		DrawPortVisuals(_ports!, false);
	}

	private void DrawPreviewPorts(CanvasItem canvas)
	{
		PreparePortVisuals();
		DrawPortVisuals(canvas, true);
	}

	private void DrawPortVisuals(CanvasItem canvas, bool preview)
	{
		foreach (var (port, visual) in _portVisuals)
		{
			if (visual.Preview != preview) continue;
			bool joined = false;
			if (_portOccupants.TryGetValue(port.Cell + port.Facing, out bool transport) && !transport)
			{
				if (!_portVisuals.TryGetValue(port.Opposite, out var opposite) ||
					!(visual.Input && opposite.Output || visual.Output && opposite.Input)) continue;
				if (visual.Order < opposite.Order) continue;
				joined = true;
			}
			DrawSocket(canvas, port, visual.Input, visual.Output, joined);
		}
	}

	private static void DrawSocket(CanvasItem canvas, BuildingPort port, bool input, bool output, bool joined)
	{
		float scale = CellSize / 32f;
		var center = ((Vector2)port.Cell + Vector2.One * 0.5f + (Vector2)port.Facing * 0.5f) * CellSize;
		// Horizontal: orange left / cyan right. Vertical: the same bar turned clockwise.
		canvas.DrawSetTransform(center, port.Facing.X == 0 ? 0 : Mathf.Pi / 2, Vector2.One * scale);
		canvas.DrawRect(new Rect2(-7, -3, 14, 6), BaseOutline);
		canvas.DrawRect(new Rect2(-8, -2, 16, 4), BaseOutline);
		canvas.DrawRect(new Rect2(-7, -2, 14, 4), BaseMetal);
		bool split = joined || input && output;
		canvas.DrawRect(new Rect2(-4, -1, split ? 4 : 8, 2), input || split ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
		if (split) canvas.DrawRect(new Rect2(0, -1, 4, 2), StyleManager.Instance.SignalCyan);
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}
}
