#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>Compact, non-interactive FIFO status for the persistent session overlay.</summary>
public sealed partial class GlobalResearchQueue : HBoxContainer
{
	private const int VisibleLimit = 4;
	private static PackedScene? _entryScene;

	private readonly List<QueueEntry> _entries = new();
	private readonly List<string> _shownIds = new();
	private int _shownProgress = -1;
	private string? _shownWaitReason;

	public override void _Ready()
	{
		Refresh(force: true);
	}

	public override void _Process(double delta) => Refresh();

	private void Refresh(bool force = false)
	{
		var research = ResearchManager.Instance;
		var queue = research.Queue;
		int count = Math.Min(queue.Count, VisibleLimit);
		bool structureChanged = force || count != _shownIds.Count;
		if (!structureChanged)
			for (int i = 0; i < count; i++)
				if (!string.Equals(queue[i], _shownIds[i], StringComparison.Ordinal))
				{
					structureChanged = true;
					break;
				}

		if (structureChanged)
		{
			while (_entries.Count > count)
			{
				var last = _entries[^1];
				RemoveChild(last);
				last.QueueFree();
				_entries.RemoveAt(_entries.Count - 1);
				_shownIds.RemoveAt(_shownIds.Count - 1);
			}
			for (int i = _entries.Count; i < count; i++)
			{
				string id = queue[i];
				var node = ResearchManager.GetNode(id);
				var entry = (_entryScene ??= GD.Load<PackedScene>("res://scene/prefab/research/research_queue_entry.tscn")).Instantiate<QueueEntry>();
				entry.Name = $"Entry{i}";
				AddChild(entry);
				MoveChild(entry, 0); // FIFO head stays rightmost without mirroring the container's screen anchors.
				entry.SetNode(node);
				_entries.Add(entry);
				_shownIds.Add(id);
			}
			for (int i = 0; i < count; i++)
			{
				if (_shownIds[i] != queue[i])
				{
					_shownIds[i] = queue[i];
					var node = ResearchManager.GetNode(queue[i]);
					_entries[i].SetNode(node);
				}
				_entries[i].SetActive(i == 0);
			}
			var minimum = GetMinimumSize();
			OffsetLeft = OffsetRight - minimum.X;
			OffsetBottom = OffsetTop + minimum.Y;
			Visible = count != 0;
			_shownProgress = -1;
		}

		if (_entries.Count != 0)
			_entries[0].SetConsumption(research.CurrentProject!, GameManager.Instance.ActiveWorld);

		bool progressChanged = _shownProgress != research.CurrentProgress;
		string? waitReason = research.QueueWaitReason;
		if (!structureChanged && !progressChanged && waitReason == _shownWaitReason) return;
		_shownWaitReason = waitReason;
		_shownProgress = research.CurrentProgress;
		if (_entries.Count != 0)
		{
			var node = research.CurrentProject!;
			float fraction = node.RequiredProgress > 0
				? Mathf.Clamp((float)research.CurrentProgress / node.RequiredProgress, 0f, 1f) : 0f;
			_entries[0].SetProgress(fraction);
			_entries[0].ProgressLabel.Text = waitReason ?? $"{Mathf.RoundToInt(fraction * 100f)}%";
		}
	}
}
