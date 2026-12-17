using System.Text;
using ChopItUp.Hub.Spawning;

namespace ChopItUp.Hub.Tests.Spawning;

[Collection(ProcessStateCollection.Name)]
public sealed class ProcessRunnerTests
{
    private const string Sh = "/bin/sh";
    private static ProcessSpec Spec(string stdin, string script) =>
        new(Sh, ["-c", script], new Dictionary<string, string>(), Path.GetTempPath(), stdin, "test");

    [Fact]
    public async Task Stdin_is_delivered_and_stdout_stderr_and_exit_code_come_back()
    {
        // grep -F (literal) echoes every stdin line that contains a dot; "exit 3" sets the code afterwards.
        var spec = Spec("alpha.\nbeta\ngamma.\n", "grep -F .; echo err >&2; exit 3");
        var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.False(r.TimedOut);
        Assert.Equal(3, r.ExitCode);
        Assert.Contains("alpha.", r.StandardOutput);
        Assert.Contains("gamma.", r.StandardOutput);
        Assert.DoesNotContain("beta", r.StandardOutput);
        Assert.Contains("err", r.StandardError);
    }

    /// <summary>The script backgrounds a sleep (the grandchild), records its PID in a file and waits.</summary>
    private static (ProcessSpec Spec, string PidFile) TreeSpec(string stdin = "")
    {
        var pidFile = Path.Combine(Path.GetTempPath(), "chopitup_pr_" + Guid.NewGuid().ToString("N") + ".pid");
        return (Spec(stdin, $"sleep 60 & echo $! > '{pidFile}'; wait"), pidFile);
    }

    private static async Task<bool> GrandchildGone(string pidFile)
    {
        try
        {
            var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            for (var i = 0; i < 50; i++)
            {
                try { using var p = System.Diagnostics.Process.GetProcessById(pid); if (p.HasExited) return true; }
                catch (ArgumentException) { return true; }
                await Task.Delay(100);
            }
            return false;
        }
        finally { File.Delete(pidFile); }
    }

    [Fact]
    public async Task A_run_past_its_timeout_is_killed_as_a_tree_and_reported()
    {
        var (spec, pidFile) = TreeSpec();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromSeconds(2), CancellationToken.None);
        sw.Stop();
        Assert.True(r.TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"took {sw.Elapsed}");
        Assert.True(await GrandchildGone(pidFile), "the grandchild (sleep under sh) survived: not a real tree kill");
    }

    [Fact]
    public async Task A_child_that_never_reads_its_stdin_still_times_out()
    {
        // A CLI stuck before reading stdin (auth prompt, MCP startup hang) must not wedge the runner on
        // a full pipe: the timeout is armed before the write, and the write is cancellable.
        var (spec, pidFile) = TreeSpec(new string('x', 1024 * 1024));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromSeconds(2), CancellationToken.None);
        sw.Stop();
        Assert.True(r.TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"took {sw.Elapsed}");
        Assert.True(await GrandchildGone(pidFile));
    }

    [Fact]
    public async Task Cancellation_kills_and_is_not_reported_as_a_timeout()
    {
        var spec = Spec("", "sleep 60; :");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromMinutes(1), cts.Token);
        Assert.False(r.TimedOut);
        Assert.True(r.Cancelled);
    }

    [Fact]
    public async Task A_running_child_is_inside_a_live_job_until_it_finishes()
    {
        var jobs = new SpawnJobs();
        var runner = new ProcessRunner(jobs);
        var spec = Spec("", "sleep 40; :");
        using var cts = new CancellationTokenSource();
        var runTask = runner.RunAsync(spec, TimeSpan.FromSeconds(30), cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (jobs.LiveCount == 0 && DateTime.UtcNow < deadline) await Task.Delay(25);
        Assert.Equal(1, jobs.LiveCount);

        cts.Cancel();
        await runTask;
        Assert.Equal(0, jobs.LiveCount);
    }

    [Fact]
    public async Task A_spawn_leads_its_own_session()
    {
        var r = await new ProcessRunner().RunAsync(Spec("", "ps -o pid= -o pgid= -p $$"), TimeSpan.FromSeconds(30), CancellationToken.None);
        var fields = r.StandardOutput.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(r.ProcessId.ToString(), fields[0]);
        Assert.Equal(fields[0], fields[1]);   // setsid made it a process group (and session) leader
    }

    [Fact]
    public async Task Environment_and_working_directory_reach_the_child()
    {
        var dir = Path.Combine(Path.GetTempPath(), "chopitup_pr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var spec = new ProcessSpec(Sh, ["-c", "echo $CHOPITUP_TEST_VAR; pwd"], new Dictionary<string, string> { ["CHOPITUP_TEST_VAR"] = "present" }, dir, "", "test");
            var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Contains("present", r.StandardOutput);
            Assert.Contains(dir, r.StandardOutput, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Stdin_is_written_as_utf8_whatever_the_console_code_page()
    {
        // Codex exited 1 with "input is not valid UTF-8" when the hub ran without a console under the
        // Desktop shell: an unset StandardInputEncoding fell back to the ANSI code page and U+2013 left
        // as the single byte 0x96. The child echoes its stdin as raw bytes; the prompt must arrive as
        // exact UTF-8.
        const string prompt = "P0–P3 ≈ café\n";
        var spec = new ProcessSpec("/usr/bin/xxd", ["-p", "-c", "256"], new Dictionary<string, string>(), Path.GetTempPath(), prompt, "test");
        var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(Convert.ToHexString(Encoding.UTF8.GetBytes(prompt)), r.StandardOutput.Trim(), ignoreCase: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Output_is_read_as_utf8_only_for_a_spec_that_asks_for_it(bool utf8)
    {
        // git writes paths as UTF-8 bytes, a gate script writes in the console code page, and both
        // model CLIs write their limit lines (U+2019, U+00B7) as UTF-8. The child writes exact bytes to
        // both pipes.
        const string name = "größe–≈’·.bin";
        var bytes = Encoding.UTF8.GetBytes(name);
        var octal = string.Concat(bytes.Select(b => "\\" + Convert.ToString(b, 8).PadLeft(3, '0')));
        var spec = new ProcessSpec(Sh, ["-c", $"printf '{octal}'; printf '{octal}' >&2"],
            new Dictionary<string, string>(), Path.GetTempPath(), "", "test") { Utf8Output = utf8 };

        var r = await new ProcessRunner().RunAsync(spec, TimeSpan.FromSeconds(30), CancellationToken.None);

        var expected = utf8 ? name : Console.OutputEncoding.GetString(bytes);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(expected, r.StandardOutput);
        Assert.Equal(expected, r.StandardError);
    }
}
