#nullable enable
using Godot;

/// <summary>Shows titled hover information on the main scene's input-transparent overlay.</summary>
public partial class InfoManager : Node
{
	public static InfoManager Instance { get; private set; } = null!;
	private static readonly StringName TitleKey = new("_boxtory_hover_title");
	private static readonly StringName BodyKey = new("_boxtory_hover_body");
	private static readonly StringName RichBodyKey = new("_boxtory_hover_rich_body");
	private const int PaddingX = 10;
	private const int PaddingY = 6;
	private const int DividerGap = 5;
	private const float MaxWidth = 360;
	private Control? _canvas;
	private Control _tip = null!;
	private Label _title = null!;
	private RichTextLabel _body = null!;
	private ColorRect _divider = null!;
	private ulong _hoveredId;
	private bool _refreshText;
	internal bool HandCursorVisible { get; set; }

	public override void _EnterTree() => Instance = this;
	public override void _Ready() => SetProcess(false);

	public override void _ExitTree() => Instance = null!;

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) _refreshText = true;
	}

	public void Register(Control target, string title, string body = "")
	{
		// Keep registrations on the control so they survive reparenting and work before AddChild.
		if (target.HasMeta(RichBodyKey)) target.RemoveMeta(RichBodyKey);
		if (title.Length == 0)
		{
			if (!target.HasMeta(TitleKey)) return;
			target.RemoveMeta(TitleKey);
			target.RemoveMeta(BodyKey);
		}
		else
		{
			target.SetMeta(TitleKey, title);
			target.SetMeta(BodyKey, body);
		}
		_refreshText = true;
	}

	internal void RegisterRich(Control target, string title, string bbcode)
	{
		Register(target, title, bbcode);
		target.SetMeta(RichBodyKey, true);
	}

	internal void AttachCanvas(Control canvas)
	{
		_canvas = canvas;
		_tip = canvas.GetNode<Control>("HoverInfo");
		_title = _tip.GetNode<Label>("Title");
		_body = _tip.GetNode<RichTextLabel>("Body");
		_divider = _tip.GetNode<ColorRect>("Divider");
		var style = StyleManager.Instance;
		style.ApplyLabelStyle(_title, style.UiBoldFont, style.SizeLabelControl, style.InkPrimary);
		_body.AddThemeFontOverride("normal_font", style.UiFont);
		_body.AddThemeFontSizeOverride("normal_font_size", style.SizeBodyMeta);
		_body.AddThemeColorOverride("default_color", style.InkSecondary);
		_divider.Color = style.BorderStruct;
		_tip.Draw += DrawPanel;
		canvas.Resized += FitText;
		_refreshText = true;
		SetProcess(true);
	}

	internal void DetachCanvas()
	{
		SetProcess(false);
		if (_canvas == null) return;
		_canvas.Resized -= FitText;
		_tip.Draw -= DrawPanel;
		_canvas = null;
		_tip = null!;
		_title = null!;
		_body = null!;
		_divider = null!;
		_hoveredId = 0;
	}

	public override void _Process(double delta)
	{
		var hovered = _canvas!.GetViewport().GuiGetHoveredControl();
		var id = hovered?.GetInstanceId() ?? 0;
		if (_refreshText || id != _hoveredId)
		{
			_hoveredId = id;
			_refreshText = false;
			string title = "", body = "";
			bool rich = false;
			for (var target = hovered; target != null; target = target.GetParent() as Control)
			{
				if (!target.HasMeta(TitleKey)) continue;
				title = target.GetMeta(TitleKey).AsString();
				body = target.GetMeta(BodyKey).AsString();
				rich = target.HasMeta(RichBodyKey);
				break;
			}
			title = L10n.Text(title);
			body = L10n.Text(body);
			if (title != _title.Text || body != _body.Text || rich != _body.BbcodeEnabled)
			{
				_title.Text = title;
				_body.BbcodeEnabled = rich;
				_body.Text = body;
				_tip.Visible = title.Length != 0;
				FitText();
			}
		}
		if (!_tip.Visible) return;

		var pointer = _canvas!.GetLocalMousePosition();
		var bounds = _canvas.Size;
		var size = _tip.Size;
		var position = pointer + new Vector2(14, HandCursorVisible ? 64 : 16);
		if (position.X + size.X > bounds.X) position.X = pointer.X - size.X - 14;
		if (position.Y + size.Y > bounds.Y) position.Y = pointer.Y - size.Y - (HandCursorVisible ? 40 : 16);
		_tip.Position = position.Round().Clamp(Vector2.Zero, (bounds - size).Max(Vector2.Zero));
	}

	private void FitText()
	{
		if (!_tip.Visible) return;
		var bounds = _canvas!.Size;
		var style = StyleManager.Instance;
		float titleWidth = style.UiBoldFont.GetMultilineStringSize(_title.Text, fontSize: style.SizeLabelControl).X;
		_body.Size = new Vector2(Mathf.Max(1, Mathf.Min(MaxWidth, bounds.X) - 2 * PaddingX), _body.Size.Y);
		float bodyWidth = _body.GetContentWidth();
		float width = Mathf.Min(Mathf.Ceil(Mathf.Max(titleWidth, bodyWidth)) + 2 * PaddingX, Mathf.Min(MaxWidth, bounds.X));
		float contentWidth = Mathf.Max(1, width - 2 * PaddingX);
		float titleEnd = PlaceLabel(_title, contentWidth, PaddingY);
		float end = titleEnd;
		_divider.Visible = _body.Visible = _body.Text.Length != 0;
		if (_body.Visible)
		{
			_divider.Position = new Vector2(PaddingX, titleEnd + DividerGap);
			_divider.Size = new Vector2(contentWidth, 1);
			_body.Position = new Vector2(PaddingX, titleEnd + 2 * DividerGap + 1);
			_body.Size = new Vector2(contentWidth, _body.Size.Y);
			_body.Size = new Vector2(contentWidth, _body.GetContentHeight());
			end = _body.GetRect().End.Y;
		}
		_tip.Size = new Vector2(width, Mathf.Min(end + PaddingY, bounds.Y));
		_tip.QueueRedraw();
	}

	private static float PlaceLabel(Label label, float width, float top)
	{
		label.Position = new Vector2(PaddingX, top);
		// Wrapped height depends on the new width, not the previous hover's width.
		label.Size = new Vector2(width, label.Size.Y);
		label.Size = new Vector2(width, label.GetMinimumSize().Y);
		return top + label.Size.Y;
	}

	private void DrawPanel()
	{
		var style = StyleManager.Instance;
		style.DrawChamferPanel(_tip, new Rect2(Vector2.One, _tip.Size - Vector2.One * 2), 6f,
			style.SurfacePanelSolid, style.BorderStruct, allCorners: true);
	}
}
