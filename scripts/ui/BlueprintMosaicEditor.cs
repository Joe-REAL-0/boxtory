#nullable enable
using System;
using Godot;

[Tool]
public partial class BlueprintMosaicEditor : GridContainer
{
	private static PackedScene? _prefab;
	private static PackedScene? _tilePrefab, _clearPrefab;
	private readonly Button[] _buttons = new Button[4];
	private BlueprintMosaic _mosaic;
	private int _editingQuadrant;
	internal SearchDropdown Picker => GetNode<SearchDropdown>("MosaicPicker");

	internal static BlueprintMosaicEditor Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_mosaic_editor.tscn")).Instantiate<BlueprintMosaicEditor>();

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

	public override void _EnterTree()
	{
		if (!Engine.IsEditorHint()) Picker.BindOptions(Populate, refreshOnCatalogChange: true);
	}
	public override void _Ready()
	{
		if (Engine.IsEditorHint()) return;
		var picker = Picker;
		for (int i = 0; i < _buttons.Length; i++)
		{
			int quadrant = i;
			var button = _buttons[i] = GetNode<Button>($"Quadrant{i}");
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
		if (what != NotificationTranslationChanged || !IsNodeReady() || Engine.IsEditorHint()) return;
		for (int i = 0; i < _buttons.Length; i++) Refresh(i);
	}

	public override void _Draw()
	{
		var rect = new Rect2(Vector2.Zero, Size);
		if (_buttons[0] == null) MosaicArt.Draw(this, rect, _mosaic);
		else MosaicArt.DrawGrid(this, rect, _mosaic);
	}

	private void Populate(SearchDropdown menu)
	{
		var clear = (_clearPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_mosaic_clear.tscn")).Instantiate<Button>();
		menu.AddOption(clear, () => Choose(null));
		foreach (var (id, tile) in MosaicArt.Tiles)
		{
			var button = (_tilePrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_mosaic_tile.tscn")).Instantiate<Button>();
			button.Name = "Tile_" + id.Replace(':', '_');
			string name = tile.Name;
			button.TooltipText = name;
			button.Draw += () => tile.Draw(button, new Rect2(Vector2.Zero, button.Size).Grow(-3));
			menu.AddOption(button, () => Choose(id), name, id);
		}

		void Choose(string? id)
		{
			Mosaic = _mosaic.With(_editingQuadrant, id);
		}
	}

	private void Refresh(int quadrant)
	{
		var button = _buttons[quadrant];
		bool hasImage = MosaicArt.TryGet(_mosaic.At(quadrant), out var tile);
		button.GetNode<Label>("EmptyMark").Visible = !hasImage;
		string name = hasImage ? tile.Name : L10n.Text(button.GetMeta("empty").AsString());
		button.TooltipText = $"{button.Atr(button.AccessibilityName)} · {name}";
	}
}
