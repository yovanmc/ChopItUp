namespace ChopItUp.Hub.Rooms;

/// <summary>Where a room file root is, or why the room file routes may not use it.</summary>
public abstract record RootOutcome
{
    public sealed record Ok(string Path, string Final) : RootOutcome;
    public sealed record Missing : RootOutcome;
    public sealed record Refused(int Status, string Error) : RootOutcome;
    /// <summary>The folder is there but this user may not read it right now: worth a retry.</summary>
    public sealed record Unreadable : RootOutcome;
}

/// <summary>Resolves a room's directory or artifacts folder for the routes that serve or list room
/// files, so both answer the same for one root.</summary>
public static class RoomFileRoots
{
    public static RootOutcome Resolve(string roomDirectory, RoomFileRoot which, RoomPathRules rules)
    {
        var root = which == RoomFileRoot.Artifacts ? RoomArtifacts.FolderFor(roomDirectory) : RoomPaths.Normalize(roomDirectory);
        if (!Directory.Exists(root)) return new RootOutcome.Missing();
        if (which == RoomFileRoot.Artifacts && new DirectoryInfo(root).LinkTarget is not null)
            return new RootOutcome.Refused(403, "The room's artifacts folder is a link.");
        if (FinalPath.OfDirectory(root, out var error) is not { } final)
            return error == FinalPath.AccessDenied ? new RootOutcome.Unreadable() : new RootOutcome.Refused(404, "The room folder is unreachable.");
        if (RoomPaths.RefusalOfNormalized(final, rules) is not null)
            return new RootOutcome.Refused(403, "The room folder leads somewhere the hub does not serve.");
        return new RootOutcome.Ok(root, final);
    }
}
