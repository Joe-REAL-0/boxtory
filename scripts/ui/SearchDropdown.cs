#nullable enable
using System;
using Godot;

/// <summary>A searchable modal anchored to a button; the owner supplies options on first open.</summary>
public partial class SearchDropdown : CanvasLayer
{
	private static PackedScene? _prefab, _clearScene, _optionScene;
	private const int ResultsWidth = 224;
	private const int ResultsMaxHeight = 264;
	private BaseButton _anchor = null!;
	private BaseButton? _trigger;
	private PanelContainer _panel = null!;
	private LineEdit _search = null!;
	private ScrollContainer _scroll = null!;
	private GridContainer _grid = null!;
	private Label _results = null!;
	private Label _noMatches = null!;
	private int _shownMatches = -1;

	private readonly System.Collections.Generic.List<(BaseButton Button, string Name, string Id)> _searchable = new();
	private Action<SearchDropdown> _populate = null!;
	private bool _refreshOnCatalogChange;
	private long _shownCatalogRevision = -1;
	public event Action<bool>? OpenChanged;
	internal Rect2? TutorialPanel => Visible ? WorkshopHud.TutorialRect(_panel) : null;

	internal Rect2? TutorialOption(string optionId)
	{
		if (!Visible) return null;
		foreach (var (button, _, id) in _searchable)
			if (id == optionId && button.Visible) return WorkshopHud.TutorialScrollTarget(button, _scroll);
		// The player may have filtered the requested option out of the list.
		return WorkshopHud.TutorialRect(_search);
	}


	internal static SearchDropdown Create(Action<SearchDropdown> populate, int columns, string hint,
		bool refreshOnCatalogChange = false, string heading = "ui.select_item")
	{
		var picker = InstantiateGrid();
		picker.BindOptions(populate, refreshOnCatalogChange);
		picker.GetNode<Label>("Backdrop/Dropdown/Padding/Content/Header/Heading").Text = L10n.Text(heading);
		picker.GetNode<GridContainer>("Backdrop/Dropdown/Padding/Content/Scroll/Options").Columns = columns;
		picker.GetNode<LineEdit>("Backdrop/Dropdown/Padding/Content/Search").PlaceholderText = L10n.Text(hint);
		return picker;
	}

	internal void BindOptions(Action<SearchDropdown> populate, bool refreshOnCatalogChange)
	{
		_populate = populate;
		_refreshOnCatalogChange = refreshOnCatalogChange;
	}

	internal static SearchDropdown ItemGrid(Action<string?> choose, string clearHint, Func<string, bool> selected, bool closeOnSelect)
	{
		var picker = InstantiateGrid();
		picker.BindItemGrid(choose, clearHint, selected, closeOnSelect);
		return picker;
	}

	private static SearchDropdown InstantiateGrid() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/common/search_dropdown.tscn")).Instantiate<SearchDropdown>();

	internal void BindItemGrid(Action<string?> choose, string clearHint, Func<string, bool> isSelected, bool closeOnSelect)
	{
		_refreshOnCatalogChange = true;
		void RefreshSelection()
		{
			foreach (var (tile, _, id) in _searchable) tile.SetPressedNoSignal(isSelected(id));
		}
		OpenChanged += open => { if (open) RefreshSelection(); };
		_populate = menu =>
		{
			var clear = (_clearScene ??= GD.Load<PackedScene>("res://scene/prefab/common/dropdown_clear_item.tscn")).Instantiate<ItemInfo>();
			clear.TooltipText = clearHint;
			menu.AddOption(clear, () => { choose(null); RefreshSelection(); }, closeOnSelect: closeOnSelect);

			var items = ItemManager.Instance;
			foreach (string id in items.ItemIds)
			{
				if (!items.IsUnlocked(id)) continue;
				var tile = (_optionScene ??= GD.Load<PackedScene>("res://scene/prefab/common/dropdown_item_option.tscn")).Instantiate<ItemInfo>();
				tile.Name = id;
				tile.SetItem(id);
				menu.AddOption(tile, () => { choose(id); RefreshSelection(); }, L10n.Text(items.GetInfo(id).Name), id,
					closeOnSelect: closeOnSelect);
			}

			RefreshSelection();
		};
	}

	public override void _Ready()
	{
		SetProcess(false);
		SetProcessInput(false);
		if (_populate == null) return; // An input port has no picker actions.
		_trigger = GetParent() as BaseButton;
		var backdrop = GetNode<Control>("Backdrop");
		_panel = backdrop.GetNode<PanelContainer>("Dropdown");
		var content = _panel.GetNode<VBoxContainer>("Padding/Content");
		_search = content.GetNode<LineEdit>("Search");
		_scroll = content.GetNode<ScrollContainer>("Scroll");
		StyleManager.Instance.StyleScrollContainer(_scroll);
		_grid = _scroll.GetNode<GridContainer>("Options");
		_results = content.GetNode<Label>("Header/Results");
		_noMatches = content.GetNode<Label>("NoMatches");
		if (_trigger != null)
		{
			_trigger.FocusMode = Control.FocusModeEnum.All;
			_trigger.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
			_trigger.Pressed += Open;
		}
		backdrop.GuiInput += OnBackdropInput;
		_search.TextChanged += Filter;
	}

	private void Open() => OpenFor(_trigger!);

	internal void OpenFor(BaseButton anchor)
	{
		if (Visible) return;
		_anchor = anchor;
		_anchor.VisibilityChanged += OnAnchorVisibilityChanged;
		if (_refreshOnCatalogChange && _shownCatalogRevision != PrototypeCatalog.Revision)
		{
			_shownCatalogRevision = PrototypeCatalog.Revision;
			ClearOptions();
		}
		if (_grid.GetChildCount() == 0) _populate(this);

		_search.Clear();
		Visible = true;
		Filter("");
		_scroll.ScrollVertical = 0;
		_search.GrabFocus();
		GetViewport().GuiFocusChanged += OnFocusChanged;
		GetWindow().FocusExited += OnWindowFocusExited;
		SetProcessInput(true);
		SetProcess(true);
		OpenChanged?.Invoke(true);
	}

	private void ClearOptions()
	{
		_searchable.Clear();
		for (int i = _grid.GetChildCount() - 1; i >= 0; i--)
		{
			var child = _grid.GetChild(i);
			_grid.RemoveChild(child);
			child.QueueFree();
		}
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || _grid == null || _grid.GetChildCount() == 0) return;
		if (Visible && GetViewport().GuiGetFocusOwner() is { } focus && _grid.IsAncestorOf(focus))
			_search.GrabFocus();
		ClearOptions();
		_shownMatches = -1;
		if (!Visible) return;
		_populate(this);
		Filter(_search.Text);
	}

	internal void AddOption(BaseButton button, Action choose, string? name = null, string? id = null, bool closeOnSelect = true)
	{
		button.FocusMode = Control.FocusModeEnum.All;
		button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
		_grid.AddChild(button);
		if (name != null && id != null) _searchable.Add((button, name, id));
		button.Pressed += () =>
		{
			if (closeOnSelect) Close(restoreFocus: true);
			choose();
		};
	}

	private void Filter(string query)
	{
		query = query.Trim();
		// The clear/disable action is never filtered out.
		int matches = 0;
		foreach (var (button, name, id) in _searchable)
		{
			button.Visible = name.Contains(query, StringComparison.OrdinalIgnoreCase) || id.Contains(query, StringComparison.OrdinalIgnoreCase);
			if (button.Visible) matches++;
		}
		if (matches != _shownMatches)
		{
			_shownMatches = matches;
			_results.Text = L10n.Format("ui.results", matches);
			_noMatches.Visible = matches == 0;
		}
		_scroll.ScrollVertical = 0;
		PositionDropdown();
	}

	public override void _Process(double delta) => PositionDropdown();

	private void PositionDropdown()
	{
		// The overlay uses viewport coordinates; the inspector may move as stocks change or the HUD tweens.
		var transform = _anchor.GetGlobalTransformWithCanvas();
		Vector2 below = transform * new Vector2(0, _anchor.Size.Y) + new Vector2(0, 4);
		Vector2 top = transform.Origin - new Vector2(0, 4);
		Vector2 viewport = GetViewport().GetVisibleRect().Size;
		float headerHeight = _panel.GetCombinedMinimumSize().Y - _scroll.CustomMinimumSize.Y;
		float rowsHeight = Mathf.Min(ResultsMaxHeight, _grid.GetCombinedMinimumSize().Y);
		float belowSpace = viewport.Y - below.Y;
		bool above = headerHeight + rowsHeight > belowSpace && top.Y > belowSpace;
		float height = Mathf.Min(rowsHeight, Mathf.Max(48, (above ? top.Y : belowSpace) - headerHeight));
		float gridWidth = _grid.GetCombinedMinimumSize().X + _scroll.GetVScrollBar().GetCombinedMinimumSize().X;
		var scrollSize = new Vector2(Mathf.Max(ResultsWidth, gridWidth), height);
		if (_scroll.CustomMinimumSize != scrollSize) _scroll.CustomMinimumSize = scrollSize;
		Vector2 panelSize = _panel.GetCombinedMinimumSize();
		if (_panel.Size != panelSize) _panel.Size = panelSize;
		Vector2 position = new Vector2(below.X, above ? top.Y - panelSize.Y : below.Y)
			.Clamp(Vector2.Zero, (viewport - panelSize).Max(Vector2.Zero));
		if (_panel.Position != position) _panel.Position = position;
	}

	public override void _Input(InputEvent e)
	{
		if (e is not InputEventKey { Pressed: true, Keycode: Key.Escape }) return;
		GetViewport().SetInputAsHandled();
		Close(restoreFocus: true);
	}

	private void OnBackdropInput(InputEvent e)
	{
		if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle }) return;
		GetViewport().SetInputAsHandled();
		Close(restoreFocus: true);
	}

	private void OnFocusChanged(Control focus)
	{
		if (!_panel.IsAncestorOf(focus)) Close(restoreFocus: false);
	}

	private void OnWindowFocusExited() => Close(restoreFocus: false);

	private void OnAnchorVisibilityChanged()
	{
		if (!_anchor.IsVisibleInTree()) Close(restoreFocus: false);
	}

	public void Close(bool restoreFocus)
	{
		if (!Visible) return;
		_anchor.VisibilityChanged -= OnAnchorVisibilityChanged;
		GetViewport().GuiFocusChanged -= OnFocusChanged;
		GetWindow().FocusExited -= OnWindowFocusExited;
		Visible = false;
		SetProcessInput(false);
		SetProcess(false);
		if (restoreFocus && _anchor.IsVisibleInTree()) _anchor.GrabFocus();
		OpenChanged?.Invoke(false);
	}

	public override void _EnterTree()
	{
		// _Ready only runs on the first mount. A suspended workshop reenters with the same picker.
		if (_trigger != null) _trigger.Pressed += Open;
	}

	public override void _ExitTree()
	{
		Close(restoreFocus: false);
		if (_trigger != null) _trigger.Pressed -= Open;
	}
}
