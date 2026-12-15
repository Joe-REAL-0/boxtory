#nullable enable
using Godot;

internal sealed partial class BlueprintLibraryCard : Button
{
	internal const int Height = 94;
	private readonly BoxBlueprint? _blueprint;
	private readonly BlueprintFolder? _folder;
	private readonly bool _showPrice;
	private readonly bool _browserCard;
	private readonly EngineStock _engines;
	private bool _active;
	internal string EntryId => _blueprint?.Id ?? _folder!.Id;
	internal bool IsFolder => _folder != null;
	internal event System.Action? Opened;
	internal event System.Action<bool>? ModifiedClick;

	internal BlueprintLibraryCard(BoxBlueprint blueprint, bool showPrice = false, bool browserCard = false, EngineStock engines = default)
	{
		_blueprint = blueprint;
		_showPrice = showPrice;
		_engines = engines;
		_browserCard = browserCard;
		Configure("Bp_" + blueprint.Id);
	}

	internal BlueprintLibraryCard(BlueprintFolder folder)
	{
		_folder = folder;
		_browserCard = true;
		Configure("Folder_" + folder.Id);
	}

	private void Configure(string name)
	{
		Name = name;
		Flat = true;
		FocusMode = FocusModeEnum.None;
		CustomMinimumSize = _browserCard ? new Vector2(100, 102) : new Vector2(46, Height);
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
			string description = Disabled ? $"包含未解锁科技的建筑，需先解锁：{missing}" : _showPrice
				? _active ? "当前蓝图已安装" : "本次安装：" + WorkshopHud.PlacementCostText(blueprint.Compiled.InstallationCost, _engines)
				: blueprint.Compiled.Summary;
			InfoManager.Instance.Register(this, $"{blueprint.Name} (Lv.{blueprint.Level})", description);
		}
		else TooltipText = _folder!.Name;
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;

		int top = _browserCard ? 65 : 47;
		AddCaption(_blueprint?.Name ?? _folder!.Name, top, 17, style.SizeBodyMeta, Disabled ? style.InkMuted : style.InkPrimary);
		string caption = _folder != null ? "文件夹" : !_showPrice ? $"Lv.{_blueprint!.Level}" :
			_active ? "已安装" : $"¥{_blueprint!.Compiled.InstallationCost}";
		AddCaption(caption, top + 16, 13, style.SizeMicroTag, Disabled ? style.InkMuted : _showPrice ? style.SignalAmber : style.InkSecondary);
		if (_showPrice && _engines.Total > 0)
			AddCaption(WorkshopHud.EngineCostText(_engines), top + 29, 13, 10, Disabled ? style.InkMuted : style.SignalAmber);
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (!_browserCard || @event is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click) return;
		if (!IsFolder && (click.ShiftPressed || click.CtrlPressed || click.MetaPressed))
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
		int side = _browserCard ? 48 : 32;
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

	private void AddCaption(string text, int top, int height, int fontSize, Color ink)
	{
		var label = new Label
		{
			Text = text,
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
