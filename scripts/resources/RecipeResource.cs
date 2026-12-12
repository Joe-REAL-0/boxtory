using Godot;

[GlobalClass]
public partial class RecipeResource : Resource
{
	[Export] public string Id { get; set; } = "";
	[Export] public Godot.Collections.Array<AmountResource> Inputs { get; set; } = new();
	[Export] public Godot.Collections.Array<AmountResource> Outputs { get; set; } = new();
	[Export] public int DurationTicks { get; set; }
	[Export] public string StudyItemId { get; set; } = "";
	[Export] public int PackingLevelDelta { get; set; }
	[Export] public bool Unlocked { get; set; } = true;
}
