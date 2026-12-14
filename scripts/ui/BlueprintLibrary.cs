#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal sealed partial class BlueprintLibrary : VBoxContainer
{
	private const int Columns = 4;
	private readonly Action<BoxBlueprint> _select;
	private readonly Func<BoxBlueprint, bool> _filter;
	private readonly bool _showPrice;
	private readonly string _emptyText;
	private Tree _tree = null!;
	private GridContainer _grid = null!;
	private Label _empty = null!;
	private readonly PlacedBuilding _shell;
	private int _folderCount = -1;
	private string? _folderId;

	internal BlueprintLibrary(Action<BoxBlueprint> select, PlacedBuilding shell,
		Func<BoxBlueprint, bool> filter, bool showPrice, string emptyText)
	{
		_select = select;
		_shell = shell;
		_filter = filter;
		_showPrice = showPrice;
		_emptyText = emptyText;
		_folderId = BlueprintManager.Instance.Get(shell.BlueprintId)?.FolderId;
	}

	public override void _EnterTree() => BlueprintManager.Instance.BlueprintsChanged += Refresh;

	public override void _ExitTree() => BlueprintManager.Instance.BlueprintsChanged -= Refresh;

	public override void _Ready()
	{
		var style = StyleManager.Instance;
		AddThemeConstantOverride("separation", 4);
		_tree = new Tree
		{
			Name = "FolderTree",
			CustomMinimumSize = new Vector2(0, 72),
			ScrollHorizontalEnabled = false
		};
		_tree.AddThemeFontOverride("font", style.UiFont);
		_tree.AddThemeFontSizeOverride("font_size", style.SizeBodyMeta);
		_tree.AddThemeStyleboxOverride("panel", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 2, 2));
		_tree.AddThemeStyleboxOverride("selected", style.MakeFlatBox(style.SurfaceActive, style.SignalCyan, 1, 0, 0));
		_tree.AddThemeStyleboxOverride("selected_focus", style.MakeFlatBox(style.SurfaceActive, style.SignalCyan, 1, 0, 0));
		_tree.SetColumnClipContent(0, true);
		_tree.ItemSelected += () =>
		{
			var metadata = _tree.GetSelected().GetMetadata(0);
			_folderId = metadata.VariantType == Variant.Type.Nil ? null : metadata.AsString();
			RefreshCards();
		};
		AddChild(_tree);

		_empty = new Label { Text = _emptyText, AutowrapMode = TextServer.AutowrapMode.WordSmart };
		_empty.AddThemeFontOverride("font", style.UiFont);
		_empty.AddThemeFontSizeOverride("font_size", style.SizeBodyMeta);
		_empty.AddThemeColorOverride("font_color", style.InkMuted);
		AddChild(_empty);

		_grid = new GridContainer { Name = "BlueprintGrid", Columns = Columns, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_grid.AddThemeConstantOverride("h_separation", 4);
		_grid.AddThemeConstantOverride("v_separation", 4);
		AddChild(_grid);
		Refresh();
	}

	private void Refresh()
	{
		if (_grid == null) return;
		var folders = BlueprintManager.Instance.Folders;
		if (_folderCount != folders.Count)
		{
			_folderCount = folders.Count;
			RebuildTree(folders);
		}
		RefreshCards();
	}

	private void RebuildTree(IReadOnlyCollection<BlueprintFolder> folders)
	{
		_tree.Clear();
		var root = _tree.CreateItem();
		root.SetText(0, "根目录");
		var byParent = folders.ToLookup(folder => folder.ParentId);
		var selected = root;
		AddChildren(root, null);
		if (selected == root) _folderId = null;
		selected.Select(0);
		_tree.ScrollToItem(selected);

		void AddChildren(TreeItem parent, string? id)
		{
			foreach (var folder in byParent[id])
			{
				var child = _tree.CreateItem(parent);
				child.SetText(0, folder.Name);
				child.SetTooltipText(0, folder.Name);
				child.SetMetadata(0, folder.Id);
				if (folder.Id == _folderId) selected = child;
				AddChildren(child, folder.Id);
			}
		}
	}

	private void RefreshCards()
	{
		while (_grid.GetChildCount() > 0)
		{
			var child = _grid.GetChild(0);
			_grid.RemoveChild(child);
			child.QueueFree();
		}

		var manager = BlueprintManager.Instance;
		foreach (var blueprint in manager.GetAll())
		{
			if (blueprint.FolderId != _folderId || !_filter(blueprint)) continue;
			bool installed = _shell.BlueprintId == blueprint.Id && _shell.Box?.Definition.Revision == blueprint.Compiled.Revision;
			var engines = installed ? default : FactoryWorld.BlueprintRebindEngines(_shell.Box?.Definition, blueprint.Compiled);
			var card = new BlueprintLibraryCard(blueprint, showPrice: _showPrice, engines: engines);
			card.SetActive(installed);
			card.Pressed += () => _select(blueprint);
			_grid.AddChild(card);
		}
		int count = _grid.GetChildCount();
		_empty.Visible = count == 0;
		_grid.Visible = count != 0;
		for (int i = count; count != 0 && i % Columns != 0; i++)
			_grid.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
	}
}
