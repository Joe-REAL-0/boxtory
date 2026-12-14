#nullable enable
using System;
using Godot;

// Equal side gutters keep the item aligned to the machine axis even when its switch is hidden.
internal sealed partial class PortDiagram : GridContainer
{
	private readonly Control[] _ports = new Control[4];
	private readonly MachineThumbControl _sprite = null!;

	// The selector receives the world-facing outlet index, or -1 on an input-only side.
	internal PortDiagram(PlacedBuilding building, Func<Vector2I, int, Control> createPort)
	{
		Name = building.Kind + "Ports";
		Columns = 3;
		SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
		AddThemeConstantOverride("h_separation", 2);
		AddThemeConstantOverride("v_separation", 6);
		MouseFilter = MouseFilterEnum.Ignore;
		SortChildren += QueueRedraw;
		int arm = 0;
		for (int y = -1; y <= 1; y++)
		for (int x = -1; x <= 1; x++)
		{
			if (x == 0 && y == 0)
			{
				var sprite = new MachineThumbControl { Name = building.Kind + "Sprite", CustomMinimumSize = new Vector2(56, 56),
					SizeFlagsHorizontal = SizeFlags.ShrinkCenter, SizeFlagsVertical = SizeFlags.ShrinkCenter };
				sprite.Configure(building.Kind, building.Rotation, building.Definition.Variant, building.Mirrored);
				_sprite = sprite;
				AddChild(sprite);
			}
			else if (x != 0 && y != 0) AddChild(new Control { MouseFilter = MouseFilterEnum.Ignore });
			else
			{
				var facing = new Vector2I(x, y);
				int port = 0;
				while (port < building.OutputPorts.Count && building.OutputPorts[port].Facing != facing) port++;
				var control = _ports[arm++] = createPort(facing, port < building.OutputPorts.Count ? port : -1);
				AddChild(control);
			}
		}
	}

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		var center = _sprite.Position + _sprite.Size * 0.5f;
		foreach (var port in _ports)
		{
			var endpoint = (port.Position + port.Size * 0.5f).Round();
			if (Mathf.Abs(endpoint.X - center.X) < Mathf.Abs(endpoint.Y - center.Y)) endpoint.X = center.X;
			else endpoint.Y = center.Y;
			DrawLine(center.Round(), endpoint, style.BorderStruct, 2f);
		}
	}
}
