using Godot;

[GlobalClass]
public partial class CatalogResource : Resource
{
	[Export] public Godot.Collections.Array<ItemResource> Items { get; set; } = new();
	[Export] public Godot.Collections.Array<RecipeResource> Recipes { get; set; } = new();
	[Export] public Godot.Collections.Array<MachineResource> Machines { get; set; } = new();
	[Export] public Godot.Collections.Array<ResearchResource> Research { get; set; } = new();
}
