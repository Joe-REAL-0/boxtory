#nullable enable
using System;

public sealed class PlayerInventorySaveData
{
	public BufferSlotSaveData? Hand { get; set; }
	public BufferSlotSaveData?[]? Slots { get; set; }
}

internal readonly record struct PlayerStack(ItemDefinition? Item, int Count)
{
	internal PlayerStack Remove(int count) => count == Count ? default : new(Item, Count - count);
	internal BufferSlotSaveData? Serialize() => Item == null ? null : new() { ItemId = Item.Id, PackingLevel = Item.PackingLevel, Count = Count };

	internal static PlayerStack Restore(BufferSlotSaveData? saved, int capacity)
	{
		if (saved == null) return default;
		if (saved.Count <= 0 || saved.Count > capacity) throw new ArgumentException("Invalid player stack count.");
		return new(ItemManager.Instance.Create(saved.ItemId, saved.PackingLevel), saved.Count);
	}
}

internal sealed class PlayerInventory
{
	internal const int HandCapacity = 10;
	internal int SlotCount => ResearchManager.Instance.BackpackSlotCount;
	internal int StackCapacity => ResearchManager.Instance.BackpackStackCapacity;
	private PlayerStack[] _slots = [];
	internal PlayerStack Hand { get; private set; }
	internal event Action? Changed;
	internal PlayerStack Slot(int index) => (uint)index < _slots.Length ? _slots[index] : default;
	internal Credits? SaleValue => Hand.Item is { PackingLevel: 0 } item && FoldingEngines.LevelOf(item.Id) == 0
		? (Credits)ItemManager.Instance.GetInfo(item.Id).Value * Hand.Count : null;

	internal EngineStock BagEngines
	{
		get
		{
			int first = 0, second = 0, slots = Math.Min(_slots.Length, SlotCount);
			for (int i = 0; i < slots; i++)
			{
				var slot = _slots[i];
				if (slot.Item?.Id == FoldingEngines.Level1Id) first += slot.Count;
				else if (slot.Item?.Id == FoldingEngines.Level2Id) second += slot.Count;
			}
			return new(first, second);
		}
	}

	internal int CountFoldingEngines()
	{
		int total = Hand.Count * FoldingEngines.Count(Hand.Item);
		foreach (var slot in _slots) total += slot.Count * FoldingEngines.Count(slot.Item);
		return total;
	}

	private int PickupLimit(string id, int level, bool bulk)
	{
		if (SlotCount == 0 || Hand.Item is { } held && (held.Id != id || held.PackingLevel != level)) return 0;
		return Math.Min(bulk ? HandCapacity : 1, HandCapacity - Hand.Count);
	}

	internal bool TakeStock(FactoryWorld world, StockLocation location, string itemId, int packingLevel, bool bulk = false)
	{
		int limit = PickupLimit(itemId, packingLevel, bulk);
		if (limit == 0) return false;
		var taken = world.TryTakeStock(location, itemId, packingLevel, limit);
		if (taken.Item == null) return false;
		Hand = new(taken.Item, Hand.Count + taken.Count);
		Changed?.Invoke();
		return true;
	}

	internal bool ReturnOrSell(FactoryWorld world, StockLocation location)
	{
		if (Hand.Item == null || world.FreeBuild || !world.IsLiveStockLocation(location)) return false;
		int moved = world.PutStock(location, Hand.Item, Hand.Count);
		return moved > 0 ? Release(moved) : Sell(world);
	}

	internal bool Feed(FactoryWorld world, PlacedBuilding machine) => Hand.Item != null &&
		Release(world.FeedMachine(machine, Hand.Item, Hand.Count));

	internal bool TakeFromBag(int index, bool bulk = false)
	{
		if ((uint)index >= SlotCount) return false;
		var slot = Slot(index);
		if (slot.Item is not { } item) return false;
		int count = Math.Min(slot.Count, PickupLimit(item.Id, item.PackingLevel, bulk));
		if (count == 0) return false;
		_slots[index] = slot.Remove(count);
		Hand = new(item, Hand.Count + count);
		Changed?.Invoke();
		return true;
	}

	internal int SpaceInSlot(int index, ItemDefinition item)
	{
		if ((uint)index >= SlotCount) return 0;
		var slot = Slot(index);
		return slot.Item == null || PlacedBuilding.SameItem(slot.Item, item) ? StackCapacity - slot.Count : 0;
	}

	private void AddToSlot(int index, ItemDefinition item, int count)
	{
		if (index >= _slots.Length) Array.Resize(ref _slots, SlotCount);
		_slots[index] = new(item, _slots[index].Count + count);
	}

	// The processing stage checks space before settlement and releases its input before notifying observers.
	internal void ReceiveUpload(int index, ItemDefinition item, int count)
	{
		AddToSlot(index, item, count);
		Changed?.Invoke();
	}

	internal bool StoreOrSell(FactoryWorld world, int index)
	{
		if ((uint)index >= SlotCount || Hand.Item == null || world.FreeBuild) return false;
		int moved = Math.Min(Hand.Count, SpaceInSlot(index, Hand.Item));
		if (moved <= 0) return Sell(world);
		AddToSlot(index, Hand.Item, moved);
		return Release(moved);
	}

	internal bool Sell(FactoryWorld world)
	{
		if (world.FreeBuild || SaleValue is not Credits value) return false;
		Hand = default;
		world.CreditPlayerSale(value);
		Changed?.Invoke();
		return true;
	}

	private bool Release(int moved)
	{
		if (moved == 0) return false;
		Hand = Hand.Remove(moved);
		Changed?.Invoke();
		return true;
	}

	internal PlayerInventorySaveData? Serialize()
	{
		if (Hand.Item == null && Array.TrueForAll(_slots, static slot => slot.Item == null)) return null;
		return new() { Hand = Hand.Serialize(), Slots = Array.ConvertAll(_slots, static slot => slot.Serialize()) };
	}

	internal void Restore(PlayerInventorySaveData? saved)
	{
		if (saved == null) return;
		Hand = PlayerStack.Restore(saved.Hand, HandCapacity);
		if (saved.Slots is not { Length: > 0 } slots) return;
		if (slots.Length > SlotCount) throw new ArgumentException("Too many backpack slots for current research.");
		_slots = new PlayerStack[slots.Length];
		for (int i = 0; i < slots.Length; i++) _slots[i] = PlayerStack.Restore(slots[i], StackCapacity);
	}
}
