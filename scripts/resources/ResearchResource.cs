using Godot;

public enum ResearchCategory { Main, Resource, Logistics, Trade, Industry }

// Stable enum values are serialized in research assets and prototype snapshots.
public enum ResearchFeature
{
	PlotPurchases = 1, Backpack = 2, BackpackSlots = 3, BackpackStack = 4,
	DataStorage = 5, DataStorageII = 6, DataStorageIII = 7,
	CentralPlotExpansion = 8, CoreSeven = 9, CoreNine = 10, ExtraPlotPurchases = 11, AllPlots = 12
}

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
	[Export] public Godot.Collections.Array<ResearchFeature> Features { get; set; } = new();
}
