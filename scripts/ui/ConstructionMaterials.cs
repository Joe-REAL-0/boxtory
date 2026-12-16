#nullable enable
using Godot;

// Read-only ItemInfo slots shared by the placement quote and on-board ghosts.
internal sealed partial class ConstructionMaterials : HBoxContainer
{
	internal const int SlotSide = 32;
	private static PackedScene? _prefab;
	private static ConstructionMaterials InstantiateConstructionMaterials() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/hud/construction_materials.tscn")).Instantiate<ConstructionMaterials>();
	internal static ConstructionMaterials Create() => InstantiateConstructionMaterials();
	private (InstallationParts Demand, bool Low1, bool Low2, bool LowSmall, bool LowTransceiver)? _shown;

	internal void Display(InstallationParts demand, InstallationParts available)
	{
		var state = (Demand: demand, Low1: available.Engines.Level1 < demand.Engines.Level1,
			Low2: available.Engines.Level2 < demand.Engines.Level2, LowSmall: available.SmallEngines < demand.SmallEngines,
			LowTransceiver: available.Transceivers < demand.Transceivers);
		if (_shown == state) return;
		_shown = state;
		Visible = !demand.IsEmpty;
		UpdateSlot(GetNode<ItemInfo>("Level1"), FoldingEngines.Level1Id, demand.Engines.Level1, state.Low1);
		UpdateSlot(GetNode<ItemInfo>("Level2"), FoldingEngines.Level2Id, demand.Engines.Level2, state.Low2);
		UpdateSlot(GetNode<ItemInfo>("Small"), InstallationParts.SmallEngineId, demand.SmallEngines, state.LowSmall);
		UpdateSlot(GetNode<ItemInfo>("Transceiver"), ResearchManager.TransceiverId, demand.Transceivers, state.LowTransceiver);
		ResetSize();
	}

	private static void UpdateSlot(ItemInfo slot, string itemId, int count, bool missing)
	{
		if (count == 0) { slot.Hide(); return; }
		slot.SetItem(itemId, count);
		slot.Modulate = missing ? StyleManager.Instance.SignalCoral : Colors.White;
		slot.Show();
	}
}
