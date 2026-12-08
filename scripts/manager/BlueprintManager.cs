#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

/// <summary>
/// Autoload singleton storing player-created BoxBlueprints (persisted to user://box_blueprints.json)
/// and holding the persistent main factory FactoryWorld across scene switches.
/// </summary>
public partial class BlueprintManager : Node
{
	public const string DefaultSavePath = "user://box_blueprints.json";

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		Converters = { new JsonStringEnumConverter() }
	};

	public static BlueprintManager Instance { get; private set; } = null!;

	private readonly Dictionary<string, BoxBlueprint> _blueprints = new(StringComparer.Ordinal);
	private readonly List<string> _order = new();
	private FactoryWorld? _mainWorld;

	public event Action? BlueprintsChanged;

	public FactoryWorld MainWorld => _mainWorld ??= new FactoryWorld();

	public override void _EnterTree()
	{
		Instance = this;
		LoadFromFile(DefaultSavePath);
	}

	public override void _ExitTree()
	{
		if (Instance == this) Instance = null!;
	}

	public IReadOnlyList<BoxBlueprint> GetAll()
	{
		var list = new List<BoxBlueprint>(_order.Count);
		foreach (var id in _order)
			if (_blueprints.TryGetValue(id, out var bp))
				list.Add(bp);
		return list;
	}

	public IReadOnlyList<BoxBlueprint> GetByLevel(int level)
	{
		var list = new List<BoxBlueprint>();
		foreach (var id in _order)
			if (_blueprints.TryGetValue(id, out var bp) && bp.Level == level)
				list.Add(bp);
		return list;
	}

	public BoxBlueprint? Get(string? id) =>
		!string.IsNullOrEmpty(id) && _blueprints.TryGetValue(id, out var bp) ? bp : null;

	public BlueprintCompiler.CompileResult SaveFromWorld(
		string? existingId,
		string name,
		int boxLevel,
		FactoryWorld workbenchWorld,
		out BoxBlueprint? savedBlueprint,
		string? savePath = DefaultSavePath)
	{
		savedBlueprint = null;
		string trimmed = string.IsNullOrWhiteSpace(name) ? $"Lv.{boxLevel} 蓝图 {_order.Count + 1}" : name.Trim();
		string id = string.IsNullOrEmpty(existingId) ? Guid.NewGuid().ToString("N")[..12] : existingId;

		var result = BlueprintCompiler.Compile(workbenchWorld, boxLevel, Get, id);
		if (!result.Ok) return result;

		var snapshot = ExportWorldBuildings(workbenchWorld);
		var bp = new BoxBlueprint
		{
			Id = id,
			Name = trimmed,
			Level = boxLevel,
			Buildings = snapshot,
			Compiled = result.Compiled
		};

		if (!_blueprints.ContainsKey(id)) _order.Add(id);
		_blueprints[id] = bp;

		// Recompile any higher-level blueprints that reference this blueprint, and refresh main world boxes.
		RecompileDependents(id);
		RefreshWorldBoxes(_mainWorld, id);

		if (!string.IsNullOrEmpty(savePath)) SaveToFile(savePath);
		BlueprintsChanged?.Invoke();
		savedBlueprint = bp;
		return result;
	}

	public bool Delete(string id, string? savePath = DefaultSavePath)
	{
		if (!_blueprints.Remove(id)) return false;
		_order.Remove(id);
		if (_mainWorld != null)
		{
			foreach (var b in _mainWorld.Buildings)
				if (b.Definition.IsBox && b.BlueprintId == id)
					b.AssignBlueprint(null);
		}
		if (!string.IsNullOrEmpty(savePath)) SaveToFile(savePath);
		BlueprintsChanged?.Invoke();
		return true;
	}

	public static List<BlueprintBuildingData> ExportWorldBuildings(FactoryWorld world)
	{
		var list = new List<BlueprintBuildingData>(world.Buildings.Count);
		foreach (var b in world.Buildings)
		{
			string?[]? filters = null;
			if (b.Kind == BuildingKind.Warehouse)
			{
				filters = new string?[4];
				for (int i = 0; i < 4; i++) filters[i] = b.GetOutputFilter(i);
			}
			list.Add(new BlueprintBuildingData
			{
				Kind = b.Kind,
				X = b.Cell.X,
				Y = b.Cell.Y,
				Rotation = b.Rotation,
				Variant = b.Definition.Variant,
				Mirrored = b.Mirrored,
				PurchaseItemId = b.PurchaseItemId,
				WarehouseFilters = filters,
				PriorityOutputPort = b.Kind == BuildingKind.Splitter ? b.PriorityOutputPort : null,
				BlueprintId = b.BlueprintId
			});
		}
		return list;
	}

	public FactoryWorld InstantiateBlueprintWorld(BoxBlueprint blueprint)
	{
		int size = BoxGeometry.InteriorSize(blueprint.Level);
		var world = new FactoryWorld(size, size, freeBuild: true);
		foreach (var data in blueprint.Buildings)
		{
			if (!world.TryPlace(data.Kind, new Vector2I(data.X, data.Y), data.Rotation, data.Variant, data.Mirrored))
				continue;
			var placed = world.At(new Vector2I(data.X, data.Y));
			if (placed == null) continue;
			placed.PurchaseItemId = data.PurchaseItemId;
			if (placed.Kind == BuildingKind.Warehouse && data.WarehouseFilters != null)
			{
				for (int i = 0; i < Math.Min(4, data.WarehouseFilters.Length); i++)
					placed.SetOutputFilter(i, data.WarehouseFilters[i]);
			}
			if (placed.Kind == BuildingKind.Splitter && data.PriorityOutputPort is int prio)
				placed.PriorityOutputPort = prio;
			if (placed.Definition.IsBox && !string.IsNullOrEmpty(data.BlueprintId))
				placed.AssignBlueprint(Get(data.BlueprintId));
		}
		return world;
	}

	private void RecompileDependents(string updatedId)
	{
		var visited = new HashSet<string>(StringComparer.Ordinal) { updatedId };
		var queue = new Queue<string>();
		queue.Enqueue(updatedId);

		while (queue.TryDequeue(out var changedId))
		{
			foreach (var bp in _blueprints.Values)
			{
				if (visited.Contains(bp.Id)) continue;
				bool uses = bp.Buildings.Any(b => b.BlueprintId == changedId);
				if (!uses) continue;
				var w = InstantiateBlueprintWorld(bp);
				var res = BlueprintCompiler.Compile(w, bp.Level, Get, bp.Id);
				bp.Compiled = res.Compiled;
				visited.Add(bp.Id);
				queue.Enqueue(bp.Id);
				RefreshWorldBoxes(_mainWorld, bp.Id);
			}
		}
	}

	private void RefreshWorldBoxes(FactoryWorld? world, string blueprintId)
	{
		if (world == null) return;
		var bp = Get(blueprintId);
		foreach (var b in world.Buildings)
		{
			if (b.Definition.IsBox && b.BlueprintId == blueprintId)
				b.AssignBlueprint(bp);
		}
	}

	public string SerializeToJson()
	{
		var list = GetAll().ToList();
		return JsonSerializer.Serialize(list, JsonOptions);
	}

	public void DeserializeFromJson(string json)
	{
		_blueprints.Clear();
		_order.Clear();
		if (string.IsNullOrWhiteSpace(json)) return;
		var list = JsonSerializer.Deserialize<List<BoxBlueprint>>(json, JsonOptions);
		if (list == null) return;
		foreach (var bp in list)
		{
			if (string.IsNullOrEmpty(bp.Id)) continue;
			_blueprints[bp.Id] = bp;
			_order.Add(bp.Id);
		}
	}

	public void SaveToFile(string path = DefaultSavePath)
	{
		try
		{
			using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
			if (file == null) return;
			file.StoreString(SerializeToJson());
		}
		catch (Exception ex)
		{
			GD.PushWarning($"BlueprintManager: failed to save blueprints to {path}: {ex.Message}");
		}
	}

	public void LoadFromFile(string path = DefaultSavePath)
	{
		try
		{
			if (!FileAccess.FileExists(path)) return;
			using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
			if (file == null) return;
			DeserializeFromJson(file.GetAsText());
		}
		catch (Exception ex)
		{
			GD.PushWarning($"BlueprintManager: failed to load blueprints from {path}: {ex.Message}");
		}
	}
}
