using System;
using Godot;

internal static class CatalogLoader
{
	// Explicit resource references retain every definition in exported PCKs, without filesystem scans.
	internal static CatalogResource Load() => ResourceLoader.Load<CatalogResource>("res://data/catalog.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
		?? throw new InvalidOperationException("The definition catalog could not be loaded.");
}
