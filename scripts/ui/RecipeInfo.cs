#nullable enable
using System.Collections.Generic;
using Godot;

public partial class RecipeInfo : PanelContainer
{
	private static PackedScene? _prefab;
	private static PackedScene? _itemScene, _iconScene, _dataScene, _labelScene;
	private Recipe? _recipe;
	private HBoxContainer _inputs = null!;
	private HBoxContainer _outputs = null!;
	private VBoxContainer? _timing;
	private Label _duration = null!;
	private Label? _studyOutput;
	private string? _studyId;
	private int _studyPackingLevel, _studySnapshot;
	private long _studyRevision = -1;

	internal static string ProductName(Recipe recipe)
	{
		if (recipe.ResearchOutputMultiplier > 0)
		{
			var input = recipe.Inputs[0];
			if (input.ResourceId.Length != 0) return L10n.Format("ui.research", L10n.Text(ItemManager.Instance.GetInfo(input.ResourceId).Name));
			string sample = WildcardName(input);
			return sample == L10n.Text("ui.any_item") ? L10n.Text("ui.research_any_item") : L10n.Format("ui.sample_research", sample);
		}
		if (recipe.PackingLevelDelta > 0) return L10n.Text("ui.pack_cargo");
		if (recipe.PackingLevelDelta < 0) return L10n.Text("ui.unpack_cargo");
		if (recipe.Outputs.Count == 0)
			return recipe.Inputs.Count > 0 && ItemManager.Instance.TryGetInfo(recipe.Inputs[0].ResourceId, out var inputItem)
				? L10n.Format("ui.process", L10n.Text(inputItem!.Name)) : L10n.Text("ui.process_cargo_6aee5a");
		if (recipe.Outputs[0].ResourceId == RecipeManager.FundsId)
			return recipe.Inputs.Count > 0 && ItemManager.Instance.TryGetInfo(recipe.Inputs[0].ResourceId, out var saleItem)
				? L10n.Format("ui.sell_97ce86", L10n.Text(saleItem!.Name)) : L10n.Text("ui.sell_cargo");
		if (!ItemManager.Instance.TryGetInfo(recipe.Outputs[0].ResourceId, out var product)) return L10n.Text("ui.process_cargo");
		return recipe.Id switch
		{
			FoldingEngines.Level1Id => L10n.Format("ui.shell_assembly", L10n.Text(product!.Name)),
			"folding_engine_iris" => L10n.Format("ui.iris_assembly", L10n.Text(product!.Name)),
			_ => L10n.Text(product!.Name),
		};
	}

	public static RecipeInfo Create(Recipe recipe)
	{
		var strip = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/common/recipe_info.tscn")).Instantiate<RecipeInfo>();
		strip.SetRecipe(recipe);
		return strip;
	}

	public void SetRecipe(Recipe recipe)
	{
		if (ReferenceEquals(_recipe, recipe)) return;
		_recipe = recipe;
		if (_timing != null) Display(recipe);
	}

	public override void _Ready()
	{
		_inputs = GetNode<HBoxContainer>("Flow/Inputs");
		_outputs = GetNode<HBoxContainer>("Flow/Outputs");
		_timing = GetNode<VBoxContainer>("Flow/Timing");
		_duration = _timing.GetNode<Label>("Duration");
		if (_recipe != null) Display(_recipe);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion() || _recipe == null) return;
		Display(_recipe);
		RefreshStudy(null);
	}

	private void Display(Recipe recipe)
	{
		_timing!.Show();
		string duration = GameManager.FormatDuration(recipe.DurationTicks);
		_duration.Text = recipe.ResearchOutputMultiplier > 0 ? L10n.Text("ui.per_sample") : duration;
		string detail = recipe.PackingLevelDelta switch
		{
			1 => L10n.Format("ui.requires_identical_cargo_at_the_same_packing_level_duration", duration),
			-1 => L10n.Format("ui.removes_one_layer_of_packaging_duration", duration),
			_ when recipe.ResearchOutputMultiplier > 0 => L10n.Format("ui.a_sample_produces_research_data_per_second_its_research_value_at_the_sta",
				(Credits)BuildingManager.TicksPerSecond, GameManager.FormatDuration(ResearchManager.AccelerationDurationTicks)),
			_ when recipe.Outputs.Count == 1 && FoldingEngines.LevelOf(recipe.Outputs[0].ResourceId) != 0 =>
				L10n.Format("ui.unpacked_items_only_duration_combined_limit_engines_across_both_levels", duration, FoldingEngines.Capacity),
			_ when recipe.DurationTicks == 0 => L10n.Text("ui.completes_instantly"),
			_ when recipe.Inputs.Count > 1 => L10n.Format("ui.ingredients_must_share_a_packing_level_unpacked_duration", duration),
			_ => L10n.Format("ui.base_duration", duration)
		};
		InfoManager.Instance.Register(_timing, ProductName(recipe), detail);
		ShowResources(_inputs, recipe.Inputs);
		_studyOutput = null;
		_studyRevision = -1;
		ShowResources(_outputs, recipe.Outputs);
		if (_studyOutput != null) RefreshStudy(null);
	}

	internal void RefreshStudy(ItemDefinition? sample, int snapshotTicks = 0)
	{
		if (_studyOutput == null || _recipe == null) return;
		string id = sample?.Id ?? _recipe.Inputs[0].ResourceId;
		int level = sample?.PackingLevel ?? 0;
		long revision = PrototypeCatalog.Revision;
		if (_studyId == id && _studyPackingLevel == level && _studySnapshot == snapshotTicks && _studyRevision == revision) return;
		(_studyId, _studyPackingLevel, _studySnapshot, _studyRevision) = (id, level, snapshotTicks, revision);
		if (id.Length == 0)
		{
			_duration.Text = L10n.Text("ui.per_sample");
			_studyOutput.Text = L10n.Format("ui.data_s_or_research_acceleration", (Credits)BuildingManager.TicksPerSecond);
			return;
		}
		int ticks = snapshotTicks;
		if (ticks <= 0 && !ResearchManager.Instance.TryGetStudyDurationTicks(id, level, _recipe.ResearchOutputMultiplier, out ticks))
		{
			_duration.Text = "—";
			_studyOutput.Text = StudyUnavailableText(id);
			return;
		}
		_duration.Text = GameManager.FormatDuration(ticks);
		_studyOutput.Text = id == ResearchManager.TransceiverId ? L10n.Format("ui.research_speed_points_s_0_data", (Credits)BuildingManager.TicksPerSecond)
			: L10n.Format("ui.data_s_total", (Credits)BuildingManager.TicksPerSecond, (Credits)ticks);
	}

	internal static string StudyUnavailableText(string id) =>
		id != ResearchManager.TransceiverId && ResearchManager.Instance.GetResearchValue(id) == 0
			? L10n.Text("ui.research_complete_try_another_sample") : L10n.Text("ui.sample_package_too_large_unpack_first");

	private void ShowResources(HBoxContainer side, IReadOnlyList<ResourceAmount> resources)
	{
		for (int i = side.GetChildCount() - 1; i >= 0; i--)
		{
			var child = side.GetChild(i);
			side.RemoveChild(child);
			child.QueueFree();
		}
		var style = StyleManager.Instance;
		if (resources.Count == 0)
		{
			AddLabel(side, "—", style.InkSecondary);
			return;
		}
		for (int i = 0; i < resources.Count; i++)
		{
			if (i != 0) AddLabel(side, "+", style.InkMuted);
			var (id, amount) = resources[i];
			if (id == RecipeManager.FundsId)
			{
				AddDataLabel(side, $"¥{(Credits)amount}", style.SignalAmber);
				continue;
			}
			if (id == RecipeManager.ResearchDataId)
			{
				ResearchIcon(side);
				if (side == _outputs && _recipe is { ResearchOutputMultiplier: > 0 })
					_studyOutput = AddDataLabel(side, L10n.Text("ui.research_data"), style.SignalCyan);
				else AddDataLabel(side, L10n.Format("ui.data", (Credits)amount), style.SignalCyan);
				continue;
			}
			if (string.IsNullOrEmpty(id))
			{
				string name = side == _outputs && resources[i].InputIndex >= 0 ? _recipe?.PackingLevelDelta switch
				{
					1 => L10n.Text("ui.packed_cargo"),
					-1 => L10n.Text("ui.package_contents"),
					_ => L10n.Text("ui.same_item")
				} : WildcardName(resources[i]);
				AddDataLabel(side, $"{name} ×{amount}", style.InkPrimary);
				continue;
			}
			var item = (_itemScene ??= GD.Load<PackedScene>("res://scene/prefab/common/recipe_item.tscn")).Instantiate<ItemInfo>();
			if (side == _inputs && _recipe is { ResearchOutputMultiplier: > 0 }) item.SetStudyRecipe(_recipe);
			if (side == _inputs && resources[i].WildcardIds.Count > 0)
				item.SetSlotDetails(L10n.Format("ui.ingredient_requirement", WildcardName(resources[i])));
			int packingLevel = _recipe?.PackingLevelDelta switch
			{
				1 when side == _outputs => 1,
				-1 when side == _inputs => 1,
				_ => 0
			};
			item.SetItem(id, amount, packingLevel: packingLevel);
			side.AddChild(item);
		}
	}

	internal static string WildcardName(ResourceAmount amount)
	{
		if (amount.InputIndex >= 0 && amount.ResourceId.Length == 0) return L10n.Text("ui.same_item");
		string? name = null;
		foreach (string wildcard in amount.WildcardIds)
		{
			string? condition = wildcard switch
			{
				RecipeManager.PackingLevelZeroWildcard => L10n.Text("ui.unpacked_items"),
				RecipeManager.PackingLevelOneWildcard => L10n.Text("ui.level_1_package"),
				RecipeManager.ResearchValueNonzeroWildcard => L10n.Text("ui.researchable_items"),
				RecipeManager.CanPackWildcard => L10n.Text("ui.packable_items"),
				RecipeManager.CanUnpackWildcard => L10n.Text("ui.packed_items"),
				RecipeManager.AnyItemWildcard => null,
				_ => L10n.Text("ui.specified_item")
			};
			if (condition != null) name = name == null ? condition : $"{name} · {condition}";
		}
		return name ?? L10n.Text("ui.any_item");
	}

	private static void ResearchIcon(HBoxContainer side)
	{
		var icon = (_iconScene ??= GD.Load<PackedScene>("res://scene/prefab/common/recipe_research_icon.tscn")).Instantiate<TextureRect>();
		side.AddChild(icon);
	}

	private static Label AddDataLabel(HBoxContainer side, string text, Color color) =>
		AddLabel(side, text, color, _dataScene ??= GD.Load<PackedScene>("res://scene/prefab/common/recipe_data_label.tscn"));

	private static Label AddLabel(HBoxContainer side, string text, Color color, PackedScene? template = null)
	{
		var label = (template ?? (_labelScene ??= GD.Load<PackedScene>("res://scene/prefab/common/recipe_label.tscn"))).Instantiate<Label>();
		label.Text = text;
		label.AddThemeColorOverride("font_color", color);
		side.AddChild(label);
		return label;
	}
}
