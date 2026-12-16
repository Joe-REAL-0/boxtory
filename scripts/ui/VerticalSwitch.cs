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
		var origin = ((Size - new Vector2(14, 26)) * 0.5f).Floor();
		var track = new Rect2(origin, new Vector2(14, 26));
		DrawRect(track, Disabled ? sm.InkMuted : IsHovered() || HasFocus() ? sm.InkPrimary : sm.InkSecondary);
		DrawRect(track.Grow(-2), sm.SurfaceRecessed);
		var thumb = new Rect2(origin + new Vector2(4, ButtonPressed ? 4 : 16), new Vector2(6, 6));
		DrawRect(thumb, Disabled ? sm.InkMuted : ButtonPressed ? sm.ToggleBlue : sm.BevelLight);
	}
}
