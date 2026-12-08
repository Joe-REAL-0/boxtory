#nullable enable
using System;
using System.Collections.Generic;

public sealed record ItemDefinition(string Id, string Name, int Value, int ProcessingDifficulty, int ResearchValue)
{
	public const int MaxLevel = 10;
	public int ProcessingDifficulty { get; } = ProcessingDifficulty is >= 1 and <= MaxLevel
		? ProcessingDifficulty : throw new ArgumentOutOfRangeException(nameof(ProcessingDifficulty));
	public int ResearchValue { get; } = ResearchValue >= 0
		? ResearchValue : throw new ArgumentOutOfRangeException(nameof(ResearchValue));

	public ItemSaveData Serialize() => new() { Id = Id };

	public static ItemDefinition Deserialize(ItemSaveData data) =>
		data != null && !string.IsNullOrWhiteSpace(data.Id)
			? ItemManager.Instance.Create(data.Id)
			: throw new ArgumentException("Invalid serialized item data.", nameof(data));

	public static ItemDefinition? DeserializeOrNull(ItemSaveData? data) =>
		data != null && !string.IsNullOrWhiteSpace(data.Id)
			? ItemManager.Instance.Create(data.Id)
			: null;
}

/// <summary>Owns immutable item prototypes. Read metadata with GetInfo; create gameplay items with Create.</summary>
public sealed class ItemManager
{
	public const string WoodId = "wood", PlankId = "plank";
	public const string CopperOreId = "copper_ore", IronOreId = "iron_ore";
	public const string CopperIngotId = "copper_ingot", IronIngotId = "iron_ingot";
	public static ItemManager Instance { get; } = new();
	private readonly Dictionary<string, ItemDefinition> _prototypes = new(StringComparer.Ordinal);
	public IReadOnlyList<string> ItemIds { get; }

	private ItemManager()
	{
		ItemDefinition[] prototypes = {
            new(WoodId, "木材", 1, 1, 520), new(PlankId, "木板", 2, 1, 1050),
            new(CopperOreId, "铜矿石", 2, 2, 1050), new(IronOreId, "铁矿石", 2, 2, 1050),
            new(CopperIngotId, "铜锭", 4, 2, 2550), new(IronIngotId, "铁锭", 4, 2, 2550)
		};
		foreach (var item in prototypes) _prototypes.Add(item.Id, item);
		ItemIds = Array.AsReadOnly(Array.ConvertAll(prototypes, item => item.Id));
	}

	public ItemDefinition GetInfo(string id) => _prototypes[id];
	public ItemDefinition Create(string id) => GetInfo(id) with { };
	public bool TryGetInfo(string id, out ItemDefinition? item) => _prototypes.TryGetValue(id, out item);
	public ItemSaveData SerializeItem(ItemDefinition item) => item.Serialize();
	public ItemDefinition DeserializeItem(ItemSaveData data) => ItemDefinition.Deserialize(data);
}
