using Godot;

public sealed partial class StartupLogo : Control
{
	[Export] public PackedScene NextScene { get; set; } = null!;

	public override void _Ready()
	{
		var logo = GetNode<TextureRect>("Logo");
		var tween = CreateTween().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.TweenProperty(logo, "self_modulate:a", 1f, 0.3);
		for (int pulse = 0; pulse < 2; pulse++)
		{
			tween.TweenProperty(logo, "self_modulate:a", 0.45f, 0.22);
			tween.TweenProperty(logo, "self_modulate:a", 1f, 0.22);
		}
		tween.TweenInterval(0.35);
		tween.TweenProperty(logo, "self_modulate:a", 0f, 0.27);
		tween.TweenCallback(Callable.From(() => GetTree().ChangeSceneToPacked(NextScene)));
	}
}
