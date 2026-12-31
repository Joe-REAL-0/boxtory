#nullable enable
using Godot;

[Tool]
internal sealed partial class BlueprintLibraryCard : Button
{
	[ExportGroup("Card surface")]
	[Export] public Color NormalFill { get; set; }
	[Export] public Color HoverFill { get; set; }
	[Export] public Color ActiveFill { get; set; }
	[Export] public Color DisabledFill { get; set; }
	[Export] public Color NormalBorder { get; set; }
	[Export] public Color ActiveBorder { get; set; }
	[Export] public Color BevelLight { get; set; }
	[Export] public Color BevelDark { get; set; }
	[Export] public float CornerCut { get; set; }
	private static PackedScene? _prefab, _partsPrefab;
	private BoxBlueprint? _blueprint;
	private BlueprintFolder? _folder;
	private bool _showPrice, _installed;
	private InstallationParts _parts;
	private Control _thumbnail = null!;
	private bool _active;
	internal string EntryId => _blueprint?.Id ?? _folder!.Id;
	internal bool IsFolder => _folder != null;
	internal event System.Action? Opened;
	internal event System.Action<bool>? ModifiedClick;

	internal static BlueprintLibraryCard Create(BoxBlueprint blueprint, bool showPrice, bool installed, InstallationParts parts)
	{
		var prefab = showPrice && !parts.IsEmpty
			? (_partsPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_library_parts_card.tscn"))
			: CardScene();
		var card = prefab.Instantiate<BlueprintLibraryCard>();
		card.Name = "Bp_" + blueprint.Id;
		card._blueprint = blueprint;
		card._showPrice = showPrice;
		card._installed = installed;
		card._parts = parts;
		return card;
	}

	internal static BlueprintLibraryCard Create(BlueprintFolder folder)
	{
		var card = CardScene().Instantiate<BlueprintLibraryCard>();
		card.Name = "Folder_" + folder.Id;
		card._folder = folder;
		return card;
	}

	private static PackedScene CardScene() => _prefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_library_card.tscn");

	public override void _Ready()
	{
		if (Engine.IsEditorHint() || (_blueprint == null && _folder == null)) return;
		var style = StyleManager.Instance;
		string missing = _showPrice && _blueprint is { } bp ? ResearchManager.Instance.MissingBlueprintResearch(bp) : "";
		bool locked = missing.Length != 0;
		if (_blueprint is { } blueprint)
		{
			string description = locked ? L10n.Format(GetMeta("locked").AsString(), missing) : _showPrice
				? _installed ? L10n.Text(GetMeta("installed").AsString()) : L10n.Format(GetMeta("price").AsString(), WorkshopHud.PlacementCostText(blueprint.Compiled.InstallationCost, _parts))
				: blueprint.Compiled.Summary;
			InfoManager.Instance.Register(this, $"{blueprint.DisplayName} (Lv.{blueprint.Level})", description);
		}
		else
		{
			TooltipAutoTranslateMode = AutoTranslateModeEnum.Disabled;
			TooltipText = _folder!.Name;
		}
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;

		_thumbnail = GetNode<Control>("Thumbnail");
		_thumbnail.GetNode<Panel>("Folder").Visible = IsFolder;
		if (_blueprint is { } entry)
			_thumbnail.Draw += () => MosaicArt.Draw(_thumbnail, new Rect2(Vector2.Zero, _thumbnail.Size), entry.Mosaic);
		var title = GetNode<Label>("EntryName");
		var caption = GetNode<Label>("Caption");
		var parts = GetNode<Label>("Parts");
		title.Text = _blueprint?.DisplayName ?? _folder!.Name;
		caption.Text = IsFolder ? caption.GetMeta("folder").AsString() : !_showPrice ? $"Lv.{_blueprint!.Level}" :
			_installed ? caption.GetMeta("installed").AsString() : $"¥{_blueprint!.Compiled.InstallationCost}";
		if (_showPrice) caption.AddThemeColorOverride("font_color", style.SignalAmber);
		parts.Visible = _showPrice && !_parts.IsEmpty;
		if (parts.Visible) parts.Text = WorkshopHud.PartsCostText(_parts);
		if (locked)
		{
			title.AddThemeColorOverride("font_color", style.InkMuted);
			caption.AddThemeColorOverride("font_color", style.InkMuted);
			parts.AddThemeColorOverride("font_color", style.InkMuted);
		}
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		if (_blueprint is { } blueprint && GetNodeOrNull<Label>("EntryName") is { } title) title.Text = blueprint.DisplayName;
		if (_showPrice && !_parts.IsEmpty) GetNode<Label>("Parts").Text = WorkshopHud.PartsCostText(_parts);
	}

	private void MoveThumbnail(int offset)
	{
		_thumbnail.Position += Vector2.Down * offset;
		QueueRedraw();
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
		if (IsFolder)
		{
			var ink = active ? ActiveBorder : GetNode<Label>("Caption").GetThemeColor("font_color");
			GetNode<ColorRect>("Thumbnail/Folder/Tab").Color = ink;
			GetNode<ColorRect>("Thumbnail/Folder/Body").Color = ink;
		}
		QueueRedraw();
	}

	public override void _Draw()
	{
		if (!IsNodeReady()) return;
		var style = StyleManager.Instance;
		bool hover = !Disabled && IsHovered();
		bool pressed = !Disabled && IsPressed();
		var rect = new Rect2(Vector2.Zero, Size);
		if (Disabled)
		{
			style.DrawOutlinedButton(this, rect, StyleManager.ButtonState.Disabled);
			return;
		}
		var fill = _active ? ActiveFill : hover ? HoverFill : NormalFill;
		var border = _active ? ActiveBorder : hover ? style.BorderStrong : NormalBorder;
		style.DrawKeycap(this, rect, fill, border, pressed);
	}
}
