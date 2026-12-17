using Godot;

[GlobalClass]
public partial class ItemResource : Resource
{
	[Export] public string Id { get; set; } = "";
	[Export] public string DisplayName { get; set; } = "";
	[Export] public Texture2D Icon { get; set; } = null!;
	[Export] public int Value { get; set; }
	/// <summary>Starting research points per sample; zero derives the value from manufacturing depth.</summary>
	[Export] public int InitialResearchValue { get; set; }
	[Export] public int ProcessingDifficulty { get; set; } = 1;
	[Export] public int PackingLevel { get; set; }
	[Export] public bool Unlocked { get; set; }
}
