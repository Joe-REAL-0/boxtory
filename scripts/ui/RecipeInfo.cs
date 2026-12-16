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
			if (input.ResourceId.Length != 0) return $"研究{ItemManager.Instance.GetInfo(input.ResourceId).Name}";
			string sample = WildcardName(input);
			return sample == "不限物品" ? "研究任意物品" : $"样品研究（{sample}）";
		}
		if (recipe.PackingLevelDelta > 0) return "打包货物";
		if (recipe.PackingLevelDelta < 0) return "解包货物";
		if (recipe.Outputs.Count == 0)
			return recipe.Inputs.Count > 0 && ItemManager.Instance.TryGetInfo(recipe.Inputs[0].ResourceId, out var inputItem)
				? $"处理{inputItem!.Name}" : "处理货物";
		if (recipe.Outputs[0].ResourceId == RecipeManager.FundsId)
			return recipe.Inputs.Count > 0 && ItemManager.Instance.TryGetInfo(recipe.Inputs[0].ResourceId, out var saleItem)
				? $"出售{saleItem!.Name}" : "出售货物";
		if (!ItemManager.Instance.TryGetInfo(recipe.Outputs[0].ResourceId, out var product)) return "加工货物";
		return recipe.Id switch
		{
			FoldingEngines.Level1Id => $"{product!.Name}（盒壳总装）",
			"folding_engine_iris" => $"{product!.Name}（光圈总装）",
			_ => product!.Name,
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

	private void Display(Recipe recipe)
	{
		_timing!.Show();
		_duration.Text = recipe.ResearchOutputMultiplier > 0 ? "按样品" : $"{recipe.DurationTicks}t";
		string duration = GameManager.FormatDuration(recipe.DurationTicks);
		string detail = recipe.PackingLevelDelta switch
		{
			1 => $"使用同种、同打包等级的货物。耗时 {duration}。",
			-1 => $"拆开一层包装。耗时 {duration}。",
			_ when recipe.ResearchOutputMultiplier > 0 => $"样品每刻产出 1 数据，耗时等于开工时的总研究价值。引力波收发器每件加速 {ResearchManager.AccelerationDurationTicks} 刻，不产出数据。",
			_ when recipe.Outputs.Count == 1 && FoldingEngines.LevelOf(recipe.Outputs[0].ResourceId) != 0 =>
				$"只收散件，耗时 {duration}。两级引擎合计上限 {FoldingEngines.Capacity} 台。",
			_ when recipe.DurationTicks == 0 => "立即完成。",
			_ when recipe.Inputs.Count > 1 => $"原料的打包等级须相同。散件耗时 {duration}。",
			_ => $"基础耗时 {duration}。"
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
			_duration.Text = "按样品";
			_studyOutput.Text = "数据 +1/刻 或科研加速";
			return;
		}
		int ticks = snapshotTicks;
		if (ticks <= 0 && !ResearchManager.Instance.TryGetStudyDurationTicks(id, level, _recipe.ResearchOutputMultiplier, out ticks))
		{
			_duration.Text = "—";
			_studyOutput.Text = StudyUnavailableText(id);
			return;
		}
		_duration.Text = $"{ticks}t";
		_studyOutput.Text = id == ResearchManager.TransceiverId ? "科研速度 +1/刻 · 0 数据" : $"数据 +1/刻 · 共 {ticks}";
	}

	internal static string StudyUnavailableText(string id) =>
		id != ResearchManager.TransceiverId && ResearchManager.Instance.GetResearchValue(id) == 0
			? "已研究完毕，请更换样品" : "样品包过大，请先解包";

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
					_studyOutput = AddDataLabel(side, "研究数据", style.SignalCyan);
				else AddDataLabel(side, $"{amount} 数据", style.SignalCyan);
				continue;
			}
			if (string.IsNullOrEmpty(id))
			{
				string name = side == _outputs && resources[i].InputIndex >= 0 ? _recipe?.PackingLevelDelta switch
				{
					1 => "打包后的货物",
					-1 => "包内货物",
					_ => "同种货物"
				} : WildcardName(resources[i]);
				AddDataLabel(side, $"{name} ×{amount}", style.InkPrimary);
				continue;
			}
			var item = (_itemScene ??= GD.Load<PackedScene>("res://scene/prefab/common/recipe_item.tscn")).Instantiate<ItemInfo>();
			if (side == _inputs && _recipe is { ResearchOutputMultiplier: > 0 }) item.SetStudyRecipe(_recipe);
			if (side == _inputs && resources[i].WildcardIds.Count > 0)
				item.SetSlotDetails($"原料要求：{WildcardName(resources[i])}");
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
		if (amount.InputIndex >= 0 && amount.ResourceId.Length == 0) return "同种货物";
		string? name = null;
		foreach (string wildcard in amount.WildcardIds)
		{
			string? condition = wildcard switch
			{
				RecipeManager.PackingLevelZeroWildcard => "散件",
				RecipeManager.PackingLevelOneWildcard => "一级包",
				RecipeManager.ResearchValueNonzeroWildcard => "可研究的物品",
				RecipeManager.CanPackWildcard => "可打包的物品",
				RecipeManager.CanUnpackWildcard => "已打包的物品",
				RecipeManager.AnyItemWildcard => null,
				_ => "指定物品"
			};
			if (condition != null) name = name == null ? condition : $"{name} · {condition}";
		}
		return name ?? "不限物品";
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
