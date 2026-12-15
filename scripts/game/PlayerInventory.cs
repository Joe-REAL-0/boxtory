#nullable enable
using System;
using System.Text.Json.Serialization;

public sealed class PlayerInventorySaveData
{
	public BufferSlotSaveData? Hand { get; set; }
	public BufferSlotSaveData?[]? Slots { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public BufferSlotSaveData?[]? DeferredEngines { get; set; }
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
	// Legacy cargo waiting for real backpack space. Never available for construction here.
	private PlayerStack[] _deferredEngines = [];
	internal bool HasDeferredEngines => _deferredEngines.Length != 0;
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
		foreach (var stack in _deferredEngines) total += stack.Count;
		return total;
	}

	// Undo can debit one level and refund the other into the same vacated slot.
	// Preflight all debits and refunds before touching inventory or notifying observers.
	internal bool TryChangeBagEngines(EngineStock delta)
	{
		if (delta == default) return true;
		int first = delta.Level1, second = delta.Level2;
		int slots = SlotCount;
		Span<int> debit = stackalloc int[slots];
		debit.Clear();
		if (first > 0 || second > 0)
		{
			int capacity = StackCapacity, empty = 0;
			for (int i = 0; i < slots; i++)
			{
				var slot = Slot(i);
				if (slot.Item == null) empty++;
				else if (slot.Item.Id == FoldingEngines.Level1Id && first > 0) first = Math.Max(0, first - (capacity - slot.Count));
				else if (slot.Item.Id == FoldingEngines.Level2Id && second > 0) second = Math.Max(0, second - (capacity - slot.Count));
			}
			int need = (Math.Max(first, 0) + capacity - 1) / capacity + (Math.Max(second, 0) + capacity - 1) / capacity;
			// A mixed undo may need the slot vacated by its debit for its refund.
			// There are at most ten engines of both levels combined, so a refund
			// of the other level fits in one empty slot.
			if (need > empty)
			{
				if (need != empty + 1 || first >= 0 && second >= 0) return false;
				string id = first < 0 ? FoldingEngines.Level1Id : FoldingEngines.Level2Id;
				ref int remaining = ref (first < 0 ? ref first : ref second);
				for (int i = 0; i < slots; i++)
				{
					var slot = Slot(i);
					if (slot.Item?.Id != id || slot.Count > -remaining) continue;
					debit[i] = slot.Count;
					remaining += slot.Count;
					empty++;
					break;
				}
				if (need > empty) return false;
			}
		}
		for (int i = 0; i < slots && (first < 0 || second < 0); i++)
		{
			var slot = Slot(i);
			if (debit[i] != 0 || slot.Item == null) continue;
			int level = FoldingEngines.LevelOf(slot.Item.Id);
			if (level == 0) continue;
			ref int remaining = ref (level == 1 ? ref first : ref second);
			if (remaining >= 0) continue;
			debit[i] = Math.Min(-remaining, slot.Count);
			remaining += debit[i];
		}
		if (first < 0 || second < 0) return false;
		for (int i = 0; i < slots; i++)
			if (debit[i] != 0) _slots[i] = _slots[i].Remove(debit[i]);
		if (delta.Level1 > 0) StoreEngines(FoldingEngines.Level1Id, delta.Level1);
		if (delta.Level2 > 0) StoreEngines(FoldingEngines.Level2Id, delta.Level2);
		return true;
	}

	private int StoreEngines(string id, int count, ItemDefinition? item = null)
	{
		int remaining = count, slots = SlotCount, capacity = StackCapacity;
		for (int i = 0; i < slots && remaining > 0; i++)
		{
			var slot = Slot(i);
			if (slot.Item?.Id != id) continue;
			int add = Math.Min(remaining, capacity - slot.Count);
			if (add > 0) AddToSlot(i, slot.Item, add);
			remaining -= add;
		}
		for (int i = 0; i < slots && remaining > 0; i++)
		{
			if (Slot(i).Item != null) continue;
			int add = Math.Min(remaining, capacity);
			AddToSlot(i, item ??= ItemManager.Instance.Create(id, 0), add);
			remaining -= add;
		}
		return count - remaining;
	}

	private bool DeliverDeferredEngines()
	{
		if (!HasDeferredEngines) return false;
		bool changed = false, waiting = false;
		for (int i = 0; i < _deferredEngines.Length; i++)
		{
			var stack = _deferredEngines[i];
			if (stack.Item == null) continue;
			int moved = StoreEngines(stack.Item.Id, stack.Count, stack.Item);
			_deferredEngines[i] = stack.Remove(moved);
			changed |= moved != 0;
			waiting |= moved < stack.Count;
		}
		if (!waiting) _deferredEngines = [];
		return changed;
	}

	internal bool RetryDeferredEngines()
	{
		if (!DeliverDeferredEngines()) return false;
		Changed?.Invoke();
		return true;
	}

	internal void BagChanged()
	{
		DeliverDeferredEngines();
		Changed?.Invoke();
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
		BagChanged();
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
		if (!HasDeferredEngines && Hand.Item == null && Array.TrueForAll(_slots, static slot => slot.Item == null)) return null;
		return new()
		{
			Hand = Hand.Serialize(), Slots = Array.ConvertAll(_slots, static slot => slot.Serialize()),
			DeferredEngines = HasDeferredEngines ? Array.ConvertAll(_deferredEngines, static slot => slot.Serialize()) : null,
		};
	}

	internal void Restore(PlayerInventorySaveData? saved, EngineStock legacy)
	{
		Hand = PlayerStack.Restore(saved?.Hand, HandCapacity);
		if (saved?.Slots is { Length: > 0 } slots)
		{
			if (slots.Length > SlotCount) throw new ArgumentException("Too many backpack slots for current research.");
			_slots = new PlayerStack[slots.Length];
			for (int i = 0; i < slots.Length; i++) _slots[i] = PlayerStack.Restore(slots[i], StackCapacity);
		}
		if (!legacy.Covers(default) || (long)legacy.Level1 + legacy.Level2 > FoldingEngines.Capacity)
			throw new ArgumentException("Invalid legacy folding engine stock.");
		if (saved?.DeferredEngines is { Length: > 0 } deferred)
		{
			if (legacy != default || deferred.Length > 2) throw new ArgumentException("Invalid deferred folding engines.");
			_deferredEngines = Array.ConvertAll(deferred, static stack => PlayerStack.Restore(stack, FoldingEngines.Capacity));
			int total = 0;
			foreach (var stack in _deferredEngines)
			{
				total += stack.Count;
				if (stack.Item != null && FoldingEngines.Count(stack.Item) == 0 || total > FoldingEngines.Capacity)
					throw new ArgumentException("Invalid deferred folding engines.");
			}
		}
		else if (legacy != default)
		{
			_deferredEngines = new PlayerStack[2];
			if (legacy.Level1 > 0) _deferredEngines[0] = new(ItemManager.Instance.Create(FoldingEngines.Level1Id, 0), legacy.Level1);
			if (legacy.Level2 > 0) _deferredEngines[1] = new(ItemManager.Instance.Create(FoldingEngines.Level2Id, 0), legacy.Level2);
		}
		DeliverDeferredEngines();
	}
}
