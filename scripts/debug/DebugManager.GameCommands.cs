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
			Print(L10n.Text("用法: /resource <credit|data> <数量>"));
			return;
		}
		if (!TryGetWorld(out var world)) return;
		if (credit)
		{
			Credits balance;
			try { balance = Credits.ParseExact(args[1]); }
			catch (JsonException)
			{
				Print(L10n.Text("信用点余额必须是整数。"));
				return;
			}
			world.SetDebugBalance(balance);
			Print(L10n.Format("信用点余额已设为 {0}。", balance.ToExactString()));
			return;
		}
		var research = ResearchManager.Instance;
		if (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int data) || !research.TrySetDebugStoredData(data))
		{
			Print(L10n.Format("研究数据必须是 0 至 {0} 之间的整数。", research.StoredDataCapacity));
			return;
		}
		Print(L10n.Format("研究数据已设为 {0}。", data));
	}

	private void AddItem(IReadOnlyList<string> args)
	{
		if (args.Count < 3)
		{
			Print(L10n.Text("用法: /item <背包格> <物品 ID 或名称> <数量>"));
			return;
		}
		if (!TryGetWorld(out var world)) return;
		var inventory = world.Inventory;
		int slots = inventory.SlotCount;
		if (slots == 0)
		{
			Print(L10n.Text("背包尚未解锁。"));
			return;
		}
		if (!int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int slot) || slot < 1 || slot > slots)
		{
			Print(L10n.Format("背包格编号必须在 1 至 {0} 之间。", slots));
			return;
		}
		if (!int.TryParse(args[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount <= 0)
		{
			Print(L10n.Text("物品数量必须是正整数。"));
			return;
		}
		if (!TryResolveCatalogId(JoinArgs(args, 1, args.Count - 2), false, out string id)) return;
		var item = ItemManager.Instance.Create(id, 0);
		if (inventory.SpaceInSlot(slot - 1, item) < amount)
		{
			Print(L10n.Format("背包格 {0} 无法容纳这批物品；未添加任何物品。", slot));
			return;
		}
		if (FoldingEngines.Count(item) != 0 && !world.CanStartEngineJob(amount))
		{
			Print(L10n.Format("两级折叠引擎合计不能超过 {0} 台。", FoldingEngines.Capacity));
			return;
		}
		inventory.ReceiveUpload(slot - 1, item, amount);
		Print(L10n.Format("已向背包格 {0} 添加 {1} 件{2}。", slot, amount, L10n.Text(item.Name)));
	}
}
