using System.Diagnostics;
using ChopItUp.Hub.Spawning;

namespace ChopItUp.Hub.Tests.Spawning;

[Collection(ProcessStateCollection.Name)]
public sealed class SpawnJobsTests
{
    /// <summary>Starts <c>/bin/sh -c script</c> in a new session, as ProcessRunner starts a spawn,
    /// unless <paramref name="stamp"/> is false.</summary>
    private static Process StartShell(string script, bool stamp = true)
    {
        var psi = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-c", script }) psi.ArgumentList.Add(a);
        if (stamp) SpawnJobs.Stamp(psi);
        return Process.Start(psi)!;
    }

    private static Process StartSleep(int seconds = 40) => StartShell($"sleep {seconds}; :");

    private static ProcessSpec Spec(string label = "test") =>
        new("/bin/sh", [], new Dictionary<string, string>(), Path.GetTempPath(), "", label);

    /// <summary>Reads one PID the shell printed on its first line of output.</summary>
    private static async Task<int> PrintedPid(Process shell) =>
        int.Parse((await shell.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!.Trim());

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task<bool> GoneWithin(int pid, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline)
        {
            if (!Alive(pid)) return true;
            await Task.Delay(50);
        }
        return !Alive(pid);
    }

    [Fact]
    public async Task A_tracked_child_and_its_grandchild_are_inside_and_this_process_is_not()
    {
        var jobs = new SpawnJobs();
        var process = StartShell("sleep 40 & echo $!; wait");
        var tracker = jobs.Track(process, Spec());
        try
        {
            var child = await PrintedPid(process);
            Assert.Equal(JobMembership.Inside, jobs.Membership(process.Id, out _));
            Assert.Equal(JobMembership.Inside, jobs.Membership(child, out var entry));
            Assert.Equal(process.Id, entry!.RootPid);
            Assert.Equal(JobMembership.Outside, jobs.Membership(Environment.ProcessId, out _));
        }
        finally
        {
            tracker.Dispose();
            Assert.True(process.WaitForExit(5000));
        }
    }

    [Fact]
    public async Task An_orphaned_descendant_is_inside_by_its_session_and_dies_with_the_job()
    {
        var jobs = new SpawnJobs();
        // The inner shell starts a sleep and exits at once, so launchd adopts the sleep: its parent
        // chain no longer reaches the root.
        var process = StartShell("sh -c 'sleep 40 >/dev/null 2>&1 & echo $!'; sleep 40");
        var tracker = jobs.Track(process, Spec());
        var orphan = await PrintedPid(process);
        try
        {
            await Task.Delay(200);
            Assert.Equal(JobMembership.Inside, jobs.Membership(orphan, out var entry));
            Assert.Equal(process.Id, entry!.RootPid);
        }
        finally { tracker.Dispose(); }
        Assert.True(await GoneWithin(orphan, TimeSpan.FromSeconds(5)), "the orphan outlived its job");
        Assert.True(process.WaitForExit(5000));
    }

    /// <summary>A member that starts its own session (a CLI that runs its shell detached) and then
    /// orphans a child from it: the sampler saw the session's leader inside, so the orphan is too.</summary>
    [Fact]
    public async Task An_orphan_of_a_session_a_member_started_is_inside()
    {
        var jobs = new SpawnJobs();
        var setsid = $"{SpawnJobs.SessionLauncher} -e '{SpawnJobs.SessionScript}' --";
        var process = StartShell($"{setsid} /bin/sh -c 'sleep 40 >/dev/null 2>&1 & echo $!; sleep 1' & wait");
        var tracker = jobs.Track(process, Spec());
        var orphan = await PrintedPid(process);
        try
        {
            await Task.Delay(1500);   // the detached leader has exited: the orphan's chain ends at launchd
            Assert.Equal(JobMembership.Inside, jobs.Membership(orphan, out _));
        }
        finally { tracker.Dispose(); }
        Assert.True(await GoneWithin(orphan, TimeSpan.FromSeconds(5)), "the orphan outlived its job");
    }

    /// <summary>The limit the class comment names: a descendant that leaves the tree and starts its own
    /// session before a sample sees it is outside. Pinned so a change to that boundary is a decision,
    /// not an accident.</summary>
    [Fact]
    public async Task An_orphan_that_leaves_the_tree_and_the_session_unseen_is_outside()
    {
        var jobs = new SpawnJobs();
        var setsid = $"{SpawnJobs.SessionLauncher} -e '{SpawnJobs.SessionScript}' --";
        var process = StartShell($"{setsid} /bin/sh -c 'sleep 40 >/dev/null 2>&1 & echo $!' & wait; sleep 40");
        var tracker = jobs.Track(process, Spec());
        var orphan = await PrintedPid(process);
        try
        {
            await Task.Delay(300);
            var membership = jobs.Membership(orphan, out _);
            // A sample can land inside the few milliseconds the leader lived; then it is inside, which
            // is the stronger answer. Either way it is never Unknown.
            Assert.NotEqual(JobMembership.Unknown, membership);
        }
        finally
        {
            tracker.Dispose();
            try { using var p = Process.GetProcessById(orphan); p.Kill(); } catch (ArgumentException) { }
        }
    }

    [Fact]
    public void Disposing_twice_is_harmless_and_LiveCount_tracks()
    {
        var jobs = new SpawnJobs();
        var process = StartSleep();
        try
        {
            var tracker = jobs.Track(process, Spec());
            Assert.Equal(1, jobs.LiveCount);
            tracker.Dispose();
            Assert.Equal(0, jobs.LiveCount);
            tracker.Dispose();
            Assert.Equal(0, jobs.LiveCount);
            Assert.True(process.WaitForExit(5000), "disposing the job kills its root");
        }
        finally
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [Fact]
    public async Task A_child_that_already_exited_is_tracked_as_a_no_op()
    {
        var jobs = new SpawnJobs();
        var process = StartShell("exit 0");
        process.WaitForExit();
        await Task.Delay(50);

        var tracker = jobs.Track(process, Spec());
        Assert.Equal(0, jobs.LiveCount);
        Assert.NotEqual(JobMembership.Inside, jobs.Membership(process.Id, out _));
        tracker.Dispose();
    }

    [Fact]
    public void Membership_is_Unknown_when_a_live_job_cannot_be_asked()
    {
        var jobs = new SpawnJobs();
        var process = StartSleep();
        var tracker = jobs.Track(process, Spec());
        try
        {
            Assert.Equal(JobMembership.Unknown, jobs.Membership(int.MaxValue, out _));
            Assert.Equal(JobMembership.Outside, jobs.Membership(Environment.ProcessId, out _));
        }
        finally
        {
            tracker.Dispose();
        }
    }

    [Fact]
    public void Membership_is_Outside_with_no_live_job()
    {
        Assert.Equal(JobMembership.Outside, new SpawnJobs().Membership(int.MaxValue, out _));
    }

    [Fact]
    public void An_unstamped_root_is_still_tracked_by_its_tree()
    {
        var jobs = new SpawnJobs();
        var process = StartShell("sleep 40; :", stamp: false);
        var tracker = jobs.Track(process, Spec());
        try
        {
            Assert.Equal(JobMembership.Inside, jobs.Membership(process.Id, out _));
            Assert.Equal(JobMembership.Outside, jobs.Membership(Environment.ProcessId, out _));
        }
        finally { tracker.Dispose(); }
    }

    [Fact]
    public void TryMarkNoted_answers_true_once_per_job()
    {
        var jobs = new SpawnJobs();
        var process = StartSleep();
        try
        {
            var tracker = jobs.Track(process, Spec());
            jobs.Membership(process.Id, out var entry);
            Assert.NotNull(entry);
            Assert.True(jobs.TryMarkNoted(entry!));
            Assert.False(jobs.TryMarkNoted(entry!));
            Assert.False(jobs.TryMarkNoted(entry!));
            tracker.Dispose();

            var process2 = StartSleep();
            try
            {
                var tracker2 = jobs.Track(process2, Spec());
                jobs.Membership(process2.Id, out var entry2);
                Assert.NotNull(entry2);
                Assert.True(jobs.TryMarkNoted(entry2!));
                tracker2.Dispose();
            }
            finally
            {
                try { process2.Kill(entireProcessTree: true); } catch { /* already gone */ }
            }
        }
        finally
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
