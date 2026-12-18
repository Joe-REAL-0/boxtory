#nullable enable
using System;
using System.Collections.Generic;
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

	private sealed class BuyerRule : IBlueprintDiagnosticRule
	{
		public IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context)
		{
			foreach (var building in context.World.Buildings)
			{
				if (building.Kind == BuildingKind.Buyer && building.GetInputSlotFilter(0) == null)
					yield return Unconfigured(context.World.MapCoordinate(building.Cell).ToString(), building.Cell);
				if (building.Blueprint is not { } blueprint || building.CompiledBox == null) continue;
				foreach (var device in building.CompiledBox.Devices)
					if (device.Layout.Kind == BuildingKind.Buyer && device.Layout.BuyerItem == null)
						yield return Unconfigured($"{context.World.MapCoordinate(building.Cell)}/{blueprint.DeviceLocation(device.Id, context.BlueprintResolver)}", building.Cell);
			}
		}

		private static BlueprintDiagnostic Unconfigured(string location, Vector2I cell) =>
			new(BlueprintDiagnosticSeverity.Warning, L10n.Format("game.buyer_at_has_no_purchase_item_selected", location)) { Cells = [cell] };
	}

	private sealed class LogisticsContentionRule : IBlueprintDiagnosticRule
	{
		public IEnumerable<BlueprintDiagnostic> Evaluate(BlueprintDiagnosticContext context)
		{
			foreach (var conflict in context.LogisticsConflicts)
				yield return new(BlueprintDiagnosticSeverity.Warning,
					L10n.Format("game.lane_at_may_jam_with_from_divert_these_items_to_keep_supplied", conflict.Lane, conflict.Origins, conflict.BlockedItems, conflict.CoreLocations)) { Cells = conflict.Cells };
		}
	}
}
