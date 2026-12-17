#nullable enable
using System;

internal readonly record struct EngineStock(int Level1, int Level2)
{
	internal int Total => Level1 + Level2;
	internal bool Covers(EngineStock cost) => Level1 >= cost.Level1 && Level2 >= cost.Level2;
	internal static EngineStock OfLevel(int level) => level switch { 1 => new(1, 0), 2 => new(0, 1), _ => default };
	public static EngineStock operator +(EngineStock a, EngineStock b) => new(a.Level1 + b.Level1, a.Level2 + b.Level2);
	public static EngineStock operator -(EngineStock a, EngineStock b) => new(a.Level1 - b.Level1, a.Level2 - b.Level2);
	public static EngineStock operator -(EngineStock stock) => new(-stock.Level1, -stock.Level2);
}

// Only the two deployable box engines count toward the global folding-engine limit.
internal readonly record struct InstallationParts(EngineStock Engines, int SmallEngines, int Transceivers = 0)
{
	internal const string SmallEngineId = "small_folding_engine";
	internal bool IsEmpty => this == default;
	internal bool Covers(InstallationParts cost) => Engines.Covers(cost.Engines) && SmallEngines >= cost.SmallEngines && Transceivers >= cost.Transceivers;
	internal InstallationParts MissingFrom(InstallationParts available) => new(new(
		Math.Max(0, Engines.Level1 - available.Engines.Level1), Math.Max(0, Engines.Level2 - available.Engines.Level2)),
		Math.Max(0, SmallEngines - available.SmallEngines), Math.Max(0, Transceivers - available.Transceivers));
	public static InstallationParts operator +(InstallationParts a, InstallationParts b) =>
		new(a.Engines + b.Engines, a.SmallEngines + b.SmallEngines, a.Transceivers + b.Transceivers);
	public static InstallationParts operator -(InstallationParts a, InstallationParts b) =>
		new(a.Engines - b.Engines, a.SmallEngines - b.SmallEngines, a.Transceivers - b.Transceivers);
	public static InstallationParts operator -(InstallationParts parts) => new(-parts.Engines, -parts.SmallEngines, -parts.Transceivers);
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
	internal InstallationParts AvailableParts => new(AvailableEngines, Inventory.LooseSmallEngines, Inventory.LooseTransceivers);
	internal int EngineUsage
	{
		get
		{
			int total = UploadedEngines.Total + Inventory.CountFoldingEngines();
			foreach (var building in _buildings) total += building.CountFoldingEngines();
			foreach (var (outlet, shipment) in _inFlight)
				if (ShipmentOwnsItem(outlet.Sender)) total += FoldingEngines.Count(shipment.Item);
			foreach (var (cargo, _) in _processCargo.UnorderedItems) total += FoldingEngines.Count(cargo.Delivery.Item);
			return total;
		}
	}

	internal bool CanStartEngineJob(int change) => _preview != null || change <= 0 || EngineUsage <= FoldingEngines.Capacity - change;

	internal bool HasParts(InstallationParts parts) => FreeBuild ||
		(parts.Engines.Total == 0 || AvailableEngines.Covers(parts.Engines)) &&
		(parts.SmallEngines == 0 || Inventory.LooseSmallEngines >= parts.SmallEngines) &&
		(parts.Transceivers == 0 || Inventory.LooseTransceivers >= parts.Transceivers);

	private bool TryPayParts(InstallationParts parts, out EngineStock legacy)
	{
		legacy = default;
		if (FreeBuild || parts.IsEmpty) return true;
		var cost = parts.Engines;
		legacy = new(Math.Min(cost.Level1, UploadedEngines.Level1), Math.Min(cost.Level2, UploadedEngines.Level2));
		if (!Inventory.TryChangeBagParts(-(parts with { Engines = cost - legacy }))) return false;
		UploadedEngines -= legacy;
		return true;
	}

	internal static InstallationParts PlacementParts(BuildingDefinition definition, BoxBlueprint? blueprint) =>
		ConstructionParts(definition, blueprint?.Compiled);

	internal static InstallationParts ConstructionParts(BuildingDefinition definition, CompiledBoxData? compiled) =>
		new InstallationParts(EngineStock.OfLevel(definition.BoxLevel), definition.Kind == BuildingKind.Packer ? 1 : 0,
			definition.Kind == BuildingKind.ResearchLab ? 1 : 0) +
		(compiled?.InstallationParts ?? default);

	internal static InstallationParts BlueprintRebindParts(CompiledBoxData? current, CompiledBoxData? next) => new(new(
		Math.Max(0, (next?.ChildLevel1Engines ?? 0) - (current?.ChildLevel1Engines ?? 0)),
		Math.Max(0, (next?.ChildLevel2Engines ?? 0) - (current?.ChildLevel2Engines ?? 0))), next?.PackerCount ?? 0, next?.ResearchLabCount ?? 0);

	private void RestoreUploadedEngines(FactoryWorldSaveData data)
	{
		if (data.UploadedEnginesLv1 < 0 || data.UploadedEnginesLv2 < 0 ||
			(long)data.UploadedEnginesLv1 + data.UploadedEnginesLv2 > FoldingEngines.Capacity)
			throw new ArgumentException("Invalid saved folding engine stock.", nameof(data));
		UploadedEngines = new(data.UploadedEnginesLv1, data.UploadedEnginesLv2);
	}
}
