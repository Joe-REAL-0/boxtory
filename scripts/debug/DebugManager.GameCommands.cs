#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

public sealed partial class DebugManager
{
	private void SetResource(IReadOnlyList<string> args)
	{
		bool credit = args.Count == 2 && args[0].Equals("credit", StringComparison.OrdinalIgnoreCase);
		if (!credit && (args.Count != 2 || !args[0].Equals("data", StringComparison.OrdinalIgnoreCase)))
		{
			Print(L10n.Text("ui.usage_resource_credit_data_amount"));
			return;
		}
		if (!TryGetWorld(out var world)) return;
		if (credit)
		{
			Credits balance;
			try { balance = Credits.ParseExact(args[1]); }
			catch (JsonException)
			{
				Print(L10n.Text("ui.the_credit_balance_must_be_a_whole_number"));
				return;
			}
			world.SetDebugBalance(balance);
			Print(L10n.Format("ui.credit_balance_set_to", balance.ToExactString()));
			return;
		}
		var research = ResearchManager.Instance;
		if (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int data) || !research.TrySetDebugStoredData(data))
		{
			Print(L10n.Format("ui.research_data_must_be_a_whole_number_from_0_to", research.StoredDataCapacity));
			return;
		}
		Print(L10n.Format("ui.research_data_set_to", data));
	}

	private void AddItem(IReadOnlyList<string> args)
	{
		if (args.Count < 3)
		{
			Print(L10n.Text("ui.usage_item_bag_slot_item_id_or_name_amount"));
			return;
		}
		if (!TryGetWorld(out var world)) return;
		var inventory = world.Inventory;
		int slots = inventory.SlotCount;
		if (slots == 0)
		{
			Print(L10n.Text("ui.the_backpack_is_not_unlocked_yet"));
			return;
		}
		if (!int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int slot) || slot < 1 || slot > slots)
		{
			Print(L10n.Format("ui.backpack_slots_are_numbered_from_1_to", slots));
			return;
		}
		if (!int.TryParse(args[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount <= 0)
		{
			Print(L10n.Text("ui.item_quantity_must_be_a_positive_whole_number"));
			return;
		}
		if (!TryResolveCatalogId(JoinArgs(args, 1, args.Count - 2), false, out string id)) return;
		var item = ItemManager.Instance.Create(id, 0);
		if (inventory.SpaceInSlot(slot - 1, item) < amount)
		{
			Print(L10n.Format("ui.backpack_slot_cannot_hold_this_stack_no_items_were_added", slot));
			return;
		}
		if (FoldingEngines.Count(item) != 0 && !world.CanStartEngineJob(amount))
		{
			Print(L10n.Format("ui.the_two_folding_engine_tiers_share_a_limit_of_engines", FoldingEngines.Capacity));
			return;
		}
		inventory.ReceiveUpload(slot - 1, item, amount);
		Print(L10n.Format("ui.added_to_backpack_slot", slot, amount, L10n.Text(item.Name)));
	}
}
