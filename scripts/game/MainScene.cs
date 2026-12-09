#nullable enable
using Godot;

public partial class MainScene : Node
{
	[Export] public PackedScene InitialScene { get; set; } = null!;

	public override void _Ready()
	{
		InfoManager.Instance.AttachCanvas(GetNode<Control>("UI/info_canvas"));
		SceneManager.Instance.AttachHost(GetNode<Node>("SceneContent"), GetNode<GlobalSessionUI>("GlobalUI"));
		SceneManager.Instance.SwitchScene(InitialScene);
	}

	public override void _ExitTree()
	{
		SceneManager.Instance.DetachHost();
		InfoManager.Instance.DetachCanvas();
	}
}
