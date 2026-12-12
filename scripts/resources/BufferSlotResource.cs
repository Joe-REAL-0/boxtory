using Godot;

[GlobalClass]
public partial class BufferSlotResource : Resource
{
	[Export] public string[] AcceptedItemIds { get; set; } = [];
}
