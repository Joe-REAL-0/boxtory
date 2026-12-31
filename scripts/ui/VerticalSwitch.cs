#nullable enable
using Godot;

/// <summary>Compact port switch: a square thumb at the top enables the outlet.</summary>
public sealed partial class VerticalSwitch : BaseButton
{
	private static PackedScene? _prefab;
	private static VerticalSwitch InstantiateVerticalSwitch() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/vertical_switch.tscn")).Instantiate<VerticalSwitch>();
	public static VerticalSwitch Create() => InstantiateVerticalSwitch();

	public override void _Draw()
	{
		var sm = StyleManager.Instance;
		var origin = ((Size - new Vector2(16, 16)) * 0.5f).Floor();
		var box = new Rect2(origin, new Vector2(16, 16));
		sm.DrawRecessedWell(this, box, borderOverride: ButtonPressed ? sm.ToggleBlue : IsHovered() || HasFocus() ? sm.BorderStrong : sm.BorderStruct);
		if (ButtonPressed)
			DrawRect(new Rect2(origin + new Vector2(4, 4), new Vector2(8, 8)), sm.ToggleBlue);
	}
}
