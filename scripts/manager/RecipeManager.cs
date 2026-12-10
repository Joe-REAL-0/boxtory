#nullable enable
using System;
using System.Collections.Generic;

public readonly record struct ResourceAmount(string ResourceId, int Amount);

public sealed class Recipe
{
	public string Id { get; }
	public IReadOnlyList<ResourceAmount> Inputs { get; }
	public IReadOnlyList<ResourceAmount> Outputs { get; }
	private readonly double _fixedDuration;
	internal string? StudyItemId { get; }
	public double DurationSeconds => StudyItemId is string id
		? 0.1 * Math.Sqrt(ResearchManager.Instance.GetResearchValue(id)) : _fixedDuration;

	private sealed class StudyOutput(string itemId) : IReadOnlyList<ResourceAmount>
	{
		public int Count => 1;
		public ResourceAmount this[int index] => index == 0
			? new(RecipeManager.ResearchDataId, ResearchManager.Instance.GetResearchValue(itemId))
			: throw new ArgumentOutOfRangeException(nameof(index));
		public IEnumerator<ResourceAmount> GetEnumerator() { yield return this[0]; }
		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
	}

	private Recipe(string studyItemId)
	{
		Id = RecipeManager.StudyId(studyItemId);
		StudyItemId = studyItemId;
		Inputs = Array.AsReadOnly(new[] { new ResourceAmount(studyItemId, 1) });
		Outputs = new StudyOutput(studyItemId);
	}

	private Recipe(string id, ResourceAmount[] inputs, ResourceAmount[] outputs, double durationSeconds)
	{
		if (!double.IsFinite(durationSeconds) || durationSeconds < 0 || (inputs.Length == 0 && outputs.Length == 0) ||
			(durationSeconds == 0 && !Array.Exists(inputs, input => input.ResourceId != RecipeManager.FundsId)))
			throw new ArgumentException($"Recipe '{id}' needs a nonnegative duration and a zero-duration recipe must consume an item.");
		ValidateAmounts(inputs);
		ValidateAmounts(outputs);
		Id = id;
		Inputs = Array.AsReadOnly(inputs);
		Outputs = Array.AsReadOnly(outputs);
		_fixedDuration = durationSeconds;
	}

	private static void ValidateAmounts(ResourceAmount[] quantities)
	{
		for (int i = 0; i < quantities.Length; i++)
		{
			var (id, amount) = quantities[i];
			if (amount <= 0 || (id != RecipeManager.FundsId && !ItemManager.Instance.TryGetInfo(id, out _)))
				throw new ArgumentException("A recipe resource must be recognized and have a positive quantity.");
			for (int j = 0; j < i; j++)
				if (quantities[j].ResourceId == id) throw new ArgumentException($"Recipe lists resource '{id}' more than once.");
		}
	}

	// Only the fixed catalog can construct recipes. The supplied arrays belong to their recipe.
	internal static Dictionary<string, Recipe> BuildCatalog()
	{
		const double processingSeconds = 2.0, transferSeconds = 0.65;
		const string funds = RecipeManager.FundsId;
		var recipes = new Dictionary<string, Recipe>(StringComparer.Ordinal);

		Add(RecipeManager.SawingId, [new(ItemManager.WoodId, 1)], [new(ItemManager.PlankId, 1)], processingSeconds);
		Add(RecipeManager.IronSmeltingId, [new(ItemManager.IronOreId, 1)], [new(ItemManager.IronIngotId, 1)], processingSeconds);
		Add(RecipeManager.CopperSmeltingId, [new(ItemManager.CopperOreId, 1)], [new(ItemManager.CopperIngotId, 1)], processingSeconds);
		foreach (var itemId in ItemManager.Instance.ItemIds)
		{
			var item = new ResourceAmount(itemId, 1);
			var price = new ResourceAmount(funds, ItemManager.Instance.GetInfo(itemId).Value);
			Add(RecipeManager.PurchaseId(itemId), [price], [item], transferSeconds);
			Add(RecipeManager.SaleId(itemId), [item], [price], 0);
			Add(RecipeManager.SourceId(itemId), [], [item], transferSeconds);
			var study = new Recipe(itemId);
			recipes.Add(study.Id, study);
		}
		return recipes;

		void Add(string id, ResourceAmount[] inputs, ResourceAmount[] outputs, double seconds) =>
			recipes.Add(id, new Recipe(id, inputs, outputs, seconds));
	}
}

public sealed class RecipeManager
{
	public const string FundsId = "funds";
	public const string ResearchDataId = "research_data";
	public const string SawingId = "sawing";
	public const string IronSmeltingId = "iron_smelting";
	public const string CopperSmeltingId = "copper_smelting";

	public static RecipeManager Instance { get; } = new();

	private readonly Dictionary<string, Recipe> _recipes = Recipe.BuildCatalog();

	public System.Collections.ObjectModel.ReadOnlyCollection<Recipe> PurchaseRecipes { get; }

	private RecipeManager()
	{
		var ids = ItemManager.Instance.ItemIds;
		var purchases = new Recipe[ids.Count];
		for (int i = 0; i < ids.Count; i++) purchases[i] = GetInfo(PurchaseId(ids[i]));
		PurchaseRecipes = Array.AsReadOnly(purchases);
	}

	// Saves and blueprints identify the one purchase recipe per product by its item ID.
	internal Recipe? FindPurchaseForItem(string? itemId) =>
		itemId != null && _recipes.TryGetValue(PurchaseId(itemId), out var recipe) ? recipe : null;

	public static string PurchaseId(string itemId) => "purchase:" + itemId;
	public static string SaleId(string itemId) => "sale:" + itemId;
	public static string SourceId(string itemId) => "source:" + itemId;
	public static string StudyId(string itemId) => "study:" + itemId;

	public Recipe GetInfo(string id) => _recipes[id];
	public bool TryGetInfo(string id, out Recipe? recipe) => _recipes.TryGetValue(id, out recipe);

	// Recipes are immutable; gameplay instances safely share prototypes.
	public Recipe Create(string id) => GetInfo(id);
}
