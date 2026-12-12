using Godot;

[GlobalClass]
public partial class ResearchResource : Resource
{
	[Export] public string Id { get; set; } = "";
	[Export] public string DisplayName { get; set; } = "";
	[Export] public int RequiredData { get; set; }
	[Export] public bool Unlocked { get; set; }
	[Export] public Godot.Collections.Array<BuildingKind> Buildings { get; set; } = new();
	[Export] public string[] Prerequisites { get; set; } = [];
	[Export] public string[] Items { get; set; } = [];
	[Export] public string[] Recipes { get; set; } = [];
}
