namespace ChopItUp.Hub.Spawning;

/// <summary>How to start a CLI: the executable to start and the arguments that must come before the
/// caller's own (none for a plain executable). <see cref="ResolvedPath"/> is what was found, for logs.</summary>
public sealed record ResolvedCli(string FileName, IReadOnlyList<string> LeadingArguments, string ResolvedPath);

/// <summary>How <see cref="SpawnerService"/> finds a CLI by participant host name. The production
/// registration is <see cref="CliResolver.Resolve(string, string?, IReadOnlyList{string}?)"/> (PATH
/// lookup); tests register a locator that never touches PATH, so a hub test never depends on
/// claude/codex being installed on the machine running it.</summary>
public delegate ResolvedCli CliLocator(string name);

public static class CliResolver
{
    /// <summary>Where the CLIs live on the owner's Mac when PATH does not say. An app started from
    /// Finder or launchd gets the short PATH <c>/usr/bin:/bin:/usr/sbin:/sbin</c>, which has neither
    /// Claude Code (<c>~/.local/bin</c>) nor Homebrew's tools.</summary>
    public static IReadOnlyList<string> UsualDirectories { get; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        "/opt/homebrew/bin",
        "/usr/local/bin",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools"),
    ];

    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>The first executable file named <paramref name="name"/> along
    /// <paramref name="pathVariable"/> (default: this process's PATH), then along
    /// <paramref name="extraDirectories"/> (default: <see cref="UsualDirectories"/>). A directory
    /// or a file without an execute bit is skipped, as a shell would.</summary>
    public static ResolvedCli Resolve(string name, string? pathVariable = null, IReadOnlyList<string>? extraDirectories = null)
    {
        pathVariable ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        var dirs = pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(extraDirectories ?? UsualDirectories)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (var dir in dirs)
        {
            var candidate = Path.Combine(dir, name);
            if (IsExecutableFile(candidate)) return new ResolvedCli(candidate, [], candidate);
        }

        throw new FileNotFoundException(
            $"'{name}' was not found on PATH or in {string.Join(", ", dirs)}. Install it, or sign in to the host that provides it, and restart the hub.");
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && (info.UnixFileMode & AnyExecute) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
