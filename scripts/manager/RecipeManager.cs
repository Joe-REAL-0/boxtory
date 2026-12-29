#nullable enable
using System;
using System.Collections.Generic;
using Godot;

public readonly record struct ResourceAmount(string ResourceId, int Amount)
{
	private readonly IReadOnlyList<string>? _wildcardIds;
	public IReadOnlyList<string> WildcardIds => _wildcardIds ?? Array.Empty<string>();
	public int InputIndex { get; init; } = -1;
	public ResourceAmount(string resourceId, int amount, IReadOnlyList<string> wildcardIds, int inputIndex = -1) : this(resourceId, amount)
	{
		var copy = new string[wildcardIds.Count];
		for (int i = 0; i < copy.Length; i++) copy[i] = wildcardIds[i];
		_wildcardIds = Array.AsReadOnly(copy);
		InputIndex = inputIndex;
	}
	public bool Matches(ItemDefinition item)
	{
		if (!string.IsNullOrEmpty(ResourceId) && ResourceId != item.Id) return false;
		foreach (string id in WildcardIds)
			if (!RecipeManager.Instance.MatchesWildcard(id, item)) return false;
		return true;
	}
}

public sealed class Recipe
{
	public string Id { get; }
	public IReadOnlyList<ResourceAmount> Inputs { get; }
	public IReadOnlyList<ResourceAmount> Outputs { get; }
	public int DurationTicks { get; }
	public int PackingLevelDelta { get; }
	internal int ResearchOutputMultiplier { get; }
	public bool Unlocked { get; internal set; }

	internal Recipe(RecipeResource resource)
	{
		Id = resource.Id;
		bool purchase = Id.StartsWith("purchase:", StringComparison.Ordinal);
		// Trade is instantaneous even when an older prototype snapshot contains a delivery time.
		DurationTicks = purchase || Id == RecipeManager.SaleRecipeId ? 0 : resource.DurationTicks;
		if (purchase && (resource.Inputs.Count != 1 || resource.Inputs[0].ResourceId != RecipeManager.FundsId ||
			resource.Outputs.Count != 1 || string.IsNullOrEmpty(resource.Outputs[0].ResourceId) ||
			resource.Outputs[0].ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId))
			throw new ArgumentException($"Purchase '{Id}' must exchange funds for a physical product.");
		if (resource.DurationTicks < 0 || (resource.Inputs.Count == 0 && resource.Outputs.Count == 0) ||
			(DurationTicks == 0 && !purchase && !HasItemInput(resource.Inputs)))
			throw new ArgumentException($"Recipe '{Id}' needs a nonnegative duration and an input that limits instantaneous execution.");
		PackingLevelDelta = resource.PackingLevelDelta;
		Unlocked = resource.Unlocked;
		Inputs = Array.AsReadOnly(ReadAmounts(resource.Inputs));
		Outputs = Array.AsReadOnly(ReadAmounts(resource.Outputs));
		foreach (var output in Outputs)
		{
			if (output.ResourceId != RecipeManager.ResearchDataId) continue;
			if (Outputs.Count != 1 || Inputs.Count != 1 || Inputs[0].Amount != 1 ||
				Inputs[0].ResourceId is RecipeManager.FundsId or RecipeManager.ResearchDataId || PackingLevelDelta != 0)
				throw new ArgumentException($"Research recipe '{Id}' must turn one physical sample into data.");
			ResearchOutputMultiplier = output.Amount;
		}
	}

	private Recipe(Recipe prototype)
	{
		Id = prototype.Id;
		Unlocked = prototype.Unlocked;
		DurationTicks = prototype.DurationTicks;
		PackingLevelDelta = prototype.PackingLevelDelta;
		ResearchOutputMultiplier = prototype.ResearchOutputMultiplier;
		Inputs = prototype.Inputs;
		Outputs = prototype.Outputs;
	}

	internal Recipe Copy() => new(this);

	internal bool TryGetDurationTicks(int packingLevel, out int duration)
	{
		duration = DurationTicks;
		if (duration == 0 || PackingLevelDelta != 0) return true;
		for (int i = 0; i < packingLevel; i++)
		{
			if (duration > int.MaxValue / 80) return false;
			duration *= 80;
		}
		return true;
	}

	private static bool HasItemInput(Godot.Collections.Array<AmountResource> inputs)
	{
		foreach (var input in inputs)
			if (input.ResourceId != RecipeManager.FundsId) return true;
		return false;
	}

	internal static ResourceAmount[] ReadAmounts(Godot.Collections.Array<AmountResource> resources)
	{
		var result = new ResourceAmount[resources.Count];
		for (int i = 0; i < result.Length; i++)
		{
			var resource = resources[i];
			if (resource.Amount <= 0 || resource.InputIndex < -1 ||
				(!string.IsNullOrEmpty(resource.ResourceId) && resource.ResourceId != RecipeManager.FundsId &&
				resource.ResourceId != RecipeManager.ResearchDataId && !ItemManager.Instance.TryGetInfo(resource.ResourceId, out _)))
				throw new ArgumentException("A recipe resource must be recognized and have a positive quantity.");
			foreach (string wildcard in resource.WildcardIds)
				if (!RecipeManager.Instance.HasWildcard(wildcard)) throw new ArgumentException($"Unknown wildcard '{wildcard}'.");
			for (int j = 0; j < i; j++)
				if (!string.IsNullOrEmpty(resource.ResourceId) && result[j].ResourceId == resource.ResourceId)
					throw new ArgumentException($"Recipe lists resource '{resource.ResourceId}' more than once.");
			result[i] = new(resource.ResourceId, resource.Amount, resource.WildcardIds, resource.InputIndex);
		}
		return result;
	}
}

public partial class RecipeManager : Node
{
	public const string FundsId = "funds";
	public const string ResearchDataId = "research_data";
	public const string IronSmeltingId = "iron_smelting";
	public const string CopperSmeltingId = "copper_smelting";
	public const string PackId = "pack", UnpackId = "unpack";
	public const string SaleRecipeId = "sale", SellableWildcard = "sellable";
	public const string PackingLevelZeroWildcard = "packing_level_0", PackingLevelOneWildcard = "packing_level_1";
	public const string ResearchValueNonzeroWildcard = "research_value_nonzero", AnyItemWildcard = "any_item";
	public const string CanPackWildcard = "can_pack", CanUnpackWildcard = "can_unpack";

	public static RecipeManager Instance { get; private set; } = null!;
	private readonly Dictionary<string, Recipe> _recipes = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Func<ItemDefinition, bool>> _wildcards = new(StringComparer.Ordinal);

	public void RegisterWildcard(string id, Func<ItemDefinition, bool> predicate)
	{
		if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("A wildcard needs an identifier.", nameof(id));
		_wildcards.Add(id, predicate ?? throw new ArgumentNullException(nameof(predicate)));
	}
	public bool HasWildcard(string id) => _wildcards.ContainsKey(id);
	public bool MatchesWildcard(string id, ItemDefinition item) => _wildcards[id](item);

	public System.Collections.ObjectModel.ReadOnlyCollection<Recipe> PurchaseRecipes
	{
		get
		{
			var ids = ItemManager.Instance.ItemIds;
			var purchases = new List<Recipe>(ids.Count);
			for (int i = 0; i < ids.Count; i++) if (FindPurchaseForItem(ids[i]) is { } recipe) purchases.Add(recipe);
			return purchases.AsReadOnly();
		}
	}

	public override void _EnterTree()
	{
		Instance = this;
		RegisterWildcard(PackingLevelZeroWildcard, item => item.PackingLevel == 0);
		RegisterWildcard(PackingLevelOneWildcard, item => item.PackingLevel == 1);
		RegisterWildcard(ResearchValueNonzeroWildcard, item => ResearchManager.Instance.GetResearchValue(item) != 0);
		RegisterWildcard(AnyItemWildcard, _ => true);
		RegisterWildcard(CanPackWildcard, item => item.PackingLevel < item.MaxPackingLevel);
		RegisterWildcard(SellableWildcard, item => item.BaseValue > 0);
		RegisterWildcard(CanUnpackWildcard, item => item.PackingLevel > 0);
		foreach (var resource in CatalogLoader.Load().Recipes) _recipes.Add(resource.Id, new(resource));
	}

	public override void _ExitTree()
	{
		if (Instance == this) Instance = null!;
	}

	// Saves and blueprints identify the one purchase recipe per product by its item ID.
	internal Recipe? FindPurchaseForItem(string? itemId) =>
		itemId != null && _recipes.TryGetValue(PurchaseId(itemId), out var recipe) ? recipe.Copy() : null;

	public static string PurchaseId(string itemId) => "purchase:" + itemId;
	public static string SaleId(string itemId) => SaleRecipeId;
	public const string StudyRecipeId = "study";
	internal Recipe StudyRecipe => _recipes[StudyRecipeId];
	internal int UnitsPerPack => _recipes[UnpackId].Outputs[0].Amount;

	// Every packing level multiplies packed item value by the pack's unit count.
	internal Credits ScalePacked(Credits amount, int packingLevel)
	{
		if (packingLevel <= 0) return amount;
		int units = UnitsPerPack;
		for (int i = 0; i < packingLevel; i++) amount *= units;
		return amount;
	}

	public Recipe GetInfo(string id) => Create(id);
	public bool TryGetInfo(string id, out Recipe? recipe)
	{
		if (_recipes.TryGetValue(id, out var prototype)) { recipe = prototype.Copy(); return true; }
		recipe = null;
		return false;
	}

	public bool IsUnlocked(string id) => _recipes[id].Unlocked;
	public void SetUnlocked(string id, bool unlocked) { _recipes[id].Unlocked = unlocked; PrototypeCatalog.NotifyChanged(); }
	internal Dictionary<string, bool> ExportUnlocks()
	{
		var result = new Dictionary<string, bool>(_recipes.Count, StringComparer.Ordinal);
		foreach (var (id, recipe) in _recipes) result.Add(id, recipe.Unlocked);
		return result;
	}
	public List<RecipePrototypeSnapshot> ExportPrototypeSnapshot()
	{
		var result = new List<RecipePrototypeSnapshot>();
		foreach (var recipe in _recipes.Values) result.Add(new() { Id = recipe.Id, DurationTicks = recipe.DurationTicks,
			PackingLevelDelta = recipe.PackingLevelDelta, Unlocked = recipe.Unlocked,
			Inputs = AmountPrototypeSnapshot.Capture(recipe.Inputs), Outputs = AmountPrototypeSnapshot.Capture(recipe.Outputs) });
		return result;
	}
	public void ImportPrototypeSnapshot(IReadOnlyList<RecipePrototypeSnapshot> snapshot)
	{
		var next = new Dictionary<string, Recipe>(StringComparer.Ordinal);
		foreach (var saved in snapshot) next.Add(saved.Id, new(saved.ToResource()));
		_recipes.Clear();
		foreach (var pair in next) _recipes.Add(pair.Key, pair.Value);
		PrototypeCatalog.NotifyChanged();
	}
	public void ResetToResources()
	{
		_recipes.Clear();
		foreach (var resource in CatalogLoader.Load().Recipes) _recipes.Add(resource.Id, new(resource));
		PrototypeCatalog.NotifyChanged();
	}
	public Recipe Create(string id) => _recipes[id].Copy();
}
