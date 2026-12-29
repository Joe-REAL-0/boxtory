#nullable enable
using System;
using Godot;

// Equal side gutters keep the item aligned to the machine axis even when its switch is hidden.
internal sealed partial class PortDiagram : GridContainer
{
	private readonly Control[] _ports = new Control[4];
	private MachineThumbControl _sprite = null!;
	private static readonly (string Node, Vector2I Facing)[] Arms =
	{
		("North", Vector2I.Up), ("West", Vector2I.Left), ("East", Vector2I.Right), ("South", Vector2I.Down)
	};
	private static PackedScene? _prefab;
	private static PortDiagram InstantiatePortDiagram() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/port_diagram.tscn")).Instantiate<PortDiagram>();
	internal static PortDiagram Create(PlacedBuilding building, Func<Vector2I, int, Control> createPort)
	{
		var diagram = InstantiatePortDiagram();
		diagram.Bind(building, createPort);
		return diagram;
	}

	internal void Bind(PlacedBuilding building, Func<Vector2I, int, Control> createPort)
	{
		Name = building.Kind + "Ports";
		_sprite = GetNode<MachineThumbControl>("Sprite");
		_sprite.Name = building.Kind + "Sprite";
		UpdateSprite(building);
		SortChildren += QueueRedraw;
		for (int i = 0; i < Arms.Length; i++)
		{
			var (node, facing) = Arms[i];
			int port = 0;
			while (port < building.OutputPorts.Count && building.OutputPorts[port].Facing != facing) port++;
			var arm = _ports[i] = GetNode<CenterContainer>(node);
			var control = createPort(facing, port < building.OutputPorts.Count ? port : -1);
			arm.AddChild(control);
		}
	}

	internal void UpdateSprite(PlacedBuilding building) =>
		_sprite.Configure(building.Kind, building.Rotation, building.Definition.Variant, building.Mirrored);

	public override void _Draw()
	{
		if (_sprite == null) return;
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
