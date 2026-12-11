using System;
using Godot;

internal static class PortDiagram
{
	// The selector receives the placed building's outlet index, or -1 on a non-output side.
	internal static GridContainer Create(PlacedBuilding building, string name, Func<Vector2I, int, Control> createSelector)
	{
		var grid = new GridContainer { Name = name, Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
		grid.AddThemeConstantOverride("h_separation", 6);
		grid.AddThemeConstantOverride("v_separation", 6);
		for (int y = -1; y <= 1; y++)
		for (int x = -1; x <= 1; x++)
		{
			if (x == 0 && y == 0)
			{
				var sprite = new MachineThumbControl { Name = $"{building.Kind}Sprite", CustomMinimumSize = new Vector2(56, 56) };
				sprite.Configure(building.Kind, building.Rotation, mirrored: building.Mirrored);
				grid.AddChild(sprite);
			}
			else if (x != 0 && y != 0)
				grid.AddChild(new Control { MouseFilter = Control.MouseFilterEnum.Ignore });
			else
			{
				var facing = new Vector2I(x, y);
				int port = 0;
				while (port < building.OutputPorts.Count && building.OutputPorts[port].Facing != facing) port++;
				grid.AddChild(createSelector(facing, port < building.OutputPorts.Count ? port : -1));
			}
		}
		return grid;
	}
}
