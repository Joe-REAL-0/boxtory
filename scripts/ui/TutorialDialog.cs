#nullable enable
using Godot;

/// <summary>
/// Top-right tutorial dialog hosted by the global session overlay.
/// Shows the active tutorial segment from TutorialManager and advances it on click.
/// </summary>
public sealed partial class TutorialDialog : Control
{
	private RichTextLabel _body = null!;
	private Label _progress = null!;

	internal bool CanShow => IsInsideTree() && GetParentOrNull<CanvasItem>()?.IsVisibleInTree() == true;

	public override void _Ready()
	{
		_body = GetNode<RichTextLabel>("Margin/Rows/Body");
		_progress = GetNode<Label>("Margin/Rows/Header/Progress");
		TutorialManager.Instance.StateChanged += Refresh;
		TutorialManager.Instance.RegisterDialog(this);
		Refresh();
	}

	public override void _ExitTree()
	{
		TutorialManager.Instance.StateChanged -= Refresh;
		TutorialManager.Instance.UnregisterDialog(this);
	}

	public override void _Notification(int what)
	{
		if (what == NotificationVisibilityChanged && IsNodeReady())
		{
			TutorialManager.Instance.RefreshVisibility();
		}
		else if (what == NotificationTranslationChanged && IsNodeReady())
		{
			Refresh();
		}
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } button)
		{
			AcceptEvent();
			if (TutorialManager.Instance.HasActiveTutorial)
				TutorialManager.Instance.Advance();
		}
	}

	private void Refresh()
	{
		var manager = TutorialManager.Instance;
		if (!manager.HasActiveTutorial)
		{
			Visible = false;
			return;
		}
		_body.Text = manager.CurrentText;
		_progress.Text = L10n.Format("ui.click_to_continue", manager.SegmentIndex + 1, manager.SegmentCount);
		Visible = true;
	}
}
