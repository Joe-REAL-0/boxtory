#nullable enable
using Godot;

/// <summary>Workshop entry terminal with an in-world containment fixture.</summary>
public sealed partial class MainMenu : Control
{
	private Control _heroAnchor = null!;
	private SaveSelectPanel _saveSelectPanel = null!;
	private SettingsPanel _settingsPanel = null!;
	private Label _summaryBannerLabel = null!;
	private Label _fixtureLabel = null!;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var sm = StyleManager.Instance;
		var hero = new VBoxContainer();
		hero.AddThemeConstantOverride("separation", 20);
		_heroAnchor = hero;
		AddChild(hero);

		var brand = new VBoxContainer();
		brand.AddThemeConstantOverride("separation", 0);
		hero.AddChild(brand);
		brand.AddChild(sm.ApplyLabelStyle(new Label { Text = "BOXTORY" }, sm.MonoBoldFont, 62, sm.InkPrimary));
		brand.AddChild(sm.ApplyLabelStyle(new Label { Text = "奇点工坊" }, sm.UiBoldFont, 26, sm.InkPrimary));

		var terminal = new ChamferPanelContainer { Cut = 8f, AccentSpine = sm.BorderStruct };
		hero.AddChild(terminal);
		var controls = new VBoxContainer();
		controls.AddThemeConstantOverride("separation", 10);
		SessionMenuLayout.Pad(terminal, 16, 14).AddChild(controls);

		var archive = new HBoxContainer { CustomMinimumSize = new Vector2(0, 20) };
		controls.AddChild(archive);
		archive.AddChild(sm.ApplyLabelStyle(new Label { Text = "存档槽位", SizeFlagsHorizontal = SizeFlags.ExpandFill }, sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary));
		_summaryBannerLabel = sm.ApplyLabelStyle(new Label(), sm.MonoBoldFont, sm.SizeBodyMeta, sm.InkPrimary);
		archive.AddChild(_summaryBannerLabel);
		controls.AddChild(SessionMenuLayout.Divider());

		var startBtn = new BlueprintActionButton("进入车间", BlueprintActionButton.AccentKind.Primary, new Vector2(0, 44));
		startBtn.Pressed += OpenSaveSelection;
		controls.AddChild(startBtn);

		var utilities = new HBoxContainer();
		utilities.AddThemeConstantOverride("separation", 8);
		controls.AddChild(utilities);

		var settingsBtn = new BlueprintActionButton("系统设置", minSize: new Vector2(0, 36)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		settingsBtn.Pressed += OpenSettings;
		utilities.AddChild(settingsBtn);

		var quitBtn = new BlueprintActionButton("退出游戏", minSize: new Vector2(0, 36)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		quitBtn.Pressed += () => GetTree().Quit();
		utilities.AddChild(quitBtn);

		_fixtureLabel = sm.ApplyLabelStyle(new Label
		{
			Text = "奇点约束台",
			MouseFilter = MouseFilterEnum.Ignore
		}, sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary);
		AddChild(_fixtureLabel);
		Resized += PlaceTerminal;
		PlaceTerminal();

		var languageButton = new BlueprintActionButton("EN", minSize: new Vector2(48, 36))
		{
			Name = "LanguageShortcut", AccessibilityName = "切换到 English"
		};
		AddChild(languageButton);
		languageButton.Size = languageButton.CustomMinimumSize;
		languageButton.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomRight, LayoutPresetMode.KeepSize, margin: 16);
		languageButton.Pressed += () =>
		{
			var game = GameManager.Instance;
			game.Settings.Locale = game.Settings.Locale == L10n.English ? L10n.Chinese : L10n.English;
			game.ApplySettings(game.Settings);
		};
		hero.VisibilityChanged += () => languageButton.Visible = hero.Visible;

		// Modal Overlays
		_saveSelectPanel = new SaveSelectPanel { Visible = false };
		_saveSelectPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			startBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		AddChild(_saveSelectPanel);

		_settingsPanel = new SettingsPanel { Visible = false };
		_settingsPanel.Closed += () =>
		{
			_heroAnchor.Visible = true;
			settingsBtn.GrabFocus();
			RefreshArchiveBanner();
		};
		AddChild(_settingsPanel);

		RefreshArchiveBanner();
		startBtn.GrabFocus();
	}

	public void OpenSaveSelection()
	{
		_heroAnchor.Visible = false;
		_saveSelectPanel.Open(SaveSelectPanel.PanelMode.StartOrLoad);
	}

	public void OpenSettings()
	{
		_heroAnchor.Visible = false;
		_settingsPanel.Open();
	}

	private void RefreshArchiveBanner()
	{
		int used = 0;
		var summaries = SaveManager.Instance.GetAllSlotSummaries();
		for (int i = 0; i < summaries.Count; i++)
		{
			if (summaries[i].Exists) used++;
		}
		_summaryBannerLabel.Text = $"{used:00} / {SaveManager.MaxSlots:00}";
	}

	private void PlaceTerminal()
	{
		_heroAnchor.Position = new Vector2(Mathf.Round(Size.X * 0.082f), Mathf.Round((Size.Y - 296f) * 0.48f));
		_heroAnchor.Size = new Vector2(328f, 0f);
		_fixtureLabel.Position = FixtureCenter + new Vector2(82f, 168f);
		QueueRedraw();
	}

	private Vector2 FixtureCenter => new(Mathf.Round(Size.X * 0.712f), Mathf.Round(Size.Y * 0.49f));

	public override void _Draw()
	{
		var sm = StyleManager.Instance;
		DrawRect(new Rect2(Vector2.Zero, Size), sm.BgCanvas);
		DrawChamber(sm);
		DrawFixture(sm);
	}

	private void DrawChamber(StyleManager sm)
	{
		float w = Size.X;
		float h = Size.Y;
		float sill = Mathf.Round(h * 0.695f);
		DrawRect(new Rect2(0f, sill, w, h - sill), sm.SurfacePanelSolid);
		DrawLine(new Vector2(0f, sill), new Vector2(w, sill), sm.BoardGridLine, 2f);

		// Recessed observation wall, structural ribs and floor seams.
		var wall = new Rect2(w * 0.395f, 54f, w * 0.605f + 80f, sill - 80f);
		if (wall.Size.Y <= 2f) return;
		DrawColoredPolygon(sm.BuildChamferPolygon(wall, 44f, 0f, 0f, 44f), sm.SurfacePanelSolid);
		var rim = sm.BuildChamferPolygon(wall.Grow(-6f), 40f, 0f, 0f, 40f);
		for (int i = 1; i < rim.Length; i++)
			DrawLine(rim[i - 1], rim[i], sm.BoardGridLine);
		DrawLine(rim[^1], rim[0], sm.BoardGridLine);

		for (int x = 0; x < w + 64f; x += 64)
		{
			float top = x < wall.Position.X + 56f ? 0f : wall.Position.Y + 12f;
			DrawLine(new Vector2(x, top), new Vector2(x, sill - 2f), sm.BoardTileA);
			DrawLine(new Vector2(x, sill + 2f), new Vector2(x + (x - w * 0.5f) * 0.35f, h), sm.BoardGridLine);
		}
		for (float y = sill + 24f, pitch = 32f; y < h; y += pitch, pitch += 8f)
			DrawLine(new Vector2(0f, y), new Vector2(w, y), sm.BoardGridLine);

		// Two rigid bulkheads continue out of frame rather than enclosing the screen in a UI border.
		foreach (float x in new[] { w * 0.428f, w * 0.956f })
		{
			DrawPolyline(new[] { new Vector2(x - 32f, 0f), new Vector2(x - 32f, 34f), new Vector2(x, 66f), new Vector2(x, sill) }, sm.BoardGridLine, 2f);
			DrawLine(new Vector2(x + 8f, 76f), new Vector2(x + 8f, sill - 18f), sm.BoardTileB, 4f);
		}
	}

	private void DrawFixture(StyleManager sm)
	{
		// The sloped front apron, recessed bed and jaws give the fixture a physical section.
		var c = FixtureCenter;
		var bed = new Rect2(c + new Vector2(-208f, -151f), new Vector2(416f, 302f));
		var baseFront = new Rect2(bed.Position + new Vector2(8f, 14f), bed.Size - new Vector2(16f, 0f));
		DrawColoredPolygon(sm.BuildChamferPolygon(baseFront, 30f, 30f, 24f, 24f), sm.BoardTileA);
		DrawLine(new Vector2(bed.Position.X + 32f, bed.End.Y + 12f), new Vector2(bed.End.X - 32f, bed.End.Y + 12f), sm.BorderStruct, 2f);
		sm.DrawChamferPanel(this, bed, 30f, sm.SurfacePanelSolid, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		var cavity = bed.Grow(-16f);
		DrawColoredPolygon(sm.BuildChamferPolygon(cavity, 20f, 20f, 20f, 20f), sm.SurfaceRecessed);
		sm.DrawCornerBrackets(this, cavity.Grow(-14f), sm.BorderStruct, 16f);

		for (int x = -170; x <= 170; x += 340)
		for (int y = -114; y <= 114; y += 228)
		{
			var fastener = c + new Vector2(x, y);
			DrawRect(new Rect2(fastener, new Vector2(8f, 6f)), sm.BorderStruct);
			DrawRect(new Rect2(fastener, new Vector2(6f, 2f)), sm.BevelLight);
		}
		DrawRect(new Rect2(c + new Vector2(-158f, -18f), new Vector2(316f, 58f)), sm.BoardTileB);
		DrawRect(new Rect2(c + new Vector2(-18f, -108f), new Vector2(36f, 216f)), sm.BoardTileB);
		DrawRect(new Rect2(c + new Vector2(-80f, -63f), new Vector2(160f, 126f)), sm.BorderStruct);
		DrawRect(new Rect2(c + new Vector2(-76f, -59f), new Vector2(152f, 118f)), sm.BoardTileA);
		DrawFixtureGrid(c, sm);

		DrawClamp(c + new Vector2(-176f, -34f), false, sm);
		DrawClamp(c + new Vector2(86f, -34f), true, sm);
		DrawJaw(c, -1f, sm);
		DrawJaw(c, 1f, sm);

		// The body is a solid black cube silhouette; the only cyan marks are the displaced grid segments.
		var top = c + new Vector2(0f, -48f);
		var left = c + new Vector2(-42f, -26f);
		var right = c + new Vector2(42f, -26f);
		DrawColoredPolygon(new[] { top, right, right + new Vector2(0f, 50f), c + new Vector2(0f, 46f), left + new Vector2(0f, 50f), left }, Colors.Black);
		DrawLine(left + new Vector2(0f, 50f), left, sm.InkSecondary);
		DrawLine(left, top, sm.InkSecondary);
		DrawLine(top, right, sm.InkMuted);

		for (int i = 0; i < 9; i++)
		{
			float x = c.X - 48f + i * 12f;
			DrawLine(new Vector2(x, c.Y + 132f), new Vector2(x, c.Y + (i % 4 == 0 ? 122f : 126f)), sm.BevelLight, 2f);
		}
		DrawPolyline(new[] { c + new Vector2(72f, 151f), c + new Vector2(72f, 177f), c + new Vector2(78f, 177f) }, sm.BevelLight);
	}

	private void DrawFixtureGrid(Vector2 c, StyleManager sm)
	{
		for (int x = -64; x <= 64; x += 16)
			DrawLine(c + new Vector2(x, -58f), c + new Vector2(x, 58f), sm.BorderStruct);
		for (int y = -48; y <= 48; y += 16)
		{
			if (y is not (-16 or 16))
			{
				DrawLine(c + new Vector2(-76f, y), c + new Vector2(76f, y), sm.BorderStruct);
				continue;
			}
			for (int sign = -1; sign <= 1; sign += 2)
			{
				var outer = c + new Vector2(sign * 76f, y);
				var elbow = c + new Vector2(sign * 62f, y);
				var shift = c + new Vector2(sign * 60f, y + 2f);
				DrawLine(outer, elbow, sm.BorderStruct);
				DrawLine(elbow, shift, sm.SignalCyan);
				DrawLine(shift, c + new Vector2(sign * 42f, y + 2f), sm.BorderStruct);
			}
		}
	}

	private void DrawClamp(Vector2 position, bool right, StyleManager sm)
	{
		var basePlate = new Rect2(position, new Vector2(90f, 68f));
		sm.DrawChamferPanel(this, basePlate, 10f, sm.SurfaceKeycap, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		var well = new Rect2(position + new Vector2(right ? 32f : 10f, 12f), new Vector2(48f, 44f));
		sm.DrawRecessedWell(this, well);
		var copperShade = new Color("7A3F2A");
		var copperFace = new Color("B4602F");
		var copperEdge = new Color("E08B4E");
		for (int i = 0; i < 4; i++)
		{
			var winding = new Rect2(well.Position + new Vector2(6f + i * 10f, 7f), new Vector2(7f, 29f));
			DrawRect(winding, copperShade);
			DrawRect(new Rect2(winding.Position, new Vector2(5f, 24f)), copperFace);
			DrawRect(new Rect2(winding.Position, new Vector2(2f, 24f)), copperEdge);
		}
		DrawRect(new Rect2(position + new Vector2(right ? 18f : 66f, 14f), new Vector2(6f, 2f)), sm.SignalAmber);
	}

	private void DrawJaw(Vector2 c, float sign, StyleManager sm)
	{
		Vector2 Point(float x, float y) => c + new Vector2(x, y * sign);
		var pivot = new Rect2(Point(-22f, 86f) - new Vector2(0f, 14f), new Vector2(44f, 28f));
		sm.DrawChamferPanel(this, pivot, 5f, sm.SurfaceKeycap, sm.BorderStruct, sm.BevelLight, sm.BevelDark, allCorners: true);
		DrawColoredPolygon(new[] { Point(-25f, 74f), Point(25f, 74f), Point(25f, 56f), Point(14f, 45f), Point(-14f, 45f), Point(-25f, 56f) }, sm.BorderStruct);
		DrawLine(Point(-20f, 72f), Point(-20f, 58f), sm.InkMuted, 2f);
		DrawLine(Point(-14f, 46f), Point(14f, 46f), sm.BevelLight, 2f);
	}
}

internal static class SessionMenuLayout
{
	internal static CenterContainer AddModalCenter(Control parent, out Control overlay)
	{
		overlay = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
		parent.AddChild(overlay);
		overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var scrim = new ColorRect
		{
			Color = new Color(StyleManager.Instance.BgCanvas, 0.64f),
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		overlay.AddChild(scrim);
		scrim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		overlay.AddChild(center);
		center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		return center;
	}

	internal static MarginContainer Pad(Control parent, int x, int y)
	{
		var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		margin.AddThemeConstantOverride("margin_left", x);
		margin.AddThemeConstantOverride("margin_right", x);
		margin.AddThemeConstantOverride("margin_top", y);
		margin.AddThemeConstantOverride("margin_bottom", y);
		parent.AddChild(margin);
		return margin;
	}

	internal static ColorRect Divider() => new()
	{
		Color = StyleManager.Instance.BorderStruct,
		CustomMinimumSize = new Vector2(0, 2),
		MouseFilter = Control.MouseFilterEnum.Ignore
	};

	internal static RecessedSlotContainer Well(Control parent)
	{
		var well = new RecessedSlotContainer();
		parent.AddChild(well);
		return well;
	}

	internal static Label Readout(Control parent, string caption, Color valueColor)
	{
		var sm = StyleManager.Instance;
		parent.AddChild(sm.ApplyLabelStyle(new Label { Text = caption }, sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary));
		var value = sm.ApplyLabelStyle(new Label
		{
			HorizontalAlignment = HorizontalAlignment.Right,
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
		}, sm.MonoBoldFont, sm.SizeBodyMeta, valueColor);
		parent.AddChild(value);
		return value;
	}

	internal static Label StatusLine(Control parent)
	{
		var sm = StyleManager.Instance;
		var label = sm.ApplyLabelStyle(new Label
		{
			CustomMinimumSize = new Vector2(0, 20),
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			VerticalAlignment = VerticalAlignment.Center
		}, sm.UiFont, sm.SizeBodyMeta, sm.InkSecondary);
		Pad(Well(parent), 10, 4).AddChild(label);
		return label;
	}

	internal static void SetStatus(Label label, string text, bool error = false)
	{
		var sm = StyleManager.Instance;
		label.Text = text;
		label.AddThemeColorOverride("font_color", error ? sm.SignalCoral : sm.InkSecondary);
	}
}
