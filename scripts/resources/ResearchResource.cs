using Godot;

public enum ResearchCategory { Main, Resource, Logistics, Trade, Industry }

[GlobalClass]
public partial class ResearchResource : Resource
{
	[Export] public string Id { get; set; } = "";
	[Export] public string DisplayName { get; set; } = "";
	[Export(PropertyHint.MultilineText)] public string Description { get; set; } = "";
	[Export] public ResearchCategory Category { get; set; }
	[Export] public int Column { get; set; }
	[Export] public int RequiredData { get; set; }
	[Export] public int RequiredFunds { get; set; }
	[Export] public bool Unlocked { get; set; }
	[Export] public Godot.Collections.Array<BuildingKind> Buildings { get; set; } = new();
	[Export] public string[] Prerequisites { get; set; } = [];
	[Export] public string[] Items { get; set; } = [];
	[Export] public string[] Recipes { get; set; } = [];
}
