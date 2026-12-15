#nullable enable
using System;

internal readonly record struct EngineStock(int Level1, int Level2)
{
	internal int Total => Level1 + Level2;
	internal bool Covers(EngineStock cost) => Level1 >= cost.Level1 && Level2 >= cost.Level2;
	internal static EngineStock OfLevel(int level) => level switch { 1 => new(1, 0), 2 => new(0, 1), _ => default };
	public static EngineStock operator +(EngineStock a, EngineStock b) => new(a.Level1 + b.Level1, a.Level2 + b.Level2);
	public static EngineStock operator -(EngineStock a, EngineStock b) => new(a.Level1 - b.Level1, a.Level2 - b.Level2);
}

// Small folding engines are loose installation parts, never deployable factory-box engines.
internal readonly record struct InstallationParts(EngineStock Engines, int SmallEngines)
{
	internal const string SmallEngineId = "small_folding_engine";
	internal bool IsEmpty => Engines.Total == 0 && SmallEngines == 0;
	public static InstallationParts operator +(InstallationParts a, InstallationParts b) =>
		new(a.Engines + b.Engines, a.SmallEngines + b.SmallEngines);
}

internal static class FoldingEngines
{
	internal const int Capacity = 10;
	internal const string Level1Id = "folding_engine";
	internal const string Level2Id = "folding_engine_mk2";
	internal static int LevelOf(string id) => id switch { Level1Id => 1, Level2Id => 2, _ => 0 };
	internal static int Count(ItemDefinition? item) => item != null && LevelOf(item.Id) != 0 ? 1 : 0;
}

public sealed partial class FactoryWorld
{
	// Pre-backpack uploads remain spendable even when a legacy save has no free bag slots.
	internal EngineStock UploadedEngines { get; private set; }
	internal EngineStock AvailableEngines => UploadedEngines + Inventory.BagEngines;
	internal int EngineUsage
	{
		get
		{
			int total = AvailableEngines.Total + Inventory.Hand.Count * FoldingEngines.Count(Inventory.Hand.Item);
			foreach (var building in _buildings) total += building.CountFoldingEngines();
			foreach (var (outlet, shipment) in _inFlight)
				if (ShipmentOwnsItem(outlet.Sender)) total += FoldingEngines.Count(shipment.Item);
			foreach (var (cargo, _) in _processCargo.UnorderedItems) total += FoldingEngines.Count(cargo.Delivery.Item);
			return total;
		}
	}

	internal bool CanStartEngineJob(int change) => _preview != null || change <= 0 || EngineUsage <= FoldingEngines.Capacity - change;

	internal bool TryDiscardEngine(int level)
	{
		var cost = EngineStock.OfLevel(level);
		if (FreeBuild || cost.Total == 0 || !AvailableEngines.Covers(cost)) return false;
		ConsumeParts(new(cost, 0));
		return true;
	}

	internal bool HasParts(InstallationParts parts) => FreeBuild ||
		(parts.Engines.Total == 0 || AvailableEngines.Covers(parts.Engines)) &&
		(parts.SmallEngines == 0 || Inventory.LooseSmallEngines >= parts.SmallEngines);

	private void ConsumeParts(InstallationParts parts)
	{
		if (FreeBuild || parts.IsEmpty) return;
		var cost = parts.Engines;
		var legacy = new EngineStock(Math.Min(cost.Level1, UploadedEngines.Level1), Math.Min(cost.Level2, UploadedEngines.Level2));
		UploadedEngines -= legacy;
		var bag = new InstallationParts(cost - legacy, parts.SmallEngines);
		if (!bag.IsEmpty) Inventory.ConsumeBagParts(bag);
	}

	internal static InstallationParts PlacementParts(BuildingDefinition definition, BoxBlueprint? blueprint) =>
		new InstallationParts(EngineStock.OfLevel(definition.BoxLevel), definition.Kind == BuildingKind.Packer ? 1 : 0) +
		(blueprint?.Compiled.InstallationParts ?? default);

	internal static InstallationParts BlueprintRebindParts(CompiledBoxData? current, CompiledBoxData? next) => new(new(
		Math.Max(0, (next?.ChildLevel1Engines ?? 0) - (current?.ChildLevel1Engines ?? 0)),
		Math.Max(0, (next?.ChildLevel2Engines ?? 0) - (current?.ChildLevel2Engines ?? 0))), next?.PackerCount ?? 0);

	private void RestoreUploadedEngines(FactoryWorldSaveData data)
	{
		if (data.UploadedEnginesLv1 < 0 || data.UploadedEnginesLv2 < 0 ||
			(long)data.UploadedEnginesLv1 + data.UploadedEnginesLv2 > FoldingEngines.Capacity)
			throw new ArgumentException("Invalid saved folding engine stock.", nameof(data));
		UploadedEngines = new(data.UploadedEnginesLv1, data.UploadedEnginesLv2);
	}
}
