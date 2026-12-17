using System.Net;
using System.Runtime.InteropServices;

namespace ChopItUp.Hub.Spawning;

/// <summary>What the hub reads about other processes on macOS, through <c>libproc</c> and
/// <c>getsid</c>. The kernel answers only for processes of the same user (and root): anything else
/// reads as null, which every caller treats as "cannot say", never as "outside".
/// Struct offsets were measured with <c>offsetof</c> against the macOS 27 SDK headers
/// (<c>sys/proc_info.h</c>) on arm64; <c>MacProcessesTests</c> binds them against live sockets and
/// processes.</summary>
internal static partial class MacProcesses
{
    private const string LibSystem = "libc";

    private const int ProcPidTBsdInfo = 3;        // PROC_PIDTBSDINFO
    private const int ProcPidListFds = 1;         // PROC_PIDLISTFDS
    private const int ProcPidFdSocketInfo = 3;    // PROC_PIDFDSOCKETINFO
    private const int ProxFdTypeSocket = 2;       // PROX_FDTYPE_SOCKET
    private const int SockInfoTcp = 2;            // SOCKINFO_TCP
    private const int TsiStateEstablished = 4;    // TSI_S_ESTABLISHED
    private const int IniIpv4 = 1, IniIpv6 = 2;   // INI_IPV4, INI_IPV6

    private const int BsdInfoSize = 136;          // sizeof(struct proc_bsdinfo)
    private const int BsdUid = 20, BsdPpid = 16, BsdStartSec = 120, BsdStartUsec = 128;

    private const int SocketFdInfoSize = 792;     // sizeof(struct socket_fdinfo)
    private const int SoiKind = 256;              // psi.soi_kind
    private const int InsiFport = 264, InsiLport = 268, InsiVflag = 288, InsiFaddr = 296, InsiLaddr = 312;
    private const int TcpState = 344;             // psi.soi_proto.pri_tcp.tcpsi_state

    [LibraryImport(LibSystem, SetLastError = true)]
    private static partial int proc_listallpids(nint buffer, int bufferSize);

    [LibraryImport(LibSystem, SetLastError = true)]
    private static partial int proc_pidinfo(int pid, int flavor, ulong arg, nint buffer, int bufferSize);

    [LibraryImport(LibSystem, SetLastError = true)]
    private static partial int proc_pidfdinfo(int pid, int fd, int flavor, nint buffer, int bufferSize);

    [LibraryImport(LibSystem, EntryPoint = "getsid", SetLastError = true)]
    private static partial int GetSid(int pid);

    /// <summary>The process's session ID, or null when it does not exist. The kernel answers this for
    /// every user's processes.</summary>
    public static int? SessionOf(int pid)
    {
        if (pid <= 0) return null;
        var sid = GetSid(pid);
        return sid < 0 ? null : sid;
    }

    /// <summary>A process's parent and its start time, which together with the PID name one process
    /// for its whole life: a PID can be reused, a PID with the same start time cannot.</summary>
    public readonly record struct ProcessInfo(int Pid, int ParentPid, uint Uid, long StartTicks);

    /// <summary>Every PID the kernel lists, of any user.</summary>
    public static int[] AllPids()
    {
        for (var capacity = 4096; ; capacity *= 2)
        {
            var buffer = new int[capacity];
            int count;
            unsafe { fixed (int* p = buffer) count = proc_listallpids((nint)p, capacity * sizeof(int)); }
            if (count < 0) return [];
            if (count < capacity) return buffer[..count];
        }
    }

    /// <summary>Null when the process does not exist or the kernel will not say.</summary>
    public static ProcessInfo? Info(int pid)
    {
        if (pid <= 0) return null;
        var buffer = Marshal.AllocHGlobal(BsdInfoSize);
        try
        {
            if (proc_pidinfo(pid, ProcPidTBsdInfo, 0, buffer, BsdInfoSize) != BsdInfoSize) return null;
            var start = Marshal.ReadInt64(buffer, BsdStartSec) * 1_000_000 + Marshal.ReadInt64(buffer, BsdStartUsec);
            return new ProcessInfo(pid, Marshal.ReadInt32(buffer, BsdPpid), (uint)Marshal.ReadInt32(buffer, BsdUid), start);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>One established TCP socket a process holds: its own end and the far end.</summary>
    public readonly record struct TcpConnection(IPAddress LocalAddress, int LocalPort, IPAddress RemoteAddress, int RemotePort);

    /// <summary>The process's established TCP sockets, or null when the kernel will not list its
    /// descriptors.</summary>
    public static List<TcpConnection>? EstablishedTcp(int pid)
    {
        var needed = proc_pidinfo(pid, ProcPidListFds, 0, 0, 0);
        if (needed <= 0) return null;
        needed += 32 * 8;   // room for descriptors opened between the two calls
        var fds = Marshal.AllocHGlobal(needed);
        var socket = Marshal.AllocHGlobal(SocketFdInfoSize);
        try
        {
            var bytes = proc_pidinfo(pid, ProcPidListFds, 0, fds, needed);
            if (bytes <= 0) return null;
            var found = new List<TcpConnection>();
            for (var offset = 0; offset + 8 <= bytes; offset += 8)
            {
                var fd = Marshal.ReadInt32(fds, offset);
                if (Marshal.ReadInt32(fds, offset + 4) != ProxFdTypeSocket) continue;
                if (proc_pidfdinfo(pid, fd, ProcPidFdSocketInfo, socket, SocketFdInfoSize) != SocketFdInfoSize) continue;
                if (Marshal.ReadInt32(socket, SoiKind) != SockInfoTcp) continue;
                if (Marshal.ReadInt32(socket, TcpState) != TsiStateEstablished) continue;
                var vflag = Marshal.ReadByte(socket, InsiVflag);
                if (Address(socket, InsiLaddr, vflag) is not { } local || Address(socket, InsiFaddr, vflag) is not { } remote) continue;
                found.Add(new TcpConnection(local, NetworkPort(Marshal.ReadInt32(socket, InsiLport)), remote, NetworkPort(Marshal.ReadInt32(socket, InsiFport))));
            }
            return found;
        }
        finally
        {
            Marshal.FreeHGlobal(socket);
            Marshal.FreeHGlobal(fds);
        }
    }

    private static int NetworkPort(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    /// <summary>The 16-byte address union: IPv4 sits in its last four bytes.</summary>
    private static IPAddress? Address(nint socket, int offset, byte vflag)
    {
        var raw = new byte[16];
        Marshal.Copy(socket + offset, raw, 0, 16);
        if ((vflag & IniIpv4) != 0) return new IPAddress(raw.AsSpan(12, 4));
        if ((vflag & IniIpv6) != 0)
        {
            var v6 = new IPAddress(raw);
            return v6.IsIPv4MappedToIPv6 ? v6.MapToIPv4() : v6;
        }
        return null;
    }
}
