using ChopItUp.Hub.Spawning;

namespace ChopItUp.Hub.Rooms;

public sealed record RefusedSubtree(string Path, string Reason);

/// <summary>What a room directory may not be: the profile folder itself, and anything under the
/// listed subtrees. Built once per hub from the data dir, the install dir and the profile; pure string
/// rules after that.</summary>
public sealed record RoomPathRules(string UserProfile, IReadOnlyList<RefusedSubtree> Subtrees)
{
    /// <summary>Where the owner's deployed apps and their data live, under the profile.</summary>
    public const string DeployFolder = "Agent Projects";

    /// <summary>Folders macOS and installers own. <c>/private/var</c> is left out on purpose: the
    /// per-user temp folder lives under it.</summary>
    public static readonly string[] SystemFolders = ["/System", "/Library", "/Applications", "/usr", "/bin", "/sbin", "/etc", "/opt", "/private/etc", "/cores", "/dev"];

    public static RoomPathRules ForHub(string dataDir) =>
        ForHub(dataDir, AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static RoomPathRules ForHub(string dataDir, string installDir, string userProfile)
    {
        var profile = RoomPaths.Normalize(userProfile);
        var subtrees = new List<RefusedSubtree>
        {
            new(RoomPaths.Normalize(dataDir), "the hub's data folder"),
            new(RoomPaths.Normalize(installDir), "the hub's install folder"),
            new(Path.Combine(profile, DeployFolder), $"~/{DeployFolder} (deployed apps and their data)"),
            new(Path.Combine(profile, "Library"), "your Library folder (app data and keychains)"),
        };
        foreach (var folder in SystemFolders) subtrees.Add(new(folder, $"a macOS system folder ({folder})"));
        foreach (var folder in SpawnCommands.CredentialFolders)
            subtrees.Add(new(Path.Combine(profile, folder), $"a credential folder ({folder})"));
        return new(profile, subtrees);
    }

    /// <summary>These rules for comparing against a path with every link resolved and long names:
    /// each folder that exists is also refused under its own resolved spelling, so a data folder reached
    /// through a junction or an 8.3 name still matches. <paramref name="resolve"/> returns null for a
    /// folder it cannot resolve, which keeps the typed spelling only.</summary>
    public RoomPathRules WithResolvedSpellings(Func<string, string?> resolve)
    {
        var resolved = Subtrees
            .Select(s => resolve(s.Path) is { } path && !RoomPaths.Same(path, s.Path) ? s with { Path = path } : null)
            .OfType<RefusedSubtree>();
        return new(resolve(UserProfile) ?? UserProfile, [.. Subtrees, .. resolved]);
    }
}

/// <summary>Path shape, normalisation and the refusal sentence. Comparisons are case-insensitive (the
/// default APFS volume is) on normalised full paths with no trailing separator (the root keeps its
/// one slash).</summary>
public static class RoomPaths
{
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd('/') : full;
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static bool IsUnderOrEqual(string path, string root)
    {
        if (Same(path, root)) return true;
        var prefix = root.EndsWith('/') ? root : root + '/';
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null when the typed path may be a room directory; otherwise the sentence the owner sees.
    /// Checks the shape, then the normalised path against the rules, then the path with every existing
    /// junction or symbolic link on it resolved (the leaf or any ancestor: `Path.GetFullPath` resolves
    /// neither) against the same rules.</summary>
    public static string? Refusal(string? typed, RoomPathRules rules)
    {
        var t = (typed ?? "").Trim();
        if (t.Length == 0) return "Directory is empty.";
        if (ShapeRefusal(t, "Room directories") is { } shape) return shape;
        string full;
        try { full = Normalize(t); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return "The directory is not a valid path.";
        }
        if (RefusalOfNormalized(full, rules) is { } refused) return refused;
        var resolved = ResolveLinks(full);
        if (!Same(resolved, full) && RefusalOfNormalized(resolved, rules) is { } viaLink)
            return $"'{full}' is a link to '{resolved}': {viaLink}";
        return null;
    }

    /// <summary>Null when <paramref name="trimmed"/> has the shape of an absolute local path;
    /// otherwise the sentence, naming <paramref name="what"/> in the network case.</summary>
    public static string? ShapeRefusal(string trimmed, string what)
    {
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
            return $"Network paths (//server/share) cannot be {what.ToLowerInvariant()}.";
        if (!trimmed.StartsWith('/'))
            return "The path must be an absolute path such as /Users/you/Projects/thing.";
        return null;
    }

    /// <summary>The path with each existing segment that is a junction or symbolic link replaced by its
    /// final target, walking from the root; segments that do not exist yet are appended as typed.
    /// A link that cannot be resolved (a loop, no access) is left as is — the refusal then rests on the
    /// typed path, which is the conservative side only when the target is outside the refused set, so
    /// <see cref="RoomDirectories"/> also refuses a folder whose git top level differs from itself.</summary>
    public static string ResolveLinks(string full)
    {
        var root = Path.GetPathRoot(full) ?? full;
        var segments = full[root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (!Directory.Exists(current))
                return i + 1 < segments.Length ? Path.Combine(current, Path.Combine(segments[(i + 1)..])) : current;
            if (LinkTarget(current) is { } target) current = Normalize(target);
        }
        return Normalize(current);
    }

    public static string? RefusalOfNormalized(string full, RoomPathRules rules)
    {
        if (Same(full, Path.GetPathRoot(full) ?? full)) return $"'{full}' is the root of the disk; use a folder on it.";
        if (Same(full, rules.UserProfile)) return $"'{full}' is your user profile folder; use a folder inside it.";
        foreach (var s in rules.Subtrees)
            if (IsUnderOrEqual(full, s.Path)) return $"'{full}' is refused: it is {s.Reason}, or inside it.";
        return null;
    }

    /// <summary>The final target when the folder exists and is a junction or symbolic link; null otherwise.</summary>
    public static string? LinkTarget(string full)
    {
        try
        {
            var info = new DirectoryInfo(full);
            if (!info.Exists || info.LinkTarget is null) return null;
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
