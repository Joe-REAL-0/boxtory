#nullable enable
using System;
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
		ShowResources(_inputs, recipe.Inputs);
		ShowResources(_outputs, recipe.Outputs, study: recipe.Id.StartsWith("study:", StringComparison.Ordinal));
	}

	private static void ShowResources(HBoxContainer side, IReadOnlyList<ResourceAmount> resources, bool study = false)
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
			AddLabel(side, study ? "科研进度" : "—", study ? style.SignalAmber : style.InkSecondary);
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
			var item = ItemInfo.Create();
			// Display only: retain icon hover but let clicks reach a surrounding recipe option.
			item.Disabled = true;
			item.MouseFilter = MouseFilterEnum.Pass;
			item.CustomMinimumSize = new Vector2(32, 32);
			item.SetItem(id, amount);
			side.AddChild(item);
		}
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
