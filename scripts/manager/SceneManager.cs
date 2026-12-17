#nullable enable
using System;
using Godot;

/// <summary>Replaces the playable scene without replacing the main scene's persistent UI.</summary>
public partial class SceneManager : Node
{
	public static SceneManager Instance { get; private set; } = null!;
	private Node? _host;
	private GlobalSessionUI? _globalUI;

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
		// Standalone (F6) scenes provide their own session overlay.
		if (scene.GetNodeOrNull<GlobalSessionUI>("GlobalUI") is { } existing) return existing;
		var overlay = GD.Load<PackedScene>("res://scene/global_ui.tscn").Instantiate<GlobalSessionUI>();
		scene.AddChild(overlay);
		overlay.SetSessionVisible(true);
		return overlay;
	}
	internal void DetachHost()
	{
		_host = null;
		_globalUI = null;
	}

	public void SwitchScene(PackedScene scene)
	{
		if (_host is not { } host)
		{
			GetTree().ChangeSceneToPacked(scene);
			return;
		}
		var next = scene.Instantiate();
		if (host.GetChildCount() != 0)
		{
			var previous = host.GetChild(0);
			host.RemoveChild(previous);
			previous.QueueFree();
		}
		host.AddChild(next);
		_globalUI!.SetSessionVisible(next is Workshop or ResearchTree);
	}
}
