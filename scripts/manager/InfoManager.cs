#nullable enable
using Godot;

/// <summary>Shows registered hover text on the main scene's input-transparent overlay.</summary>
public partial class InfoManager : Node
{
	public static InfoManager Instance { get; private set; } = null!;
	private static readonly StringName TextKey = new("_boxtory_hover_text");
	private const int PaddingX = 8;
	private const float MaxWidth = 360;
	private Control? _canvas;
	private Label _tip = null!;
	private ulong _hoveredId;
	private bool _refreshText;
	private string _text = string.Empty;

	public override void _EnterTree() => Instance = this;
	public override void _Ready() => SetProcess(false);

	public override void _ExitTree() => Instance = null!;

	public void Register(Control target, string text)
	{
		// Store registrations on their controls, not in a registry that outlives them.
		// This also works before AddChild and survives reparenting.
		if (string.IsNullOrEmpty(text))
		{
			if (!target.HasMeta(TextKey)) return;
			target.RemoveMeta(TextKey);
		}
		else target.SetMeta(TextKey, text);
		_refreshText = true;
	}

	internal void AttachCanvas(Control canvas)
	{
		_canvas = canvas;
		_tip = canvas.GetNode<Label>("HoverInfo");
		StyleManager.Instance.ApplyLabelStyle(_tip, StyleManager.Instance.UiFont, StyleManager.Instance.SizeBodyMeta, StyleManager.Instance.InkPrimary);
		var panel = new StyleBoxFlat
		{
			BgColor = StyleManager.Instance.SurfacePanelSolid,
			BorderColor = StyleManager.Instance.BorderStruct,
			ContentMarginLeft = PaddingX, ContentMarginRight = PaddingX,
			ContentMarginTop = 5, ContentMarginBottom = 5
		};
		panel.SetBorderWidthAll(1);
		_tip.AddThemeStyleboxOverride("normal", panel);
		_tip.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		canvas.Resized += FitText;
		_refreshText = true;
		SetProcess(true);
	}

	internal void DetachCanvas()
	{
		SetProcess(false);
		if (_canvas != null) _canvas.Resized -= FitText;
		_canvas = null;
		_tip = null!;
		_text = string.Empty;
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
			string text = string.Empty;
			for (var target = hovered; target != null; target = target.GetParent() as Control)
			{
				if (!target.HasMeta(TextKey)) continue;
				text = target.GetMeta(TextKey).AsString();
				break;
			}
			if (text != _text)
			{
				_text = _tip.Text = text;
				_tip.Visible = text.Length != 0;
				FitText();
			}
		}
		if (!_tip.Visible) return;

		var pointer = _canvas!.GetLocalMousePosition();
		var bounds = _canvas.Size;
		var size = _tip.Size;
		var position = pointer + new Vector2(14, 16);
		if (position.X + size.X > bounds.X) position.X = pointer.X - size.X - 14;
		if (position.Y + size.Y > bounds.Y) position.Y = pointer.Y - size.Y - 16;
		_tip.Position = position.Round().Clamp(Vector2.Zero, (bounds - size).Max(Vector2.Zero));
	}

	private void FitText()
	{
		if (_text.Length == 0) return;
		var bounds = _canvas!.Size;
		float natural = StyleManager.Instance.UiFont.GetMultilineStringSize(_text, fontSize: StyleManager.Instance.SizeBodyMeta).X + 2 * PaddingX;
		float width = Mathf.Min(Mathf.Ceil(natural), Mathf.Min(MaxWidth, bounds.X));
		_tip.CustomMaximumSize = new Vector2(width, bounds.Y);
		_tip.Size = new Vector2(width, bounds.Y);
		_tip.Size = new Vector2(width, Mathf.Min(_tip.GetMinimumSize().Y, bounds.Y));
	}
}
