#nullable enable
using System.Collections.Generic;
using Godot;

public partial class FactoryBoard
{
	private static Color BaseMetal => StyleManager.Instance.BorderStruct;
	private static Color BaseOutline => StyleManager.Instance.BgCanvas;
	private readonly Dictionary<Vector2I, bool> _portOccupants = new();
	private readonly Dictionary<BuildingPort, PortVisual> _portVisuals = new();
	private readonly record struct PortVisual(int Order, bool Input, bool Output);

	private static void DrawMetalBase(CanvasItem canvas, Rect2 footprint)
	{
		// One continuous backing plate, without seams between cells of a multi-cell device.
		canvas.DrawRect(footprint, BaseOutline);
		canvas.DrawRect(footprint.Grow(-1), BaseMetal);
	}

	private void PreparePortVisuals()
	{
		_portOccupants.Clear();
		_portVisuals.Clear();
		if (_world == null) return;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			AddPortBuilding(building, i);
		}
	}

	private void AddPortBuilding(PlacedBuilding building, int order)
	{
		var cell = building.Cell;
		var size = building.Size;
		var definition = building.Definition;
		for (int y = 0; y < size.Y; y++)
			for (int x = 0; x < size.X; x++) _portOccupants[cell + new Vector2I(x, y)] = definition.IsTransport;
		// Logistics remains a continuous track; only production-side sockets cover it.
		if (definition.IsTransport) return;
		for (int side = 0; side < 2; side++)
		{
			bool input = side == 0;
			var ports = input ? building.InputPorts : building.OutputPorts;
			for (int i = 0; i < ports.Count; i++)
			{
				if (definition.IsBox && !(input ? building.IsInputPortActive(i) : building.IsOutputPortActive(i))) continue;
				var port = ports[i];
				bool alsoInput = !input && _portVisuals.TryGetValue(port, out var existing) && existing.Input;
				_portVisuals[port] = new(order, input || alsoInput, !input);
			}
		}
	}

	private void DrawBuildingPorts()
	{
		PreparePortVisuals();
		DrawPortVisuals(_ports!);
	}

	private static void DrawPreviewPorts(CanvasItem canvas, BuildingDefinition definition, Vector2I cell, int rotation,
		bool mirrored, BoxBlueprint? blueprint = null)
	{
		if (definition.IsTransport) return;
		DrawPorts(input: true, definition.InputPorts);
		DrawPorts(input: false, definition.OutputPorts);

		void DrawPorts(bool input, IReadOnlyList<BuildingPort> ports)
		{
			var compiled = blueprint?.Compiled;
			var active = input ? compiled?.ActiveInputPorts : compiled?.ActiveOutputPorts;
			var opposite = input ? definition.OutputPorts : definition.InputPorts;
			var oppositeActive = input ? compiled?.ActiveOutputPorts : compiled?.ActiveInputPorts;
			var style = StyleManager.Instance;
			for (int i = 0; i < ports.Count; i++)
			{
				if (definition.IsBox && active?.Contains(i) != true) continue;
				var port = ports[i];
				bool bidirectional = false;
				for (int j = 0; j < opposite.Count; j++)
				{
					if (opposite[j] != port || definition.IsBox && oppositeActive?.Contains(j) != true) continue;
					bidirectional = true;
					break;
				}
				port = definition.Kind == BuildingKind.Warehouse ? new BuildingPort(cell, port.Facing) :
					port.InWorld(cell, definition.Size, rotation, mirrored);
				DrawPreviewArrow(canvas, port, input, bidirectional, input ? style.SignalAmber : style.SignalCyan);
			}
		}
	}

	private static void DrawPreviewArrow(CanvasItem canvas, BuildingPort port, bool input, bool bidirectional, Color color)
	{
		var center = PortEdgeCenter(port);
		float angle = ((Vector2)port.Facing).Angle();
		canvas.DrawSetTransform(center, angle);
		int y = bidirectional ? (input ? -5 : 5) : 0;
		canvas.DrawRect(new Rect2(2, y - 4, 15, 8), StyleManager.Instance.OutlineHard);
		// Three stepped chevrons. The local X axis points away from the building.
		for (int x = 4; x <= 12; x += 4)
		{
			int tail = input ? x + 2 : x;
			int tip = input ? x : x + 2;
			canvas.DrawRect(new Rect2(tail, y - 3, 1, 2), color);
			canvas.DrawRect(new Rect2(x + 1, y - 2, 1, 4), color);
			canvas.DrawRect(new Rect2(tip, y - 1, 1, 2), color);
			canvas.DrawRect(new Rect2(tail, y + 1, 1, 2), color);
		}
		canvas.DrawSetTransform(Vector2.Zero);
	}


	private static Vector2 PortEdgeCenter(BuildingPort port) =>
		((Vector2)port.Cell + Vector2.One * 0.5f + (Vector2)port.Facing * 0.5f) * CellSize;

	private void DrawPortVisuals(CanvasItem canvas)
	{
		foreach (var (port, visual) in _portVisuals)
		{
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
		var center = PortEdgeCenter(port);
		// Horizontal: orange left / cyan right. Vertical: the same bar turned clockwise.
		canvas.DrawSetTransform(center, port.Facing.X == 0 ? 0 : Mathf.Pi / 2, Vector2.One);
		canvas.DrawRect(new Rect2(-7, -3, 14, 6), BaseOutline);
		canvas.DrawRect(new Rect2(-8, -2, 16, 4), BaseOutline);
		canvas.DrawRect(new Rect2(-7, -2, 14, 4), BaseMetal);
		bool split = joined || input && output;
		canvas.DrawRect(new Rect2(-4, -1, split ? 4 : 8, 2), input || split ? StyleManager.Instance.SignalAmber : StyleManager.Instance.SignalCyan);
		if (split) canvas.DrawRect(new Rect2(0, -1, 4, 2), StyleManager.Instance.SignalCyan);
		canvas.DrawSetTransform(Vector2.Zero, 0, Vector2.One);
	}
}
