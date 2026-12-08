#nullable enable
using System;
using Godot;

/// <summary>Replaces the playable scene without replacing the main scene's persistent UI.</summary>
public partial class SceneManager : Node
{
	public static SceneManager Instance { get; private set; } = null!;
	private Node? _host;
	private Node? _suspendedScene;

	public override void _EnterTree() => Instance = this;
	public override void _ExitTree() => Instance = null!;

	internal void AttachHost(Node host) => _host = host;
	internal void DetachHost()
	{
		DiscardSuspendedScene();
		_host = null;
	}

	public void SwitchScene(PackedScene scene)
	{
		var host = _host ?? throw new InvalidOperationException("The main scene has not mounted its content host.");
		var next = scene.Instantiate();
		DiscardSuspendedScene();
		if (host.GetChildCount() != 0)
		{
			var previous = host.GetChild(0);
			host.RemoveChild(previous);
			previous.QueueFree();
		}
		host.AddChild(next);
	}

	internal bool IsCurrentScene(Node scene) => (_host == null
		? scene.GetTree().CurrentScene
		: _host.GetChildOrNull<Node>(0)) == scene;

	internal void PushScene(Node current, Node next)
	{
		_suspendedScene = current;
		ReplaceScene(current, next);
	}

	internal Node? PopScene(Node current)
	{
		if (_suspendedScene is not Node previous || !IsCurrentScene(current)) return null;
		_suspendedScene = null;
		ReplaceScene(current, previous);
		current.QueueFree();
		return previous;
	}

	private void ReplaceScene(Node current, Node next)
	{
		var parent = current.GetParent();
		var tree = current.GetTree();
		parent.RemoveChild(current);
		parent.AddChild(next);
		if (_host == null) tree.CurrentScene = next;
	}

	private void DiscardSuspendedScene()
	{
		_suspendedScene?.QueueFree();
		_suspendedScene = null;
	}
}
