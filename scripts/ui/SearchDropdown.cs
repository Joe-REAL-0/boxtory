#nullable enable
using System;
using Godot;

/// <summary>A searchable modal anchored to a button; the owner supplies options on first open.</summary>
public partial class SearchDropdown : CanvasLayer
{
	private static PackedScene? _prefab;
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
	private string _heading = "选择物品";
	private long _shownCatalogRevision = -1;
	public event Action<bool>? OpenChanged;

	internal static SearchDropdown Create(Action<SearchDropdown> populate, int columns, string hint,
		bool refreshOnCatalogChange = false, string heading = "选择物品")
	{
		var picker = InstantiateGrid();
		picker._populate = populate;
		picker._refreshOnCatalogChange = refreshOnCatalogChange;
		picker._heading = heading;
		picker.GetNode<GridContainer>("Backdrop/Dropdown/Content/Scroll/Options").Columns = columns;
		picker.GetNode<LineEdit>("Backdrop/Dropdown/Content/Search").PlaceholderText = hint;
		return picker;
	}

	internal static SearchDropdown ItemGrid(Action<string?> choose, string clearHint, Func<string, bool> selected, bool closeOnSelect)
	{
		var picker = InstantiateGrid();
		picker.BindItemGrid(choose, clearHint, selected, closeOnSelect);
		return picker;
	}

	private static SearchDropdown InstantiateGrid() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/search_dropdown.tscn")).Instantiate<SearchDropdown>();

	internal void BindItemGrid(Action<string?> choose, string clearHint, Func<string, bool> isSelected, bool closeOnSelect)
	{
		void RefreshSelection()
		{
			foreach (var (tile, _, id) in _searchable) tile.SetPressedNoSignal(isSelected(id));
		}
		OpenChanged += open => { if (open) RefreshSelection(); };
		_populate = menu =>
		{
			var clear = ItemInfo.Create();
			clear.Name = "Clear";
			clear.SetEmptyMark("×");
			clear.TooltipText = clearHint;
			menu.AddOption(clear, () => { choose(null); RefreshSelection(); }, closeOnSelect: closeOnSelect);

			foreach (string id in ItemManager.Instance.ItemIds)
			{
				if (!ItemManager.Instance.IsUnlocked(id)) continue;
				var tile = ItemInfo.Create();
				tile.Name = id;
				tile.ToggleMode = true;
				tile.SetItem(id);
				menu.AddOption(tile, () => { choose(id); RefreshSelection(); }, L10n.Text(ItemManager.Instance.GetInfo(id).Name), id,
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
		var oldPanel = backdrop.GetNode<PanelContainer>("Dropdown");
		var content = oldPanel.GetNode<VBoxContainer>("Content");
		_search = content.GetNode<LineEdit>("Search");
		_scroll = content.GetNode<ScrollContainer>("Scroll");
		_grid = _scroll.GetNode<GridContainer>("Options");
		backdrop.RemoveChild(oldPanel);
		oldPanel.RemoveChild(content);
		oldPanel.QueueFree();
		var shade = new ColorRect { Color = new Color(StyleManager.Instance.OutlineHard, 0.42f), MouseFilter = Control.MouseFilterEnum.Ignore };
		backdrop.AddChild(shade);
		shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		_panel = new ChamferPanelContainer { Name = "Dropdown", Cut = 8f, AllCorners = true,
			MouseFilter = Control.MouseFilterEnum.Stop, MouseForcePassScrollEvents = false };
		backdrop.AddChild(_panel);
		var padding = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		padding.AddThemeConstantOverride("margin_left", 12);
		padding.AddThemeConstantOverride("margin_top", 10);
		padding.AddThemeConstantOverride("margin_right", 12);
		padding.AddThemeConstantOverride("margin_bottom", 10);
		_panel.AddChild(padding);
		padding.AddChild(content);
		StyleContents(content);
		if (_trigger != null)
		{
			_trigger.FocusMode = Control.FocusModeEnum.All;
			_trigger.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
			_trigger.Pressed += Open;
		}
		backdrop.GuiInput += OnBackdropInput;
		_search.TextChanged += Filter;
	}

	private void StyleContents(VBoxContainer content)
	{
		var style = StyleManager.Instance;
		var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		content.AddChild(head);
		content.MoveChild(head, 0);
		head.AddChild(style.ApplyLabelStyle(new Label { Text = _heading, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill },
			style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		_results = style.ApplyLabelStyle(new Label(), style.MonoBoldFont, style.SizeBodyMeta, style.SignalCyan);
		head.AddChild(_results);
		var divider = new ColorRect { Color = style.BorderStruct, CustomMinimumSize = new Vector2(0, 1), MouseFilter = Control.MouseFilterEnum.Ignore };
		content.AddChild(divider);
		content.MoveChild(divider, _scroll.GetIndex());
		_noMatches = style.ApplyLabelStyle(new Label { Text = "没有匹配项", Visible = false },
			style.UiFont, style.SizeBodyMeta, style.InkSecondary);
		content.AddChild(_noMatches);
		content.MoveChild(_noMatches, _scroll.GetIndex());
		_search.CustomMinimumSize = new Vector2(0, 32);
		_search.ClearButtonEnabled = true;
		_search.AddThemeFontOverride("font", style.UiFont);
		_search.AddThemeFontSizeOverride("font_size", style.SizeLabelControl);
		_search.AddThemeColorOverride("font_color", style.InkPrimary);
		_search.AddThemeColorOverride("font_placeholder_color", style.InkSecondary);
		_search.AddThemeColorOverride("caret_color", style.SignalCyan);
		_search.AddThemeStyleboxOverride("normal", style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 8, 3));
		_search.AddThemeStyleboxOverride("focus", style.MakeFlatBox(Colors.Transparent, style.SignalCyan, 1, 8, 3));
		_grid.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		_scroll.VerticalScrollMode = ScrollContainer.ScrollMode.Reserve;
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
			_results.Text = L10n.Format("{0:D2} 项", matches);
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
