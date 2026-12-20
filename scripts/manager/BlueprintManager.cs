#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

internal sealed record BlueprintFolder(string Id, string Name, string? ParentId);
internal sealed record BlueprintDeletion(string[] BlueprintIds, string[] FolderIds);

/// <summary>
/// Autoload singleton storing player-created BoxBlueprints in the active game data directory.
/// </summary>
public partial class BlueprintManager : Node
{
	private const int WildcardStudyLibraryVersion = 1;
	private const int CargoDriveLibraryVersion = 2;
	private const int TargetedUploadLibraryVersion = 3;
	private const int BuiltInBlueprintsLibraryVersion = 4;
	internal const string BuiltInTripleFurnaceId = "builtin_triple_furnace";
	private const string BuiltInTripleFurnaceName = "ui.builtin_triple_furnace_blueprint";
	private sealed record LibraryData(IReadOnlyList<BoxBlueprint> Blueprints, IReadOnlyCollection<BlueprintFolder> Folders, int Version);

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		Converters = { new BuildingKindJsonConverter(), new JsonStringEnumConverter() }
	};

	public static BlueprintManager Instance { get; private set; } = null!;

	private readonly Dictionary<string, BoxBlueprint> _blueprints = new(StringComparer.Ordinal);
	private readonly List<string> _order = new();
	private readonly Dictionary<string, BlueprintFolder> _folders = new(StringComparer.Ordinal);
	internal IReadOnlyCollection<BlueprintFolder> Folders => _folders.Values;
	internal BlueprintFolder? GetFolder(string? id) => id != null && _folders.TryGetValue(id, out var folder) ? folder : null;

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
		IReadOnlyDictionary<int, string[]>? admissionOverrides = null,
		BlueprintMosaic? mosaic = null,
		string? folderId = null)
	{
		savedBlueprint = null;
		string trimmed = string.IsNullOrWhiteSpace(name) ? L10n.Format("ui.lv_blueprint", boxLevel, _order.Count + 1) : name.Trim();
		string id = string.IsNullOrEmpty(existingId) ? Guid.NewGuid().ToString("N")[..12] : existingId;
		var previous = Get(existingId);

		var result = BlueprintCompiler.Compile(workbenchWorld, boxLevel, Get, id, admissionOverrides);
		if (!result.Ok) return result;

		var snapshot = ExportWorldBuildings(workbenchWorld);
		var bp = new BoxBlueprint
		{
			Id = id,
			Name = trimmed,
			FolderId = previous == null ? FindFolderId(folderId) : previous.FolderId,
			Mosaic = mosaic ?? previous?.Mosaic ?? default,
			IsFavorite = previous?.IsFavorite ?? false,
			Level = boxLevel,
			Buildings = snapshot,
			AdmissionOverrides = CloneAdmissionOverrides(admissionOverrides),
			Compiled = result.Compiled
		};

		if (!_blueprints.ContainsKey(id)) _order.Add(id);
		_blueprints[id] = bp;

		var affected = FindDependents([id]);
		// Publish child edits only if enclosing layouts still meet their depth limits and the save succeeds.
		var originals = affected.Count > 1 ? new List<(BoxBlueprint Blueprint, CompiledBoxData Compiled, CompiledBoxData? Legacy)>() : null;
		RecompileLayouts(affected, alreadyCompiled: id, originals: originals);
		string? failure = null;
		if (originals != null)
			foreach (var (parent, old, _) in originals)
			{
				int limit = BoxGeometry.MaxNestingDepth(parent.Level), depth = parent.Compiled.NestingDepth;
				if (depth <= limit || depth <= old.NestingDepth) continue;
				failure = L10n.Format("game.dependent_nesting_depth_exceeded", parent.DisplayName, depth, limit);
				break;
			}
		if (failure == null && !string.IsNullOrEmpty(savePath) && !TrySaveToFile(savePath))
			failure = L10n.Text("ui.save_failed_check_disk_space_and_write_permissions");
		if (failure != null)
		{
			if (originals != null)
				foreach (var (parent, compiled, legacy) in originals) (parent.Compiled, parent.LegacyUploaderDefinition) = (compiled, legacy);
			if (previous != null) _blueprints[id] = previous;
			else { _blueprints.Remove(id); _order.Remove(id); }
			return result with { Ok = false, Message = failure };
		}
		RefreshWorldBoxes(GameManager.Instance.ActiveWorld, affected);
		BlueprintsChanged?.Invoke();
		savedBlueprint = bp;
		return result;
	}

	internal BlueprintFolder CreateFolder(string name, string? parentId)
	{
		var folder = new BlueprintFolder(Guid.NewGuid().ToString("N"), name.Trim(), FindFolderId(parentId));
		_folders.Add(folder.Id, folder);
		SaveToFile();
		BlueprintsChanged?.Invoke();
		return folder;
	}

	internal BlueprintDeletion PlanFolderDeletion(string id)
	{
		var children = _folders.Values.ToLookup(folder => folder.ParentId);
		var folders = new List<string> { id };
		var seen = new HashSet<string>(StringComparer.Ordinal) { id };
		for (int i = 0; i < folders.Count; i++)
			foreach (var child in children[folders[i]])
				if (seen.Add(child.Id)) folders.Add(child.Id);
		var blueprints = new List<string>();
		foreach (var blueprint in _blueprints.Values)
			if (blueprint.FolderId is { } folderId && seen.Contains(folderId)) blueprints.Add(blueprint.Id);
		return new BlueprintDeletion(blueprints.ToArray(), folders.ToArray());
	}

	internal bool MoveBlueprints(IEnumerable<string> ids, string? folderId)
	{
		if (folderId != null && !_folders.ContainsKey(folderId)) return false;
		bool moved = false;
		foreach (string id in ids)
		{
			if (Get(id) is not { } blueprint || blueprint.FolderId == folderId) continue;
			blueprint.FolderId = folderId;
			moved = true;
		}
		if (!moved) return false;
		SaveToFile();
		BlueprintsChanged?.Invoke();
		return true;
	}

	internal List<string> CopyBlueprints(IReadOnlySet<string> ids, string? folderId)
	{
		var copies = new List<string>(ids.Count);
		if (folderId != null && !_folders.ContainsKey(folderId)) return copies;
		int originalCount = _order.Count;
		for (int i = 0; i < originalCount; i++)
		{
			string id = _order[i];
			if (!ids.Contains(id)) continue;
			var source = _blueprints[id];
			var buildings = new List<BlueprintBuildingData>(source.Buildings.Count);
			foreach (var building in source.Buildings) buildings.Add(building.Copy());
			var copy = new BoxBlueprint
			{
				Id = Guid.NewGuid().ToString("N")[..12],
				Name = L10n.Format("ui.copy", source.DisplayName),
				FolderId = folderId,
				Level = source.Level,
				Mosaic = source.Mosaic,
				Buildings = buildings,
				AdmissionOverrides = CloneAdmissionOverrides(source.AdmissionOverrides),
				Compiled = source.Compiled // Published compiled definitions are replaced, never edited.
			};
			_blueprints.Add(copy.Id, copy);
			_order.Add(copy.Id);
			copies.Add(copy.Id);
		}
		if (copies.Count != 0)
		{
			SaveToFile();
			BlueprintsChanged?.Invoke();
		}
		return copies;
	}

	internal bool RenameBlueprint(string id, string name)
	{
		name = name.Trim();
		if (name.Length == 0 || Get(id) is not { } blueprint || blueprint.DisplayName == name) return false;
		blueprint.Name = name;
		SaveToFile();
		BlueprintsChanged?.Invoke();
		return true;
	}

	private string? FindFolderId(string? id) => id != null && _folders.ContainsKey(id) ? id : null;

	internal void SetFavorite(BoxBlueprint blueprint, bool favorite)
	{
		if (Get(blueprint.Id) != blueprint || blueprint.IsFavorite == favorite) return;
		blueprint.IsFavorite = favorite;
		SaveToFile();
		BlueprintsChanged?.Invoke();
	}

	public bool Delete(string id) => Delete(id, GameDataPaths.Blueprints);

	public bool Delete(string id, string? savePath) => DeleteEntries(new BlueprintDeletion([id], []), savePath);

	internal bool DeleteEntries(BlueprintDeletion deletion) => DeleteEntries(deletion, GameDataPaths.Blueprints);

	private bool DeleteEntries(BlueprintDeletion deletion, string? savePath)
	{
		bool removedFolder = false;
		foreach (string id in deletion.FolderIds) removedFolder |= _folders.Remove(id);
		var removed = new List<string>(deletion.BlueprintIds.Length);
		foreach (string id in deletion.BlueprintIds)
			if (_blueprints.Remove(id)) removed.Add(id);
		if (!removedFolder && removed.Count == 0) return false;
		if (removed.Count != 0)
		{
			_order.RemoveAll(id => !_blueprints.ContainsKey(id));
			var affected = FindDependents(removed);
			RecompileLayouts(affected);
			RefreshWorldBoxes(GameManager.Instance.ActiveWorld, affected);
		}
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

	private HashSet<string> FindDependents(IEnumerable<string> changedIds)
	{
		var affected = new HashSet<string>(changedIds, StringComparer.Ordinal);
		var changed = new Queue<string>(affected);
		while (changed.TryDequeue(out var id))
			foreach (var bp in _blueprints.Values)
				if (bp.Buildings.Any(building => building.BlueprintId == id) && affected.Add(bp.Id)) changed.Enqueue(bp.Id);

		return affected;
	}

	// Shared libraries load before a slot's unlocks. Rebuild migrated graphs against those saved
	// prototypes before restoring installed devices, including nested layouts with a locked recipe at startup.
	internal void RefreshMigratedLayouts()
	{
		if (_blueprints.Values.Any(HasMigratedLayout))
			RecompileLayouts(_order.Where(id => HasMigratedLayout(_blueprints[id])), loadingLibrary: true);

		static bool HasMigratedLayout(BoxBlueprint bp) => bp.LegacyUploaderDefinition != null || bp.Compiled.PreBackpackUploadRevision != null ||
			bp.Compiled.PreWildcardStudyRevision != null || bp.Compiled.PreCargoDriveRevision != null || bp.Compiled.PreTargetedUploadRevision != null ||
			bp.Compiled.PreAutoSaleRevision != null;
	}

	private void RecompileLayouts(IEnumerable<string> ids, string? alreadyCompiled = null, bool loadingLibrary = false,
		bool preWildcardStudy = false, bool preCargoDrive = false, bool preTargetedUpload = false,
		List<(BoxBlueprint, CompiledBoxData, CompiledBoxData?)>? originals = null)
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
			var previous = blueprint.Compiled;
			originals?.Add((blueprint, previous, blueprint.LegacyUploaderDefinition));
			bool legacyFilters = false;
			if (loadingLibrary)
			{
				foreach (var layout in blueprint.Buildings)
				{
					if (layout.HasLegacySaleFilter) layout.InputSlotFilters![0] = null;
					legacyFilters |= ResearchSaveMigration.UpgradeLayoutFilters(layout);
				}
				// A nested layout's compiled state is flattened, so its own placements need not mention the upgraded device.
				foreach (var device in previous.Devices)
				{
					// Keep the original engine-slot graph intact for revision validation, including nested uploaders.
					if (device.Layout.HasLegacyUploaderSlots) legacyFilters = true;
					else legacyFilters |= ResearchSaveMigration.UpgradeLayoutFilters(device.Layout);
				}
				if (preCargoDrive)
					foreach (var layout in blueprint.Buildings) ResearchSaveMigration.UpgradeIrisLayout(layout);
			}
			blueprint.Compiled = blueprint.Level is 1 or 2
				? BlueprintCompiler.Compile(InstantiateBlueprintWorld(blueprint), blueprint.Level, Get, blueprint.Id, blueprint.AdmissionOverrides).Compiled
				: new CompiledBoxData();
			// Only a library reload may carry the old revision forward. Player edits (including edits to a child)
			// must still invalidate installed state and follow the normal rebind/purchase path.
			if (loadingLibrary)
			{
				blueprint.Compiled.PreAutoSaleRevision = previous.Devices.Exists(d => d.Layout.HasLegacySaleFilter)
					? previous.Revision : previous.PreAutoSaleRevision;
				blueprint.Compiled.PreBackpackUploadRevision = legacyFilters ? previous.Revision : previous.PreBackpackUploadRevision;
				blueprint.Compiled.PreWildcardStudyRevision = preWildcardStudy && previous.Devices.Exists(d => d.Layout.Kind == BuildingKind.ResearchLab)
					? previous.Revision : previous.PreWildcardStudyRevision;
				blueprint.Compiled.PreCargoDriveRevision = preCargoDrive && previous.Devices.Exists(d => d.Layout.SelectedRecipeId == "folding_engine_iris")
					? previous.Revision : previous.PreCargoDriveRevision;
				blueprint.Compiled.PreTargetedUploadRevision = preTargetedUpload && previous.Devices.Exists(d => d.Layout.Kind == BuildingKind.Uploader)
					? previous.Revision : previous.PreTargetedUploadRevision;
				if (blueprint.LegacyUploaderDefinition is { } old) BlueprintCompiler.PreserveUploaderRevision(old, blueprint.Compiled);
			}
			else
			{
				// Editing a child invalidates the enclosing layout's historical revision as well.
				blueprint.LegacyUploaderDefinition = null;
			}
			visiting.Remove(blueprint.Id);
			compiled.Add(blueprint.Id);
		}
	}

	private void RefreshWorldBoxes(FactoryWorld? world, HashSet<string> affected)
	{
		if (world == null) return;
		foreach (var b in world.Buildings)
			if (b.Definition.IsBox && b.BlueprintId is { } id && affected.Contains(id))
				world.AssignBoxBlueprint(b, Get(id));
	}

	public string SerializeToJson()
	{
		// Compiled graphs are derived from the layout, not trusted as save input.
		return JsonSerializer.Serialize(new LibraryData(GetAll(), Folders, BuiltInBlueprintsLibraryVersion), JsonOptions);
	}

	public void DeserializeFromJson(string json) => DeserializeFromJsonCore(json);

	private bool DeserializeFromJsonCore(string json)
	{
		_blueprints.Clear();
		_order.Clear();
		_folders.Clear();
		if (string.IsNullOrWhiteSpace(json)) return SeedBuiltInBlueprints();
		// Older libraries were a bare array and had no folders.
		IReadOnlyList<BoxBlueprint>? list;
		int version = 0;
		if (json.AsSpan().TrimStart().StartsWith("[", StringComparison.Ordinal))
			list = JsonSerializer.Deserialize<List<BoxBlueprint>>(json, JsonOptions);
		else
		{
			var library = JsonSerializer.Deserialize<LibraryData>(json, JsonOptions);
			if (library == null) return false;
			foreach (var folder in library.Folders)
				_folders.TryAdd(folder.Id, folder);
			list = library.Blueprints;
			version = library.Version;
		}
		if (list == null) return false;
		foreach (var bp in list)
		{
			if (bp.Level is not (1 or 2) || bp.Buildings.Any(b =>
					!Enum.IsDefined(b.Kind) || (uint)b.Variant >= MachineManager.Instance.DemoVariantCount(b.Kind) ||
					!PlacedBuilding.IsValidUploadTarget(b.Kind, b.UploadTargetSlot))) continue;
			if (bp.Compiled.Devices.Any(device => device.Layout.HasLegacyUploaderSlots)) bp.LegacyUploaderDefinition = bp.Compiled;
			MetalFormingMigration.UpgradeBlueprint(bp);
			bp.FolderId = FindFolderId(bp.FolderId);
			if (bp.AdmissionOverrides == null) bp.AdmissionOverrides = new();
			if (_blueprints.TryAdd(bp.Id, bp)) _order.Add(bp.Id);
		}

		bool upgraded = version < BuiltInBlueprintsLibraryVersion;
		if (upgraded) SeedBuiltInBlueprints();
		RecompileLayouts(_order, loadingLibrary: true, preWildcardStudy: version < WildcardStudyLibraryVersion,
			preCargoDrive: version < CargoDriveLibraryVersion, preTargetedUpload: version < TargetedUploadLibraryVersion);
		return upgraded;
	}

	private bool SeedBuiltInBlueprints()
	{
		if (_blueprints.ContainsKey(BuiltInTripleFurnaceId)) return false;
		var world = new FactoryWorld(BoxGeometry.InteriorSize(1), BoxGeometry.InteriorSize(1), freeBuild: true);
		if (!world.TryPlace(BuildingKind.Belt, new Vector2I(0, 1), 0) ||
			!world.TryPlace(BuildingKind.Splitter, new Vector2I(1, 1), 0) ||
			!world.TryPlace(BuildingKind.Furnace, new Vector2I(2, 1), 0) ||
			!world.TryPlace(BuildingKind.Furnace, new Vector2I(1, 0), 3) ||
			!world.TryPlace(BuildingKind.Furnace, new Vector2I(1, 2), 1) ||
			world.At(new Vector2I(2, 1))?.TrySelectRecipe(RecipeManager.IronSmeltingId) != true ||
			world.At(new Vector2I(1, 0))?.TrySelectRecipe(RecipeManager.IronSmeltingId) != true ||
			world.At(new Vector2I(1, 2))?.TrySelectRecipe(RecipeManager.IronSmeltingId) != true)
		{
			GD.PushWarning("BlueprintManager: could not build the bundled triple furnace layout.");
			return false;
		}
		var result = BlueprintCompiler.Compile(world, 1, _ => null, selfBlueprintId: BuiltInTripleFurnaceId);
		if (!result.Ok)
		{
			GD.PushWarning($"BlueprintManager: bundled triple furnace blueprint failed to compile: {result.Message}");
			return false;
		}
		var blueprint = new BoxBlueprint
		{
			Id = BuiltInTripleFurnaceId,
			Name = BuiltInTripleFurnaceName,
			Level = 1,
			Mosaic = new BlueprintMosaic($"machine:{BuildingKind.Furnace}:0", "3", $"machine:{BuildingKind.Furnace}:0", $"machine:{BuildingKind.Furnace}:0"),
			Buildings = ExportWorldBuildings(world),
			Compiled = result.Compiled
		};
		_blueprints.Add(blueprint.Id, blueprint);
		_order.Insert(0, blueprint.Id);
		return true;
	}

	public void SaveToFile(string? path = null) => TrySaveToFile(path ?? GameDataPaths.Blueprints);

	private bool TrySaveToFile(string path)
	{
		string? ownedTemp = null;
		try
		{
			var destination = ProjectSettings.GlobalizePath(path);
			var directory = System.IO.Path.GetDirectoryName(destination);
			if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
			var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
			using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
			{
				ownedTemp = temporary;
				JsonSerializer.Serialize(stream, new LibraryData(GetAll(), Folders, BuiltInBlueprintsLibraryVersion), JsonOptions);
			}
			System.IO.File.Move(temporary, destination, overwrite: true);
			ownedTemp = null;
			return true;
		}
		catch (Exception ex)
		{
			GD.PushWarning($"BlueprintManager: failed to save blueprints to {path}: {ex.Message}");
			return false;
		}
		finally
		{
			if (ownedTemp != null)
			{
				try { System.IO.File.Delete(ownedTemp); }
				catch (Exception ex) { GD.PushWarning($"BlueprintManager: failed to remove temporary library: {ex.Message}"); }
			}
		}
	}

	public void LoadFromFile(string? path = null)
	{
		path ??= GameDataPaths.Blueprints;
		try
		{
			if (!FileAccess.FileExists(path))
			{
				_blueprints.Clear();
				_order.Clear();
				_folders.Clear();
				if (SeedBuiltInBlueprints()) TrySaveToFile(path);
				return;
			}
			using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
			if (file == null) return;
			if (DeserializeFromJsonCore(file.GetAsText())) TrySaveToFile(path);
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
