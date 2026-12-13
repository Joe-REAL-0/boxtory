using Godot;

[GlobalClass]
public partial class BufferSlotResource : Resource
{
	[Export] public string FilterItemId { get; set; } = ""; // Empty in Godot's inspector means unrestricted.
}
