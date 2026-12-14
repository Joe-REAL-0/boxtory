#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

/// <summary>
/// Autoload singleton storing player-created BoxBlueprints in the active game data directory.
/// </summary>
public partial class BlueprintManager : Node
{
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		Converters = { new BuildingKindJsonConverter(), new JsonStringEnumConverter() }
	};

	public static BlueprintManager Instance { get; private set; } = null!;

	private readonly Dictionary<string, BoxBlueprint> _blueprints = new(StringComparer.Ordinal);
	private readonly List<string> _order = new();

	public event Action? BlueprintsChanged;


	public override void _EnterTree()
	{
		Instance = this;
		LoadFromFile();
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
		string? existingId, string name, int boxLevel, FactoryWorld workbenchWorld, out BoxBlueprint? savedBlueprint) =>
		SaveFromWorld(existingId, name, boxLevel, workbenchWorld, out savedBlueprint, GameDataPaths.Blueprints, null);

	public BlueprintCompiler.CompileResult SaveFromWorld(
		string? existingId,
		string name,
		int boxLevel,
		FactoryWorld workbenchWorld,
		out BoxBlueprint? savedBlueprint,
		string? savePath,
		IReadOnlyDictionary<int, string[]>? admissionOverrides = null)
	{
		savedBlueprint = null;
		string trimmed = string.IsNullOrWhiteSpace(name) ? $"Lv.{boxLevel} 蓝图 {_order.Count + 1}" : name.Trim();
		string id = string.IsNullOrEmpty(existingId) ? Guid.NewGuid().ToString("N")[..12] : existingId;

		var result = BlueprintCompiler.Compile(workbenchWorld, boxLevel, Get, id, admissionOverrides);
		if (!result.Ok) return result;

		var snapshot = ExportWorldBuildings(workbenchWorld);
		var bp = new BoxBlueprint
		{
			Id = id,
			Name = trimmed,
			Level = boxLevel,
			Buildings = snapshot,
			AdmissionOverrides = CloneAdmissionOverrides(admissionOverrides),
			Compiled = result.Compiled
		};

		if (!_blueprints.ContainsKey(id)) _order.Add(id);
		_blueprints[id] = bp;

		RecompileDependents(id);

		if (!string.IsNullOrEmpty(savePath)) SaveToFile(savePath);
		BlueprintsChanged?.Invoke();
		savedBlueprint = bp;
		return result;
	}

	public bool Delete(string id) => Delete(id, GameDataPaths.Blueprints);

	public bool Delete(string id, string? savePath)
	{
		if (!_blueprints.Remove(id)) return false;
		_order.Remove(id);
		RecompileDependents(id);
		if (!string.IsNullOrEmpty(savePath)) SaveToFile(savePath);
		BlueprintsChanged?.Invoke();
		return true;
	}

	public static List<BlueprintBuildingData> ExportWorldBuildings(FactoryWorld world)
	{
		var list = new List<BlueprintBuildingData>(world.Buildings.Count);
		foreach (var building in world.Buildings) list.Add(BlueprintBuildingData.Snapshot(building));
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
			data.Configure(placed);
			if (placed.Definition.IsBox && !string.IsNullOrEmpty(data.BlueprintId))
				world.AssignBoxBlueprint(placed, Get(data.BlueprintId));
		}
		return world;
	}

	private void RecompileDependents(string updatedId)
	{
		var affected = new HashSet<string>(StringComparer.Ordinal) { updatedId };
		var changed = new Queue<string>();
		changed.Enqueue(updatedId);
		while (changed.TryDequeue(out var id))
			foreach (var bp in _blueprints.Values)
				if (bp.Buildings.Any(building => building.BlueprintId == id) && affected.Add(bp.Id)) changed.Enqueue(bp.Id);

		RecompileLayouts(affected, updatedId);
		foreach (string id in affected) RefreshWorldBoxes(GameManager.Instance?.ActiveWorld, id);
	}

	private void RecompileLayouts(IEnumerable<string> ids, string? alreadyCompiled = null)
	{
		var visiting = new HashSet<string>(StringComparer.Ordinal);
		var compiled = new HashSet<string>(StringComparer.Ordinal);
		if (alreadyCompiled != null) compiled.Add(alreadyCompiled);
		foreach (var id in ids) if (Get(id) is { } blueprint) Recompile(blueprint);

		void Recompile(BoxBlueprint blueprint)
		{
			if (compiled.Contains(blueprint.Id) || !visiting.Add(blueprint.Id)) return;
			foreach (var placement in blueprint.Buildings)
				if (Get(placement.BlueprintId) is { } child) Recompile(child);
			blueprint.Compiled = blueprint.Level is 1 or 2
				? BlueprintCompiler.Compile(InstantiateBlueprintWorld(blueprint), blueprint.Level, Get, blueprint.Id, blueprint.AdmissionOverrides).Compiled
				: new CompiledBoxData();
			visiting.Remove(blueprint.Id);
			compiled.Add(blueprint.Id);
		}
	}

	private void RefreshWorldBoxes(FactoryWorld? world, string blueprintId)
	{
		if (world == null) return;
		var bp = Get(blueprintId);
		foreach (var b in world.Buildings)
		{
			if (b.Definition.IsBox && b.BlueprintId == blueprintId)
				world.AssignBoxBlueprint(b, bp);
		}
	}

	public string SerializeToJson()
	{
		// Compiled graphs are derived from the layout, not trusted as save input.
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
			if (bp.Level is not (1 or 2) || bp.Buildings.Any(b =>
					!Enum.IsDefined(b.Kind) || (uint)b.Variant >= MachineManager.Instance.DemoVariantCount(b.Kind))) continue;
			if (bp.AdmissionOverrides == null) bp.AdmissionOverrides = new();
			if (_blueprints.TryAdd(bp.Id, bp)) _order.Add(bp.Id);
		}

		RecompileLayouts(_order);
	}

	public void SaveToFile(string? path = null)
	{
		path ??= GameDataPaths.Blueprints;
		try
		{
			var directory = System.IO.Path.GetDirectoryName(ProjectSettings.GlobalizePath(path));
			if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
			using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
			if (file == null)
			{
				GD.PushWarning($"BlueprintManager: failed to open {path}: {FileAccess.GetOpenError()}");
				return;
			}
			file.StoreString(SerializeToJson());
		}
		catch (Exception ex)
		{
			GD.PushWarning($"BlueprintManager: failed to save blueprints to {path}: {ex.Message}");
		}
	}

	public void LoadFromFile(string? path = null)
	{
		path ??= GameDataPaths.Blueprints;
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
	private static Dictionary<int, string[]> CloneAdmissionOverrides(IReadOnlyDictionary<int, string[]>? overrides)
	{
		var copy = new Dictionary<int, string[]>();
		if (overrides != null)
			foreach (var (port, ids) in overrides) copy[port] = ids.ToArray();
		return copy;
	}
}
