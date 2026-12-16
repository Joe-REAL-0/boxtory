#nullable enable
using Godot;

internal sealed partial class BlueprintLibraryCard : Button
{
	private readonly BoxBlueprint? _blueprint;
	private readonly BlueprintFolder? _folder;
	private readonly bool _showPrice;
	private readonly bool _installed;
	private readonly InstallationParts _parts;
	private bool _active;
	internal string EntryId => _blueprint?.Id ?? _folder!.Id;
	internal bool IsFolder => _folder != null;
	internal event System.Action? Opened;
	internal event System.Action<bool>? ModifiedClick;

	internal BlueprintLibraryCard(BoxBlueprint blueprint, bool showPrice, bool installed, InstallationParts parts)
	{
		_blueprint = blueprint;
		_showPrice = showPrice;
		_installed = installed;
		_parts = parts;
		Configure("Bp_" + blueprint.Id);
	}

	internal BlueprintLibraryCard(BlueprintFolder folder)
	{
		_folder = folder;
		Configure("Folder_" + folder.Id);
	}

	private void Configure(string name)
	{
		Name = name;
		Flat = true;
		FocusMode = FocusModeEnum.None;
		CustomMinimumSize = new Vector2(100, _showPrice && !_parts.IsEmpty ? 112 : 102);
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
	}

	public override void _Ready()
	{
		var style = StyleManager.Instance;
		string missing = _showPrice && _blueprint is { } bp ? ResearchManager.Instance.MissingBlueprintResearch(bp) : "";
		Disabled = missing.Length != 0;
		MouseDefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		if (_blueprint is { } blueprint)
		{
			string description = Disabled ? L10n.Format("包含未解锁科技的建筑，需先解锁：{0}", missing) : _showPrice
				? _installed ? L10n.Text("当前蓝图已安装") : L10n.Format("本次安装：{0}", WorkshopHud.PlacementCostText(blueprint.Compiled.InstallationCost, _parts))
				: blueprint.Compiled.Summary;
			InfoManager.Instance.Register(this, $"{blueprint.Name} (Lv.{blueprint.Level})", description);
		}
		else
		{
			AutoTranslateMode = AutoTranslateModeEnum.Disabled;
			TooltipText = _folder!.Name;
		}
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;

		const int top = 65;
		AddCaption(_blueprint?.Name ?? _folder!.Name, top, 17, style.SizeBodyMeta, Disabled ? style.InkMuted : style.InkPrimary, userName: true);
		string caption = _folder != null ? L10n.Text("文件夹") : !_showPrice ? $"Lv.{_blueprint!.Level}" :
			_installed ? "已安装" : $"¥{_blueprint!.Compiled.InstallationCost}";
		AddCaption(caption, top + 16, 13, style.SizeMicroTag, Disabled ? style.InkMuted : _showPrice ? style.SignalAmber : style.InkSecondary);
		if (_showPrice && !_parts.IsEmpty)
			AddCaption(WorkshopHud.PartsCostText(_parts), top + 29, 13, 10, Disabled ? style.InkMuted : style.SignalAmber);
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (Disabled || @event is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click) return;
		if (ModifiedClick != null && (click.ShiftPressed || click.CtrlPressed || click.MetaPressed))
		{
			AcceptEvent();
			ModifiedClick?.Invoke(click.ShiftPressed);
			return;
		}
		if (!click.DoubleClick) return;
		AcceptEvent();
		Opened?.Invoke();
	}

	internal void SetActive(bool active)
	{
		if (_active == active) return;
		_active = active;
		QueueRedraw();
	}

	public override void _Draw()
	{
		var style = StyleManager.Instance;
		bool hover = !Disabled && IsHovered();
		bool pressed = !Disabled && IsPressed();
		var fill = Disabled ? style.SurfaceRecessed : _active ? style.SurfaceActive : hover ? style.SurfaceHover : style.SurfaceKeycap;
		var border = _active ? style.SignalCyan : hover ? style.BevelLight : style.BorderStruct;
		style.DrawKeycap(this, new Rect2(Vector2.Zero, Size), fill, border, style.BevelLight, style.BevelDark,
			topRightCut: 4, pressed: pressed);
		const int side = 48;
		var bounds = new Rect2(Mathf.Floor((Size.X - side) * .5f), (pressed ? 2 : 0) + 14, side, side);
		if (_blueprint is { } blueprint) MosaicArt.Draw(this, bounds, blueprint.Mosaic);
		else DrawFolder(bounds, style);
	}

	private void DrawFolder(Rect2 bounds, StyleManager style)
	{
		DrawRect(bounds, style.SurfaceRecessed);
		DrawRect(bounds, style.BorderStruct, false, 1);
		var origin = bounds.Position + new Vector2(8, 10);
		var ink = _active ? style.SignalCyan : style.InkSecondary;
		DrawRect(new Rect2(origin, new Vector2(14, 8)), ink);
		DrawRect(new Rect2(origin + new Vector2(0, 6), new Vector2(32, 22)), ink);
		DrawRect(new Rect2(origin + new Vector2(2, 10), new Vector2(28, 16)), style.SurfaceKeycap);
	}

	private void AddCaption(string text, int top, int height, int fontSize, Color ink, bool userName = false)
	{
		var label = new Label
		{
			Text = text, AutoTranslateMode = userName ? AutoTranslateModeEnum.Disabled : AutoTranslateModeEnum.Inherit,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			MouseFilter = MouseFilterEnum.Ignore,
			AnchorRight = 1, OffsetLeft = 3, OffsetRight = -3, OffsetTop = top, OffsetBottom = top + height
		};
		label.AddThemeFontOverride("font", StyleManager.Instance.UiFont);
		label.AddThemeFontSizeOverride("font_size", fontSize);
		label.AddThemeColorOverride("font_color", ink);
		AddChild(label);
	}
}
