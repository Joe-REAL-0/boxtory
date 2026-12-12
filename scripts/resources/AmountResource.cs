using Godot;

[GlobalClass]
public partial class AmountResource : Resource
{
	[Export] public string ResourceId { get; set; } = "";
	[Export] public int Amount { get; set; } = 1;
	[Export] public string[] WildcardIds { get; set; } = [];
	[Export] public int InputIndex { get; set; } = -1;
}
