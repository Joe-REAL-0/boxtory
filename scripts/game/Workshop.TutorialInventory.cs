#nullable enable
using Godot;

public partial class Workshop
{
	private Rect2? TutorialInventoryTarget(TutorialGoal goal)
	{
		if (_workspace != WorkspaceKind.Factory || _hud.IsPickerOpen || _world.Inventory.SlotCount == 0) return null;
		var inventory = _world.Inventory;
		if (goal is TutorialGoal.StoreInBag or TutorialGoal.SellHeld)
		{
			if (inventory.Hand.Item != null) return _backpack.TutorialBagTarget(goal);
			for (int i = 0; i < inventory.SlotCount; i++)
				if (inventory.Slot(i).Count > 0) return _backpack.TutorialBagTarget(goal);
		}
		if (_hud.TutorialStockTarget(_world) is { } slot && !_backpack.BlocksWorld(slot.GetCenter())) return slot;
		// A held stack intercepts factory floor clicks. Put it away before inspecting another building.
		if (inventory.Hand.Item != null) return _backpack.TutorialBagTarget(TutorialGoal.StoreInBag);
		bool stockExists = false;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			if (building.PendingPurchase || building.Definition.IsBox || !building.PoweredOn || !HasTakeableStock(building)) continue;
			stockExists = true;
			if (building == _inspected) continue;
			var rect = BoardTarget(building.Cell, building.Size);
			if (IsWorldPointer(rect.GetCenter())) return InspectTarget(building);
		}
		return stockExists ? null : PlacementTarget(BuildingKind.IronSource);

		bool HasTakeableStock(PlacedBuilding building)
		{
			for (int i = 0; i < building.InputSlotCount; i++)
				if (inventory.CanTakeStock(_world, new(building, building, StockArea.Input, i))) return true;
			if (building.Kind != BuildingKind.Warehouse)
				for (int i = 0; i < building.OutputSlotCount; i++)
					if (inventory.CanTakeStock(_world, new(building, building, StockArea.Output, i))) return true;
			return false;
		}
	}
}
