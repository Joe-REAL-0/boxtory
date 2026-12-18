#nullable enable
using Godot;

/// <summary>
/// Top-right tutorial dialog hosted by the global session overlay.
/// Shows the active tutorial segment from TutorialManager, advances it on click or after
/// a timeout without interaction, and offers a button to skip the tutorial entirely.
/// </summary>
public sealed partial class TutorialDialog : Control
{
	internal const double DefaultAutoAdvanceSeconds = 10.0;

	/// <summary>Seconds without dialog interaction before the segment auto-advances; tests shorten it.</summary>
	internal double AutoAdvanceDelay { get; set; } = DefaultAutoAdvanceSeconds;

	private RichTextLabel _body = null!;
	private Label _progress = null!;
	private Button _skip = null!;
	private Timer _autoAdvance = null!;
	private (string Id, int Segment) _timedSegment = (string.Empty, -1);

	internal bool CanShow => IsInsideTree() && GetParentOrNull<CanvasItem>()?.IsVisibleInTree() == true;

	public override void _Ready()
	{
		_body = GetNode<RichTextLabel>("Margin/Rows/Body");
		_progress = GetNode<Label>("Margin/Rows/Header/Progress");
		_skip = GetNode<Button>("%Skip");
		_skip.Pressed += OnSkipPressed;
		_autoAdvance = new Timer { OneShot = true };
		_autoAdvance.Timeout += OnAutoAdvanceTimeout;
		AddChild(_autoAdvance);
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
			if (!IsVisibleInTree())
			{
				_timedSegment = (string.Empty, -1);
				_autoAdvance?.Stop();
			}
			else if (TutorialManager.Instance.HasActiveTutorial && _timedSegment != CurrentSegment())
			{
				RestartTimer();
			}
		}
		else if (what == NotificationTranslationChanged && IsNodeReady())
		{
			Refresh();
		}
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
		{
			AcceptEvent();
			if (TutorialManager.Instance.HasActiveTutorial)
				TutorialManager.Instance.Advance();
			return;
		}
		if (@event is InputEventMouseMotion or InputEventMouseButton)
			RestartTimer();
	}

	private static (string Id, int Segment) CurrentSegment()
	{
		var manager = TutorialManager.Instance;
		return (manager.ActiveId ?? string.Empty, manager.SegmentIndex);
	}

	private void Refresh()
	{
		var manager = TutorialManager.Instance;
		if (!manager.HasActiveTutorial)
		{
			Visible = false;
			_timedSegment = (string.Empty, -1);
			_autoAdvance.Stop();
			return;
		}
		_body.Text = manager.CurrentText;
		_progress.Text = L10n.Format("ui.click_to_continue", manager.SegmentIndex + 1, manager.SegmentCount);
		_skip.Text = Atr("ui.skip_tutorial");
		Visible = true;
		if (_timedSegment != CurrentSegment())
			RestartTimer();
	}

	private void RestartTimer()
	{
		_autoAdvance.Stop();
		if (!IsNodeReady() || !TutorialManager.Instance.HasActiveTutorial || !IsVisibleInTree()) return;
		_timedSegment = CurrentSegment();
		_autoAdvance.WaitTime = AutoAdvanceDelay;
		_autoAdvance.Start();
	}

	private void OnAutoAdvanceTimeout()
	{
		if (TutorialManager.Instance.HasActiveTutorial)
			TutorialManager.Instance.Advance();
	}

	private void OnSkipPressed() => TutorialManager.Instance.SkipAll();
}
