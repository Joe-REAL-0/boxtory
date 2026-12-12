#nullable enable
using System;
using Godot;

internal readonly record struct BlueprintBoundary(BuildingPort Boundary, PlacedBuilding Owner, int Port)
{
	internal static BlueprintBoundary? Find(FactoryWorld world, BuildingPort boundary, bool input)
	{
		if (world.At(boundary.Cell) is not { } owner) return null;
		var ports = input ? owner.InputPorts : owner.OutputPorts;
		for (int i = 0; i < ports.Count; i++)
			if (ports[i] == boundary && (input ? owner.IsInputPortActive(i) : owner.IsOutputPortActive(i)))
				return new(boundary, owner, i);
		return null;
	}
}

// Exterior belts use the same reservations, travel time and downstream demand as the interior.
// Only the boundary creates and discards items. These belts are never part of the editable layout.
internal sealed class BlueprintPreview
{
	private readonly BuildingPort[] _ports;
	private readonly PlacedBuilding?[] _feeders;
	private readonly PlacedBuilding?[] _drains;
	private readonly ItemDefinition?[] _items;
	private readonly Func<int, string, bool>? _accepts;
	internal ReadOnlySpan<PlacedBuilding?> FeederBelts => _feeders;
	internal ReadOnlySpan<PlacedBuilding?> DrainBelts => _drains;
	internal FactoryWorld World { get; }
	internal bool Playing { get; private set; }

	internal BlueprintPreview(FactoryWorld world, int level, Func<int, string, bool>? accepts = null)
	{
		World = world;
		_ports = BoxGeometry.InteriorPorts(level);
		_feeders = new PlacedBuilding?[_ports.Length];
		_drains = new PlacedBuilding?[_ports.Length];
		_items = new ItemDefinition?[_ports.Length];
		_accepts = accepts;
		world.AttachPreview(this);
	}

	internal bool IsPlaying(int portIndex) => (uint)portIndex < _items.Length && _items[portIndex] != null;

	internal bool TrySetInput(int portIndex, string itemId)
	{
		if ((uint)portIndex >= _ports.Length || BlueprintBoundary.Find(World, _ports[portIndex], input: true) == null ||
			!ItemManager.Instance.TryGetInfo(itemId, out var item)) return false;
		_items[portIndex] = item;
		Playing = true;
		return true;
	}

	internal bool AdvanceTicks(int ticks) => World.AdvanceTicks(ticks);

	internal void Stop()
	{
		Array.Clear(_items);
		Playing = false;
		World.ClearPreviewItems();
		foreach (var belt in _feeders) belt?.ClearItems();
		foreach (var belt in _drains) belt?.ClearItems();
	}

	internal void RefreshConnections()
	{
		World.InvalidatePreviewConnections();
		if (!Playing) return;
		for (int i = 0; i < _items.Length; i++)
			if (_items[i] != null && BlueprintBoundary.Find(World, _ports[i], input: true) == null) _items[i] = null;
		if (Array.TrueForAll(_items, item => item == null)) Stop();
	}

	internal void ConnectBelts()
	{
		for (int i = 0; i < _ports.Length; i++)
		{
			var port = _ports[i];
			if (BlueprintBoundary.Find(World, port, input: true) is { } inlet)
			{
				var feeder = _feeders[i] ??= OutsideBelt(port, -port.Facing);
				World.ConnectPreviewBelt(feeder, inlet, input: true, overrideAdmission: _accepts != null);
			}
			if (BlueprintBoundary.Find(World, port, input: false) is { } outlet)
			{
				var drain = _drains[i] ??= OutsideBelt(port, port.Facing);
				World.ConnectPreviewBelt(drain, outlet, input: false, overrideAdmission: false);
			}
		}
	}

	private static PlacedBuilding OutsideBelt(BuildingPort port, Vector2I facing)
	{
		int rotation = facing == Vector2I.Right ? 0 : facing == Vector2I.Down ? 1 : facing == Vector2I.Left ? 2 : 3;
		return new(BuildingCatalog.Get(BuildingKind.Belt), port.Opposite.Cell, rotation, mirrored: false);
	}

	internal void PrepareBelts()
	{
		for (int i = 0; i < _ports.Length; i++)
		{
			if (_feeders[i] is { } feeder)
			{
				var item = _items[i];
				if (item != null && _accepts?.Invoke(i, item.Id) == false) item = null;
				feeder.SetPreviewSupply(item);
			}
			_drains[i]?.DiscardPreviewArrival();
		}
	}

	internal bool TryGetIncoming(int portIndex, out ItemDefinition item, out Vector2 cellPosition)
	{
		if ((uint)portIndex < _ports.Length && _feeders[portIndex] is { } feeder &&
			World.TryGetDelivery(feeder, 0, out item, out var offset))
		{
			cellPosition = (Vector2)feeder.Cell + Vector2.One * 0.5f + offset;
			return true;
		}
		item = null!;
		cellPosition = Vector2.Zero;
		return false;
	}
}
