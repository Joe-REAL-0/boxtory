#nullable enable
using System.Collections.Generic;
using Godot;

public partial class RecipeInfo : PanelContainer
{
	private static PackedScene? _prefab;
	private static StyleBoxFlat? _stripStyle;
	private static StyleBoxFlat? _dataStyle;
	private static Texture2D? _researchTexture;
	private Recipe? _recipe;
	private HBoxContainer _inputs = null!;
	private HBoxContainer _outputs = null!;
	private VBoxContainer? _timing;
	private Label _duration = null!;
	private Label? _studyOutput;
	private long? _studyAmount;
	private ItemDefinition? _studySample;
	private int _studyPackingLevel = -1;

	internal static string ProductName(Recipe recipe)
	{
		if (recipe.ResearchOutputMultiplier > 0)
		{
			var input = recipe.Inputs[0];
			if (input.ResourceId.Length != 0) return L10n.Format("研究{0}", L10n.Text(ItemManager.Instance.GetInfo(input.ResourceId).Name));
			string sample = WildcardName(input);
			return sample == L10n.Text("不限物品") ? L10n.Text("研究任意物品") : L10n.Format("样品研究（{0}）", sample);
		}
		if (recipe.PackingLevelDelta > 0) return L10n.Text("打包货物");
		if (recipe.PackingLevelDelta < 0) return L10n.Text("解包货物");
		if (recipe.Outputs.Count == 0)
			return recipe.Inputs.Count > 0 && ItemManager.Instance.TryGetInfo(recipe.Inputs[0].ResourceId, out var inputItem)
				? L10n.Format("处理{0}", L10n.Text(inputItem!.Name)) : L10n.Text("处理货物");
		if (recipe.Outputs[0].ResourceId == RecipeManager.FundsId)
			return recipe.Inputs.Count > 0 && ItemManager.Instance.TryGetInfo(recipe.Inputs[0].ResourceId, out var saleItem)
				? L10n.Format("出售{0}", L10n.Text(saleItem!.Name)) : L10n.Text("出售货物");
		if (!ItemManager.Instance.TryGetInfo(recipe.Outputs[0].ResourceId, out var product)) return L10n.Text("加工货物");
		return recipe.Id switch
		{
			FoldingEngines.Level1Id => L10n.Format("{0}（盒壳总装）", L10n.Text(product!.Name)),
			"folding_engine_iris" => L10n.Format("{0}（光圈总装）", L10n.Text(product!.Name)),
			_ => L10n.Text(product!.Name),
		};
	}

	public static RecipeInfo Create(Recipe recipe)
	{
		var strip = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/recipe_info.tscn")).Instantiate<RecipeInfo>();
		strip.SetRecipe(recipe);
		return strip;
	}

	public void SetRecipe(Recipe recipe)
	{
		if (ReferenceEquals(_recipe, recipe)) return;
		_studySample = null;
		_recipe = recipe;
		if (_timing != null) Display(recipe);
	}

	public override void _Ready()
	{
		_inputs = GetNode<HBoxContainer>("Flow/Inputs");
		_outputs = GetNode<HBoxContainer>("Flow/Outputs");
		_timing = GetNode<VBoxContainer>("Flow/Timing");
		_duration = _timing.GetNode<Label>("Duration");
		var style = StyleManager.Instance;
		AddThemeStyleboxOverride("panel", _stripStyle ??= style.MakeFlatBox(style.SurfaceKeycap, style.BorderStruct, 1, 5, 3));
		GetNode<HBoxContainer>("Flow").AddThemeConstantOverride("separation", 5);
		_inputs.AddThemeConstantOverride("separation", 2);
		_outputs.AddThemeConstantOverride("separation", 2);
		style.ApplyLabelStyle(_timing.GetNode<Label>("Arrow"), style.MonoBoldFont, style.SizeLabelControl, style.SignalCyan);
		style.ApplyLabelStyle(_duration, style.MonoFont, style.SizeMicroTag, style.InkSecondary);
		if (_recipe != null) Display(_recipe);
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady() || IsQueuedForDeletion()) return;
		if (_recipe == null) return;
		Display(_recipe);
		RefreshStudy(_studySample);
	}

	private void Display(Recipe recipe)
	{
		_timing!.Show();
		SetDuration(recipe, 0);
		string duration = GameManager.FormatDuration(recipe.DurationTicks);
		string detail = recipe.PackingLevelDelta switch
		{
			1 => L10n.Format("使用同种、同打包等级的货物。耗时 {0}。", duration),
			-1 => L10n.Format("拆开一层包装。耗时 {0}。", duration),
			_ when recipe.ResearchOutputMultiplier > 0 => L10n.Format("每次研究一件样品。散件耗时 {0}。", duration),
			_ when recipe.Outputs.Count == 1 && FoldingEngines.LevelOf(recipe.Outputs[0].ResourceId) != 0 =>
				L10n.Format("只收散件，耗时 {0}。两级引擎合计上限 {1} 台。", duration, FoldingEngines.Capacity),
			_ when recipe.DurationTicks == 0 => L10n.Text("立即完成。"),
			_ when recipe.Inputs.Count > 1 => L10n.Format("原料的打包等级须相同。散件耗时 {0}。", duration),
			_ => L10n.Format("基础耗时 {0}。", duration)
		};
		InfoManager.Instance.Register(_timing, ProductName(recipe), detail);
		ShowResources(_inputs, recipe.Inputs);
		_studyOutput = null;
		_studyAmount = null;
		_studyPackingLevel = -1;
		ShowResources(_outputs, recipe.Outputs);
	}

	internal void RefreshStudy(ItemDefinition? sample)
	{
		if (_studyOutput == null || _recipe == null) return;
		_studySample = sample;
		int level = sample?.PackingLevel ?? -1;
		long? amount = sample == null ? null : ResearchManager.Instance.GetSampleYield(sample.Id, level, _recipe.ResearchOutputMultiplier);
		if (_studyPackingLevel == level && _studyAmount == amount) return;
		if (_studyPackingLevel != level) SetDuration(_recipe, sample?.PackingLevel ?? 0);
		(_studyPackingLevel, _studyAmount) = (level, amount);
		_studyOutput.Text = sample == null ? L10n.Text("研究数据") : amount == null ? L10n.Text("样品包过大，请先解包") : L10n.Format("预计 {0} 数据", amount);
	}

	private void SetDuration(Recipe recipe, int packingLevel) =>
		_duration.Text = recipe.TryGetDurationTicks(packingLevel, out int ticks) ? $"{ticks}t" : L10n.Text("耗时过长");

	internal static string StudyDurationText(Recipe recipe, int packingLevel) =>
		recipe.TryGetDurationTicks(packingLevel, out int ticks) ? GameManager.FormatDuration(ticks) : L10n.Text("耗时过长");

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
					_studyOutput = AddDataLabel(side, L10n.Text("研究数据"), style.SignalCyan);
				else AddDataLabel(side, L10n.Format("{0} 数据", amount), style.SignalCyan);
				continue;
			}
			if (string.IsNullOrEmpty(id))
			{
				string name = side == _outputs && resources[i].InputIndex >= 0 ? _recipe?.PackingLevelDelta switch
				{
					1 => L10n.Text("打包后的货物"),
					-1 => L10n.Text("包内货物"),
					_ => L10n.Text("同种货物")
				} : WildcardName(resources[i]);
				AddDataLabel(side, $"{name} ×{amount}", style.InkPrimary);
				continue;
			}
			var item = ItemInfo.Create();
			// Display only: retain icon hover but let clicks reach a surrounding recipe option.
			item.Disabled = true;
			item.MouseFilter = MouseFilterEnum.Pass;
			item.CustomMinimumSize = new Vector2(32, 32);
			if (side == _inputs && _recipe is { ResearchOutputMultiplier: > 0 }) item.SetStudyRecipe(_recipe);
			if (side == _inputs && resources[i].WildcardIds.Count > 0)
				item.SetSlotDetails(L10n.Format("原料要求：{0}", WildcardName(resources[i])));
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
		if (amount.InputIndex >= 0 && amount.ResourceId.Length == 0) return L10n.Text("同种货物");
		string? name = null;
		foreach (string wildcard in amount.WildcardIds)
		{
			string? condition = wildcard switch
			{
				RecipeManager.PackingLevelZeroWildcard => L10n.Text("散件"),
				RecipeManager.PackingLevelOneWildcard => L10n.Text("一级包"),
				RecipeManager.ResearchValueNonzeroWildcard => L10n.Text("可研究的物品"),
				RecipeManager.CanPackWildcard => L10n.Text("可打包的物品"),
				RecipeManager.CanUnpackWildcard => L10n.Text("已打包的物品"),
				RecipeManager.AnyItemWildcard => null,
				_ => L10n.Text("指定物品")
			};
			if (condition != null) name = name == null ? condition : $"{name} · {condition}";
		}
		return name ?? L10n.Text("不限物品");
	}

	private static void ResearchIcon(HBoxContainer side)
	{
		var icon = new TextureRect
		{
			Texture = _researchTexture ??= GD.Load<Texture2D>("res://assets/research_data.svg"),
			CustomMinimumSize = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Ignore
		};
		side.AddChild(icon);
	}

	private static Label AddDataLabel(HBoxContainer side, string text, Color color)
	{
		var style = StyleManager.Instance;
		var label = AddLabel(side, text, color);
		label.AddThemeStyleboxOverride("normal", _dataStyle ??= style.MakeFlatBox(style.SurfaceRecessed, style.BorderStruct, 1, 4, 2));
		return label;
	}

	private static Label AddLabel(HBoxContainer side, string text, Color color)
	{
		var style = StyleManager.Instance;
		var label = style.ApplyLabelStyle(new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore,
			SizeFlagsVertical = SizeFlags.ShrinkCenter }, style.MonoFont, style.SizeBodyMeta, color);
		side.AddChild(label);
		return label;
	}
}
