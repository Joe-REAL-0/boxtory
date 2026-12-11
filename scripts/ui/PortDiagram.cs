#nullable enable
using System;
using Godot;

// Equal side gutters keep the item aligned to the machine axis even when its switch is hidden.
internal sealed partial class PortDiagram : GridContainer
{
	internal PortDiagram(PlacedBuilding building, Func<Vector2I, Control> createPort)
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
			else AddChild(createPort(new(x, y)));
		}
	}

}
