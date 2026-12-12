using Godot;

[GlobalClass]
public partial class PortResource : Resource
{
	[Export] public Vector2I Cell { get; set; }
	[Export] public Vector2I Facing { get; set; }
}
