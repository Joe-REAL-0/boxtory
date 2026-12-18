#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal sealed partial class UploaderTargetPicker : VBoxContainer
{
	private static PackedScene? _prefab;
	private static UploaderTargetPicker InstantiateUploaderTargetPicker() =>
		(_prefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/uploader_target_picker.tscn")).Instantiate<UploaderTargetPicker>();
	private ProcessingStage _machine = null!;
	private PlayerInventory? _inventory;
	private Action _changed = null!;
	private GridContainer _grid = null!;
	private Label _status = null!;
	private readonly List<ItemInfo> _slots = new();
	private (int? Target, int Count)? _displayed;

	internal static UploaderTargetPicker Create(ProcessingStage machine, PlayerInventory? inventory, Action changed)
	{
		var view = InstantiateUploaderTargetPicker();
		view.Bind(machine, inventory, changed);
		return view;
	}

	private void Bind(ProcessingStage machine, PlayerInventory? inventory, Action changed)
	{
		_machine = machine;
		_inventory = inventory;
		_changed = changed;
		_grid = GetNode<GridContainer>("UploadTargetSlots");
		_status = GetNode<Label>("UploadTargetStatus");
	}

	public override void _EnterTree()
	{
		if (_inventory != null) _inventory.Changed += RefreshBag;
		PrototypeCatalog.Changed += RefreshBag;
		RefreshBag();
	}


	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		for (int i = 0; i < _slots.Count; i++)
			_slots[i].SetSlotDetails(SlotHint(i));
		_displayed = null;
		RefreshTarget();
	}
	public override void _ExitTree()
	{
		if (_inventory != null) _inventory.Changed -= RefreshBag;
		PrototypeCatalog.Changed -= RefreshBag;
	}

	private void RefreshBag()
	{
		int count = _inventory?.SlotCount ?? 0;
		for (int i = 0; i < count; i++)
		{
			if (i == _slots.Count) AddSlot(i);
			var cell = _slots[i];
			cell.Show();
			var stack = _inventory!.Slot(i);
			cell.ShowCapacity(_inventory.StackCapacity);
			cell.SetItem(stack.Item?.Id, stack.Count, packingLevel: stack.Item?.PackingLevel ?? 0);
		}
		for (int i = count; i < _slots.Count; i++) _slots[i].Hide();
		_grid.Visible = count > 0;
		RefreshTarget();
	}

	private static PackedScene? _slotPrefab;
	private static ItemInfo InstantiateItemInfo() =>
		(_slotPrefab ??= GD.Load<PackedScene>("res://scene/prefab/machine/upload_target_slot.tscn")).Instantiate<ItemInfo>();

	private static string SlotHint(int index) =>
		L10n.Format("ui.slot_click_to_make_this_the_upload_target_if_full_or_incompatible_the_up", index + 1);

	private void AddSlot(int index)
	{
		var cell = InstantiateItemInfo();
		cell.Name = $"UploadTargetSlot{index}";
		cell.SetSlotDetails(SlotHint(index));
		cell.Pressed += () => Select(index);
		_grid.AddChild(cell);
		_slots.Add(cell);
	}

	private void Select(int index)
	{
		if (!IsVisibleInTree() || (uint)index >= (_inventory?.SlotCount ?? 0)) return;
		bool changed = _machine.UploadTargetSlot != index;
		_machine.UploadTargetSlot = index;
		_displayed = null; // A toggle click on the current destination must leave it selected.
		RefreshTarget();
		if (changed) _changed();
	}

	internal void RefreshTarget()
	{
		int count = _inventory?.SlotCount ?? 0;
		int? target = _machine.UploadTargetSlot;
		if (_displayed == (target, count)) return;
		_displayed = (target, count);
		for (int i = 0; i < _slots.Count; i++) _slots[i].SetPressedNoSignal(target == i && i < count);
		string prompt = L10n.Text(count == 0 ? "ui.backpack_locked_tech_l02" : "ui.choose_the_backpack_slot_for_incoming_items");
		_status.Text = target is not int slot ? prompt : (uint)slot < count ? L10n.Format("ui.target_slot", slot + 1)
			: L10n.Format("ui.target_slot_unavailable", slot + 1, prompt);
	}
}
