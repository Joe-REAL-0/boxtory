#nullable enable
using Godot;

/// <summary>
/// Shows the current goal. Only informational pages advance when the dialog is clicked.
/// </summary>
public sealed partial class TutorialDialog : Control
{
	private const float PreferredWidth = 288f;
	private const float Inset = 16f;
	private Control _guidance = null!;
	private HBoxContainer _header = null!;
	private Vector2 _chromeSize;
	private RichTextLabel _body = null!;
	private Label _progress = null!;
	private Button _skip = null!;
	private VScrollBar _bodyScroll = null!;

	internal bool CanShow => IsInsideTree() && GetParentOrNull<CanvasItem>()?.IsVisibleInTree() == true;

	public override void _Ready()
	{
		_guidance = GetParent<Control>();
		_header = GetNode<HBoxContainer>("Margin/Rows/Header");
		_body = GetNode<RichTextLabel>("Margin/Rows/Body");
		_progress = GetNode<Label>("Margin/Rows/Header/Progress");
		_skip = GetNode<Button>("%Skip");
		_skip.Pressed += OnSkipPressed;
		_bodyScroll = _body.GetVScrollBar();
		MeasureChrome();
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
		if (!IsNodeReady()) return;
		if (what == NotificationThemeChanged) MeasureChrome();
		else if (what == NotificationTranslationChanged)
		{
			TutorialManager.Instance.RefreshLanguage();
			Refresh();
		}
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (@event is not InputEventMouseButton { Pressed: true } click) return;
		if (click.ButtonIndex == MouseButton.Left)
		{
			AcceptEvent();
			TutorialManager.Instance.Report(TutorialGoal.Read);
		}
		else if (_bodyScroll.Visible && click.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
		{
			AcceptEvent();
			_bodyScroll.Value += click.ButtonIndex == MouseButton.WheelDown ? 24 : -24;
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
		bool read = manager.CurrentGoal == TutorialGoal.Read;
		_progress.Text = read ? L10n.Format("ui.click_to_continue", manager.SegmentIndex + 1, manager.SegmentCount)
			: $"{manager.SegmentIndex + 1} / {manager.SegmentCount}";
		MouseDefaultCursorShape = read ? CursorShape.PointingHand : CursorShape.Arrow;
		_bodyScroll.Value = 0;
		_skip.Text = Atr("ui.skip_tutorial");
		Visible = true;
	}

	private void MeasureChrome()
	{
		var margin = GetNode<MarginContainer>("Margin");
		var rows = GetNode<VBoxContainer>("Margin/Rows");
		_chromeSize = GetThemeStylebox("panel").GetMinimumSize() + new Vector2(
			margin.GetThemeConstant("margin_left") + margin.GetThemeConstant("margin_right"),
			margin.GetThemeConstant("margin_top") + margin.GetThemeConstant("margin_bottom") +
			2 * rows.GetThemeConstant("separation") + rows.GetNode<Control>("Divider").GetCombinedMinimumSize().Y);
	}

	internal void Place(Rect2? obstruction, Rect2? target)
	{
		var area = _guidance.Size;
		float margin = Mathf.Min(Inset, Mathf.Max(0f, (area.X - _header.GetCombinedMinimumSize().X - _chromeSize.X) * 0.5f));
		float width = Mathf.Min(PreferredWidth, area.X - 2f * margin);
		float top = Mathf.Min(GlobalSessionUI.HeaderHeight + 8f, area.Y * 0.2f);
		var bodyLimit = new Vector2(Mathf.Max(1f, width - _chromeSize.X),
			Mathf.Max(1f, area.Y - top - Inset - _header.Size.Y - _chromeSize.Y));
		if (_body.CustomMaximumSize != bodyLimit) _body.CustomMaximumSize = bodyLimit;
		var size = new Vector2(width, GetCombinedMinimumSize().Y);
		var actual = Size;
		if (actual != size)
		{
			Size = size;
			size = Size;
		}
		// Always test the *default* footprint, not the current one, so a move can't undo itself.
		var position = new Vector2(Mathf.Max(0f, area.X - margin - size.X), top);
		var toViewport = _guidance.GetGlobalTransformWithCanvas();
		var right = toViewport * new Rect2(position, size);
		if (target?.Intersects(right) == true || obstruction?.Intersects(right) == true)
		{
			position.X = margin;
			// On narrow viewports the two corners can overlap. Keep the actual button clickable.
			if (target is { } button && button.Intersects(toViewport * new Rect2(position, size)))
			{
				var bottomLeft = new Vector2(margin, Mathf.Max(top, area.Y - Inset - size.Y));
				if (!button.Intersects(toViewport * new Rect2(bottomLeft, size))) position = bottomLeft;
			}
		}
		if (Position != position) Position = position;
	}

	private void OnSkipPressed() => TutorialManager.Instance.SkipAll();
}
