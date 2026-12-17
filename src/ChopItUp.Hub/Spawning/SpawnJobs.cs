using System.Diagnostics;

namespace ChopItUp.Hub.Spawning;

/// <summary>What a tracked process is: a spawn (a model CLI, a gate, git) or a background job a spawn
/// started through <c>start_job</c>.</summary>
public enum SpawnJobKind { Spawn, BackgroundJob }

/// <summary>What a live job was started for: enough for the middleware's refusal note to name the
/// spawn, nothing the child could use.</summary>
public sealed record SpawnJobEntry(int RootPid, string Label, string? RoomId, string? ParticipantId, SpawnJobKind Kind = SpawnJobKind.Spawn);

/// <summary><see cref="Unknown"/> is an answer, not an absence: a PID whose membership could not be
/// read is neither inside nor outside, and the middleware fails closed on it.</summary>
public enum JobMembership { Inside, Outside, Unknown }

/// <summary>Every process <see cref="ProcessRunner"/> starts is recorded here for the life of the run.
/// <see cref="Membership"/> is the question <c>BearerTokenMiddleware</c> asks about the peer of a
/// loopback connection: is this PID inside any job the hub currently owns?
///
/// macOS has no Job Object an unprivileged process can create, so a job is built from what the kernel
/// does let every process keep and the hub read:
/// <list type="bullet">
/// <item>Its root, named by PID and start time (a reused PID has a different start time), and every
/// process whose parent chain reaches the root.</item>
/// <item>Its sessions. <see cref="Stamp"/> starts the root through <c>setsid</c>, so the root leads a
/// new session that every descendant inherits, including one whose parent exited and that launchd
/// adopted, which the parent chain loses. A member that leads a session of its own (a CLI that starts
/// its shell detached) adds that session too.</item>
/// <item>Its members as seen. While a job is live, a sampler records every member every
/// <see cref="SampleInterval"/>, so a process seen once stays inside after it leaves the tree.</item>
/// </list>
/// A descendant that leaves the tree, calls <c>setsid</c> itself and does both between two samples
/// escapes. That takes deliberate effort from a spawn whose tools are already narrowed. The Windows
/// build had a kernel boundary here and this one does not. Releasing a job kills every member found,
/// the nearest thing to kill-on-close.</summary>
public sealed class SpawnJobs : IDisposable
{
    /// <summary>The interpreter that starts a root in a new session. Every macOS release ships it.</summary>
    public const string SessionLauncher = "/usr/bin/perl";

    /// <summary>Calls setsid, then replaces itself with the real program: the PID, the pipes and the
    /// start time stay the root's own. A failed setsid exits 126 rather than run outside a session.</summary>
    internal const string SessionScript = "use POSIX (); my $s = POSIX::setsid(); defined($s) && $s > 0 or exit 126; exec { $ARGV[0] } @ARGV or exit 127;";

    public static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(200);

    private const int MaxAncestry = 256;
    private static readonly TimeSpan ReapGrace = TimeSpan.FromMilliseconds(500);

    private sealed class Slot
    {
        public required SpawnJobEntry Entry;
        public required long RootStart;
        public readonly HashSet<int> Sessions = [];
        public readonly HashSet<(int Pid, long Start)> Members = [];
        public bool Noted;
    }

    private static readonly IDisposable Untracked = new NoOp();
    private static readonly uint CurrentUid = MacProcesses.Info(Environment.ProcessId)?.Uid ?? uint.MaxValue;
    private readonly object _gate = new();
    private readonly Dictionary<long, Slot> _live = new();
    private readonly Timer _sampler;
    private long _next;

    public SpawnJobs()
    {
        _sampler = new Timer(_ => Sample(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public int LiveCount { get { lock (_gate) return _live.Count; } }

    /// <summary>How many live entries are background jobs.</summary>
    public int LiveBackgroundJobs { get { lock (_gate) return _live.Values.Count(s => s.Entry.Kind == SpawnJobKind.BackgroundJob); } }

    /// <summary>Rewrites <paramref name="psi"/> so the process it starts leads a new session. Call
    /// before <c>Process.Start</c>, after the arguments are final.</summary>
    public static void Stamp(ProcessStartInfo psi)
    {
        if (!string.IsNullOrEmpty(psi.Arguments)) throw new ArgumentException("Stamp needs ArgumentList, not Arguments.", nameof(psi));
        var original = psi.ArgumentList.ToArray();
        var program = psi.FileName;
        psi.FileName = SessionLauncher;
        psi.ArgumentList.Clear();
        foreach (var a in (string[])["-e", SessionScript, "--", program, .. original]) psi.ArgumentList.Add(a);
    }

    /// <summary>Records <paramref name="process"/> as a job root. Dispose the result when the run is
    /// over: that kills anything still inside the job. A child that has already exited (a
    /// `git rev-parse` can finish between <c>Start()</c> and this call) has nothing to confine and gets
    /// a no-op tracker. A LIVE child the hub cannot read throws: the caller kills it rather than
    /// running it unconfined.</summary>
    public IDisposable Track(Process process, ProcessSpec spec, SpawnJobKind kind = SpawnJobKind.Spawn)
    {
        if (process.HasExited) return Untracked;
        if (MacProcesses.Info(process.Id) is not { } root)
        {
            // An exited child the runtime has not reaped yet (a zombie) cannot be read either: give the
            // reaper a moment before calling it unconfinable.
            if (process.WaitForExit(ReapGrace)) return Untracked;
            throw new InvalidOperationException($"process {process.Id} ({spec.Label}) cannot be read, so the hub cannot confine it");
        }
        var entry = new SpawnJobEntry(process.Id, spec.Label, spec.RoomId, spec.ParticipantId, kind);
        var slot = new Slot { Entry = entry, RootStart = root.StartTicks };
        slot.Members.Add((root.Pid, root.StartTicks));
        long id;
        lock (_gate)
        {
            id = ++_next;
            _live[id] = slot;
            if (_live.Count == 1) _sampler.Change(SampleInterval, SampleInterval);
        }
        return new Tracked(this, id);
    }

    /// <summary>Inside with the entry when <paramref name="pid"/> is a member of a live job; Unknown
    /// when live jobs exist and the PID cannot be read; Outside otherwise, including when no job is live.</summary>
    public JobMembership Membership(int pid, out SpawnJobEntry? entry)
    {
        Slot[] snapshot;
        lock (_gate) snapshot = _live.Values.ToArray();
        entry = null;
        if (snapshot.Length == 0) return JobMembership.Outside;
        if (MacProcesses.Info(pid) is not { } info || MacProcesses.SessionOf(pid) is null) return JobMembership.Unknown;
        lock (_gate)
        {
            if (JobOf(info, snapshot, MacProcesses.Info) is { } slot) { entry = slot.Entry; return JobMembership.Inside; }
        }
        return JobMembership.Outside;
    }

    /// <summary>The live job <paramref name="info"/> belongs to: it, or an ancestor, is the root, a
    /// recorded member, or in one of the job's sessions. Call under <see cref="_gate"/> while the slot is live.</summary>
    private static Slot? JobOf(MacProcesses.ProcessInfo info, Slot[] slots, Func<int, MacProcesses.ProcessInfo?> lookup)
    {
        MacProcesses.ProcessInfo? current = info;
        for (var step = 0; current is { } c && step < MaxAncestry; step++)
        {
            var sid = MacProcesses.SessionOf(c.Pid);
            foreach (var slot in slots)
            {
                if (slot.Members.Contains((c.Pid, c.StartTicks))) return slot;
                if (c.Pid == slot.Entry.RootPid && c.StartTicks == slot.RootStart) return slot;
                if (sid is { } s && SessionIsTheJobs(s, slot)) return slot;
            }
            if (c.ParentPid <= 1 || c.ParentPid == c.Pid) return null;
            var parent = lookup(c.ParentPid);
            // A child never starts before its parent: a younger "parent" is a reused PID.
            if (parent is { } p && p.StartTicks > c.StartTicks) return null;
            current = parent;
        }
        return null;
    }

    /// <summary>A session is the job's once a member has been seen leading it. The root's own session
    /// counts from the moment the root leads it, checked live, so an orphan is inside before the first
    /// sample. Until then (or for a root started without <see cref="Stamp"/>) a session numbered after
    /// the root names whatever older session once had a leader with that PID, and does not count.</summary>
    private static bool SessionIsTheJobs(int sid, Slot slot)
    {
        if (slot.Sessions.Contains(sid)) return true;
        if (sid != slot.Entry.RootPid) return false;
        if (MacProcesses.Info(sid)?.StartTicks != slot.RootStart || MacProcesses.SessionOf(sid) != sid) return false;
        slot.Sessions.Add(sid);
        return true;
    }

    /// <summary>Records every current member of every live job, and every session a member leads.</summary>
    private void Sample()
    {
        try
        {
            lock (_gate) if (_live.Count == 0) return;
            var processes = Snapshot();
            var byPid = processes.ToDictionary(p => p.Pid);
            lock (_gate)
            {
                var slots = _live.Values.ToArray();
                foreach (var p in processes)
                {
                    if (JobOf(p, slots, pid => byPid.TryGetValue(pid, out var found) ? found : MacProcesses.Info(pid)) is not { } slot) continue;
                    slot.Members.Add((p.Pid, p.StartTicks));
                    if (MacProcesses.SessionOf(p.Pid) == p.Pid) slot.Sessions.Add(p.Pid);
                }
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"spawn jobs: sample failed: {e.GetType().Name}: {e.Message}"); }
    }

    private static MacProcesses.ProcessInfo[] Snapshot() =>
        MacProcesses.AllPids()
            .Where(pid => pid != Environment.ProcessId)
            .Select(MacProcesses.Info)
            .OfType<MacProcesses.ProcessInfo>()
            .Where(p => p.Uid == CurrentUid)
            .ToArray();

    /// <summary>True exactly once per live job: the middleware posts its room note on the first
    /// refusal and only writes stderr for every later one.</summary>
    public bool TryMarkNoted(SpawnJobEntry entry)
    {
        lock (_gate)
        {
            foreach (var slot in _live.Values)
            {
                if (!ReferenceEquals(slot.Entry, entry)) continue;
                if (slot.Noted) return false;
                slot.Noted = true;
                return true;
            }
            return false;
        }
    }

    private void Release(long id)
    {
        Slot? slot;
        lock (_gate)
        {
            if (!_live.Remove(id, out slot)) return;
            if (_live.Count == 0) _sampler.Change(Timeout.Infinite, Timeout.Infinite);
        }
        KillJob(slot);
    }

    /// <summary>Kills every process that is still a member of <paramref name="slot"/>, by tree,
    /// session or record. The same PID with a different start time is a new process and is spared.</summary>
    private static void KillJob(Slot slot)
    {
        var processes = Snapshot();
        var byPid = processes.ToDictionary(p => p.Pid);
        var only = new[] { slot };
        // The slot has left _live, so the sampler no longer touches it and no lock is needed.
        var targets = processes.Where(p => JobOf(p, only, pid => byPid.TryGetValue(pid, out var found) ? found : MacProcesses.Info(pid)) is not null).ToList();
        foreach (var target in targets)
        {
            if (MacProcesses.Info(target.Pid)?.StartTicks != target.StartTicks) continue;
            try { using var victim = Process.GetProcessById(target.Pid); victim.Kill(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { /* already gone */ }
        }
    }

    public void Dispose() => _sampler.Dispose();

    private sealed class NoOp : IDisposable { public void Dispose() { } }

    private sealed class Tracked(SpawnJobs owner, long id) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) owner.Release(id); }
    }
}
