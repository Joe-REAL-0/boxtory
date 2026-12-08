#nullable enable
using System;
using Godot;

/// <summary>A modal item grid mounted directly on the ItemInfo that holds the selection.</summary>
public partial class ChooseItem : CanvasLayer
{
	private static PackedScene? _prefab;
	private ItemInfo _anchor = null!;
	private PanelContainer _panel = null!;
	private LineEdit _search = null!;
	private ScrollContainer _scroll = null!;
	private GridContainer _grid = null!;

	public event Action<string?>? ItemChosen;
	public event Action<bool>? OpenChanged;

	public static ChooseItem Create() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/choose_item.tscn")).Instantiate<ChooseItem>();

	public override void _Ready()
	{
		_anchor = GetParent<ItemInfo>();
		var backdrop = GetNode<Control>("Backdrop");
		_panel = backdrop.GetNode<PanelContainer>("Dropdown");
		_search = _panel.GetNode<LineEdit>("Content/Search");
		_scroll = _panel.GetNode<ScrollContainer>("Content/Scroll");
		_grid = _scroll.GetNode<GridContainer>("Items");
		_anchor.FocusMode = Control.FocusModeEnum.All;
		_anchor.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
		_anchor.Pressed += Open;
		_anchor.VisibilityChanged += OnAnchorVisibilityChanged;
		backdrop.GuiInput += OnBackdropInput;
		_search.TextChanged += Filter;
		SetProcess(false);
		SetProcessInput(false);
	}

	private void Open()
	{
		if (Visible) return;
		if (_grid.GetChildCount() == 0)
		{
			_panel.AddThemeStyleboxOverride("panel", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfacePanelSolid, StyleManager.Instance.BorderStruct, 2, 8, 8));
			_search.AddThemeFontOverride("font", StyleManager.Instance.UiFont);
			_search.AddThemeFontSizeOverride("font_size", StyleManager.Instance.SizeLabelControl);
			_search.AddThemeColorOverride("font_color", StyleManager.Instance.InkPrimary);
			_search.AddThemeColorOverride("font_placeholder_color", StyleManager.Instance.InkSecondary);
			_search.AddThemeStyleboxOverride("normal", StyleManager.Instance.MakeFlatBox(StyleManager.Instance.SurfaceRecessed, StyleManager.Instance.BorderStruct, 1, 6, 2));
			_search.AddThemeStyleboxOverride("focus", StyleManager.Instance.MakeFlatBox(Colors.Transparent, StyleManager.Instance.SignalCyan, 1, 6, 2));
			AddOption(null);
			foreach (string id in ItemManager.Instance.ItemIds) AddOption(id);
		}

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

	private void AddOption(string? id)
	{
		var slot = ItemInfo.Create();
		slot.Name = id ?? "Clear";
		slot.FocusMode = Control.FocusModeEnum.All;
		slot.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
		_grid.AddChild(slot);
		slot.SetItem(id);
		slot.Pressed += () =>
		{
			_anchor.SetItem(id);
			Close(restoreFocus: true);
			ItemChosen?.Invoke(id);
		};
	}

	private void Filter(string query)
	{
		query = query.Trim();
		// Slot zero is deliberately empty and always visible, even with no matches.
		var ids = ItemManager.Instance.ItemIds;
		for (int i = 0; i < ids.Count; i++)
		{
			string id = ids[i];
			_grid.GetChild<ItemInfo>(i + 1).Visible = query.Length == 0 ||
				id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
				ItemManager.Instance.GetInfo(id).Name.Contains(query, StringComparison.OrdinalIgnoreCase);
		}
		_scroll.ScrollVertical = 0;
		PositionDropdown();
	}

	public override void _Process(double delta) => PositionDropdown();

	private void PositionDropdown()
	{
		// The overlay uses viewport coordinates; the inspector may move as stocks change or the HUD tweens.
		Vector2 below = _anchor.GetGlobalTransformWithCanvas() * new Vector2(0, _anchor.Size.Y) + new Vector2(0, 4);
		Vector2 viewport = GetViewport().GetVisibleRect().Size;
		float rowsHeight = _grid.GetCombinedMinimumSize().Y;
		float headerHeight = 16 + _search.GetCombinedMinimumSize().Y + 6;
		float height = Mathf.Min(rowsHeight, Mathf.Max(48, viewport.Y - below.Y - headerHeight));
		var scrollSize = new Vector2(224, height);
		if (_scroll.CustomMinimumSize != scrollSize) _scroll.CustomMinimumSize = scrollSize;
		Vector2 panelSize = _panel.GetCombinedMinimumSize();
		if (_panel.Size != panelSize) _panel.Size = panelSize;
		Vector2 position = below.Clamp(Vector2.Zero, (viewport - panelSize).Max(Vector2.Zero));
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
		if (_anchor == null) return;
		_anchor.Pressed += Open;
		_anchor.VisibilityChanged += OnAnchorVisibilityChanged;
	}

	public override void _ExitTree()
	{
		Close(restoreFocus: false);
		_anchor.Pressed -= Open;
		_anchor.VisibilityChanged -= OnAnchorVisibilityChanged;
	}
}
