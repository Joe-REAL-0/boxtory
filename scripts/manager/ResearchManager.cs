#nullable enable
using System;
using System.Collections.Generic;

/// <summary>Owns the global mutable item-to-research-value table. All research value queries and adjustments go through here.</summary>
public sealed class ResearchManager
{
	public const int ValuePerProgressPercent = 500;
	public const int MaxProgressPercentPerItem = 10;

	public static ResearchManager Instance { get; } = new();
	private readonly Dictionary<string, int> _researchValues = new(StringComparer.Ordinal);
	public IReadOnlyDictionary<string, int> ResearchValues { get; }

	private ResearchManager()
	{
		ResearchValues = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(_researchValues);
		Reset();
	}

	public void Reset()
	{
		_researchValues.Clear();
		foreach (string id in ItemManager.Instance.ItemIds)
			_researchValues[id] = ItemManager.Instance.GetInfo(id).ResearchValue;
	}

	public int GetResearchValue(string itemId) =>
		_researchValues.TryGetValue(itemId, out int value) ? value : throw new KeyNotFoundException($"Unknown item '{itemId}'.");

	public int GetResearchValue(ItemDefinition item) => GetResearchValue(item.Id);

	public void SetResearchValue(string itemId, int value)
	{
		if (!_researchValues.ContainsKey(itemId)) throw new KeyNotFoundException($"Unknown item '{itemId}'.");
		if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
		_researchValues[itemId] = value;
	}

	public int AdjustResearchValue(string itemId, int delta)
	{
		int current = GetResearchValue(itemId);
		int next = Math.Max(0, current + delta);
		_researchValues[itemId] = next;
		return next;
	}

	/// <summary>Snapshot of every item's current research value for serialization.</summary>
	public Dictionary<string, int> ExportValues() => new(_researchValues, StringComparer.Ordinal);

	/// <summary>Restores a snapshot; missing or negative entries fall back to the prototype values.</summary>
	public void ImportValues(IReadOnlyDictionary<string, int>? values)
	{
		Reset();
		if (values == null) return;
		foreach (var (id, value) in values)
			if (_researchValues.ContainsKey(id) && value >= 0)
				_researchValues[id] = value;
	}

	/// <summary>Consumes one research study of the item: computes progress % from current value (1% per 500, max 10%), then decrements global value by 1.</summary>
	public int ConsumeForResearch(string itemId)
	{
		int value = GetResearchValue(itemId);
		int progress = ProgressPercentForValue(value);
		if (value > 0) _researchValues[itemId] = value - 1;
		return progress;
	}

	public static int ProgressPercentForValue(int researchValue) =>
		researchValue <= 0 ? 0 : Math.Min(MaxProgressPercentPerItem, researchValue / ValuePerProgressPercent);
}
