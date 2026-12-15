#nullable enable
using Godot;

/// <summary>
/// 92x110 Tactile Blueprint building module card:
/// - Raised keycap body with top-right 4px 45-degree chamfer, 2px top bevel highlight, 2px bottom dark thickness
/// - Hover micro-float (-2px) and SignalCyan rim; Pressed physical sink (+2px)
/// - Top micro tags: footprint size (e.g. 1x1) and numeric shortcut key
/// - Recessed blueprint preview well with a center crosshair and undimmed machine art
/// - Centered building title, reduced to fit the card width when needed
/// - Bottom semantic price slot: funds and required uploaded engines with affordability feedback
/// </summary>
public partial class BuildCard : Button
{
	public const int CardWidth = 92;
	public const int CardHeight = 110;
	private const int TitleWidth = CardWidth - 8;

	public BuildingKind Kind { get; init; }
	internal BoxBlueprint? Blueprint { get; init; }
	internal Credits PlacementPrice => Definition.PlacementPrice + (Blueprint?.Compiled.InstallationCost ?? 0);
	internal EngineStock RequiredEngines => FactoryWorld.PlacementEngines(Definition, Blueprint);
	internal string PlacementCostText => WorkshopHud.PlacementCostText(PlacementPrice, RequiredEngines);
	public int SlotNumber { get; init; }

	private bool _affordable = true;
	private BuildingDefinition? _definition;
	private long _definitionRevision = -1;
	private int _titleFontSize;
	private string Title => Blueprint?.Name ?? Definition.Name;
	private BuildingDefinition Definition
	{
		get
		{
			long revision = PrototypeCatalog.Revision;
			if (_definition == null || _definitionRevision != revision)
			{
				_definition = MachineManager.Instance.Create(Kind);
				_definitionRevision = revision;
				var style = StyleManager.Instance;
				_titleFontSize = style.SizeLabelControl;
				string title = Blueprint?.Name ?? _definition.Name;
				while (_titleFontSize > 1 && style.UiBoldFont.GetStringSize(title, fontSize: _titleFontSize).X > TitleWidth)
					_titleFontSize--;
			}
			return _definition;
		}
	}
	public bool Affordable
	{
		get => _affordable;
		set
		{
			if (_affordable == value) return;
			_affordable = value;
			QueueRedraw();
		}
	}

	public override void _Ready()
	{
		Flat = true;
		TextureFilter = TextureFilterEnum.Nearest;
		CustomMinimumSize = new Vector2(CardWidth, CardHeight + 4);
		FocusMode = FocusModeEnum.None;
		MouseDefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.PointingHand;

		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public override void _Draw()
	{
		var def = Definition;
		var engines = RequiredEngines;
		bool showEngines = !Disabled && engines.Total > 0;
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

		// 1. Top micro header: footprint size on left, slot index badge on right
		string footprintText = $"{def.Size.X}×{def.Size.Y}";
		DrawString(
			StyleManager.Instance.MonoBoldFont,
			new Vector2(6, topY + 13),
			footprintText,
			HorizontalAlignment.Left,
			36,
			10,
			StyleManager.Instance.InkSecondary);

		if (SlotNumber > 0)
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
		var wellRect = new Rect2((CardWidth - 56) * 0.5f, topY + 16, 56, showEngines ? 41 : 54);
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
			new Vector2(4, topY + (showEngines ? 71 : 84)),
			Title,
			HorizontalAlignment.Center,
			TitleWidth,
			_titleFontSize,
			StyleManager.Instance.InkPrimary);

		// Engine costs need a second line below the funds price.
		float priceHeight = showEngines ? 30f : 18f;
		float priceBottomMargin = pressed ? 2f : 4f;
		var priceRect = new Rect2(
			4f,
			cardRect.End.Y - priceHeight - priceBottomMargin,
			CardWidth - 8f,
			priceHeight);

		var style = StyleManager.Instance;
		style.DrawRecessedWell(this, priceRect, _affordable ? null : style.SignalCoralBacking,
			_affordable ? null : style.SignalCoral.Darkened(0.4f));
		if (!_affordable)
			style.DrawHazardHatching(this, priceRect.Grow(-2f), new Color(style.SignalCoral, 0.18f), 8f, 2f);
		DrawString(style.MonoBoldFont, new Vector2(priceRect.Position.X, priceRect.Position.Y + 13f),
			Disabled ? "不可放置" : $"¥{PlacementPrice}", HorizontalAlignment.Center, priceRect.Size.X,
			style.SizeMicroTag, Disabled ? style.InkMuted : _affordable ? style.SignalAmber : style.SignalCoral);
		if (showEngines)
		{
			string engineText = WorkshopHud.EngineCostText(engines);
			int engineFontSize = style.SizeMicroTag;
			while (engineFontSize > 1 && style.UiBoldFont.GetStringSize(engineText, fontSize: engineFontSize).X > priceRect.Size.X)
				engineFontSize--;
			DrawString(style.UiBoldFont, new Vector2(priceRect.Position.X, priceRect.Position.Y + 25f),
				engineText, HorizontalAlignment.Center, priceRect.Size.X, engineFontSize,
				_affordable ? style.SignalAmber : style.SignalCoral);
		}
	}
}
