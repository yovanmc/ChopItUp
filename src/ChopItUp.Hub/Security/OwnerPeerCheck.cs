using Microsoft.AspNetCore.Http;
using ChopItUp.Hub.Spawning;

namespace ChopItUp.Hub.Security;

public abstract record OwnerPeerVerdict
{
    public sealed record Allowed : OwnerPeerVerdict;
    public sealed record Unresolvable(string Reason) : OwnerPeerVerdict;
    /// <summary><paramref name="NoteDue"/> is true for the first refusal against this job only.</summary>
    public sealed record InsideSpawn(int Pid, SpawnJobEntry Entry, bool NoteDue) : OwnerPeerVerdict;
}

/// <summary>The one question the middleware asks about an owner-class bearer: where is it coming
/// from? Seamed so tests can answer it without a real child process.</summary>
public interface IOwnerPeerCheck
{
    OwnerPeerVerdict Check(ConnectionInfo connection);

    /// <summary>Asked about every bearer while a background job is live, because a job may not act
    /// as anyone, even with a bearer its starter pasted into its command:
    /// <see cref="OwnerPeerVerdict.InsideSpawn"/> when the peer runs inside a background job,
    /// <see cref="OwnerPeerVerdict.Unresolvable"/> when its job membership cannot be read (a job can
    /// hide its own process from the query, or its connection row cannot be found after a short
    /// retry), null otherwise.</summary>
    OwnerPeerVerdict? InsideBackgroundJob(ConnectionInfo connection) => null;
}

public sealed class OwnerPeerCheck(SpawnJobs jobs) : IOwnerPeerCheck
{
    private const int LookupAttempts = 3;
    private static readonly TimeSpan LookupRetry = TimeSpan.FromMilliseconds(25);

    public OwnerPeerVerdict Check(ConnectionInfo connection)
    {
        if (connection.RemoteIpAddress is null) return new OwnerPeerVerdict.Unresolvable("no remote address");
        if (connection.LocalIpAddress is null) return new OwnerPeerVerdict.Unresolvable("no local address");
        // Nothing is spawned for this check to be guarding against: with zero live jobs
        // SpawnJobs.Membership can only ever answer Outside, so skip the peer lookup rather than let
        // a lookup failure in this state turn into a lockout the check exists to prevent, not cause.
        if (jobs.LiveCount == 0) return new OwnerPeerVerdict.Allowed();
        var endpoints = new PeerProcess.Endpoints(connection.RemoteIpAddress, connection.RemotePort, connection.LocalIpAddress, connection.LocalPort);
        var pids = PeerProcess.OwningPids(endpoints);
        if (pids.Count == 0) return new OwnerPeerVerdict.Unresolvable(NoHolder(connection));
        return Judge(pids, _ => true) ?? new OwnerPeerVerdict.Allowed();
    }

    public OwnerPeerVerdict? InsideBackgroundJob(ConnectionInfo connection)
    {
        if (jobs.LiveBackgroundJobs == 0) return null;
        if (connection.RemoteIpAddress is null || connection.LocalIpAddress is null) return new OwnerPeerVerdict.Unresolvable("no peer address");
        var endpoints = new PeerProcess.Endpoints(connection.RemoteIpAddress, connection.RemotePort, connection.LocalIpAddress, connection.LocalPort);
        var pids = PeerProcess.OwningPids(endpoints);
        for (var attempt = 1; pids.Count == 0 && attempt < LookupAttempts; attempt++)
        {
            Thread.Sleep(LookupRetry);
            pids = PeerProcess.OwningPids(endpoints);
        }
        if (pids.Count == 0) return new OwnerPeerVerdict.Unresolvable(NoHolder(connection));
        return Judge(pids, entry => entry.Kind == SpawnJobKind.BackgroundJob);
    }

    /// <summary>Every holder of the socket is asked: one inside a counted job refuses, then one whose
    /// membership cannot be read refuses, and only when every holder is outside is the answer null.</summary>
    private OwnerPeerVerdict? Judge(IReadOnlyList<int> pids, Func<SpawnJobEntry, bool> counts)
    {
        OwnerPeerVerdict? unknown = null;
        foreach (var pid in pids)
        {
            switch (jobs.Membership(pid, out var entry))
            {
                case JobMembership.Inside when counts(entry!):
                    return new OwnerPeerVerdict.InsideSpawn(pid, entry!, jobs.TryMarkNoted(entry!));
                case JobMembership.Unknown:
                    unknown ??= new OwnerPeerVerdict.Unresolvable($"job membership unreadable for pid {pid}");
                    break;
            }
        }
        return unknown;
    }

    private static string NoHolder(ConnectionInfo c) =>
        $"no process of this user holds {c.RemoteIpAddress}:{c.RemotePort} -> {c.LocalIpAddress}:{c.LocalPort}";
}

/// <summary>`--owner-peer-check off`: every owner-class request is allowed wherever it comes from.
/// Exists so a lookup failure on the owner's own machine has a recovery that is not a rebuild.</summary>
public sealed class DisabledOwnerPeerCheck : IOwnerPeerCheck
{
    public OwnerPeerVerdict Check(ConnectionInfo connection) => new OwnerPeerVerdict.Allowed();
}
