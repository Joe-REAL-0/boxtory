using Godot;

/// <summary>Blueprint checkbox. The project theme supplies its square on/off indicators.</summary>
public sealed partial class SquareToggle : CheckBox
{
	public const int IndicatorGutter = 24;

	private static PackedScene? _prefab;
	private static SquareToggle InstantiateSquareToggle() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/common/square_toggle.tscn")).Instantiate<SquareToggle>();
	public static SquareToggle Create() => InstantiateSquareToggle();
}
