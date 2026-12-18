#nullable enable
using System;
using System.Text.Json.Serialization;
using Godot;

public sealed class PlayerInventorySaveData
{
	public BufferSlotSaveData? Hand { get; set; }
	public BufferSlotSaveData?[]? Slots { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public BufferSlotSaveData?[]? DeferredEngines { get; set; }
}

internal readonly record struct PlayerStack(ItemDefinition? Item, int Count)
{
	internal Credits? SaleValue => Item is { } item ? item.SaleValue * Count : null;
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
	internal Credits? SaleValue => Hand.SaleValue;
	internal Credits LiquidationValue
	{
		get
		{
			Credits value = SaleValue ?? 0;
			for (int i = 0, count = Math.Min(_slots.Length, SlotCount); i < count; i++)
				value += _slots[i].SaleValue ?? 0;
			return value;
		}
	}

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

	internal int LooseSmallEngines => LooseCount(InstallationParts.SmallEngineId);
	internal int LooseTransceivers => LooseCount(ResearchManager.TransceiverId);

	private int LooseCount(string id)
	{
		int count = 0;
		for (int i = 0, n = Math.Min(_slots.Length, SlotCount); i < n; i++)
			if (_slots[i].Item is { PackingLevel: 0 } item && item.Id == id) count += _slots[i].Count;
		return count;
	}

	// Undo can debit one part and refund another into the same vacated slot. Preflight the
	// entire transfer without mutating stacks; the caller notifies after the world edit commits.
	internal bool TryChangeBagParts(InstallationParts delta)
	{
		if (delta.IsEmpty) return true;
		int first = delta.Engines.Level1, second = delta.Engines.Level2, small = delta.SmallEngines, transceivers = delta.Transceivers;
		int slots = SlotCount;
		Span<int> debit = stackalloc int[slots];
		debit.Clear();
		bool refund = first > 0 || second > 0 || small > 0 || transceivers > 0;
		if (!PlanDebit(FoldingEngines.Level1Id, -first, debit, refund) ||
			!PlanDebit(FoldingEngines.Level2Id, -second, debit, refund) ||
			!PlanDebit(InstallationParts.SmallEngineId, -small, debit, refund) ||
			!PlanDebit(ResearchManager.TransceiverId, -transceivers, debit, refund)) return false;
		if (refund)
		{
			int empty = 0, capacity = StackCapacity;
			for (int i = 0; i < slots; i++)
			{
				var slot = Slot(i);
				int count = slot.Count - debit[i];
				if (count == 0) { empty++; continue; }
				if (slot.Item!.PackingLevel != 0) continue;
				int room = capacity - count;
				switch (slot.Item.Id)
				{
					case FoldingEngines.Level1Id: first -= room; break;
					case FoldingEngines.Level2Id: second -= room; break;
					case InstallationParts.SmallEngineId: small -= room; break;
					case ResearchManager.TransceiverId: transceivers -= room; break;
				}
			}
			int SlotsFor(int count) => (Math.Max(0, count) + capacity - 1) / capacity;
			if (SlotsFor(first) + SlotsFor(second) + SlotsFor(small) + SlotsFor(transceivers) > empty) return false;
		}
		for (int i = 0; i < slots; i++)
			if (debit[i] != 0) _slots[i] = _slots[i].Remove(debit[i]);
		if (delta.Engines.Level1 > 0) StoreLoose(FoldingEngines.Level1Id, delta.Engines.Level1);
		if (delta.Engines.Level2 > 0) StoreLoose(FoldingEngines.Level2Id, delta.Engines.Level2);
		if (delta.SmallEngines > 0) StoreLoose(InstallationParts.SmallEngineId, delta.SmallEngines);
		if (delta.Transceivers > 0) StoreLoose(ResearchManager.TransceiverId, delta.Transceivers);
		return true;
	}

	private bool PlanDebit(string id, int needed, Span<int> debit, bool freeSlotsForRefund)
	{
		// In a mixed transfer, consume the smallest stacks first to maximize empty slots.
		while (needed > 0)
		{
			int next = -1;
			for (int i = 0; i < debit.Length; i++)
			{
				var slot = Slot(i);
				if (debit[i] != 0 || slot.Item is not { PackingLevel: 0 } item || item.Id != id) continue;
				if (!freeSlotsForRefund)
				{
					debit[i] = Math.Min(needed, slot.Count);
					if ((needed -= debit[i]) == 0) return true;
				}
				else if (next < 0 || slot.Count < Slot(next).Count) next = i;
			}
			if (next < 0) return false;
			debit[next] = Math.Min(needed, Slot(next).Count);
			needed -= debit[next];
		}
		return true;
	}

	private int StoreLoose(string id, int count, ItemDefinition? item = null)
	{
		int remaining = count, slots = SlotCount, capacity = StackCapacity;
		for (int i = 0; i < slots && remaining > 0; i++)
		{
			var slot = Slot(i);
			if (slot.Item is not { PackingLevel: 0 } stored || stored.Id != id) continue;
			int add = Math.Min(remaining, capacity - slot.Count);
			if (add > 0) AddToSlot(i, stored, add);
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
			int moved = StoreLoose(stack.Item.Id, stack.Count, stack.Item);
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

	internal bool CanTakeStock(FactoryWorld world, StockLocation location)
	{
		if (!world.CanTransferStock(location)) return false;
		var slot = location.Area == StockArea.Input ? location.Device.GetInputSlot(location.Index) : location.Device.GetOutputSlot(location.Index);
		return slot.Count > (location.Area == StockArea.Input ? slot.Occupied : 0) && slot.Item is { } item &&
			PickupLimit(item.Id, item.PackingLevel, bulk: false) > 0;
	}

	private static void ReportAction(FactoryWorld world, TutorialGoal goal)
	{
		if (world == GameManager.Instance.ActiveWorld) TutorialManager.Instance.Report(goal);
	}

	internal bool TakeStock(FactoryWorld world, StockLocation location, string? itemId, int packingLevel, bool bulk = false)
	{
		if (world.FreeBuild) return false;
		if (itemId == null) return Reject(location.Owner?.Cell);
		int limit = PickupLimit(itemId, packingLevel, bulk);
		if (limit == 0) return Reject(location.Owner?.Cell);
		var taken = world.TryTakeStock(location, itemId, packingLevel, limit);
		if (taken.Item == null) return Reject(location.Owner?.Cell);
		Hand = new(taken.Item, Hand.Count + taken.Count);
		Changed?.Invoke();
		SoundTriggers.Pulse(SoundCue.ItemTake, location.Owner.Cell);
		ReportAction(world, TutorialGoal.PickUpStock);
		return true;
	}

	internal bool ReturnOrSell(FactoryWorld world, StockLocation location)
	{
		if (world.FreeBuild) return false;
		if (Hand.Item == null || !world.IsLiveStockLocation(location)) return Reject(location.Owner?.Cell);
		int moved = world.PutStock(location, Hand.Item, Hand.Count);
		return moved > 0 ? Release(moved, location.Owner.Cell) : Sell(world, location.Owner.Cell);
	}

	internal bool Feed(FactoryWorld world, PlacedBuilding machine)
	{
		if (world.FreeBuild) return false;
		return Hand.Item != null ? Release(world.FeedMachine(machine, Hand.Item, Hand.Count), machine.Cell) : Reject(machine.Cell);
	}

	internal bool TakeFromBag(int index, bool bulk = false)
	{
		if ((uint)index >= SlotCount) return Reject();
		var slot = Slot(index);
		if (slot.Item is not { } item) return Reject();
		int count = Math.Min(slot.Count, PickupLimit(item.Id, item.PackingLevel, bulk));
		if (count == 0) return Reject();
		_slots[index] = slot.Remove(count);
		Hand = new(item, Hand.Count + count);
		BagChanged();
		SoundTriggers.Pulse(SoundCue.ItemTake);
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
		if (world.FreeBuild) return false;
		if ((uint)index >= SlotCount || Hand.Item == null) return Reject();
		int moved = Math.Min(Hand.Count, SpaceInSlot(index, Hand.Item));
		if (moved <= 0) return Sell(world);
		AddToSlot(index, Hand.Item, moved);
		Release(moved);
		ReportAction(world, TutorialGoal.StoreInBag);
		return true;
	}

	internal bool Sell(FactoryWorld world, Vector2I? cell = null)
	{
		if (world.FreeBuild) return false;
		if (SaleValue is not Credits value) return Reject(cell);
		Hand = default;
		world.CreditPlayerSale(value);
		Changed?.Invoke();
		SoundTriggers.Pulse(SoundCue.Income, cell);
		ReportAction(world, TutorialGoal.SellHeld);
		return true;
	}

	private bool Release(int moved, Vector2I? cell = null)
	{
		if (moved == 0) return Reject(cell);
		Hand = Hand.Remove(moved);
		Changed?.Invoke();
		SoundTriggers.Pulse(SoundCue.ItemPut, cell);
		return true;
	}

	private static bool Reject(Vector2I? cell = null)
	{
		SoundTriggers.Pulse(SoundCue.Rejected, cell);
		return false;
	}

#if BOXTORY_DEBUG
	// The research jump checks every stack before removing any backing slots.
	internal void TrimEmptyDebugSlots(int count)
	{
		if (_slots.Length > count) Array.Resize(ref _slots, count);
	}
#endif

	internal PlayerInventorySaveData? Serialize()
	{
		if (!HasDeferredEngines && Hand.Item == null && Array.TrueForAll(_slots, static slot => slot.Item == null)) return null;
		return new()
		{
			Hand = Hand.Serialize(), Slots = Array.ConvertAll(_slots, static slot => slot.Serialize()),
			DeferredEngines = HasDeferredEngines ? Array.ConvertAll(_deferredEngines, static slot => slot.Serialize()) : null,
		};
	}

	internal void Restore(PlayerInventorySaveData? saved)
	{
		Hand = PlayerStack.Restore(saved?.Hand, HandCapacity);
		if (saved?.Slots is { Length: > 0 } slots)
		{
			if (slots.Length > SlotCount) throw new ArgumentException("Too many backpack slots for current research.");
			_slots = new PlayerStack[slots.Length];
			for (int i = 0; i < slots.Length; i++) _slots[i] = PlayerStack.Restore(slots[i], StackCapacity);
		}
		if (saved?.DeferredEngines is { Length: > 0 } deferred)
		{
			if (deferred.Length > 2) throw new ArgumentException("Invalid deferred folding engines.");
			_deferredEngines = Array.ConvertAll(deferred, static stack => PlayerStack.Restore(stack, FoldingEngines.Capacity));
			int total = 0;
			foreach (var stack in _deferredEngines)
			{
				total += stack.Count;
				if (stack.Item != null && FoldingEngines.Count(stack.Item) == 0 || total > FoldingEngines.Capacity)
					throw new ArgumentException("Invalid deferred folding engines.");
			}
		}
		DeliverDeferredEngines();
	}
}
