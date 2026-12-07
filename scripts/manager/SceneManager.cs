#nullable enable
using System;
using Godot;

/// <summary>Replaces the playable scene without replacing the main scene's persistent UI.</summary>
public partial class SceneManager : Node
{
	public static SceneManager Instance { get; private set; } = null!;
	private Node? _host;

	public override void _EnterTree() => Instance = this;
	public override void _ExitTree() => Instance = null!;

	internal void AttachHost(Node host) => _host = host;
	internal void DetachHost() => _host = null;

	public void SwitchScene(PackedScene scene)
	{
		var host = _host ?? throw new InvalidOperationException("The main scene has not mounted its content host.");
		var next = scene.Instantiate();
		if (host.GetChildCount() != 0)
		{
			var previous = host.GetChild(0);
			host.RemoveChild(previous);
			previous.QueueFree();
		}
		host.AddChild(next);
	}
}
