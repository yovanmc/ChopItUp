using System.Net;
using ChopItUp.Hub.Spawning;

namespace ChopItUp.Hub.Security;

/// <summary>Which local processes hold the client end of a loopback TCP connection. Lists every
/// process's established TCP sockets through <c>libproc</c> (what <c>lsof -i</c> reads) and matches the
/// socket whose LOCAL end is the peer Kestrel reports and whose REMOTE end is the hub's own listening
/// end: the port alone is not enough. A socket can be held by more than one process (a forked child
/// inherits its parent's descriptors), so every holder is returned and the caller judges each. The
/// kernel lists only the current user's processes, so a peer that belongs to another user is not
/// found, and the caller refuses it.</summary>
public static class PeerProcess
{
    /// <summary>The two ends of one connection as Kestrel reports them: the peer (client) end and the
    /// hub's own listening end.</summary>
    public readonly record struct Endpoints(IPAddress RemoteAddress, int RemotePort, IPAddress LocalAddress, int LocalPort);

    /// <summary>Every PID holding the peer end, or empty when none of this user's processes holds it.</summary>
    public static IReadOnlyList<int> OwningPids(Endpoints e) => OwningPids(e, MacProcesses.AllPids());

    internal static IReadOnlyList<int> OwningPids(Endpoints e, IEnumerable<int> pids)
    {
        var peer = Plain(e.RemoteAddress);
        var hub = Plain(e.LocalAddress);
        if (peer.AddressFamily != hub.AddressFamily) return [];
        var holders = new List<int>();
        foreach (var pid in pids)
        {
            if (MacProcesses.EstablishedTcp(pid) is not { } sockets) continue;
            foreach (var s in sockets)
            {
                if (s.LocalPort != e.RemotePort || s.RemotePort != e.LocalPort) continue;
                if (!Plain(s.LocalAddress).Equals(peer) || !Plain(s.RemoteAddress).Equals(hub)) continue;
                holders.Add(pid);
                break;
            }
        }
        return holders;
    }

    private static IPAddress Plain(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
}
