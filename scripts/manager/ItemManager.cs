#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public sealed record ItemDefinition
{
	public const int MaxLevel = 10;
	public string Id { get; }
	public string Name { get; }
	public int Value { get; internal init; }
	public int BaseProcessingDifficulty { get; }
	public int PackingLevel { get; }
	public int ProcessingDifficulty => BaseProcessingDifficulty + PackingLevel;
	public int MaxPackingLevel => FoldingEngines.LevelOf(Id) != 0 ? 0 : int.MaxValue - BaseProcessingDifficulty;
	public int ResearchValue { get; internal init; }
	public bool Unlocked { get; internal set; }

	internal ItemDefinition(string id, string name, int value, int processingDifficulty, int researchValue, int packingLevel = 0, bool unlocked = true)
	{
		if (processingDifficulty is < 1 or > MaxLevel) throw new ArgumentOutOfRangeException(nameof(processingDifficulty));
		if (packingLevel < 0 || packingLevel > (FoldingEngines.LevelOf(id) != 0 ? 0 : int.MaxValue - processingDifficulty))
			throw new ArgumentOutOfRangeException(nameof(packingLevel));
		if (researchValue < 0) throw new ArgumentOutOfRangeException(nameof(researchValue));
		Id = id;
		Name = name;
		Value = value;
		BaseProcessingDifficulty = processingDifficulty;
		ResearchValue = researchValue;
		Unlocked = unlocked;
		PackingLevel = packingLevel;
	}

	public ItemSaveData Serialize() => new() { Id = Id, PackingLevel = PackingLevel };

	public static ItemDefinition Deserialize(ItemSaveData data) =>
		data != null && !string.IsNullOrWhiteSpace(data.Id)
			? ItemManager.Instance.Create(data.Id, data.PackingLevel)
			: throw new ArgumentException("Invalid serialized item data.", nameof(data));

	public static ItemDefinition? DeserializeOrNull(ItemSaveData? data) =>
		data != null && !string.IsNullOrWhiteSpace(data.Id)
			? ItemManager.Instance.Create(data.Id, data.PackingLevel)
			: null;
}

/// <summary>Loads resource prototypes at startup and gives every caller an independent item.</summary>
public partial class ItemManager : Node
{
	public const string SingularityOreId = "singularity_crystal";
	public const string CopperOreId = "copper_ore", IronOreId = "iron_ore";
	public const string CopperIngotId = "copper_ingot", IronIngotId = "iron_ingot";
	[Export] private CatalogResource _catalog = null!;
	public static ItemManager Instance { get; private set; } = null!;
	private readonly Dictionary<string, ItemDefinition> _prototypes = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Texture2D> _icons = new(StringComparer.Ordinal);
	internal Texture2D GetIcon(string id) => _icons[id];
	public IReadOnlyList<string> ItemIds { get; private set; } = Array.Empty<string>();

	public override void _EnterTree()
	{
		Instance = this;
		LoadPrototypes();
	}

	public override void _ExitTree()
	{
		if (Instance == this) Instance = null!;
	}

	public ItemDefinition GetInfo(string id) => Copy(_prototypes[id]);
	public ItemDefinition Copy(ItemDefinition item) => item with { };
	public ItemDefinition Create(string id, int? packingLevel = null)
	{
		var prototype = _prototypes[id];
		return new(prototype.Id, prototype.Name, prototype.Value, prototype.BaseProcessingDifficulty, prototype.ResearchValue, packingLevel ?? prototype.PackingLevel, prototype.Unlocked);
	}
	public bool TryGetInfo(string id, out ItemDefinition? item)
	{
		if (_prototypes.TryGetValue(id, out var prototype)) { item = Copy(prototype); return true; }
		item = null;
		return false;
	}

	public bool IsUnlocked(string id) => _prototypes[id].Unlocked;
	internal int GetResearchValue(string id) => _prototypes[id].ResearchValue;
	public void SetUnlocked(string id, bool unlocked) { _prototypes[id].Unlocked = unlocked; PrototypeCatalog.NotifyChanged(); }
	public void SetValue(string id, int value) { _prototypes[id] = _prototypes[id] with { Value = value }; PrototypeCatalog.NotifyChanged(); }
	public void SetResearchValue(string id, int value)
	{
		if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
		_prototypes[id] = _prototypes[id] with { ResearchValue = value };
		PrototypeCatalog.NotifyChanged();
	}
	public List<ItemPrototypeSnapshot> ExportPrototypeSnapshot()
	{
		var result = new List<ItemPrototypeSnapshot>();
		foreach (var item in _prototypes.Values) result.Add(new() { Id = item.Id, Name = item.Name, Value = item.Value,
			ProcessingDifficulty = item.BaseProcessingDifficulty, PackingLevel = item.PackingLevel, ResearchValue = item.ResearchValue, Unlocked = item.Unlocked });
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<ItemPrototypeSnapshot> snapshot)
	{
		var next = new Dictionary<string, ItemDefinition>(StringComparer.Ordinal);
		foreach (var item in snapshot) next.Add(item.Id, new(item.Id, item.Name, item.Value, item.ProcessingDifficulty, item.ResearchValue, item.PackingLevel, item.Unlocked));
		_prototypes.Clear();
		foreach (var pair in next) _prototypes.Add(pair.Key, pair.Value);
		ItemIds = new List<string>(next.Keys).AsReadOnly();
		PrototypeCatalog.NotifyChanged();
	}
	public void ResetToResources() => LoadPrototypes();
	private void LoadPrototypes()
	{
		_prototypes.Clear();
		var resources = CatalogLoader.Load().Items;
		var ids = new string[resources.Count];
		for (int i = 0; i < resources.Count; i++)
		{
			var item = resources[i];
			_prototypes.Add(item.Id, new(item.Id, item.DisplayName, item.Value, item.ProcessingDifficulty, item.ResearchValue, item.PackingLevel, item.Unlocked));
			_icons[item.Id] = item.Icon;
			ids[i] = item.Id;
		}
		ItemIds = Array.AsReadOnly(ids);
		PrototypeCatalog.NotifyChanged();
	}
	public ItemSaveData SerializeItem(ItemDefinition item) => item.Serialize();
	public ItemDefinition DeserializeItem(ItemSaveData data) => ItemDefinition.Deserialize(data);
}
