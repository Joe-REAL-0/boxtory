#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

public sealed partial class FactoryWorld
{
	private sealed record Addition(PlacedBuilding Building, int Price, BoxRuntime? InstalledBox);
	private sealed record Settlement(PlacedBuilding Building, int Price, string State);
	private sealed class LayoutEdit
	{
		internal readonly List<Addition> Added = new();
		internal readonly List<PlacedBuilding> Removed = new();
		internal readonly List<Settlement> Settled = new();
		internal (PlacedBuilding Building, int Rotation, bool Mirrored)? PreviousOrientation;
		internal int Proceeds, Sales;
	}
	private readonly Stack<LayoutEdit> _editHistory = new();

	internal bool CanEditPlace(BuildingDefinition definition, Vector2I cell, int rotation, BoxBlueprint? blueprint) =>
		CanEditLayout(definition, cell, rotation, blueprint) && CanPayForPlacement(definition, cell, blueprint);

	private bool CanPayForPlacement(BuildingDefinition definition, Vector2I cell, BoxBlueprint? blueprint)
	{
		if (FreeBuild || MatchingBuilding(definition, cell) != null) return true;
		var engines = PlacementEngines(definition, blueprint);
		return engines.Total == 0 || UploadedEngines.Covers(engines) &&
			CanAffordPlacement(Money, definition.PlacementPrice + (blueprint?.Compiled.InstallationCost ?? 0));
	}

	private bool CanEditLayout(BuildingDefinition definition, Vector2I cell, int rotation, BoxBlueprint? blueprint) =>
		CanPlace(definition, cell, rotation) &&
		(blueprint == null || blueprint.CanInstall && blueprint.Level == definition.BoxLevel &&
		 (FreeBuild || !ResearchManager.Instance.IsBlueprintLocked(blueprint)) &&
		 (MatchingBuilding(definition, cell) is not { } existing || existing.BlueprintId == blueprint.Id));


	private static BoxBlueprint? ResolveStampBlueprint(BlueprintBuildingData layout) =>
		BlueprintManager.Instance?.Get(layout.BlueprintId) ?? layout.StampBlueprint;

	internal bool CanEditPlace(IReadOnlyList<BlueprintBuildingData> group, Vector2I anchor)
	{
		var engines = default(EngineStock);
		int cost = 0;
		for (int i = 0; i < group.Count; i++)
		{
			var layout = group[i];
			var cell = anchor + new Vector2I(layout.X, layout.Y);
			var definition = MachineManager.Instance.GetInfo(layout.Kind, layout.Variant);
			var blueprint = ResolveStampBlueprint(layout);
			if (layout.BlueprintId != null && blueprint == null || !CanEditLayout(definition, cell, layout.Rotation, blueprint)) return false;
			if (!FreeBuild && MatchingBuilding(definition, cell) == null)
			{
				engines += PlacementEngines(definition, blueprint);
				cost += Math.Max(0, PlacementCost(definition, cell, out _) + (blueprint?.Compiled.InstallationCost ?? 0));
			}
			if (At(cell) is { } existing && existing.Kind == definition.Kind && !layout.MatchesPlacement(existing, cell)) return false;
			var bounds = new Rect2I(cell, definition.RotatedSize(layout.Rotation));
			for (int j = 0; j < i; j++)
			{
				var other = group[j];
				if (bounds.Intersects(new Rect2I(anchor + new Vector2I(other.X, other.Y),
					MachineManager.Instance.GetRotatedSize(other.Kind, other.Variant, other.Rotation)))) return false;
			}
		}
		return group.Count != 0 && (engines.Total == 0 || UploadedEngines.Covers(engines) && CanAffordPlacement(Money, cost));
	}

	internal bool EditPlace(BlueprintBuildingData layout, Vector2I cell)
	{
		var definition = MachineManager.Instance.Create(layout.Kind, layout.Variant);
		var blueprint = ResolveStampBlueprint(layout);
		if (layout.BlueprintId != null && blueprint == null || !CanEditPlace(definition, cell, layout.Rotation, blueprint)) return false;
		if (MatchingBuilding(definition, cell) is { } existing)
			return OrientBuilding(existing, layout.Rotation, layout.Mirrored, recordEdit: true);
		var edit = new LayoutEdit();
		ApplyPlacement(CreateFromLayout(layout, cell, definition), edit);
		_editHistory.Push(edit);
		SettlePendingPurchases(edit);
		return true;
	}

	private bool OrientBuilding(PlacedBuilding building, int rotation, bool mirrored, bool recordEdit)
	{
		if (building.Rotation == (rotation & 3) && building.Mirrored == mirrored) return true;
		if (recordEdit)
			_editHistory.Push(new LayoutEdit { PreviousOrientation = (building, building.Rotation, building.Mirrored) });
		CancelDeliveriesFor(building);
		FillFootprint(building, null);
		building.SetOrientation(rotation, mirrored);
		FillFootprint(building, building);
		_topologyDirty = true;
		return true;
	}

	internal bool EditPlaceGroup(IReadOnlyList<BlueprintBuildingData> group, Vector2I anchor)
	{
		if (!CanEditPlace(group, anchor)) return false;
		LayoutEdit? edit = null;
		for (int i = 0; i < group.Count; i++)
		{
			var layout = group[i];
			var cell = anchor + new Vector2I(layout.X, layout.Y);
			// After validation, a same-kind occupant is an exact match; a replaceable belt is a different kind.
			if (At(cell)?.Kind == layout.Kind) continue;
			edit ??= new LayoutEdit();
			ApplyPlacement(CreateFromLayout(layout, cell, MachineManager.Instance.Create(layout.Kind, layout.Variant)), edit);
		}
		if (edit == null) return true;
		_editHistory.Push(edit);
		SettlePendingPurchases(edit);
		return true;
	}

	private static PlacedBuilding CreateFromLayout(BlueprintBuildingData layout, Vector2I cell, BuildingDefinition definition)
	{
		var building = new PlacedBuilding(definition, cell, layout.Rotation, layout.Mirrored);
		layout.Configure(building);
		if (layout.BlueprintId != null && ResolveStampBlueprint(layout) is { } blueprint)
			building.SetBlueprint(blueprint, false, building.PrepareBlueprint(blueprint, false));
		return building;
	}

	private void ApplyPlacement(PlacedBuilding building, LayoutEdit? edit)
	{
		int cost = PlacementCost(building.Definition, building.Cell, out var replaced);
		if (!FreeBuild) cost += building.Box?.Definition.InstallationCost ?? 0;
		ConsumeEngines(PlacementEngines(building.Definition, building.Blueprint));
		if (replaced != null)
		{
			int sale = FreeBuild || replaced.PendingPurchase ? 0 : InventorySaleValue(replaced);
			Remove(replaced);
			edit?.Removed.Add(replaced);
			// Trade-in credit stays tied to the new body, including when it is bought later.
			cost += sale;
			if (sale != 0)
			{
				Money += sale;
				Earned += sale;
				FundsGained?.Invoke(replaced, sale);
				if (edit != null) { edit.Proceeds += sale; edit.Sales += sale; }
			}
		}
		bool pending = !FreeBuild && !CanAffordPlacement(Money, cost);
		building.PendingPurchasePrice = pending ? cost : null;
		if (!pending) Money -= cost;
		AddBuilding(building);
		edit?.Added.Add(new(building, cost, building.Box));
	}

	private void AddBuilding(PlacedBuilding building)
	{
		FillFootprint(building, building);
		_buildings.Add(building);
		building.RecipeSelectionChanged += InvalidateRecipeTopology;
		_topologyDirty = true;
	}

	private void InvalidateRecipeTopology() => _topologyDirty = true;

	private bool _settlingPurchases;
	private void SettlePendingPurchases(LayoutEdit? edit = null)
	{
		if (_settlingPurchases) return;
		_settlingPurchases = true;
		try
		{
			for (int i = 0; i < _buildings.Count; i++)
			{
				var building = _buildings[i];
				if (building.PendingPurchasePrice is not int cost || cost > Money) continue;
				building.PendingPurchasePrice = null;
				Money -= cost;
				_topologyDirty = true;
				if (edit != null && !ContainsAddition(edit, building))
					edit.Settled.Add(new(building, cost, JsonSerializer.Serialize(building.Serialize())));
				PurchaseCompleted?.Invoke(building);
			}
		}
		finally { _settlingPurchases = false; }
	}

	private static bool ContainsAddition(LayoutEdit edit, PlacedBuilding building)
	{
		foreach (var added in edit.Added) if (added.Building == building) return true;
		return false;
	}

	internal bool EditRemove(IReadOnlyList<PlacedBuilding> group)
	{
		if (group.Count == 0) return false;
		var edit = new LayoutEdit();
		foreach (var building in group)
		{
			if (At(building.Cell) != building || edit.Removed.Contains(building) || HasPackedCargo(building)) return false;
			edit.Removed.Add(building);
		}
		// Settle machine intakes before a selected upstream belt can claim the same cargo.
		foreach (var building in edit.Removed) SettleBeltIntakesForDemolition(building);
		foreach (var building in edit.Removed)
		{
			int sale = FreeBuild || building.PendingPurchase ? 0 : InventorySaleValue(building);
			int refund = FreeBuild || building.PendingPurchase ? 0 : building.Definition.Price / 2;
			Remove(building);
			edit.Proceeds += sale + refund;
			edit.Sales += sale;
			if (sale + refund > 0) FundsGained?.Invoke(building, sale + refund);
		}
		Money += edit.Proceeds;
		Earned += edit.Sales;
		_editHistory.Push(edit);
		SettlePendingPurchases(edit);
		return true;
	}

	internal bool UndoEdit()
	{
		if (!_editHistory.TryPeek(out var edit)) return false;
		if (edit.PreviousOrientation is { } previous)
		{
			if (At(previous.Building.Cell) != previous.Building ||
				!CanPlace(previous.Building.Definition, previous.Building.Cell, previous.Rotation)) return false;
			OrientBuilding(previous.Building, previous.Rotation, previous.Mirrored, recordEdit: false);
			_editHistory.Pop();
			return true;
		}
		int balance = Money - edit.Proceeds;
		foreach (var added in edit.Added)
		{
			var building = added.Building;
			if (At(building.Cell) != building)
			{
				// A fully consumed supply crate vanishes; its stock is no longer refundable.
				if (building.Definition.SourceItemId != null && building.RemainingStock == 0) continue;
				return false;
			}
			if (HasPackedCargo(building)) return false;
			if (!building.PendingPurchase && !FreeBuild)
			{
				int refund = added.Price - UsedPreloadValue(building);
				if (added.InstalledBox is { } box)
				{
					if (box != building.Box) refund -= box.Definition.InstallationCost;
					else foreach (var device in box.Devices.Values) refund -= UsedPreloadValue(device);
				}
				balance += Math.Max(0, refund);
			}
		}
		// Cargo retained for undo is no longer in the workshop. Restoring it must not exceed the limit.
		int restoredEngines = 0;
		if (!FreeBuild)
			foreach (var removed in edit.Removed) restoredEngines += removed.CountFoldingEngines();
		if (restoredEngines != 0 && !CanStartEngineJob(restoredEngines)) return false;
		foreach (var building in edit.Removed)
		{
			var end = building.Cell + building.Size;
			for (int x = building.Cell.X; x < end.X; x++)
				for (int y = building.Cell.Y; y < end.Y; y++)
					if (_cells[x, y] is { } occupant && !ContainsAddition(edit, occupant)) return false;
		}
		var reversals = new List<(PlacedBuilding Building, int Cost)>();
		foreach (var settlement in edit.Settled)
		{
			var building = settlement.Building;
			if (At(building.Cell) != building || HasLiveDelivery(building) ||
				JsonSerializer.Serialize(building.Serialize()) != settlement.State) continue;
			int cost = settlement.Price;
			balance += cost;
			reversals.Add((building, cost));
		}
		if (balance < 0 || Earned < edit.Sales) return false;
		foreach (var added in edit.Added) if (At(added.Building.Cell) == added.Building) Remove(added.Building);
		foreach (var building in edit.Removed) AddBuilding(building);
		foreach (var (building, cost) in reversals) building.PendingPurchasePrice = cost;
		Money = balance;
		Earned -= edit.Sales;
		_topologyDirty = true;
		_editHistory.Pop();
		SettlePendingPurchases();
		return true;
	}

	private bool HasLiveDelivery(PlacedBuilding building)
	{
		foreach (var (cargo, _) in _processCargo.UnorderedItems)
			if (cargo.Owner == building) return true;
		foreach (var (outlet, delivery) in _inFlight)
			if (BelongsTo(outlet.Sender, building) || BelongsTo(delivery.Inlet.Receiver, building)) return true;
		return false;
	}

	private static int UsedPreloadValue(PlacedBuilding building) => building.Definition.SourceItemId != null
		? Math.Max(0, building.Definition.PlacementPrice - building.Definition.Price - building.StoredItemValue) : 0;
}
