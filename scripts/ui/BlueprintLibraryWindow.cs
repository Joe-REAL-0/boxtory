#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal sealed partial class BlueprintLibraryWindow : Control
{
	private static PackedScene? _prefab, _spacerPrefab, _dragPreviewPrefab;
	private Action<BoxBlueprint> _open = null!;
	private Action<string, string, string>? _renamed;
	private Action<BlueprintDeletion>? _delete;
	private Func<BoxBlueprint, bool>? _filter;
	private bool _showPrice;
	private PlacedBuilding? _shell;
	private bool CanManage => !_showAll;
	private ScrollContainer _scroll = null!;
	private GridContainer _grid = null!;
	private Label _location = null!, _count = null!, _empty = null!, _detailsHint = null!, _metadata = null!;
	private Label _heading = null!, _deleteMessage = null!;
	private string _libraryTitle = "", _previewCaption = "", _emptyHint = "", _favoriteOff = "";
	private VBoxContainer _blueprintDetails = null!;
	private Control _mosaicPreview = null!, _folderDialog = null!, _deleteDialog = null!, _fileTools = null!, _detailsActions = null!;
	private Control _mainOverlay = null!;
	private LineEdit _nameInput = null!, _folderInput = null!;
	private BlueprintActionButton _up = null!, _root = null!, _preview = null!, _cut = null!, _copy = null!, _paste = null!, _rename = null!, _favorite = null!, _create = null!, _deleteButton = null!, _cancelDelete = null!;
	private BlueprintActionButton _close = null!, _cancelFolder = null!;
	private string? _folderId, _selectionAnchor, _selectedFolderId;
	private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
	private BlueprintDeletion? _pendingDelete;
	private bool _showAll;
	private (HashSet<string> Ids, bool Cut)? _clipboard;
	internal string? FolderId => _folderId;

	internal void BindLibrary(Action<BoxBlueprint> open, Action<string, string, string> renamed, Action<BlueprintDeletion> delete, Func<BoxBlueprint, bool>? filter = null)
	{
		_open = open;
		_renamed = renamed;
		_delete = delete;
		_filter = filter;
	}

	internal static BlueprintLibraryWindow Create(Action<BoxBlueprint> choose, Func<BoxBlueprint, bool> filter, bool showPrice,
		Action<string, string, string> renamed, Action<BlueprintDeletion> delete)
	{
		var window = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_library_window.tscn")).Instantiate<BlueprintLibraryWindow>();
		window.Name = "BoxBlueprintBrowser";
		window.BindLibrary(choose, renamed, delete, filter);
		window._showPrice = showPrice;
		return window;
	}

	public override void _EnterTree() => BlueprintManager.Instance.BlueprintsChanged += OnLibraryChanged;
	public override void _ExitTree() => BlueprintManager.Instance.BlueprintsChanged -= OnLibraryChanged;

	public override void _Ready()
	{
		_mainOverlay = GetNode<Control>("%Browser");
		_folderDialog = GetNode<Control>("%BlueprintFolderDialog");
		_deleteDialog = GetNode<Control>("%BlueprintDeleteDialog");
		_fileTools = GetNode<Control>("%FileTools");
		_detailsActions = GetNode<Control>("%DetailsActions");
		_mosaicPreview = GetNode<Control>("%MosaicPreview");
		_blueprintDetails = GetNode<VBoxContainer>("%BlueprintDetails");
		_grid = GetNode<GridContainer>("%BlueprintBrowserGrid");
		_scroll = GetNode<ScrollContainer>("%BlueprintBrowserScroll");
		StyleManager.Instance.StyleScrollContainer(_scroll);
		_nameInput = GetNode<LineEdit>("%LibraryBlueprintName");
		_folderInput = GetNode<LineEdit>("%BlueprintFolderName");
		_empty = GetNode<Label>("%Empty");
		_location = GetNode<Label>("%Location");
		_heading = GetNode<Label>("%Heading");
		_count = GetNode<Label>("%Count");
		_metadata = GetNode<Label>("%Metadata");
		_detailsHint = GetNode<Label>("%DetailsHint");
		_deleteMessage = GetNode<Label>("%DeleteBlueprintMessage");

		_preview = BindButton("%PreviewAllBlueprints", TogglePreview);
		_close = BindButton("%CloseBlueprintLibrary", Close);
		_root = BindButton("%RootBlueprintFolder", () => Navigate(null));
		_up = BindButton("%ParentBlueprintFolder", () => Navigate(ParentFolder()));
		BindButton("%NewBlueprintFolder", OpenFolderDialog);
		_cut = BindButton("%CutBlueprint", () => PutOnClipboard(cut: true));
		_copy = BindButton("%CopyBlueprint", () => PutOnClipboard(cut: false));
		_paste = BindButton("%PasteBlueprint", Paste);
		_deleteButton = BindButton("%DeleteSelectedBlueprint", RequestDelete);
		_rename = BindButton("%RenameBlueprint", Rename);
		_favorite = BindButton("%FavoriteBlueprint", ToggleFavorite);
		_cancelFolder = BindButton("%CancelCreateBlueprintFolder", _folderDialog.Hide);
		_create = BindButton("%ConfirmCreateBlueprintFolder", CreateFolder);
		_cancelDelete = BindButton("%CancelDeleteBlueprint", CancelDelete);
		BindButton("%ConfirmDeleteBlueprint", ConfirmDelete);
		_libraryTitle = _heading.Text;
		_previewCaption = _preview.Text;
		_emptyHint = _detailsHint.Text;
		_favoriteOff = _favorite.Text;
		EnableDrop(_root, () => null);
		EnableDrop(_up, ParentFolder, () => _folderId != null);
		_mosaicPreview.Draw += () =>
		{
			if (SelectedBlueprint() is { } bp) MosaicArt.Draw(_mosaicPreview, new Rect2(Vector2.Zero, _mosaicPreview.Size), bp.Mosaic);
		};
		_nameInput.TextChanged += _ => UpdateActions();
		_nameInput.TextSubmitted += _ => Rename();

		_folderInput.TextChanged += text => _create.SetDisabledState(string.IsNullOrWhiteSpace(text));
		_folderInput.TextSubmitted += _ => CreateFolder();
		_folderDialog.VisibilityChanged += UpdateModalFocus;
		_deleteDialog.VisibilityChanged += UpdateModalFocus;
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady() && IsVisibleInTree() && SelectedBlueprint() is { } bp)
		{
			if (!_nameInput.HasFocus()) _nameInput.Text = bp.DisplayName;
			RefreshMetadata(bp);
		}
	}

	internal void Open(PlacedBuilding? shell = null)
	{
		_shell = shell;
		if (shell != null) _clipboard = null;
		Show();
		_showAll = false;
		var selected = BlueprintManager.Instance.Get(shell?.BlueprintId);
		Navigate(selected?.FolderId);
		if (selected != null && (_filter?.Invoke(selected) ?? true)) Select(selected.Id, null);
		if (shell == null) TutorialManager.Instance.Report(TutorialGoal.OpenBlueprintLibrary);
	}

	internal void Close()
	{
		_folderDialog.Hide();
		CancelDelete();
		Hide();
		_shell = null;
	}

	internal Rect2? TutorialCloseTarget() => WorkshopHud.TutorialRect(_folderDialog.Visible ? _cancelFolder : _deleteDialog.Visible ? _cancelDelete : _close);

	internal Rect2? TutorialFavoriteTarget(string? preferredId)
	{
		if (!IsVisibleInTree() || _shell != null) return null;
		var manager = BlueprintManager.Instance;
		if (SelectedBlueprint() != null) return WorkshopHud.TutorialRect(_favorite);
		string? targetId = preferredId != null && manager.Get(preferredId) != null ? preferredId :
			manager.GetAll().FirstOrDefault(blueprint => !blueprint.IsFavorite)?.Id;
		if (targetId == null) return null;
		for (int i = 0, n = _grid.GetChildCount(); i < n; i++)
			if (_grid.GetChild(i) is BlueprintLibraryCard { IsFolder: false } card && card.EntryId == targetId)
				return WorkshopHud.TutorialScrollTarget(card, _scroll);
		return null;
	}

	internal Rect2? TutorialInstallTarget(string? blueprintId)
	{
		if (!IsVisibleInTree() || _shell == null) return null;
		var manager = BlueprintManager.Instance;
		for (int i = 0, n = _grid.GetChildCount(); i < n; i++)
		{
			if (_grid.GetChild(i) is not BlueprintLibraryCard { Disabled: false, IsFolder: false } card ||
				(blueprintId != null && card.EntryId != blueprintId) || manager.Get(card.EntryId) is not { } bp ||
				IsInstalled(bp) || ResearchManager.Instance.IsBlueprintLocked(bp)) continue;
			return WorkshopHud.TutorialScrollTarget(card, _scroll);
		}
		return !_showAll ? WorkshopHud.TutorialRect(_preview) : null;
	}

	public override void _Input(InputEvent @event)
	{
		if (!IsVisibleInTree() || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
		if (key.Keycode == Key.Escape && !GetViewport().GuiIsDragging())
		{
			GetViewport().SetInputAsHandled();
			if (_folderDialog.Visible) _folderDialog.Hide();
			else if (_deleteDialog.Visible) CancelDelete();
			else if (_showAll) TogglePreview();
			else Close();
			return;
		}
		if (!CanManage || _folderDialog.Visible || _deleteDialog.Visible || GetViewport().GuiIsDragging() || GetViewport().GuiGetFocusOwner() is LineEdit) return;
		if (key.Keycode == Key.Delete || (key.MetaPressed && key.Keycode == Key.Backspace))
		{
			GetViewport().SetInputAsHandled();
			RequestDelete();
			return;
		}
		if (!(key.CtrlPressed || key.MetaPressed)) return;
		switch (key.Keycode)
		{
			case Key.X: PutOnClipboard(cut: true); break;
			case Key.C: PutOnClipboard(cut: false); break;
			case Key.V: Paste(); break;
			default: return;
		}
		GetViewport().SetInputAsHandled();
	}

	private void TogglePreview()
	{
		_showAll = !_showAll;
		Navigate(_folderId);
	}

	private void Navigate(string? id)
	{
		_folderId = id;
		_selected.Clear();
		_selectionAnchor = _selectedFolderId = null;
		_scroll.ScrollVertical = 0;
		RefreshGrid();
		RefreshDetails();
	}

	private string? ParentFolder() => BlueprintManager.Instance.GetFolder(_folderId)?.ParentId;
	private BoxBlueprint? SelectedBlueprint() => _selected.Count == 1 ? BlueprintManager.Instance.Get(_selected.First()) : null;

	internal void OnLibraryChanged()
	{
		if (!IsVisibleInTree()) return;
		var manager = BlueprintManager.Instance;
		if (_clipboard is { } clip)
		{
			clip.Ids.RemoveWhere(id => manager.Get(id) == null);
			if (clip.Ids.Count == 0) _clipboard = null;
		}
		if (_selected.RemoveWhere(id => manager.Get(id) is not { } selected || (!_showAll && selected.FolderId != _folderId) || _filter?.Invoke(selected) == false) != 0)
			RefreshDetails();
		if (_selectionAnchor != null && (manager.Get(_selectionAnchor) is not { } anchor || anchor.FolderId != _folderId)) _selectionAnchor = null;
		RefreshGrid();
	}

	private void RefreshGrid()
	{
		while (_grid.GetChildCount() != 0)
		{
			var child = _grid.GetChild(0);
			_grid.RemoveChild(child);
			child.QueueFree();
		}

		var manager = BlueprintManager.Instance;
		int folders = 0, blueprints = 0;
		if (!_showAll)
		{
			foreach (var folder in manager.Folders)
			{
				if (folder.ParentId != _folderId) continue;
				var card = BlueprintLibraryCard.Create(folder);
				card.Pressed += () => Select(null, folder.Id);
				card.Opened += () => Navigate(folder.Id);
				EnableDrop(card, () => folder.Id);
				_grid.AddChild(card);
				folders++;
			}
		}
		foreach (var blueprint in manager.GetAll())
		{
			if ((!_showAll && blueprint.FolderId != _folderId) || _filter?.Invoke(blueprint) == false) continue;
			bool installed = IsInstalled(blueprint);
			var parts = _showPrice && !installed ? InstallParts(blueprint) : default;
			var card = BlueprintLibraryCard.Create(blueprint, _showPrice, installed, parts);
			card.Pressed += () => Select(blueprint.Id, null);
			if (CanManage) card.ModifiedClick += range => SelectModified(blueprint.Id, range);
			card.Opened += () =>
			{
				if (manager.Get(blueprint.Id) is not { } bp || _filter?.Invoke(bp) == false ||
					_shell != null && (!bp.CanInstall || _showPrice && ResearchManager.Instance.IsBlueprintLocked(bp))) return;
				bool alreadyInstalled = IsInstalled(bp);
				Close();
				if (!alreadyInstalled) _open(bp);
			};
			if (CanManage) card.SetDragForwarding(Callable.From<Vector2, Variant>(_ => StartDrag(card, blueprint)), default, default);
			_grid.AddChild(card);
			blueprints++;
		}
		int count = folders + blueprints;
		for (int i = count; count != 0 && i % _grid.Columns != 0; i++)
			_grid.AddChild((_spacerPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_grid_spacer.tscn")).Instantiate<Control>());
		_empty.Visible = count == 0;
		_count.Text = _showAll ? L10n.Format(_count.GetMeta("all").AsString(), blueprints)
			: L10n.Format(_count.GetMeta("directory").AsString(), folders, blueprints);
		_heading.Text = _showAll ? L10n.Text(_heading.GetMeta("preview").AsString()) : _shell != null ? L10n.Text(_heading.GetMeta("select").AsString()) : _libraryTitle;
		_preview.Text = _showAll ? _preview.GetMeta("back").AsString() : _previewCaption;
		_location.AutoTranslateMode = !_showAll && _folderId != null ? AutoTranslateModeEnum.Disabled : AutoTranslateModeEnum.Inherit;
		_location.Text = _showAll ? _location.GetMeta("all").AsString() : _folderId == null ? _root.Text : FolderPath(_folderId);
		_root.Visible = _up.Visible = !_showAll;
		_fileTools.Visible = _detailsActions.Visible = _nameInput.Editable = CanManage;
		_location.TooltipText = _location.Text;
		UpdateCardStates();
		UpdateActions();
	}

	private Variant StartDrag(BlueprintLibraryCard card, BoxBlueprint blueprint)
	{
		if (!_selected.Contains(blueprint.Id)) Select(blueprint.Id, null);
		var preview = (_dragPreviewPrefab ??= GD.Load<PackedScene>("res://scene/prefab/blueprint/blueprint_drag_preview.tscn")).Instantiate<Label>();
		preview.Text = _selected.Count == 1 ? blueprint.DisplayName : L10n.Format(preview.GetMeta("multiple").AsString(), _selected.Count);
		card.SetDragPreview(preview);
		return new Godot.Collections.Dictionary { ["blueprint_ids"] = _selected.ToArray() };
	}

	private void EnableDrop(Control target, Func<string?> destination, Func<bool>? enabled = null)
	{
		target.SetDragForwarding(default,
			Callable.From<Vector2, Variant, bool>((_, data) =>
				(enabled?.Invoke() ?? true) && destination() != _folderId && DragIds(data).VariantType == Variant.Type.PackedStringArray),
			Callable.From<Vector2, Variant>((_, data) =>
			{
				var payload = DragIds(data);
				if (payload.VariantType != Variant.Type.PackedStringArray) return;
				var ids = payload.AsStringArray();
				string? folder = destination();
				// Rebuild cards after Godot finishes dispatching to the drop target.
				Callable.From(() => Move(ids, folder)).CallDeferred();
			}));
	}

	private static Variant DragIds(Variant data) => data.VariantType == Variant.Type.Dictionary &&
		data.AsGodotDictionary().TryGetValue("blueprint_ids", out var ids) ? ids : default;

	private void PutOnClipboard(bool cut)
	{
		if (_selected.Count == 0) return;
		_clipboard = (new HashSet<string>(_selected, StringComparer.Ordinal), cut);
		UpdateCardStates();
		UpdateActions();
	}

	private void Paste()
	{
		if (_clipboard is not { } entry || _paste.Disabled) return;
		if (entry.Cut) Move(entry.Ids.ToArray(), _folderId);
		else SetBlueprintSelection(BlueprintManager.Instance.CopyBlueprints(entry.Ids, _folderId));
	}

	private void Move(string[] ids, string? folder)
	{
		if (!BlueprintManager.Instance.MoveBlueprints(ids, folder)) return;
		if (_clipboard is { Cut: true } entry)
		{
			entry.Ids.ExceptWith(ids);
			if (entry.Ids.Count == 0) _clipboard = null;
		}
		if (folder == _folderId) SetBlueprintSelection(ids);
		else SelectionChanged();
	}

	private void Select(string? blueprintId, string? folderId)
	{
		_selected.Clear();
		if (blueprintId != null) _selected.Add(blueprintId);
		_selectionAnchor = blueprintId;
		_selectedFolderId = folderId;
		SelectionChanged();
	}

	private void SelectModified(string id, bool range)
	{
		if (range && _selectionAnchor is { } anchor)
		{
			int from = _grid.GetNode<BlueprintLibraryCard>("Bp_" + anchor).GetIndex();
			int to = _grid.GetNode<BlueprintLibraryCard>("Bp_" + id).GetIndex();
			_selected.Clear();
			for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
				if (_grid.GetChild(i) is BlueprintLibraryCard { IsFolder: false } card) _selected.Add(card.EntryId);
		}
		else if (range) { Select(id, null); return; }
		else
		{
			if (!_selected.Add(id)) _selected.Remove(id);
			_selectionAnchor = id;
		}
		_selectedFolderId = null;
		SelectionChanged();
	}

	private void SetBlueprintSelection(IEnumerable<string> ids)
	{
		_selected.Clear();
		_selected.UnionWith(ids);
		_selectionAnchor = _selected.FirstOrDefault();
		_selectedFolderId = null;
		SelectionChanged();
	}

	private void SelectionChanged()
	{
		if (_nameInput.HasFocus()) _nameInput.ReleaseFocus();
		UpdateCardStates();
		RefreshDetails();
	}

	private void UpdateCardStates()
	{
		foreach (var child in _grid.GetChildren())
		{
			if (child is not BlueprintLibraryCard card) continue;
			card.SetActive(card.IsFolder ? card.EntryId == _selectedFolderId : _selected.Contains(card.EntryId));
			card.Modulate = !card.IsFolder && _clipboard is { Cut: true } entry && entry.Ids.Contains(card.EntryId)
				? new Color(1, 1, 1, .5f) : Colors.White;
		}
	}

	private bool IsInstalled(BoxBlueprint bp) => _shell?.BlueprintId == bp.Id && _shell.Box?.Definition.Revision == bp.Compiled.Revision;

	private InstallationParts InstallParts(BoxBlueprint bp) => _shell == null ? bp.Compiled.InstallationParts :
		FactoryWorld.BlueprintRebindParts(_shell.Box?.Definition, bp.Compiled);

	private void RefreshDetails()
	{
		var bp = SelectedBlueprint();
		var folder = BlueprintManager.Instance.GetFolder(_selectedFolderId);
		_detailsHint.Visible = bp == null;
		_detailsHint.AutoTranslateMode = folder == null || _selected.Count > 1 ? AutoTranslateModeEnum.Inherit : AutoTranslateModeEnum.Disabled;
		_detailsHint.Text = _selected.Count > 1 ? L10n.Format(_detailsHint.GetMeta("multiple").AsString(), _selected.Count)
			: folder == null ? _emptyHint : FolderPath(folder.Id);
		_blueprintDetails.Visible = bp != null;
		if (bp != null)
		{
			_nameInput.Text = bp.DisplayName;
			RefreshMetadata(bp);
			_mosaicPreview.QueueRedraw();
		}
		UpdateActions();
	}

	private void RefreshMetadata(BoxBlueprint bp)
	{
		string price = IsInstalled(bp) ? L10n.Text(_metadata.GetMeta("installed").AsString())
			: L10n.Format(_metadata.GetMeta("cost").AsString(), WorkshopHud.PlacementCostText(bp.Compiled.InstallationCost, InstallParts(bp)));
		string location = bp.FolderId == null ? _root.Atr(_root.Text) : FolderPath(bp.FolderId);
		_metadata.Text = L10n.Format(_metadata.GetMeta("details").AsString(), bp.Level, location,
			bp.Buildings.Count, bp.Compiled.Cores.Count, bp.Compiled.ActiveInputPorts.Count, bp.Compiled.ActiveOutputPorts.Count, price,
			bp.Compiled.NestingDepth, BoxGeometry.MaxNestingDepth(bp.Level));
	}

	private void UpdateActions()
	{
		var bp = SelectedBlueprint();
		_up.SetDisabledState(_folderId == null);
		_root.Accent = _folderId == null ? BlueprintActionButton.AccentKind.Primary : BlueprintActionButton.AccentKind.Neutral;
		_cut.SetDisabledState(_selected.Count == 0);
		_copy.SetDisabledState(_selected.Count == 0);
		_deleteButton.SetDisabledState(_selected.Count == 0 && _selectedFolderId == null);
		var manager = BlueprintManager.Instance;
		_paste.SetDisabledState(_clipboard is not { } entry || !entry.Ids.Any(id =>
			manager.Get(id) is { } source && (!entry.Cut || source.FolderId != _folderId)));
		string name = _nameInput.Text.Trim();
		_rename.SetDisabledState(bp == null || name.Length == 0 || bp.DisplayName == name);
		_favorite.Text = bp?.IsFavorite == true ? _favorite.GetMeta("on").AsString() : _favoriteOff;
		_favorite.Accent = bp?.IsFavorite == true ? BlueprintActionButton.AccentKind.Amber : BlueprintActionButton.AccentKind.Neutral;
		_favorite.TooltipText = _favorite.GetMeta(bp?.IsFavorite == true ? "remove" : "add").AsString();
	}

	private void Rename()
	{
		if (!CanManage || SelectedBlueprint() is not { } bp) return;
		string oldName = bp.DisplayName;
		if (!BlueprintManager.Instance.RenameBlueprint(bp.Id, _nameInput.Text)) return;
		_renamed?.Invoke(bp.Id, oldName, bp.DisplayName);
		_nameInput.ReleaseFocus();
		RefreshDetails();
	}

	private void ToggleFavorite()
	{
		if (SelectedBlueprint() is not { } bp) return;
		bool favorite = !bp.IsFavorite;
		BlueprintManager.Instance.SetFavorite(bp, favorite);
		if (favorite && _shell == null) TutorialManager.Instance.Report(TutorialGoal.FavoriteBlueprint, blueprintId: bp.Id);
		UpdateActions();
	}

	private void UpdateModalFocus()
	{
		_mainOverlay.FocusBehaviorRecursive = _folderDialog.Visible || _deleteDialog.Visible
			? FocusBehaviorRecursiveEnum.Disabled : FocusBehaviorRecursiveEnum.Inherited;
	}

	private void RequestDelete()
	{
		if (BlueprintManager.Instance.GetFolder(_selectedFolderId) is { } folder)
		{
			_pendingDelete = BlueprintManager.Instance.PlanFolderDeletion(folder.Id);
			_deleteMessage.Text = L10n.Format(_deleteMessage.GetMeta("folder").AsString(), folder.Name,
				_pendingDelete.BlueprintIds.Length, _pendingDelete.FolderIds.Length - 1);
		}
		else if (_selected.Count != 0)
		{
			_pendingDelete = new BlueprintDeletion(_selected.ToArray(), []);
			_deleteMessage.Text = SelectedBlueprint() is { } blueprint ? L10n.Format(_deleteMessage.GetMeta("single").AsString(), blueprint.DisplayName)
				: L10n.Format(_deleteMessage.GetMeta("multiple").AsString(), _selected.Count);
		}
		else return;
		if (_pendingDelete.BlueprintIds.Length != 0) _deleteMessage.Text += L10n.Text(_deleteMessage.GetMeta("warning").AsString());
		_deleteDialog.Show();
		_cancelDelete.GrabFocus();
	}

	private void CancelDelete()
	{
		_pendingDelete = null;
		_deleteDialog.Hide();
	}

	private void ConfirmDelete()
	{
		if (_pendingDelete is not { } deletion) return;
		CancelDelete();
		Select(null, null);
		_delete?.Invoke(deletion);
	}

	private void OpenFolderDialog()
	{
		_folderInput.Clear();
		_create.SetDisabledState(true);
		_folderDialog.Show();
		_folderInput.GrabFocus();
	}

	private void CreateFolder()
	{
		if (string.IsNullOrWhiteSpace(_folderInput.Text)) return;
		var folder = BlueprintManager.Instance.CreateFolder(_folderInput.Text, _folderId);
		_folderDialog.Hide();
		Select(null, folder.Id);
	}

	private static string FolderPath(string? id)
	{
		var path = new System.Collections.Generic.Stack<string>();
		var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
		var manager = BlueprintManager.Instance;
		while (manager.GetFolder(id) is { } folder && seen.Add(folder.Id))
		{
			path.Push(folder.Name);
			id = folder.ParentId;
		}
		return string.Join(" / ", path);
	}

	private BlueprintActionButton BindButton(NodePath path, Action pressed)
	{
		var button = GetNode<BlueprintActionButton>(path);
		button.Pressed += pressed;
		return button;
	}
}
