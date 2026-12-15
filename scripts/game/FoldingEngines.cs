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
	internal int EngineUsage
	{
		get
		{
			int total = Inventory.CountFoldingEngines();
			foreach (var building in _buildings) total += building.CountFoldingEngines();
			foreach (var (outlet, shipment) in _inFlight)
				if (ShipmentOwnsItem(outlet.Sender)) total += FoldingEngines.Count(shipment.Item);
			foreach (var (cargo, _) in _processCargo.UnorderedItems) total += FoldingEngines.Count(cargo.Delivery.Item);
			return total;
		}
	}

	internal bool CanStartEngineJob(int change) => _preview != null || change <= 0 || EngineUsage <= FoldingEngines.Capacity - change;

	internal static EngineStock PlacementEngines(BuildingDefinition definition, BoxBlueprint? blueprint) =>
		ConstructionEngines(definition, blueprint?.Compiled);

	internal static EngineStock ConstructionEngines(BuildingDefinition definition, CompiledBoxData? compiled) =>
		EngineStock.OfLevel(definition.Kind == BuildingKind.Packer ? 1 : definition.BoxLevel) +
		(compiled?.InstallationEngines ?? default);

	internal static EngineStock BlueprintRebindEngines(CompiledBoxData? current, CompiledBoxData? next) => new(
		Math.Max(0, (next?.ChildLevel1Engines ?? 0) - (current?.ChildLevel1Engines ?? 0)) + (next?.PackerEngines ?? 0),
		Math.Max(0, (next?.ChildLevel2Engines ?? 0) - (current?.ChildLevel2Engines ?? 0)));
}
