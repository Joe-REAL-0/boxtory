#nullable enable
using Godot;

// Read-only item slots. Only placement quotes compare demand with available stock.
internal sealed partial class ConstructionMaterials : HBoxContainer
{
	internal const int SlotSide = 32;
	private static PackedScene? _prefab;
	internal static ConstructionMaterials CreateForBoard()
	{
		var row = (_prefab ??= GD.Load<PackedScene>("res://scene/prefab/hud/construction_materials.tscn")).Instantiate<ConstructionMaterials>();
		foreach (ItemInfo slot in row.GetChildren()) slot.ShowSlotBackground = false;
		return row;
	}
	private (InstallationParts Demand, InstallationParts Shortage)? _shown;

	internal void DisplayQuote(InstallationParts demand, InstallationParts available) => Display(demand, demand.MissingFrom(available));
	internal void Display(InstallationParts demand) => Display(demand, default);

	private void Display(InstallationParts demand, InstallationParts shortage)
	{
		var state = (demand, shortage);
		if (_shown == state) return;
		_shown = state;
		Visible = !demand.IsEmpty;
		UpdateSlot(GetNode<ItemInfo>("Level1"), FoldingEngines.Level1Id, demand.Engines.Level1, shortage.Engines.Level1 > 0);
		UpdateSlot(GetNode<ItemInfo>("Level2"), FoldingEngines.Level2Id, demand.Engines.Level2, shortage.Engines.Level2 > 0);
		UpdateSlot(GetNode<ItemInfo>("Small"), InstallationParts.SmallEngineId, demand.SmallEngines, shortage.SmallEngines > 0);
		UpdateSlot(GetNode<ItemInfo>("Transceiver"), ResearchManager.TransceiverId, demand.Transceivers, shortage.Transceivers > 0);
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
