internal static class GameDataPaths
{
	private static readonly string Root =
#if BOXTORY_DEBUG
		DebugMode.Enabled ? "user://debug/" :
#endif
		"user://";

	internal static readonly string SaveDirectory = Root + "saves";
	internal static readonly string Blueprints = Root + "singularity_workshop_blueprints.json";
}
