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
			int first = 0, second = 0;
			foreach (var slot in _slots)
				switch (slot.Item?.Id)
				{
					case FoldingEngines.Level1Id: first += slot.Count; break;
					case FoldingEngines.Level2Id: second += slot.Count; break;
				}
			return new(first, second);
		}
	}

	internal int LooseSmallEngines
	{
		get
		{
			int count = 0;
			foreach (var slot in _slots)
				if (slot.Item is { Id: InstallationParts.SmallEngineId, PackingLevel: 0 }) count += slot.Count;
			return count;
		}
	}

	// The world checks the complete installation bill before consuming any backpack parts.
	internal void ConsumeBagParts(InstallationParts cost)
	{
		int first = cost.Engines.Level1, second = cost.Engines.Level2, small = cost.SmallEngines;
		for (int i = 0; i < _slots.Length && (first != 0 || second != 0 || small != 0); i++)
		{
			var slot = _slots[i];
			int used;
			switch (slot.Item?.Id)
			{
				case FoldingEngines.Level1Id: used = Math.Min(first, slot.Count); first -= used; break;
				case FoldingEngines.Level2Id: used = Math.Min(second, slot.Count); second -= used; break;
				case InstallationParts.SmallEngineId when slot.Item!.PackingLevel == 0: used = Math.Min(small, slot.Count); small -= used; break;
				default: continue;
			}
			_slots[i] = slot.Remove(used);
		}
		Changed?.Invoke();
	}

	// Automatic uploads never use the hand or the manual sale fallback.
	internal bool TryUploadFrom(ProcessingStage source, int inputSlot, ItemDefinition item)
	{
		int slots = SlotCount, capacity = StackCapacity, destination = -1;
		for (int i = 0; i < slots; i++)
		{
			var stack = Slot(i);
			if (stack.Item == null)
			{
				if (destination < 0) destination = i;
			}
			else if (stack.Count < capacity && PlacedBuilding.SameItem(stack.Item, item))
			{
				destination = i;
				break;
			}
		}
		if (destination < 0) return false;
		if (destination >= _slots.Length) Array.Resize(ref _slots, slots);
		var existing = _slots[destination];
		source.TakeStock(input: true, inputSlot, 1);
		_slots[destination] = new(existing.Item ?? item, existing.Count + 1);
		Changed?.Invoke();
		return true;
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

	internal bool StoreOrSell(FactoryWorld world, int index)
	{
		if ((uint)index >= SlotCount || Hand.Item == null || world.FreeBuild) return false;
		var slot = Slot(index);
		if (slot.Item != null && !PlacedBuilding.SameItem(slot.Item, Hand.Item)) return Sell(world);
		int moved = Math.Min(Hand.Count, StackCapacity - slot.Count);
		if (moved <= 0) return Sell(world);
		if (index >= _slots.Length) Array.Resize(ref _slots, SlotCount);
		_slots[index] = new(Hand.Item, slot.Count + moved);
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
