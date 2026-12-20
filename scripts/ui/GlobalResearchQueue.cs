#nullable enable
using System.Collections.Generic;
using Godot;

/// <summary>Right-aligned FIFO status with project hints on the persistent session overlay.</summary>
public sealed partial class GlobalResearchQueue : HBoxContainer
{
	private const int VisibleLimit = 4;
	private static PackedScene? _entryScene;

	private readonly List<QueueEntry> _entries = new();
	private bool _refreshHints;
	private int _shownProgress = -1;
	private string? _shownWaitReason;

	public override void _Ready()
	{
		Refresh(force: true);
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged) _refreshHints = true;
	}

	public override void _Process(double delta) => Refresh();

	private void Refresh(bool force = false)
	{
		var research = ResearchManager.Instance;
		var queue = research.Queue;
		int count = Mathf.Min(queue.Count, VisibleLimit);
		bool structureChanged = force || count != _entries.Count;
		if (!structureChanged)
			for (int i = 0; i < count; i++)
				if (_entries[i].Project.Id != queue[i])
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
			}
			for (int i = _entries.Count; i < count; i++)
			{
				var entry = (_entryScene ??= GD.Load<PackedScene>("res://scene/prefab/research/research_queue_entry.tscn")).Instantiate<QueueEntry>();
				entry.Name = $"Entry{i}";
				AddChild(entry);
				MoveChild(entry, 0); // FIFO head stays rightmost without mirroring the container's screen anchors.
				entry.SetActive(i == 0);
				entry.SetNode(ResearchManager.GetNode(queue[i]));
				_entries.Add(entry);
			}
			for (int i = 0; i < count; i++)
				if (_entries[i].Project.Id != queue[i])
					_entries[i].SetNode(ResearchManager.GetNode(queue[i]));
			var minimum = GetMinimumSize();
			OffsetLeft = OffsetRight - minimum.X;
			OffsetBottom = OffsetTop + minimum.Y;
			Visible = count != 0;
			_shownProgress = -1;
		}

		if (count == 0) return;
		string? waitReason = research.QueueWaitReason;
		if (structureChanged || _refreshHints)
		{
			for (int i = 0; i < count; i++)
				_entries[i].RefreshHint(i == 0 ? waitReason : null);
			_refreshHints = false;
		}
		else if (waitReason != _shownWaitReason)
		{
			_entries[0].RefreshHint(waitReason);
		}
		_shownWaitReason = waitReason;
		int progress = research.CurrentProgress;
		if (_shownProgress != progress)
		{
			_shownProgress = progress;
			_entries[0].SetProgress((float)progress / _entries[0].Project.RequiredProgress);
		}
	}
}
