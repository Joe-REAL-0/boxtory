#nullable enable
using Godot;

/// <summary>Recessed machine thumbnail for inspector diagrams and research cards.</summary>
internal sealed partial class MachineThumbControl : Control
{
	private BuildingKind _kind;
	private int _rotation;
	private int _variant;
	private bool _mirrored;

	public void Configure(BuildingKind kind, int rotation, int variant = 0, bool mirrored = false)
	{
		_kind = kind;
		_rotation = rotation & 3;
		_variant = variant;
		_mirrored = mirrored;
		QueueRedraw();
	}

	public override void _Draw()
	{
		var well = new Rect2(Vector2.Zero, Size);
		StyleManager.Instance.DrawRecessedWell(this, well);
		FactoryBoard.DrawMachine(this, _kind, well.Grow(-2f), _rotation, variant: _variant, mirrored: _mirrored);
	}
}
