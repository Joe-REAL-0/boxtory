#nullable enable
using Godot;

// Read-only ItemInfo slots shared by the placement quote and on-board ghosts.
internal sealed partial class ConstructionMaterials : HBoxContainer
{
	internal const int SlotSide = 32;
	private const int Gap = 2;
	private ItemInfo? _level1, _level2;
	private (EngineStock Demand, bool Low1, bool Low2)? _shown;

	internal ConstructionMaterials()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		SizeFlagsVertical = SizeFlags.ShrinkCenter;
		AddThemeConstantOverride("separation", Gap);
	}

	internal void Display(EngineStock demand, EngineStock available)
	{
		var state = (demand, available.Level1 < demand.Level1, available.Level2 < demand.Level2);
		if (_shown == state) return;
		_shown = state;
		Visible = demand.Total > 0;
		UpdateSlot(ref _level1, FoldingEngines.Level1Id, demand.Level1, state.Item2);
		UpdateSlot(ref _level2, FoldingEngines.Level2Id, demand.Level2, state.Item3);
		if (_level1 != null && _level1.GetIndex() != 0) MoveChild(_level1, 0);
		ResetSize();
	}

	private void UpdateSlot(ref ItemInfo? slot, string itemId, int count, bool missing)
	{
		if (count == 0) { slot?.Hide(); return; }
		if (slot == null)
		{
			slot = ItemInfo.Create();
			slot.CustomMinimumSize = slot.Size = Vector2.One * SlotSide;
			slot.MouseFilter = MouseFilterEnum.Ignore;
			slot.AlwaysShowQuantity = true;
			AddChild(slot);
		}
		slot.SetItem(itemId, count);
		slot.Modulate = missing ? StyleManager.Instance.SignalCoral : Colors.White;
		slot.Show();
	}
}
