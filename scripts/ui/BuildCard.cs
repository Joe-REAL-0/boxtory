#nullable enable
using Godot;

/// <summary>
/// 92x110 Tactile Blueprint building module card:
/// - Raised keycap body with top-right 4px 45-degree chamfer, 2px top bevel highlight, 2px bottom dark thickness
/// - Hover micro-float (-2px) and SignalCyan rim; Pressed physical sink (+2px)
/// - Top micro tags: footprint size (e.g. 1x1) and numeric shortcut key
/// - 52x52 recessed blueprint preview well with center crosshair and un-dimmed 1:1 nearest-neighbor machine art
/// - Centered 13px building title
/// - Bottom 20px semantic price slot: affordable SignalAmber vs. unaffordable SignalCoral + 45-degree hazard stripes
/// </summary>
public partial class BuildCard : Button
{
	public const int CardWidth = 92;
	public const int CardHeight = 110;

	public BuildingKind Kind { get; init; }
	public int SlotNumber { get; init; }

	private bool _affordable = true;
	private BuildingDefinition? _definition;
	private long _definitionRevision = -1;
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
		MouseDefaultCursorShape = CursorShape.PointingHand;

		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public override void _Draw()
	{
		long revision = PrototypeCatalog.Revision;
		if (_definition == null || _definitionRevision != revision)
		{
			_definition = MachineManager.Instance.Create(Kind);
			_definitionRevision = revision;
		}
		var def = _definition;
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
			StyleManager.Instance.InkMuted);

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
				hovered ? StyleManager.Instance.SignalCyan : StyleManager.Instance.InkMuted);
		}

		// 2. 52x52 Recessed blueprint preview well (with 56x56 outer housing so 52x52 art breathes cleanly)
		var wellRect = new Rect2((CardWidth - 56) * 0.5f, topY + 16, 56, 54);
		StyleManager.Instance.DrawRecessedWell(this, wellRect);

		// Subtle center blueprint crosshair inside preview well
		var wellCenter = wellRect.GetCenter();
		var gridColor = new Color(StyleManager.Instance.BoardGridLine, 0.65f);
		DrawLine(new Vector2(wellRect.Position.X + 2, wellCenter.Y), new Vector2(wellRect.End.X - 2, wellCenter.Y), gridColor, 1f);
		DrawLine(new Vector2(wellCenter.X, wellRect.Position.Y + 2), new Vector2(wellCenter.X, wellRect.End.Y - 2), gridColor, 1f);

		// 1:1 native 52x52 sprite preview (or crisp 44x44 for 32px belt) - NEVER dimmed when unaffordable!
		float iconSide = Kind == BuildingKind.Belt ? 40f : 48f;
		var iconRect = new Rect2(
			Mathf.Round(wellCenter.X - iconSide * 0.5f),
			Mathf.Round(wellCenter.Y - iconSide * 0.5f),
			iconSide,
			iconSide);
		FactoryBoard.DrawMachine(this, Kind, iconRect, 0, false);

		// 3. Building title (13px Medium InkPrimary centered)
		string displayName = def.Name == "木材资源箱" ? "资源箱" : def.Name;
		DrawString(
			StyleManager.Instance.UiBoldFont,
			new Vector2(4, topY + 84),
			displayName,
			HorizontalAlignment.Center,
			CardWidth - 8,
			StyleManager.Instance.SizeLabelControl,
			StyleManager.Instance.InkPrimary);

		// 4. Bottom 20px price slot inside card bottom
		float priceHeight = 18f;
		float priceBottomMargin = pressed ? 2f : 4f;
		var priceRect = new Rect2(
			4f,
			cardRect.End.Y - priceHeight - priceBottomMargin,
			CardWidth - 8f,
			priceHeight);

		if (_affordable)
		{
			DrawRect(priceRect, StyleManager.Instance.SurfaceRecessed);
			DrawRect(new Rect2(priceRect.Position.X, priceRect.Position.Y, priceRect.Size.X, 1f), StyleManager.Instance.BorderStruct);
			DrawString(
				StyleManager.Instance.MonoBoldFont,
				new Vector2(priceRect.Position.X, priceRect.Position.Y + 13f),
				$"¥{def.PlacementPrice}",
				HorizontalAlignment.Center,
				priceRect.Size.X,
				StyleManager.Instance.SizeMicroTag,
				StyleManager.Instance.SignalAmber);
		}
		else
		{
			DrawRect(priceRect, StyleManager.Instance.SignalCoralBacking);
			StyleManager.Instance.DrawHazardHatching(this, priceRect, new Color(StyleManager.Instance.SignalCoral, 0.28f), 8f, 2f);
			DrawRect(priceRect, new Color(StyleManager.Instance.SignalCoral, 0.55f), false, 1f);
			DrawString(
				StyleManager.Instance.MonoBoldFont,
				new Vector2(priceRect.Position.X, priceRect.Position.Y + 13f),
				$"¥{def.PlacementPrice}",
				HorizontalAlignment.Center,
				priceRect.Size.X,
				StyleManager.Instance.SizeMicroTag,
				StyleManager.Instance.SignalCoral);
		}
	}
}
