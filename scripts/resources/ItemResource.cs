using Godot;

[GlobalClass]
public partial class ItemResource : Resource
{
	[Export] public string Id { get; set; } = "";
	[Export] public string DisplayName { get; set; } = "";
	[Export] public int Value { get; set; }
	[Export] public int ProcessingDifficulty { get; set; } = 1;
	[Export] public int PackingLevel { get; set; }
	[Export] public int ResearchValue { get; set; } = 1;
	[Export] public bool Unlocked { get; set; } = true;
}
