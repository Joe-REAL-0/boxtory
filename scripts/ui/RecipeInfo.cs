#nullable enable
using System.Collections.Generic;
using Godot;

public partial class RecipeInfo : PanelContainer
{
	private static PackedScene? _prefab;
	private static StyleBoxFlat? _stripStyle;
	private Recipe? _recipe;
	private HBoxContainer _inputs = null!;
	private HBoxContainer _outputs = null!;
	private Label? _arrow;
	private Label? _studyOutput;
	private int _studyAmount = -1;
	private int _studyDuration = -1;

	public static RecipeInfo Create(Recipe recipe)
	{
		var strip = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/recipe_info.tscn")).Instantiate<RecipeInfo>();
		strip.SetRecipe(recipe);
		return strip;
	}

	public void SetRecipe(Recipe recipe)
	{
		if (ReferenceEquals(_recipe, recipe)) return;
		_recipe = recipe;
		if (_arrow != null) Display(recipe);
	}

	public override void _Ready()
	{
		_inputs = GetNode<HBoxContainer>("Flow/Inputs");
		_outputs = GetNode<HBoxContainer>("Flow/Outputs");
		_arrow = GetNode<Label>("Flow/Arrow");
		var style = StyleManager.Instance;
		AddThemeStyleboxOverride("panel", _stripStyle ??= style.MakeFlatBox(style.SurfacePanelSolid, style.BorderStruct, 1, 6, 3));
		style.ApplyLabelStyle(_arrow, style.UiFont, style.SizeBodyMeta, style.SignalCyan);
		if (_recipe != null) Display(_recipe);
	}

	private void Display(Recipe recipe)
	{
		_arrow!.Show();
		_arrow.MouseFilter = MouseFilterEnum.Pass;
		InfoManager.Instance.Register(_arrow, "加工规则", recipe.PackingLevelDelta switch
		{
			1 => "100 件同种同等级物品 → 1 件；打包等级与加工等级各加 1，耗时 40 刻。",
			-1 => "1 件已打包物品 → 100 件；打包等级与加工等级各减 1，耗时 40 刻。",
			_ => "原料须为相同打包等级，产物继承此等级；每级使总耗时乘以 80。"
		});
		ShowResources(_inputs, recipe.Inputs);
		_studyOutput = null;
		_studyAmount = -1;
		_studyDuration = -1;
		ShowResources(_outputs, recipe.Outputs);
		RefreshStudy();
	}

	internal void RefreshStudy(int? duration = null)
	{
		if (_studyOutput == null || _recipe?.StudyItemId == null) return;
		int amount = _recipe.Outputs[0].Amount;
		int ticks = duration ?? _recipe.DurationTicks;
		if (_studyAmount == amount && _studyDuration == ticks) return;
		_studyAmount = amount;
		_studyDuration = ticks;
		_studyOutput.Text = $"{amount} 研究数据 · {ticks} 刻";
	}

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
			var (id, amount) = resources[i];
			if (id == RecipeManager.FundsId)
			{
				var funds = AddLabel(side, $"¥{amount}", style.SignalAmber);
				funds.MouseFilter = MouseFilterEnum.Pass;
				InfoManager.Instance.Register(funds, "资金", $"全局资源 · ¥{amount}，不占用物品缓存槽。");
				continue;
			}
			if (id == RecipeManager.ResearchDataId)
			{
				_studyOutput = AddLabel(side, "", style.SignalAmber);
				continue;
			}
			if (string.IsNullOrEmpty(id))
			{
				var wildcard = AddLabel(side, $"{WildcardName(resources[i])} ×{amount}", style.SignalAmber);
				wildcard.MouseFilter = MouseFilterEnum.Pass;
				InfoManager.Instance.Register(wildcard, "配方通配符", "多个通配符与物品 ID 条件同时满足时才匹配。");
				continue;
			}
			var item = ItemInfo.Create();
			// Display only: retain icon hover but let clicks reach a surrounding recipe option.
			item.Disabled = true;
			item.MouseFilter = MouseFilterEnum.Pass;
			item.CustomMinimumSize = new Vector2(32, 32);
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

	private static string WildcardName(ResourceAmount amount)
	{
		var parts = new List<string>();
		foreach (string wildcard in amount.WildcardIds)
			parts.Add(wildcard switch
			{
				RecipeManager.PackingLevelZeroWildcard => "打包等级 0",
				RecipeManager.PackingLevelOneWildcard => "打包等级 1",
				RecipeManager.ResearchValueNonzeroWildcard => "科研价值非 0",
				RecipeManager.CanPackWildcard => "可打包物品",
				RecipeManager.CanUnpackWildcard => "可解包物品",
				_ => "任意物品"
			});
		return parts.Count == 0 ? "任意物品" : string.Join(" 且 ", parts);
	}

	private static Label AddLabel(HBoxContainer side, string text, Color color)
	{
		var style = StyleManager.Instance;
		var label = style.ApplyLabelStyle(new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore },
			style.UiFont, style.SizeBodyMeta, color);
		side.AddChild(label);
		return label;
	}
}
