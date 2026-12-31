#nullable enable
using Godot;

/// <summary>Diffuse blue edge glow drawn above the world and below every UI layer while the game is paused.</summary>
internal sealed partial class PauseGlow : ColorRect
{
	private static readonly StringName AreaParameter = "area";

	public override void _Ready() => UpdateArea();

	public override void _Notification(int what)
	{
		if (what == NotificationResized) UpdateArea();
	}

	private void UpdateArea()
	{
		if (Material is ShaderMaterial material) material.SetShaderParameter(AreaParameter, Size);
	}
}
