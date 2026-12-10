#nullable enable
using System;
using Godot;

/// <summary>Replaces the playable scene without replacing the main scene's persistent UI.</summary>
public partial class SceneManager : Node
{
	public static SceneManager Instance { get; private set; } = null!;
	private Node? _host;
	private GlobalSessionUI? _globalUI;
	private Node? _suspendedScene;

	public override void _EnterTree()
	{
		Instance = this;
#if BOXTORY_DEBUG
		if (DebugMode.Enabled) AddChild(new DebugManager { Name = "DebugManager" });
#endif
	}
	public override void _ExitTree() => Instance = null!;

	internal void AttachHost(Node host, GlobalSessionUI globalUI)
	{
		_host = host;
		_globalUI = globalUI;
	}

	internal GlobalSessionUI GetSessionUI(Node scene)
	{
		if (_globalUI != null) return _globalUI;
		// F6 has no Main host. Keep the same overlay when swapping standalone scenes.
		if (scene.GetNodeOrNull<GlobalSessionUI>("GlobalUI") is { } existing) return existing;
		var overlay = GD.Load<PackedScene>("res://scene/global_ui.tscn").Instantiate<GlobalSessionUI>();
		scene.AddChild(overlay);
		overlay.SetSessionVisible(true);
		return overlay;
	}
	internal void DetachHost()
	{
		DiscardSuspendedScene();
		_host = null;
		_globalUI = null;
	}

	public void SwitchScene(PackedScene scene)
	{
		if (_host is not { } host)
		{
			DiscardSuspendedScene();
			GetTree().ChangeSceneToPacked(scene);
			return;
		}
		var next = scene.Instantiate();
		DiscardSuspendedScene();
		if (host.GetChildCount() != 0)
		{
			var previous = host.GetChild(0);
			host.RemoveChild(previous);
			previous.QueueFree();
		}
		host.AddChild(next);
		_globalUI!.SetSessionVisible(next is Workshop or ResearchTree);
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
		if (_host == null && current.GetNodeOrNull<GlobalSessionUI>("GlobalUI") is { } overlay)
			overlay.Reparent(next, keepGlobalTransform: false);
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
