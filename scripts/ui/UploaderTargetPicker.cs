#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal sealed partial class UploaderTargetPicker : VBoxContainer
{
	private readonly ProcessingStage _machine;
	private readonly PlayerInventory? _inventory;
	private readonly Action _changed;
	private readonly GridContainer _grid = new() { Name = "UploadTargetSlots", Columns = 4 };
	private readonly Label _status = new() { Name = "UploadTargetStatus", MouseFilter = MouseFilterEnum.Ignore };
	private readonly List<ItemInfo> _slots = new();
	private (int? Target, int Count)? _displayed;

	internal UploaderTargetPicker(ProcessingStage machine, PlayerInventory? inventory, Action changed)
	{
		Name = "UploaderTargetPicker";
		_machine = machine;
		_inventory = inventory;
		_changed = changed;
		var style = StyleManager.Instance;
		AddChild(style.ApplyLabelStyle(new Label { Text = "上传到背包" },
			style.UiBoldFont, style.SizeLabelControl, style.InkPrimary));
		AddChild(style.ApplyLabelStyle(_status, style.UiFont, style.SizeBodyMeta, style.InkSecondary));
		AddChild(_grid);
	}

	public override void _EnterTree()
	{
		if (_inventory != null) _inventory.Changed += RefreshBag;
		PrototypeCatalog.Changed += RefreshBag;
		RefreshBag();
	}

	public override void _ExitTree()
	{
		if (_inventory != null) _inventory.Changed -= RefreshBag;
		PrototypeCatalog.Changed -= RefreshBag;
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		_displayed = null;
		RefreshTarget();
		for (int i = 0; i < _slots.Count; i++) UpdateSlotHint(_slots[i], i);
	}

	private static void UpdateSlotHint(ItemInfo cell, int index) => cell.SetSlotDetails(
		L10n.Format("背包格 {0} · 点击设为上传目的地。格满或物品不匹配时等待，不转存。", index + 1));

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

	private void AddSlot(int index)
	{
		var cell = ItemInfo.Create();
		cell.Name = $"UploadTargetSlot{index}";
		cell.ToggleMode = true;
		cell.MouseFilter = MouseFilterEnum.Stop;
		cell.MouseDefaultCursorShape = CursorShape.PointingHand;
		UpdateSlotHint(cell, index);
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
		string prompt = L10n.Text(count == 0 ? "背包未解锁 · 科技 L02" : "请选择目标格，上传器将把来料送到这里");
		_status.Text = target is not int slot ? prompt : (uint)slot < count ? L10n.Format("目标：背包格 {0}", slot + 1)
			: L10n.Format("目标：背包格 {0}（不可用）\n{1}", slot + 1, prompt);
	}
}
