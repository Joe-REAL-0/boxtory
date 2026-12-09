#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>Compact, non-interactive FIFO status for the persistent session overlay.</summary>
public sealed partial class GlobalResearchQueue : Control
{
	public const float TileWidth = 72f;
	public const float TileHeight = 88f;
	public const float WaitingIconSize = 48f;
	public const float ActiveIconSize = 57.6f;
	public const float TileGap = 8f;

	private readonly List<QueueEntry> _entries = new();
	private readonly List<string> _shownIds = new();
	private int _shownData = -1;

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		SetProcess(true);
		Refresh(force: true);
	}

	public override void _Process(double delta) => Refresh();

	private void Refresh(bool force = false)
	{
		var research = ResearchManager.Instance;
		var queue = research.Queue;
		bool structureChanged = force || queue.Count != _shownIds.Count;
		if (!structureChanged)
			for (int i = 0; i < queue.Count; i++)
				if (!string.Equals(queue[i], _shownIds[i], StringComparison.Ordinal))
				{
					structureChanged = true;
					break;
				}

		if (structureChanged)
		{
			while (_entries.Count > queue.Count)
			{
				var last = _entries[^1];
				RemoveChild(last);
				last.QueueFree();
				_entries.RemoveAt(_entries.Count - 1);
				_shownIds.RemoveAt(_shownIds.Count - 1);
			}
			for (int i = _entries.Count; i < queue.Count; i++)
			{
				string id = queue[i];
				var node = ResearchManager.GetNode(id);
				var entry = new QueueEntry { Name = $"Entry{i}" };
				var icon = new MachineThumbControl
				{
					Name = "Icon",
					MouseFilter = MouseFilterEnum.Ignore,
					TextureFilter = TextureFilterEnum.Nearest
				};
				icon.Configure(node.Buildings[0], 0);
				entry.AddChild(icon);
				var progress = new Label
				{
					Name = "Progress",
					HorizontalAlignment = HorizontalAlignment.Center,
					VerticalAlignment = VerticalAlignment.Center,
					MouseFilter = MouseFilterEnum.Ignore
				};
				var style = StyleManager.Instance;
				progress.AddThemeFontOverride("font", style.MonoFont);
				progress.AddThemeFontSizeOverride("font_size", style.SizeMicroTag);
				entry.AddChild(progress);
				entry.SetControls(icon, progress);
				AddChild(entry);
				_entries.Add(entry);
				_shownIds.Add(id);
			}
			for (int i = 0; i < queue.Count; i++)
			{
				if (_shownIds[i] != queue[i])
				{
					_shownIds[i] = queue[i];
					var node = ResearchManager.GetNode(queue[i]);
					_entries[i].SetNode(node);
				}
				_entries[i].Name = $"Entry{i}";
				_entries[i].Position = new Vector2(i * (TileWidth + TileGap), 0f);
				_entries[i].Size = new Vector2(TileWidth, TileHeight);
				_entries[i].SetActive(i == 0);
			}
			_shownData = -1;
		}

		bool dataChanged = _shownData != research.CurrentData;
		if (!structureChanged && !dataChanged) return;
		_shownData = research.CurrentData;
		if (_entries.Count != 0)
		{
			var node = ResearchManager.GetNode(queue[0]);
			float fraction = node.RequiredData > 0
				? Mathf.Clamp((float)research.CurrentData / node.RequiredData, 0f, 1f) : 0f;
			_entries[0].SetProgress(fraction);
			_entries[0].ProgressLabel.Text = node.RequiredData > 0 ? $"{Mathf.RoundToInt(fraction * 100f)}%" : "100%";
		}
		Visible = _entries.Count != 0;
		CustomMinimumSize = new Vector2(_entries.Count == 0 ? 0 : _entries.Count * TileWidth + (_entries.Count - 1) * TileGap, _entries.Count == 0 ? 0 : TileHeight);
		Size = CustomMinimumSize;
	}
}

internal sealed partial class QueueEntry : Control
{
	private MachineThumbControl _icon = null!;
	private float _fraction;
	private bool _configured;
	private bool _active;
	public Label ProgressLabel { get; private set; } = null!;

	public QueueEntry() => MouseFilter = MouseFilterEnum.Ignore;

	public void SetControls(MachineThumbControl icon, Label progress)
	{
		_icon = icon;
		ProgressLabel = progress;
		ProgressLabel.Position = new Vector2(0f, 68f);
		ProgressLabel.Size = new Vector2(GlobalResearchQueue.TileWidth, 18f);
	}

	public void SetNode(ResearchNode node) => _icon.Configure(node.Buildings[0], 0);

	public void SetActive(bool active)
	{
		if (_configured && _active == active) return;
		_configured = true;
		_active = active;
		float iconSize = active ? GlobalResearchQueue.ActiveIconSize : GlobalResearchQueue.WaitingIconSize;
		_icon.Size = new Vector2(iconSize, iconSize);
		_icon.Position = new Vector2((GlobalResearchQueue.TileWidth - iconSize) * 0.5f, active ? 5f : 9.8f);
		ProgressLabel.Visible = active;
		QueueRedraw();
	}

	public void SetProgress(float fraction)
	{
		if (_fraction == fraction) return;
		_fraction = fraction;
		QueueRedraw();
	}

	public override void _Draw()
	{
		if (!_active) return;
		var sm = StyleManager.Instance;
		// Outline and progress sit outside the opaque MachineThumbControl well.
		var rect = new Rect2(2f, 0f, GlobalResearchQueue.TileWidth - 4f, GlobalResearchQueue.ActiveIconSize + 10f);
		DrawRect(rect, new Color(sm.SignalCyan, 0.14f));
		DrawRect(rect, sm.SignalCyan, false, 1.5f);
		if (_fraction <= 0f) return;
		float x = rect.Position.X + 1f;
		float y = rect.Position.Y + 1f;
		float w = rect.Size.X - 2f;
		float h = rect.Size.Y - 2f;
		float remaining = (w + h) * 2f * _fraction;
		var color = sm.SignalAmber;
		DrawSide(new Vector2(x, y), new Vector2(x + w, y), ref remaining, color);
		DrawSide(new Vector2(x + w, y), new Vector2(x + w, y + h), ref remaining, color);
		DrawSide(new Vector2(x + w, y + h), new Vector2(x, y + h), ref remaining, color);
		DrawSide(new Vector2(x, y + h), new Vector2(x, y), ref remaining, color);
	}

	private void DrawSide(Vector2 start, Vector2 end, ref float remaining, Color color)
	{
		if (remaining <= 0f) return;
		float length = start.DistanceTo(end);
		float drawn = Mathf.Min(length, remaining);
		DrawLine(start, start.Lerp(end, drawn / length), color, 2.5f, false);
		remaining -= drawn;
	}
}
