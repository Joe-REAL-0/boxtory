using System.Diagnostics;
using System.Text.RegularExpressions;

const string usage = "release.sh | release.ps1 [--fix | --feat]";
if (args is ["--help" or "-h"])
{
	Console.WriteLine(usage + "\nNo option: rebuild latest. --fix: patch +1. --feat: minor +1, patch 0.");
	return 0;
}
if (args is not ([] or ["--fix" or "--feat"]))
{
	Console.Error.WriteLine(usage);
	return 2;
}

try
{
	var output = Path.GetFullPath(Environment.GetEnvironmentVariable("BOXTORY_RELEASE_DIR") ??
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Godot", "builds", "boxtory"));
	Directory.CreateDirectory(output);
	using var releaseLock = new FileStream(Path.Combine(output, ".release.lock"), FileMode.OpenOrCreate,
		FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
	const string project = "project.godot";
	var original = File.ReadAllText(project);
	var config = Regex.Match(original, "(?m)^config/version=\"([0-9]+\\.[0-9]+\\.[0-9]+)\"\\r?$");
	if (!config.Success) throw new InvalidDataException("Expected config/version=\"major.minor.patch\" in project.godot");
	var current = config.Groups[1];
	var latest = Version.Parse(current.Value);
	foreach (var dir in Directory.EnumerateDirectories(output, "v*"))
	{
		var name = Path.GetFileName(dir);
		if (Version.TryParse(name.AsSpan(1), out var version) && version.Build >= 0 && version.Revision < 0
			&& name == $"v{version}" && version > latest)
			latest = version;
	}
	var next = args switch
	{
		["--fix"] => new Version(latest.Major, latest.Minor, checked(latest.Build + 1)),
		["--feat"] => new Version(latest.Major, checked(latest.Minor + 1), 0),
		_ => latest
	};
	var target = Path.Combine(output, $"v{next}");
	Console.WriteLine($"Boxtory v{next} -> {target}");
	var godot = Environment.GetEnvironmentVariable("GODOT") ?? FindGodot();
	var temp = Path.Combine(output, $".release-{Guid.NewGuid():N}");
	var previous = temp + "-previous";
	var changed = current.Value != next.ToString();
	try
	{
		Run("dotnet", "build", "boxtory.csproj", "--nologo");
		if (changed) File.WriteAllText(project, original[..current.Index] + next + original[(current.Index + current.Length)..]);
		Run(godot, "--headless", "--import");
		Export("Windows", "win_amd64", "boxtory.exe");
		Export("macOS", "darwin_arm64", OperatingSystem.IsMacOS() ? "boxtory.app" : "boxtory.zip");
		Export("Linux", "linux_amd64", OperatingSystem.IsWindows() ? "boxtory.zip" : "boxtory.x86_64");
		// Stage beside the target so publishing uses same-volume directory renames.
		if (Directory.Exists(target)) Directory.Move(target, previous);
		Directory.Move(temp, target);
	}
	catch
	{
		if (changed) File.WriteAllText(project, original);
		if (Directory.Exists(previous)) Directory.Move(previous, target);
		if (Directory.Exists(temp)) Directory.Delete(temp, true);
		throw;
	}
	if (Directory.Exists(previous)) Directory.Delete(previous, true);
	Console.WriteLine($"Published {target}");
	return 0;

	void Export(string platform, string suffix, string file)
	{
		var folder = Directory.CreateDirectory(Path.Combine(temp, "boxtory_" + suffix));
		var path = Path.Combine(folder.FullName, file);
		Run(godot, "--headless", "--export-release", $"Release ({platform})", path);
		if (file.EndsWith(".app")) path = Path.Combine(path, "Contents", "MacOS", "boxtory");
		if (!File.Exists(path) || new FileInfo(path).Length == 0)
			throw new IOException($"Missing {platform} export: {path}");
	}
}
catch (Exception error)
{
	Console.Error.WriteLine($"Release failed: {error.Message}");
	return 1;
}

static string FindGodot()
{
	const string mac = "/Applications/Godot_mono_v4.7.2.app/Contents/MacOS/Godot";
	if (OperatingSystem.IsMacOS() && File.Exists(mac)) return mac;
	return "godot";
}

static void Run(string program, params string[] arguments)
{
	var info = new ProcessStartInfo(program) { UseShellExecute = false };
	foreach (var argument in arguments) info.ArgumentList.Add(argument);
	using var process = Process.Start(info) ?? throw new IOException($"Cannot launch {program}. Set GODOT to the .NET editor path.");
	process.WaitForExit();
	if (process.ExitCode != 0) throw new Exception($"{program} {string.Join(' ', arguments)} exited {process.ExitCode}");
}
