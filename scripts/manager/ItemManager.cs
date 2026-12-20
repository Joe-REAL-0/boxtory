#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed record ItemDefinition
{
	public const int MaxLevel = 10;
	public string Id { get; }
	public string Name { get; }
	public int BaseValue { get; internal init; }
	public int Value => PackedValue.ToInt32Checked();
	internal Credits PackedValue => RecipeManager.Instance.ScalePacked(BaseValue, PackingLevel);
	internal Credits LiquidationValue => PackedValue;
	internal Credits SaleValue => PackedValue;
	public int BaseProcessingDifficulty { get; }
	public int PackingLevel { get; }
	public int ProcessingDifficulty => BaseProcessingDifficulty;
	public int MaxPackingLevel => FoldingEngines.LevelOf(Id) != 0 ? 0 : int.MaxValue;
	internal int BaseResearchValue { get; init; }
	public int ResearchValue => PackedResearchValue.ToInt32Checked();
	internal Credits PackedResearchValue => ItemManager.Instance.GetResearchValue(Id, PackingLevel);
	public bool Unlocked { get; internal set; }

	internal ItemDefinition(string id, string name, int value, int processingDifficulty, int researchValue, int packingLevel = 0, bool unlocked = true)
	{
		if (processingDifficulty is < 1 or > MaxLevel) throw new ArgumentOutOfRangeException(nameof(processingDifficulty));
		if (packingLevel < 0 || packingLevel > (FoldingEngines.LevelOf(id) != 0 ? 0 : int.MaxValue))
			throw new ArgumentOutOfRangeException(nameof(packingLevel));
		if (researchValue < 0) throw new ArgumentOutOfRangeException(nameof(researchValue));
		Id = id;
		Name = name;
		BaseValue = value;
		BaseProcessingDifficulty = processingDifficulty;
		BaseResearchValue = researchValue;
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
	internal string GetDisplayName(string id) => _prototypes[id].Name;
	internal Credits GetSaleValue(string id) => _prototypes[id].SaleValue;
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
        return new(prototype.Id, prototype.Name, prototype.BaseValue, prototype.BaseProcessingDifficulty, prototype.BaseResearchValue, packingLevel ?? prototype.PackingLevel, prototype.Unlocked);
	}
	public bool TryGetInfo(string id, out ItemDefinition? item)
	{
		if (_prototypes.TryGetValue(id, out var prototype)) { item = Copy(prototype); return true; }
		item = null;
		return false;
	}

	public bool IsUnlocked(string id) => _prototypes[id].Unlocked;
	internal int GetResearchValue(string id) => _prototypes[id].BaseResearchValue;
	internal Credits GetResearchValue(string id, int packingLevel) => RecipeManager.Instance.ScalePacked(_prototypes[id].BaseResearchValue, packingLevel);
	public void SetUnlocked(string id, bool unlocked) { _prototypes[id].Unlocked = unlocked; PrototypeCatalog.NotifyChanged(); }
	public void SetValue(string id, int value) { _prototypes[id] = _prototypes[id] with { BaseValue = value }; PrototypeCatalog.NotifyChanged(); }
	public void SetResearchValue(string id, int value)
	{
		if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
		_prototypes[id] = _prototypes[id] with { BaseResearchValue = value };
		PrototypeCatalog.NotifyChanged();
	}
	public List<ItemPrototypeSnapshot> ExportPrototypeSnapshot()
	{
		var result = new List<ItemPrototypeSnapshot>();
		foreach (var item in _prototypes.Values) result.Add(new() { Id = item.Id, Name = item.Name, Value = item.BaseValue,
			ProcessingDifficulty = item.BaseProcessingDifficulty, PackingLevel = item.PackingLevel, ResearchValue = item.BaseResearchValue, Unlocked = item.Unlocked });
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<ItemPrototypeSnapshot> snapshot)
	{
		var baseline = CatalogLoader.Load().Items.ToDictionary(item => item.Id, StringComparer.Ordinal);
		var text = new LegacyPrototypeText("item");
		var next = new Dictionary<string, ItemDefinition>(StringComparer.Ordinal);
		foreach (var item in snapshot)
		{
			string name = baseline.TryGetValue(item.Id, out var resource) ? text.Normalize(item.Name, resource.DisplayName) : item.Name;
			next.Add(item.Id, new(item.Id, name, item.Value, item.ProcessingDifficulty, item.ResearchValue, item.PackingLevel, item.Unlocked));
		}
		_prototypes.Clear();
		foreach (var pair in next) _prototypes.Add(pair.Key, pair.Value);
		ItemIds = new List<string>(next.Keys).AsReadOnly();
		PrototypeCatalog.NotifyChanged();
	}
	public void ResetToResources() => LoadPrototypes();
	private void LoadPrototypes()
	{
		_prototypes.Clear();
		var catalog = CatalogLoader.Load();
		var resources = catalog.Items;
		var defaultResearchValues = DefaultResearchValues(catalog);
		var ids = new string[resources.Count];
		for (int i = 0; i < resources.Count; i++)
		{
			var item = resources[i];
			int researchValue = item.InitialResearchValue > 0 ? item.InitialResearchValue : defaultResearchValues[item.Id];
			_prototypes.Add(item.Id, new(item.Id, item.DisplayName, item.Value, item.ProcessingDifficulty, researchValue, item.PackingLevel, item.Unlocked));
			_icons[item.Id] = item.Icon;
			ids[i] = item.Id;
		}
		ItemIds = Array.AsReadOnly(ids);
		PrototypeCatalog.NotifyChanged();
	}

	// Depth is the number of successive manufacturing steps, not machine difficulty or packing level.
	// For alternative recipes use the shallowest route; assembly waits for its deepest ingredient.
	internal static Dictionary<string, int> DefaultResearchValues(CatalogResource catalog)
	{
		const int step = ResearchManager.InitialResearchValuePerStep;
		var values = new Dictionary<string, int>(catalog.Items.Count, StringComparer.Ordinal);
		foreach (var item in catalog.Items) values.Add(item.Id, step);
		var processingIds = new HashSet<string>(StringComparer.Ordinal);
		foreach (var machine in catalog.Machines)
			if (machine.Kind is BuildingKind.Furnace or BuildingKind.Processor or BuildingKind.Assembler)
				processingIds.UnionWith(machine.RecipeIds);
		var processing = new List<RecipeResource>(processingIds.Count);
		foreach (var recipe in catalog.Recipes)
		{
			if (!processingIds.Contains(recipe.Id)) continue;
			processing.Add(recipe);
			foreach (var output in recipe.Outputs) values[output.ResourceId] = int.MaxValue;
		}
		bool changed;
		do
		{
			changed = false;
			foreach (var recipe in processing)
			{
				int deepest = 0;
				foreach (var input in recipe.Inputs) deepest = Math.Max(deepest, values[input.ResourceId]);
				if (deepest == int.MaxValue) continue;
				foreach (var output in recipe.Outputs)
				{
					if (deepest + step >= values[output.ResourceId]) continue;
					values[output.ResourceId] = deepest + step;
					changed = true;
				}
			}
		} while (changed);
		if (values.ContainsValue(int.MaxValue)) throw new InvalidOperationException("A manufactured item has no route from raw materials.");
		return values;
	}

	public ItemSaveData SerializeItem(ItemDefinition item) => item.Serialize();
	public ItemDefinition DeserializeItem(ItemSaveData data) => ItemDefinition.Deserialize(data);
}
