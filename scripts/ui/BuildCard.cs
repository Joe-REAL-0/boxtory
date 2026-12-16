#nullable enable
using Godot;

/// <summary>Building or favorite blueprint with a fixed preview, name, materials row and funds bar.</summary>
public partial class BuildCard : Button
{
	public const int CardWidth = 104;
	public const int CardHeight = 126;
	private const int TitleWidth = CardWidth - 8;
	private const int MaterialsTop = 70;

	public BuildingKind Kind { get; init; }
	internal BoxBlueprint? Blueprint { get; init; }
	internal Credits PlacementPrice => Definition.PlacementPrice + (Blueprint?.Compiled.InstallationCost ?? 0);
	internal InstallationParts RequiredParts => FactoryWorld.PlacementParts(Definition, Blueprint);
	internal string PlacementCostText => WorkshopHud.PlacementCostText(PlacementPrice, RequiredParts);
	public int SlotNumber { get; init; }

	private bool _hasFunds = true;
	private InstallationParts _available;
	private ConstructionMaterials? _materials;
	private BuildingDefinition? _definition;
	private long _definitionRevision = -1;
	private int _titleFontSize;
	private string _title = "";
	private BuildingDefinition Definition
	{
		get
		{
			long revision = PrototypeCatalog.Revision;
			if (_definition == null || _definitionRevision != revision)
			{
				_definition = MachineManager.Instance.Create(Kind);
				_definitionRevision = revision;
				RefreshTitle(_definition);
			}
			return _definition;
		}
	}
	private void RefreshTitle(BuildingDefinition definition)
	{
		var style = StyleManager.Instance;
		_title = Blueprint?.Name ?? definition.Name;
		_titleFontSize = style.SizeLabelControl;
		while (_titleFontSize > 1 && style.UiBoldFont.GetStringSize(_title, fontSize: _titleFontSize).X > TitleWidth)
			_titleFontSize--;
		string description = definition.HoverDescription;
		if (Disabled && Blueprint is { } bp)
			description += "\n" + L10n.Text(bp.CanInstall ? "包含未解锁的建筑" : "蓝图未通过扫描");
		InfoManager.Instance.Register(this, Blueprint == null ? _title : $"{_title} (Lv.{Blueprint.Level})", description);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || _definition == null) return;
		RefreshTitle(_definition);
		QueueRedraw();
	}

	internal void SetResources(bool hasFunds, InstallationParts available)
	{
		_available = available;
		_materials?.Display(RequiredParts, available);
		if (_hasFunds == hasFunds) return;
		_hasFunds = hasFunds;
		QueueRedraw();
	}

	public override void _Ready()
	{
		Flat = true;
		TextureFilter = TextureFilterEnum.Nearest;
		CustomMinimumSize = new Vector2(CardWidth, CardHeight + 4);
		FocusMode = FocusModeEnum.None;
		MouseDefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.PointingHand;
		if (!RequiredParts.IsEmpty)
		{
			_materials = new ConstructionMaterials
			{
				Name = "RequiredItems",
				Alignment = BoxContainer.AlignmentMode.Center,
				CustomMinimumSize = new Vector2(CardWidth, ConstructionMaterials.SlotSide),
			};
			AddChild(_materials);
			_materials.Display(RequiredParts, _available);
		}

		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public override void _Draw()
	{
		var def = Definition;
		bool hovered = IsHovered();
		bool pressed = IsPressed();

		// Reserve 2px top headroom so hover float (-2px) stays crisp and unclipped
		float floatOffset = pressed ? 0f : (hovered ? -2f : 0f);
		var cardRect = new Rect2(0, 2f + floatOffset, CardWidth, CardHeight);

		var fill = hovered ? StyleManager.Instance.SurfaceHover : StyleManager.Instance.SurfaceKeycap;
		var border = hovered ? StyleManager.Instance.SignalCyan : StyleManager.Instance.BorderStruct;
		var topBevel = hovered ? StyleManager.Instance.SignalCyan.Darkened(0.25f) : StyleManager.Instance.BevelLight;

		StyleManager.Instance.DrawKeycap(
			this,
			cardRect,
			fill,
			border,
			topBevel,
			StyleManager.Instance.BevelDark,
			topRightCut: 4f,
			pressed: pressed);

		float contentShift = pressed ? 2f : 0f;
		float topY = cardRect.Position.Y + contentShift;

		// The shortcut sits beside the art; it does not get a separate header row.
		if (SlotNumber is > 0 and <= 10)
		{
			string slotTag = $"[{SlotNumber % 10}]";
			DrawString(
				StyleManager.Instance.MonoBoldFont,
				new Vector2(CardWidth - 32, topY + 13),
				slotTag,
				HorizontalAlignment.Right,
				26,
				10,
				hovered ? StyleManager.Instance.SignalCyan : StyleManager.Instance.InkSecondary);
		}

		// Recessed blueprint preview well.
		var wellRect = new Rect2((CardWidth - 46) * 0.5f, topY + 5, 46, 44);
		StyleManager.Instance.DrawRecessedWell(this, wellRect);

		// Subtle center blueprint crosshair inside preview well
		var wellCenter = wellRect.GetCenter();
		var gridColor = new Color(StyleManager.Instance.BoardGridLine, 0.65f);
		DrawLine(new Vector2(wellRect.Position.X + 2, wellCenter.Y), new Vector2(wellRect.End.X - 2, wellCenter.Y), gridColor, 1f);
		DrawLine(new Vector2(wellCenter.X, wellRect.Position.Y + 2), new Vector2(wellCenter.X, wellRect.End.Y - 2), gridColor, 1f);

		if (Blueprint is { Mosaic: var mosaic } && mosaic != default)
			MosaicArt.Draw(this, wellRect.Grow(-3), mosaic);
		else
		{
			var iconSize = ((Vector2)(def.Size * FactoryBoard.CellSize)).Min(wellRect.Size - Vector2.One * 6);
			FactoryBoard.DrawMachine(this, Kind, new Rect2(wellCenter - iconSize * 0.5f, iconSize), 0);
		}

		// Use the catalog name so resource variants remain distinguishable.
		DrawString(
			StyleManager.Instance.UiBoldFont,
			new Vector2(4, topY + 65),
			_title,
			HorizontalAlignment.Center,
			TitleWidth,
			_titleFontSize,
			StyleManager.Instance.InkPrimary);

		if (_materials != null) _materials.Position = new Vector2(0, topY + MaterialsTop);
		var priceRect = new Rect2(4, topY + MaterialsTop + ConstructionMaterials.SlotSide + 2, CardWidth - 8, 18);

		var style = StyleManager.Instance;
		style.DrawRecessedWell(this, priceRect, _hasFunds ? null : style.SignalCoralBacking,
			_hasFunds ? null : style.SignalCoral.Darkened(0.4f));
		if (!_hasFunds)
			style.DrawHazardHatching(this, priceRect.Grow(-2f), new Color(style.SignalCoral, 0.18f), 8f, 2f);
		DrawString(style.MonoBoldFont, new Vector2(priceRect.Position.X, priceRect.Position.Y + 13f),
			Disabled ? L10n.Text("不可放置") : $"¥{PlacementPrice}", HorizontalAlignment.Center, priceRect.Size.X, style.SizeMicroTag,
			Disabled ? style.InkMuted : _hasFunds ? style.SignalAmber : style.SignalCoral);
	}
}
