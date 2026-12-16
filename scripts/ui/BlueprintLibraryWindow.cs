#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal sealed partial class BlueprintLibraryWindow : Control
{
	private const int Columns = 4;
	private readonly Action<BoxBlueprint> _open;
	private readonly Action<string, string, string>? _renamed;
	private readonly Action<BlueprintDeletion>? _delete;
	private readonly Func<BoxBlueprint, bool>? _filter;
	private readonly bool _showPrice;
	private PlacedBuilding? _shell;
	private bool CanManage => _filter == null && !_showAll;
	private ScrollContainer _scroll = null!;
	private GridContainer _grid = null!;
	private Label _location = null!, _count = null!, _empty = null!, _detailsHint = null!, _metadata = null!;
	private Label _heading = null!, _deleteMessage = null!;
	private VBoxContainer _blueprintDetails = null!;
	private Control _mosaicPreview = null!, _folderDialog = null!, _deleteDialog = null!, _fileTools = null!, _detailsActions = null!;
	private Control _mainOverlay = null!;
	private LineEdit _nameInput = null!, _folderInput = null!;
	private BlueprintActionButton _up = null!, _root = null!, _preview = null!, _cut = null!, _copy = null!, _paste = null!, _rename = null!, _favorite = null!, _create = null!, _deleteButton = null!, _cancelDelete = null!;
	private string? _folderId, _selectionAnchor, _selectedFolderId;
	private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
	private BlueprintDeletion? _pendingDelete;
	private bool _showAll;
	private (HashSet<string> Ids, bool Cut)? _clipboard;
	internal string? FolderId => _folderId;

	internal BlueprintLibraryWindow(Action<BoxBlueprint> open, Action<string, string, string> renamed, Action<BlueprintDeletion> delete)
	{
		_open = open;
		_renamed = renamed;
		_delete = delete;
		Name = "BlueprintLibraryWindow";
		Hide();
	}

	internal BlueprintLibraryWindow(Action<BoxBlueprint> choose, Func<BoxBlueprint, bool> filter, bool showPrice)
	{
		_open = choose;
		_filter = filter;
		_showPrice = showPrice;
		Name = "BoxBlueprintBrowser";
		Hide();
	}

	public override void _EnterTree() => BlueprintManager.Instance.BlueprintsChanged += OnLibraryChanged;
	public override void _ExitTree() => BlueprintManager.Instance.BlueprintsChanged -= OnLibraryChanged;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		var style = StyleManager.Instance;
		var center = SessionMenuLayout.AddModalCenter(this, out _mainOverlay);
		var frame = new ChamferPanelContainer
		{
			Cut = 8, AllCorners = true, AccentSpine = style.SignalCyan,
			CustomMinimumSize = new Vector2(820, 520), MouseFilter = MouseFilterEnum.Stop
		};
		center.AddChild(frame);
		var content = new VBoxContainer();
		content.AddThemeConstantOverride("separation", 10);
		SessionMenuLayout.Pad(frame, 16, 14).AddChild(content);

		var title = new HBoxContainer();
		content.AddChild(title);
		_heading = MakeLabel("蓝图库", style.InkPrimary, title: true);
		_heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		title.AddChild(_heading);
		_preview = ActionButton(title, "PreviewAllBlueprints", "全部预览", TogglePreview, 92);
		ActionButton(title, "CloseBlueprintLibrary", "关闭", Close, 60);
		content.AddChild(SessionMenuLayout.Divider());

		var tools = new HBoxContainer();
		tools.AddThemeConstantOverride("separation", 6);
		content.AddChild(tools);
		_root = ActionButton(tools, "RootBlueprintFolder", "根目录", () => Navigate(null), 68);
		_root.TooltipText = "返回根目录 · 拖到这里移回根目录";
		EnableDrop(_root, () => null);
		_up = ActionButton(tools, "ParentBlueprintFolder", "↑", () => Navigate(ParentFolder()), 34);
		_up.TooltipText = "返回上一级 · 拖到这里移至上一级";
		EnableDrop(_up, ParentFolder, () => _folderId != null);
		_location = MakeLabel("", style.InkSecondary);
		_location.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
		_location.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		tools.AddChild(_location);
		var fileTools = new HBoxContainer();
		fileTools.AddThemeConstantOverride("separation", 6);
		_fileTools = fileTools;
		tools.AddChild(fileTools);
		ActionButton(fileTools, "NewBlueprintFolder", "＋ 文件夹", OpenFolderDialog, 92);
		_cut = ActionButton(fileTools, "CutBlueprint", "剪切", () => PutOnClipboard(cut: true), 56);
		_copy = ActionButton(fileTools, "CopyBlueprint", "复制", () => PutOnClipboard(cut: false), 56);
		_paste = ActionButton(fileTools, "PasteBlueprint", "粘贴", Paste, 56);
		_deleteButton = ActionButton(fileTools, "DeleteSelectedBlueprint", "删除", RequestDelete, 56, BlueprintActionButton.AccentKind.Danger);
		_deleteButton.TooltipText = "删除选中项 (Delete / ⌘+⌫)";
		_cut.TooltipText = "剪切 (Ctrl/⌘+X)";
		_copy.TooltipText = "复制 (Ctrl/⌘+C)";

		var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		body.AddThemeConstantOverride("separation", 12);
		content.AddChild(body);
		var listing = SessionMenuLayout.Well(body);
		listing.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		var listingColumn = new VBoxContainer();
		SessionMenuLayout.Pad(listing, 10, 10).AddChild(listingColumn);
		_empty = MakeLabel("此处没有蓝图或文件夹", style.InkSecondary);
		listingColumn.AddChild(_empty);
		_scroll = new ScrollContainer
		{
			Name = "BlueprintBrowserScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		listingColumn.AddChild(_scroll);
		_grid = new GridContainer { Name = "BlueprintBrowserGrid", Columns = Columns, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_grid.AddThemeConstantOverride("h_separation", 8);
		_grid.AddThemeConstantOverride("v_separation", 8);
		_scroll.AddChild(_grid);

		var inspector = SessionMenuLayout.Well(body);
		inspector.CustomMinimumSize = new Vector2(232, 0);
		var sidebar = new VBoxContainer();
		sidebar.AddThemeConstantOverride("separation", 8);
		SessionMenuLayout.Pad(inspector, 12, 10).AddChild(sidebar);
		sidebar.AddChild(MakeLabel("详情", style.InkPrimary, title: true));
		sidebar.AddChild(SessionMenuLayout.Divider());
		_detailsHint = MakeLabel("未选择蓝图", style.InkSecondary);
		_detailsHint.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
		sidebar.AddChild(_detailsHint);
		_blueprintDetails = new VBoxContainer();
		_blueprintDetails.AddThemeConstantOverride("separation", 8);
		sidebar.AddChild(_blueprintDetails);
		_mosaicPreview = new Control
		{
			CustomMinimumSize = new Vector2(72, 72), SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Ignore
		};
		_mosaicPreview.Draw += () =>
		{
			if (SelectedBlueprint() is { } bp) MosaicArt.Draw(_mosaicPreview, new Rect2(Vector2.Zero, _mosaicPreview.Size), bp.Mosaic);
		};
		_blueprintDetails.AddChild(_mosaicPreview);
		_blueprintDetails.AddChild(MakeLabel("蓝图名称", style.InkSecondary));
		_nameInput = MakeNameInput("LibraryBlueprintName", "蓝图名称");
		_blueprintDetails.AddChild(_nameInput);
		var detailsActions = new HBoxContainer();
		_detailsActions = detailsActions;
		_blueprintDetails.AddChild(detailsActions);
		_rename = ActionButton(detailsActions, "RenameBlueprint", "保存名称", Rename, 100, BlueprintActionButton.AccentKind.Primary);
		_rename.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_favorite = ActionButton(detailsActions, "FavoriteBlueprint", "☆", ToggleFavorite, 36);
		_blueprintDetails.AddChild(SessionMenuLayout.Divider());
		_metadata = MakeLabel("", style.InkPrimary);
		_metadata.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
		_metadata.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_blueprintDetails.AddChild(_metadata);
		_nameInput.TextChanged += _ => UpdateActions();
		_nameInput.TextSubmitted += _ => Rename();

		_count = MakeLabel("", style.InkSecondary);
		content.AddChild(_count);
		BuildFolderDialog();
		BuildDeleteDialog();
		_folderDialog.VisibilityChanged += UpdateModalFocus;
		_deleteDialog.VisibilityChanged += UpdateModalFocus;
	}

	internal void Open(PlacedBuilding? shell = null)
	{
		_shell = shell;
		Show();
		_showAll = false;
		var selected = BlueprintManager.Instance.Get(shell?.BlueprintId);
		Navigate(selected?.FolderId);
		if (selected != null && (_filter?.Invoke(selected) ?? true)) Select(selected.Id, null);
	}

	internal void Close()
	{
		_folderDialog.Hide();
		CancelDelete();
		Hide();
		_shell = null;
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

	private void OnLibraryChanged()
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
				var card = new BlueprintLibraryCard(folder);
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
			var card = new BlueprintLibraryCard(blueprint, _showPrice, installed, parts);
			card.Pressed += () => Select(blueprint.Id, null);
			if (CanManage) card.ModifiedClick += range => SelectModified(blueprint.Id, range);
			card.Opened += () =>
			{
				if (manager.Get(blueprint.Id) is not { } bp || _filter?.Invoke(bp) == false || (_showPrice && ResearchManager.Instance.IsBlueprintLocked(bp))) return;
				bool alreadyInstalled = IsInstalled(bp);
				Close();
				if (!alreadyInstalled) _open(bp);
			};
			if (CanManage) card.SetDragForwarding(Callable.From<Vector2, Variant>(_ => StartDrag(card, blueprint)), default, default);
			_grid.AddChild(card);
			blueprints++;
		}
		int count = folders + blueprints;
		for (int i = count; count != 0 && i % Columns != 0; i++)
			_grid.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
		_empty.Visible = count == 0;
		_count.Text = _showAll ? L10n.Format("{0} 张蓝图", blueprints) : L10n.Format("{0} 个文件夹  ·  {1} 张蓝图", folders, blueprints);
		_heading.Text = _filter != null ? "选择蓝图" : _showAll ? "全部蓝图预览" : "蓝图库";
		_preview.LabelText = _showAll ? "返回目录" : "全部预览";
		_location.Text = _showAll ? L10n.Text("全部蓝图") : FolderPath(_folderId, L10n.Text("根目录"));
		_root.Visible = _up.Visible = !_showAll;
		_fileTools.Visible = _detailsActions.Visible = _nameInput.Editable = CanManage;
		_location.TooltipText = _location.Text;
		UpdateCardStates();
		UpdateActions();
	}

	private Variant StartDrag(BlueprintLibraryCard card, BoxBlueprint blueprint)
	{
		if (!_selected.Contains(blueprint.Id)) Select(blueprint.Id, null);
		var preview = MakeLabel(_selected.Count == 1 ? blueprint.Name : L10n.Format("{0} 张蓝图", _selected.Count), StyleManager.Instance.InkPrimary);
		preview.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
		preview.CustomMinimumSize = new Vector2(100, 26);
		preview.AddThemeStyleboxOverride("normal", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceActive, StyleManager.Instance.SignalCyan, 1, 8, 4));
		card.SetDragPreview(preview);
		return new Godot.Collections.Dictionary { ["blueprint_ids"] = _selected.ToArray() };
	}

	private void EnableDrop(Control target, Func<string?> destination, Func<bool>? enabled = null)
	{
		if (_filter != null) return;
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

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		RefreshGrid();
		RefreshDetails(preserveName: true);
		if (_pendingDelete != null) RequestDelete();
	}

	private void RefreshDetails(bool preserveName = false)
	{
		var bp = SelectedBlueprint();
		var folder = BlueprintManager.Instance.GetFolder(_selectedFolderId);
		_detailsHint.Visible = bp == null;
		_detailsHint.Text = _selected.Count > 1 ? L10n.Format("已选中 {0} 张蓝图", _selected.Count) : folder == null ? L10n.Text("未选择蓝图") : FolderPath(folder.Id, L10n.Text("根目录"));
		_blueprintDetails.Visible = bp != null;
		if (bp != null)
		{
			if (!preserveName) _nameInput.Text = bp.Name;
			_metadata.Text = $"Lv.{bp.Level}  ·  {FolderPath(bp.FolderId, L10n.Text("根目录"))}\n\n" +
				L10n.Format("建筑 {0}  ·  加工核心 {1}\n", bp.Buildings.Count, bp.Compiled.Cores.Count) +
				L10n.Format("入口 {0}  ·  出口 {1}\n", bp.Compiled.ActiveInputPorts.Count, bp.Compiled.ActiveOutputPorts.Count) +
				(IsInstalled(bp) ? L10n.Text("当前蓝图已安装") : L10n.Format("安装费用 {0}", WorkshopHud.PlacementCostText(bp.Compiled.InstallationCost, InstallParts(bp))));
			_mosaicPreview.QueueRedraw();
		}
		UpdateActions();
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
		_paste.TooltipText = "粘贴到当前目录 (Ctrl/⌘+V)";
		string name = _nameInput.Text.Trim();
		_rename.SetDisabledState(bp == null || name.Length == 0 || bp.Name == name);
		_favorite.LabelText = bp?.IsFavorite == true ? "★" : "☆";
		_favorite.Accent = bp?.IsFavorite == true ? BlueprintActionButton.AccentKind.Amber : BlueprintActionButton.AccentKind.Neutral;
		_favorite.TooltipText = bp?.IsFavorite == true ? "取消收藏" : "收藏蓝图";
	}

	private void Rename()
	{
		if (!CanManage || SelectedBlueprint() is not { } bp) return;
		string oldName = bp.Name;
		if (!BlueprintManager.Instance.RenameBlueprint(bp.Id, _nameInput.Text)) return;
		_renamed?.Invoke(bp.Id, oldName, bp.Name);
		_nameInput.ReleaseFocus();
		RefreshDetails();
	}

	private void ToggleFavorite()
	{
		if (SelectedBlueprint() is not { } bp) return;
		BlueprintManager.Instance.SetFavorite(bp, !bp.IsFavorite);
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
			_deleteMessage.Text = L10n.Format("永久删除文件夹「{0}」及其内容？\n包含 {1} 张蓝图、{2} 个子文件夹。", folder.Name, _pendingDelete.BlueprintIds.Length, _pendingDelete.FolderIds.Length - 1);
		}
		else if (_selected.Count != 0)
		{
			_pendingDelete = new BlueprintDeletion(_selected.ToArray(), []);
			_deleteMessage.Text = SelectedBlueprint() is { } blueprint ? L10n.Format("永久删除「{0}」？", blueprint.Name) : L10n.Format("永久删除选中的 {0} 张蓝图？", _selected.Count);
		}
		else return;
		if (_pendingDelete.BlueprintIds.Length != 0) _deleteMessage.Text += "\n" + L10n.Text("使用这些蓝图的盒子可能会失去当前配置。");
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

	private void BuildDeleteDialog()
	{
		var style = StyleManager.Instance;
		var column = BuildDialog("BlueprintDeleteDialog", "确认删除", style.SignalCoral, out _deleteDialog);
		_deleteMessage = MakeLabel("", style.InkPrimary);
		_deleteMessage.Name = "DeleteBlueprintMessage";
		_deleteMessage.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
		_deleteMessage.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_deleteMessage.CustomMinimumSize = new Vector2(0, 56);
		column.AddChild(_deleteMessage);
		var row = new HBoxContainer();
		column.AddChild(row);
		_cancelDelete = ActionButton(row, "CancelDeleteBlueprint", "取消", CancelDelete, 88);
		_cancelDelete.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		ActionButton(row, "ConfirmDeleteBlueprint", "永久删除", ConfirmDelete, 88, BlueprintActionButton.AccentKind.Danger)
			.SizeFlagsHorizontal = SizeFlags.ExpandFill;
	}

	private void BuildFolderDialog()
	{
		var column = BuildDialog("BlueprintFolderDialog", "新建蓝图文件夹", StyleManager.Instance.SignalCyan, out _folderDialog);
		_folderInput = MakeNameInput("BlueprintFolderName", "文件夹名称");
		_folderInput.MaxLength = 64;
		column.AddChild(_folderInput);
		var row = new HBoxContainer();
		column.AddChild(row);
		var cancel = ActionButton(row, "CancelCreateBlueprintFolder", "取消", _folderDialog.Hide, 88);
		cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_create = ActionButton(row, "ConfirmCreateBlueprintFolder", "创建", CreateFolder, 88, BlueprintActionButton.AccentKind.Primary);
		_create.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_folderInput.TextChanged += text => _create.SetDisabledState(string.IsNullOrWhiteSpace(text));
		_folderInput.TextSubmitted += _ => CreateFolder();
	}

	private VBoxContainer BuildDialog(string name, string title, Color accent, out Control overlay)
	{
		var center = SessionMenuLayout.AddModalCenter(this, out overlay);
		overlay.Name = name;
		overlay.Hide();
		var panel = new ChamferPanelContainer
		{
			AccentSpine = accent, Cut = 8, AllCorners = true,
			CustomMinimumSize = new Vector2(340, 0), MouseFilter = MouseFilterEnum.Stop
		};
		center.AddChild(panel);
		var column = new VBoxContainer();
		column.AddThemeConstantOverride("separation", 10);
		SessionMenuLayout.Pad(panel, 16, 14).AddChild(column);
		column.AddChild(MakeLabel(title, StyleManager.Instance.InkPrimary, title: true));
		column.AddChild(SessionMenuLayout.Divider());
		return column;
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

	private static string FolderPath(string? id, string rootName)
	{
		if (id == null) return rootName;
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

	private static Label MakeLabel(string text, Color ink, bool title = false)
	{
		var style = StyleManager.Instance;
		return style.ApplyLabelStyle(new Label { Text = text, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis },
			title ? style.UiBoldFont : style.UiFont, title ? style.SizeTitlePanel : style.SizeBodyMeta, ink);
	}

	private static LineEdit MakeNameInput(string id, string placeholder)
	{
		var style = StyleManager.Instance;
		var input = new LineEdit { Name = id, PlaceholderText = placeholder, CustomMinimumSize = new Vector2(0, 32) };
		input.AddThemeFontOverride("font", style.UiFont);
		input.AddThemeFontSizeOverride("font_size", style.SizeLabelControl);
		input.AddThemeColorOverride("font_color", style.InkPrimary);
		input.AddThemeColorOverride("font_placeholder_color", style.InkSecondary);
		input.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 8, 4));
		var focus = style.MakeFlatBox(style.SurfaceRecessed, style.SignalCyan, 1, 8, 4);
		focus.DrawCenter = false;
		input.AddThemeStyleboxOverride("focus", focus);
		return input;
	}

	private static BlueprintActionButton ActionButton(Control parent, string id, string text, Action pressed, int width,
		BlueprintActionButton.AccentKind accent = BlueprintActionButton.AccentKind.Neutral)
	{
		var button = new BlueprintActionButton(text, accent, new Vector2(width, 32)) { Name = id };
		button.Pressed += pressed;
		parent.AddChild(button);
		return button;
	}
}
