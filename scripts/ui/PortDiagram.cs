#nullable enable
using System;
using Godot;

// Equal side gutters keep the item aligned to the machine axis even when its switch is hidden.
internal sealed partial class PortDiagram : GridContainer
{
	// The selector receives the world-facing outlet index, or -1 on an input-only side.
	internal PortDiagram(PlacedBuilding building, Func<Vector2I, int, Control> createPort)
	{
		Name = building.Kind + "Ports";
		Columns = 3;
		SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
		AddThemeConstantOverride("h_separation", 2);
		AddThemeConstantOverride("v_separation", 6);
		for (int y = -1; y <= 1; y++)
		for (int x = -1; x <= 1; x++)
		{
			if (x == 0 && y == 0)
			{
				var sprite = new MachineThumbControl { Name = building.Kind + "Sprite", CustomMinimumSize = new Vector2(56, 56),
					SizeFlagsHorizontal = SizeFlags.ShrinkCenter, SizeFlagsVertical = SizeFlags.ShrinkCenter };
				sprite.Configure(building.Kind, building.Rotation, building.Definition.Variant, building.Mirrored);
				AddChild(sprite);
			}
			else if (x != 0 && y != 0) AddChild(new Control { MouseFilter = MouseFilterEnum.Ignore });
			else
			{
				var facing = new Vector2I(x, y);
				int port = 0;
				while (port < building.OutputPorts.Count && building.OutputPorts[port].Facing != facing) port++;
				AddChild(createPort(facing, port < building.OutputPorts.Count ? port : -1));
			}
		}
	}
}
