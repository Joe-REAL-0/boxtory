#nullable enable
using System.Globalization;
using Godot;

/// <summary>Bottom placement readout showing every switchable variant as a contiguous square tile.</summary>
internal sealed partial class BuildingVariantStrip : Control
{
	private const float BoxSize = 48f;
	private BuildingKind? _kind;
	private int _count, _selected;

	internal void ShowVariants(BuildingKind kind, int selectedVariant, int count)
	{
		if (_kind == kind && _selected == selectedVariant && _count == count) return;
		_kind = kind;
		_selected = selectedVariant;
		_count = count;
		CustomMinimumSize = new Vector2(BoxSize * count, BoxSize);
		Size = CustomMinimumSize;
		Visible = count > 1;
		QueueRedraw();
	}

	internal void HideVariants()
	{
		if (_kind == null && _count == 0) return;
		_kind = null;
		_count = 0;
		Visible = false;
		QueueRedraw();
	}

	public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) QueueRedraw();
	}

	public override void _Draw()
	{
		if (_kind is not { } kind || _count <= 0) return;
		var style = StyleManager.Instance;
		for (int i = 0; i < _count; i++)
		{
			var rect = new Rect2(i * BoxSize, 0, BoxSize, BoxSize);
			bool selected = i == _selected;
			DrawRect(rect, selected ? style.SurfaceActive : style.SurfaceKeycap);
			var definition = MachineManager.Instance.Create(kind, i);
			FactoryBoard.DrawMachine(this, kind, new Rect2(rect.Position + new Vector2(10, 4), new Vector2(28, 28)), 0, variant: i);
			DrawString(style.UiFont, new Vector2(rect.Position.X, rect.Position.Y + BoxSize - 6f),
				VariantLabel(kind, definition, i), HorizontalAlignment.Center, BoxSize, style.SizeMicroTag,
				selected ? style.InkPrimary : style.InkSecondary);
			if (selected) DrawRect(rect.Grow(-1f), Colors.White, false, 2f);
			else DrawRect(rect.Grow(-0.5f), style.BorderStruct, false, 1f);
		}
	}

	private static string VariantLabel(BuildingKind kind, BuildingDefinition definition, int variant)
	{
		if (BuildingDefinition.HasCornerLayout(kind))
			return L10n.Text(variant == 0 ? "ui.variant_straight" : "ui.variant_corner");
		if (definition.SourceItemId != null && definition.InitialItems.Count > 0)
			return definition.InitialItems[0].Amount.ToString(CultureInfo.InvariantCulture);
		if (kind == BuildingKind.Crossing) return L10n.Format("ui.variant_route", variant + 1);
		return (variant + 1).ToString(CultureInfo.InvariantCulture);
	}
}
