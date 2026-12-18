#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

public sealed partial class FactoryWorld
{
	private sealed record Addition(PlacedBuilding Building, Credits Price, BoxRuntime? InstalledBox);
	private sealed record Settlement(PlacedBuilding Building, Credits Price, InstallationParts FromBag, EngineStock FromLegacy, InstallationParts Delivered, string State);
	private sealed class LayoutEdit
	{
		internal readonly List<Addition> Added = new();
		internal readonly List<PlacedBuilding> Removed = new();
		internal readonly List<Settlement> Settled = new();
		internal (PlacedBuilding Building, int Rotation, bool Mirrored)? PreviousOrientation;
		internal Credits Proceeds, Sales;
	}
	private readonly Stack<LayoutEdit> _editHistory = new();
	internal bool ConstructionSoundsSuppressed { get; private set; }

	internal bool CanEditPlace(BuildingDefinition definition, Vector2I cell, int rotation, BoxBlueprint? blueprint) =>
		CanPlace(definition, cell, rotation) &&
		(blueprint == null || blueprint.CanInstall && blueprint.Level == definition.BoxLevel &&
		 (FreeBuild || !ResearchManager.Instance.IsBlueprintLocked(blueprint)) &&
		 (MatchingBuilding(definition, cell) is not { } existing || existing.BlueprintId == blueprint.Id));


	private static BoxBlueprint? ResolveStampBlueprint(BlueprintBuildingData layout) =>
		BlueprintManager.Instance?.Get(layout.BlueprintId) ?? layout.StampBlueprint;

	internal bool CanEditPlace(IReadOnlyList<BlueprintBuildingData> group, Vector2I anchor)
	{
		for (int i = 0; i < group.Count; i++)
		{
			var layout = group[i];
			var cell = anchor + new Vector2I(layout.X, layout.Y);
			var definition = MachineManager.Instance.GetInfo(layout.Kind, layout.Variant);
			var blueprint = ResolveStampBlueprint(layout);
			if (layout.BlueprintId != null && blueprint == null || !CanEditPlace(definition, cell, layout.Rotation, blueprint)) return false;
			if (At(cell) is { } existing && existing.Kind == definition.Kind && !layout.MatchesPlacement(existing, cell)) return false;
			var bounds = new Rect2I(cell, definition.RotatedSize(layout.Rotation));
			for (int j = 0; j < i; j++)
			{
				var other = group[j];
				if (bounds.Intersects(new Rect2I(anchor + new Vector2I(other.X, other.Y),
					MachineManager.Instance.GetRotatedSize(other.Kind, other.Variant, other.Rotation)))) return false;
			}
		}
		return group.Count != 0;
	}

	internal bool EditPlace(BlueprintBuildingData layout, Vector2I cell)
	{
		var definition = MachineManager.Instance.Create(layout.Kind, layout.Variant);
		var blueprint = ResolveStampBlueprint(layout);
		if (layout.BlueprintId != null && blueprint == null || !CanEditPlace(definition, cell, layout.Rotation, blueprint))
		{
			SoundTriggers.Pulse(SoundCue.Rejected, cell);
			return false;
		}
		if (MatchingBuilding(definition, cell) is { } existing)
		{
			bool mirror = existing.Mirrored != layout.Mirrored;
			bool rotate = existing.Rotation != (layout.Rotation & 3);
			OrientBuilding(existing, layout.Rotation, layout.Mirrored, recordEdit: true);
			if (mirror || rotate) SoundTriggers.Pulse(mirror ? SoundCue.Mirror : SoundCue.Rotate, cell);
			return true;
		}
		var edit = new LayoutEdit();
		var building = CreateFromLayout(layout, cell, definition);
		ApplyPlacement(building, edit);
		_editHistory.Push(edit);
		SoundTriggers.Pulse(PlacementCue(building), cell);
		SettlePendingPurchases(edit);
		return true;
	}

	internal SoundCue PlacementCue(PlacedBuilding building) => building.PendingPurchase ? SoundCue.GhostPlace :
		!FreeBuild && building.Box != null ? SoundCue.BoxDeploy :
		building.Definition.IsTransport ? SoundCue.BeltPlace : SoundCue.MachinePlace;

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
		SettlePendingPurchases(edit, silent: true);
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
		var replaced = ReplaceableBelt(building.Definition, building.Cell);
		Credits cost = FreeBuild ? 0 : PlacementCost(building.Definition, replaced) + (building.Box?.Definition.InstallationCost ?? 0);
		if (replaced != null)
		{
			Credits sale = FreeBuild || replaced.PendingPurchase ? 0 : InventorySaleValue(replaced);
			Remove(replaced);
			edit?.Removed.Add(replaced);
			// Trade-in credit stays tied to the new body, including when it is bought later.
			cost += sale;
			if (sale != 0)
			{
				SetMoney(Money + sale, saleIncome: true);
				Earned += sale;
				FundsGained?.Invoke(replaced, sale);
				if (edit != null) { edit.Proceeds += sale; edit.Sales += sale; }
			}
		}
		var parts = building.ConstructionParts;
		bool pending = !FreeBuild && (!CanAffordPlacement(Money, cost) || !TryPayParts(parts, out _));
		building.PendingPurchasePrice = pending ? cost : null;
		if (pending && building.Box is { } plannedBox) plannedBox.PreserveInstalledDefinition = true;
		if (!pending) Money -= cost;
		AddBuilding(building);
		edit?.Added.Add(new(building, cost, building.Box));
		if (!FreeBuild && !pending && !parts.IsEmpty) Inventory.BagChanged();
	}

	private void AddBuilding(PlacedBuilding building)
	{
		FillFootprint(building, building);
		_buildings.Add(building);
		if (building.PendingPurchase) _pendingPurchaseCount++;
		building.RecipeSelectionChanged += InvalidateRecipeTopology;
		_topologyDirty = true;
	}

	private void InvalidateRecipeTopology() => _topologyDirty = true;

	private int _pendingPurchaseCount;
	private bool _settlingPurchases;
	private bool SettlePendingPurchases(LayoutEdit? edit = null, bool silent = false, bool allowStationDelivery = false)
	{
		if (_pendingPurchaseCount == 0 || _settlingPurchases) return false;
		bool changed = false;
		_settlingPurchases = true;
		ConstructionSoundsSuppressed = silent;
		try
		{
			for (int i = 0; i < _buildings.Count; i++)
			{
				var building = _buildings[i];
				if (building.PendingPurchasePrice is not Credits cost || building.BlueprintLocked || !CanAffordPlacement(Money, cost)) continue;
				var demand = building.PendingPartsDemand;
				if (!TryPayParts(demand, out var legacy))
				{
					// Before the backpack unlocks, the commissioning part can come from the line
					// facing the station. Take it only when this purchase can settle in full.
					if (!allowStationDelivery || building.Kind != BuildingKind.ResearchLab || !TryDeliverStationPart(building)) continue;
					demand = default;
				}
				var delivered = building.DeliveredParts;
				building.DeliveredParts = default;
				_pendingPurchaseCount--;
				building.PendingPurchasePrice = null;
				Money -= cost;
				_topologyDirty = changed = true;
				if (edit != null && !ContainsAddition(edit, building))
					edit.Settled.Add(new(building, cost, demand - new InstallationParts(legacy, 0), legacy, delivered, JsonSerializer.Serialize(building.Serialize())));
				if (!demand.IsEmpty) Inventory.BagChanged();
				PurchaseCompleted?.Invoke(building);
			}
		}
		finally { _settlingPurchases = ConstructionSoundsSuppressed = false; }
		return changed;
	}

	private bool TryDeliverStationPart(PlacedBuilding station)
	{
		for (int inlet = 0; inlet < station.InputPorts.Count; inlet++)
		{
			var facing = station.InputPorts[inlet].Opposite;
			if (At(facing.Cell) is not { PendingPurchase: false } neighbor) continue;
			for (int port = 0; port < neighbor.OutputPorts.Count; port++)
			{
				if (neighbor.OutputPorts[port] != facing || !TryResolvePort(neighbor, port, input: false, out var sender, out int outlet, out var resources) ||
					_inFlight.ContainsKey(new Outlet(sender, outlet)) || sender.GetDispatchItem(outlet, station, inlet, resources, CurrentTick) is not { } item) continue;
				sender.BeginDelivery(outlet, item, CurrentTick, inFlight: false);
				sender.CompleteOutputDelivery(outlet, item);
				FeedMachine(station, item, 1);
				return true;
			}
		}
		return false;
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
		InstallationParts deposits = default;
		foreach (var building in group)
		{
			if (At(building.Cell) != building || edit.Removed.Contains(building) || HasPackedCargo(building)) return false;
			edit.Removed.Add(building);
			deposits += building.DeliveredParts;
		}
		if (!Inventory.TryChangeBagParts(deposits)) return false;
		// Settle machine intakes before a selected upstream belt can claim the same cargo.
		foreach (var building in edit.Removed) SettleBeltIntakesForDemolition(building);
		foreach (var building in edit.Removed)
		{
			Credits sale = FreeBuild || building.PendingPurchase ? 0 : InventorySaleValue(building);
			int refund = FreeBuild ? 0 : building.BodyRefund;
			Remove(building);
			edit.Proceeds += sale + refund;
			edit.Sales += sale;
			if (sale + refund > 0) FundsGained?.Invoke(building, sale + refund);
		}
		SetMoney(Money + edit.Proceeds, saleIncome: edit.Sales > 0);
		Earned += edit.Sales;
		_editHistory.Push(edit);
		if (edit.Proceeds > 0) SoundTriggers.Pulse(SoundCue.Income, group[0].Cell);
		if (deposits != default) Inventory.BagChanged();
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
		Credits balance = Money - edit.Proceeds;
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
				Credits refund = added.Price - UsedPreloadValue(building);
				if (added.InstalledBox is { } box)
				{
					if (box != building.Box) refund -= box.Definition.InstallationCost;
					else foreach (var device in box.Devices.Values) refund -= UsedPreloadValue(device);
				}
				if (refund > 0) balance += refund;
			}
		}
		foreach (var building in edit.Removed)
		{
			if (!OwnsFootprint(building.Cell, building.Size)) return false;
			var end = building.Cell + building.Size;
			for (int x = building.Cell.X; x < end.X; x++)
				for (int y = building.Cell.Y; y < end.Y; y++)
					if (_cells[x, y] is { } occupant && !ContainsAddition(edit, occupant)) return false;
		}
		var reversals = new List<Settlement>();
		foreach (var settlement in edit.Settled)
		{
			var building = settlement.Building;
			if (At(building.Cell) != building || HasLiveDelivery(building) ||
				JsonSerializer.Serialize(building.Serialize()) != settlement.State) continue;
			balance += settlement.Price;
			reversals.Add(settlement);
		}
		if (balance < 0 || Earned < edit.Sales) return false;
		// Reverse deposits and indirect purchases in one backpack transfer: refunds can
		// fund restored deposits even when there is no empty slot between the two.
		InstallationParts bagChange = default;
		EngineStock legacyRefund = default;
		int usageChange = 0;
		foreach (var added in edit.Added)
			if (At(added.Building.Cell) == added.Building)
			{
				bagChange += added.Building.DeliveredParts;
				usageChange -= added.Building.CountFoldingEngines() - added.Building.DeliveredParts.Engines.Total;
			}
		foreach (var settlement in reversals)
		{
			bagChange += settlement.FromBag;
			legacyRefund += settlement.FromLegacy;
			usageChange += settlement.FromBag.Engines.Total + settlement.FromLegacy.Total + settlement.Delivered.Engines.Total;
		}
		foreach (var removed in edit.Removed)
		{
			bagChange -= removed.DeliveredParts;
			usageChange += removed.CountFoldingEngines() - removed.DeliveredParts.Engines.Total;
		}
		if (!CanStartEngineJob(usageChange) || !Inventory.TryChangeBagParts(bagChange)) return false;
		UploadedEngines += legacyRefund;
		foreach (var added in edit.Added) if (At(added.Building.Cell) == added.Building) Remove(added.Building);
		foreach (var building in edit.Removed) AddBuilding(building);
		foreach (var settlement in reversals)
		{
			settlement.Building.PendingPurchasePrice = settlement.Price;
			settlement.Building.DeliveredParts = settlement.Delivered;
			_pendingPurchaseCount++;
		}
		Money = balance;
		Earned -= edit.Sales;
		_topologyDirty = true;
		_editHistory.Pop();
		if (!bagChange.IsEmpty || legacyRefund != default) Inventory.BagChanged();
		SettlePendingPurchases(silent: true);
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

	private static Credits UsedPreloadValue(PlacedBuilding building)
	{
		if (building.Definition.SourceItemId == null) return 0;
		var used = building.Definition.PlacementPrice - building.Definition.Price - building.StoredItemValue;
		return used > 0 ? used : 0;
	}
}
