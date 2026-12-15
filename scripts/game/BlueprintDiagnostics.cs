#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public enum BlueprintDiagnosticSeverity { Warning, Error }
public sealed record BlueprintDiagnostic(BlueprintDiagnosticSeverity Severity, string Message)
{
	// Visible board coordinates, primary focus first. Global diagnostics have no target.
	public IReadOnlyList<Vector2I> Cells { get; init; } = Array.Empty<Vector2I>();
}

// Compiled is null when the layout could not be scanned. Layout rules still run in that case.
public sealed class BlueprintDiagnosticContext
{
	internal BlueprintDiagnosticContext(FactoryWorld world, int boxLevel, Func<string, BoxBlueprint?>? blueprintResolver) =>
		(World, BoxLevel, BlueprintResolver) = (world, boxLevel, blueprintResolver);
	public FactoryWorld World { get; }
	public int BoxLevel { get; }
	public CompiledBoxData? Compiled { get; internal set; }
	public Func<string, BoxBlueprint?>? BlueprintResolver { get; }
	internal IEnumerable<LogisticsConflict> LogisticsConflicts { get; set; } = Array.Empty<LogisticsConflict>();
}

internal sealed record LogisticsConflict(string Lane, string Origins, string BlockedItems, string CoreLocations, Vector2I[] Cells);

public interface IBlueprintDiagnosticRule
{
	IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context);
}

public static class BlueprintDiagnostics
{
	private static readonly List<IBlueprintDiagnosticRule> Rules = [new BuyerRule(), new LogisticsContentionRule()];
	internal static event Action? RulesChanged;

	public static bool Register(IBlueprintDiagnosticRule rule)
	{
		ArgumentNullException.ThrowIfNull(rule);
		if (Rules.Contains(rule)) return false;
		Rules.Add(rule);
		RulesChanged?.Invoke();
		return true;
	}

	public static bool Unregister(IBlueprintDiagnosticRule rule)
	{
		if (!Rules.Remove(rule)) return false;
		RulesChanged?.Invoke();
		return true;
	}

	public static IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context)
	{
		foreach (var rule in Rules)
			foreach (var finding in rule.Evaluate(context)) yield return finding;
	}

	// Device IDs are position paths, including each enclosing box. Match the editor's grid labels.
	internal static string Location(Vector2I cell) => $"{(char)('A' + cell.X)}{cell.Y + 1}";
	internal static string Location(string deviceId) => string.Join("/", deviceId.Split('/').Select(cell =>
	{
		int comma = cell.IndexOf(',');
		return comma > 0 && int.TryParse(cell.AsSpan(0, comma), out int x) && int.TryParse(cell.AsSpan(comma + 1), out int y) &&
			x is >= 0 and < 26 && y >= 0 ? Location(new Vector2I(x, y)) : "未知位置";
	}));

	private sealed class BuyerRule : IBlueprintDiagnosticRule
	{
		public IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context)
		{
			foreach (var building in context.World.Buildings)
			{
				string cell = Location(building.Cell);
				if (building.Kind == BuildingKind.Buyer && building.GetInputSlotFilter(0) == null)
					yield return Unconfigured(cell, building.Cell);
				if (!building.Definition.IsBox || building.CompiledBox == null) continue;
				foreach (var device in building.CompiledBox.Devices)
					if (device.Layout.Kind == BuildingKind.Buyer && device.Layout.BuyerItem == null)
						yield return Unconfigured($"{cell}/{Location(device.Id)}", building.Cell);
			}
		}

		private static BlueprintDiagnostic Unconfigured(string location, Vector2I cell) =>
			new(BlueprintDiagnosticSeverity.Warning, $"{location} 的采购站未选择采购物品。") { Cells = [cell] };
	}

	private sealed class LogisticsContentionRule : IBlueprintDiagnosticRule
	{
		public IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context)
		{
			foreach (var conflict in context.LogisticsConflicts)
				yield return new(BlueprintDiagnosticSeverity.Warning,
					$"{conflict.Lane} 的通道可能被来自{conflict.Origins}的{conflict.BlockedItems}堵住。请将这些物品分流，以免 {conflict.CoreLocations} 缺料。") { Cells = conflict.Cells };
		}
	}
}
