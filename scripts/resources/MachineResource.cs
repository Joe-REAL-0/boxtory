using Godot;

[GlobalClass]
public partial class MachineResource : Resource
{
	[Export] public BuildingKind Kind { get; set; }
	[Export] public int Variant { get; set; }
	[Export] public bool Unlocked { get; set; }
	[Export] public string DisplayName { get; set; } = "";
	[Export(PropertyHint.MultilineText)] public string Description { get; set; } = "";
	[Export] public int Price { get; set; }
	[Export] public Vector2I Size { get; set; } = Vector2I.One;
	[Export] public Godot.Collections.Array<PortResource> InputPorts { get; set; } = new();
	[Export] public Godot.Collections.Array<PortResource> OutputPorts { get; set; } = new();
	[Export] public bool AcceptsAllItems { get; set; }
	[Export] public string[] AcceptedItemIds { get; set; } = [];
	[Export] public string SourceItemId { get; set; } = "";
	[Export] public int ProcessingLevel { get; set; }
	[Export] public string[] RecipeIds { get; set; } = [];
	[Export] public bool AllowsConcurrentInputs { get; set; }
	[Export] public Godot.Collections.Array<BufferSlotResource> InputBufferSlots { get; set; } = new();
	[Export] public Godot.Collections.Array<BufferSlotResource> OutputBufferSlots { get; set; } = new();
	[Export] public Godot.Collections.Array<AmountResource> InitialItems { get; set; } = new();
	[Export] public int InputStackLimit { get; set; } = 10;
	[Export] public int OutputStackLimit { get; set; } = 1;
}
