#nullable enable
using Godot;

/// <summary>Building or favorite blueprint with a fixed preview, name, materials row and funds bar.</summary>
public partial class BuildCard : Button
{
	public const int CardWidth = 104;
	public const int CardHeight = 126;

	private static PackedScene? _scene;
	internal static BuildCard Create(BuildingKind kind, int slotNumber = 0, BoxBlueprint? blueprint = null)
	{
		var card = (_scene ??= GD.Load<PackedScene>("res://scene/prefab/hud/build_card.tscn")).Instantiate<BuildCard>();
		(card.Kind, card.SlotNumber, card.Blueprint) = (kind, slotNumber, blueprint);
		return card;
	}
	public BuildingKind Kind { get; private set; }
	internal BoxBlueprint? Blueprint { get; private set; }
	private Control _content = null!, _preview = null!;
	private Label _shortcut = null!, _title = null!, _price = null!;
	internal Credits PlacementPrice => Definition.PlacementPrice + (Blueprint?.Compiled.InstallationCost ?? 0);
	internal InstallationParts RequiredParts => FactoryWorld.PlacementParts(Definition, Blueprint);
	internal string PlacementCostText => WorkshopHud.PlacementCostText(PlacementPrice, RequiredParts);
	public int SlotNumber { get; private set; }

	private bool _hasFunds = true;
	private InstallationParts _available;
	private ConstructionMaterials? _materials;
	private BuildingDefinition? _definition;
	private long _definitionRevision = -1;
	private long _labelRevision = -1;
	private int _baseTitleSize;
	private Color _shortcutIdle, _priceNormal;
	private BuildingDefinition Definition
	{
		get
		{
			long revision = PrototypeCatalog.Revision;
			if (_definition == null || _definitionRevision != revision)
			{
				_definition = MachineManager.Instance.Create(Kind);
				_definitionRevision = revision;
			}
			return _definition;
		}
	}
	internal void SetResources(bool hasFunds, InstallationParts available)
	{
		_available = available;
		_materials?.DisplayQuote(RequiredParts, available);
		if (_hasFunds == hasFunds) return;
		_hasFunds = hasFunds;
		QueueRedraw();
		if (_price != null) UpdatePrice();
	}

	public override void _Ready()
	{
		_content = GetNode<Control>("Content");
		_preview = _content.GetNode<Control>("Preview");
		_shortcut = _content.GetNode<Label>("Shortcut");
		_title = _content.GetNode<Label>("Title");
		_baseTitleSize = _title.GetThemeFontSize("font_size");
		_price = _content.GetNode<Label>("Price");
		_shortcutIdle = _shortcut.GetThemeColor("font_color");
		_priceNormal = _price.GetThemeColor("font_color");
		_materials = _content.GetNode<ConstructionMaterials>("RequiredItems");
		_materials.DisplayQuote(RequiredParts, _available);
		float width = _materials.GetCombinedMinimumSize().X;
		if (width > CardWidth) _materials.Scale = Vector2.One * (CardWidth / width);
		_shortcut.Visible = SlotNumber is > 0 and <= 10;
		_shortcut.Text = $"[{SlotNumber % 10}]";
		if (Disabled) MouseDefaultCursorShape = CursorShape.Arrow;

		MouseEntered += UpdateHover;
		MouseExited += UpdateHover;
		ButtonDown += QueueRedraw;
		ButtonUp += QueueRedraw;
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged) return;
		_labelRevision = -1;
		QueueRedraw();
	}

	private void UpdateHover()
	{
		_shortcut.AddThemeColorOverride("font_color", IsHovered() ? StyleManager.Instance.SignalCyan : _shortcutIdle);
		QueueRedraw();
	}

	private void UpdatePrice()
	{
		_price.Text = Disabled ? "ui.cannot_place" : $"¥{PlacementPrice}";
		_price.AddThemeColorOverride("font_color", Disabled ? StyleManager.Instance.InkMuted : _hasFunds ? _priceNormal : StyleManager.Instance.SignalCoral);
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
		_content.Position = new Vector2(0, topY);

		// Recessed blueprint preview well.
		var wellRect = new Rect2(_content.Position + _preview.Position, _preview.Size);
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

		if (_labelRevision != _definitionRevision)
		{
			_labelRevision = _definitionRevision;
			string displayTitle = Blueprint?.DisplayName ?? def.Name;
			_title.Text = displayTitle;
			var font = _title.GetThemeFont("font");
			int size = _baseTitleSize;
			float width = _title.OffsetRight - _title.OffsetLeft;
			while (size > 1 && font.GetStringSize(displayTitle, fontSize: size).X > width) size--;
			_title.AddThemeFontSizeOverride("font_size", size);
			UpdatePrice();
		}
		var priceRect = new Rect2(_content.Position + _price.Position, _price.Size);

		var style = StyleManager.Instance;
		style.DrawRecessedWell(this, priceRect, _hasFunds ? null : style.SignalCoralBacking,
			_hasFunds ? null : style.SignalCoral.Darkened(0.4f));
		if (!_hasFunds)
			style.DrawHazardHatching(this, priceRect.Grow(-2f), new Color(style.SignalCoral, 0.18f), 8f, 2f);
	}
}
