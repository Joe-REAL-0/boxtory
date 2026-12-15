#nullable enable
using Godot;

// Read-only ItemInfo slots shared by the placement quote and on-board ghosts.
internal sealed partial class ConstructionMaterials : HBoxContainer
{
	internal const int SlotSide = 32;
	private const int Gap = 2;
	private ItemInfo? _level1, _level2, _small;
	private (InstallationParts Demand, bool Low1, bool Low2, bool LowSmall)? _shown;

	internal ConstructionMaterials()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		SizeFlagsVertical = SizeFlags.ShrinkCenter;
		AddThemeConstantOverride("separation", Gap);
	}

	internal void Display(InstallationParts demand, InstallationParts available)
	{
		var state = (Demand: demand, Low1: available.Engines.Level1 < demand.Engines.Level1,
			Low2: available.Engines.Level2 < demand.Engines.Level2, LowSmall: available.SmallEngines < demand.SmallEngines);
		if (_shown == state) return;
		_shown = state;
		Visible = !demand.IsEmpty;
		UpdateSlot(ref _level1, FoldingEngines.Level1Id, demand.Engines.Level1, state.Low1);
		UpdateSlot(ref _level2, FoldingEngines.Level2Id, demand.Engines.Level2, state.Low2);
		UpdateSlot(ref _small, InstallationParts.SmallEngineId, demand.SmallEngines, state.LowSmall);
		if (_level1 != null && _level1.GetIndex() != 0) MoveChild(_level1, 0);
		if (_small != null && _small.GetIndex() != GetChildCount() - 1) MoveChild(_small, -1);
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
