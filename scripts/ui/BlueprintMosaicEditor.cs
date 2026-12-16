#nullable enable
using System;
using Godot;

public partial class BlueprintMosaicEditor : GridContainer
{
	private static PackedScene? _prefab;
	private static Theme? _tileTheme;
	private static Theme? _quadrantTheme;
	private static readonly string[] Quadrants = ["左上", "右上", "左下", "右下"];
	private readonly Button[] _buttons = new Button[4];
	private BlueprintMosaic _mosaic;
	private int _editingQuadrant;
	internal event Action<SearchDropdown>? PickerCreated;

	internal static BlueprintMosaicEditor Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint_mosaic_editor.tscn")).Instantiate<BlueprintMosaicEditor>();

	internal BlueprintMosaic Mosaic
	{
		get => _mosaic;
		set
		{
			_mosaic = value;
			QueueRedraw();
			for (int i = 0; i < _buttons.Length; i++)
				if (_buttons[i] != null) Refresh(i);
		}
	}

	public override void _Ready()
	{
		var picker = SearchDropdown.Create(Populate, 5, "搜索图像名称", refreshOnCatalogChange: true, heading: "选择拼图图像");
		PickerCreated?.Invoke(picker);
		AddChild(picker);
		for (int i = 0; i < _buttons.Length; i++)
		{
			int quadrant = i;
			var button = _buttons[i] = new Button
			{
				Name = $"Quadrant{i}", CustomMinimumSize = Vector2.One * 30,
				MouseDefaultCursorShape = CursorShape.PointingHand,
				Theme = _quadrantTheme ??= CreateQuadrantTheme()
			};
			AddChild(button);
			button.Pressed += () =>
			{
				_editingQuadrant = quadrant;
				picker.OpenFor(button);
			};
			Refresh(i);
		}
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady())
			for (int i = 0; i < _buttons.Length; i++) Refresh(i);
	}

	public override void _Draw() => MosaicArt.Draw(this, new Rect2(Vector2.Zero, Size), _mosaic, markEmpty: true);

	private void Populate(SearchDropdown menu)
	{
		var clear = MakeTile("Clear", 40);
		clear.TooltipText = "清除图像";
		clear.Draw += () => DrawTile(clear, null, "×");
		menu.AddOption(clear, () => Choose(null));
		foreach (var (id, tile) in MosaicArt.Tiles)
		{
			var button = MakeTile("Tile_" + id.Replace(':', '_'), 40);
			button.TooltipText = tile.Name;
			button.Draw += () => DrawTile(button, id, "");
			menu.AddOption(button, () => Choose(id), tile.Name, id);
		}

		void Choose(string? id)
		{
			Mosaic = _mosaic.With(_editingQuadrant, id);
		}
	}

	private void Refresh(int quadrant)
	{
		var button = _buttons[quadrant];
		string name = MosaicArt.TryGet(_mosaic.At(quadrant), out var tile) ? tile.Name : L10n.Text("未选图像");
		button.TooltipText = $"{L10n.Text(Quadrants[quadrant])} · {name}";
	}

	private static Button MakeTile(string name, int size) => new()
	{
		Name = name, CustomMinimumSize = Vector2.One * size, SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
		TextureFilter = TextureFilterEnum.Nearest, MouseDefaultCursorShape = CursorShape.PointingHand,
		Theme = _tileTheme ??= CreateTileTheme()
	};

	private static Theme CreateQuadrantTheme()
	{
		var style = StyleManager.Instance;
		var theme = new Theme();
		theme.SetStylebox("normal", "Button", new StyleBoxEmpty());
		theme.SetStylebox("focus", "Button", style.MakeFlatBox(new Color(style.SignalCyan, .08f), Colors.Transparent, 0, 0, 0));
		theme.SetStylebox("hover", "Button", style.MakeFlatBox(new Color(style.SignalCyan, .14f), Colors.Transparent, 0, 0, 0));
		theme.SetStylebox("pressed", "Button", style.MakeFlatBox(new Color(style.SignalCyan, .24f), Colors.Transparent, 0, 0, 0));
		return theme;
	}

	private static Theme CreateTileTheme()
	{
		var style = StyleManager.Instance;
		var theme = new Theme();
		theme.SetStylebox("normal", "Button", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 0, 0));
		theme.SetStylebox("hover", "Button", style.MakeFlatBox(style.SurfaceHover, style.SignalCyan, 1, 0, 0));
		theme.SetStylebox("pressed", "Button", style.MakeFlatBox(style.SurfaceActive, style.SignalCyan, 1, 0, 0));
		var focus = style.MakeFlatBox(Colors.Transparent, style.SignalCyan, 1, 0, 0);
		focus.DrawCenter = false;
		theme.SetStylebox("focus", "Button", focus);
		return theme;
	}

	private static void DrawTile(Button button, string? id, string emptyMark)
	{
		if (MosaicArt.TryGet(id, out var tile))
			tile.Draw(button, new Rect2(Vector2.Zero, button.Size).Grow(-3));
		else if (emptyMark.Length != 0)
		{
			var style = StyleManager.Instance;
			var font = style.MonoBoldFont;
			const int size = 16;
			float baseline = (button.Size.Y + font.GetAscent(size) - font.GetDescent(size)) / 2;
			button.DrawString(font, new Vector2(0, baseline), emptyMark, HorizontalAlignment.Center, button.Size.X, size, style.InkSecondary);
		}
	}
}
