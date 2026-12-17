using ChopItUp.Hub.Spawning;

namespace ChopItUp.Hub.Tests.Spawning;

public sealed class CliResolverTests : IDisposable
{
    private readonly string _dirA = Path.Combine(Path.GetTempPath(), "chopitup_cli_" + Guid.NewGuid().ToString("N"));
    private readonly string _dirB = Path.Combine(Path.GetTempPath(), "chopitup_cli_" + Guid.NewGuid().ToString("N"));

    public CliResolverTests()
    {
        Directory.CreateDirectory(_dirA);
        Directory.CreateDirectory(_dirB);
    }

    private string PathOf(params string[] dirs) => string.Join(Path.PathSeparator, dirs);

    private static string Executable(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "#!/bin/sh\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public void An_executable_on_path_is_run_directly()
    {
        var tool = Executable(_dirB, "tool");
        var r = CliResolver.Resolve("tool", PathOf(_dirA, _dirB));
        Assert.Equal(tool, r.FileName);
        Assert.Empty(r.LeadingArguments);
        Assert.Equal(tool, r.ResolvedPath);
    }

    [Fact]
    public void The_first_directory_on_path_wins()
    {
        var first = Executable(_dirA, "tool");
        Executable(_dirB, "tool");
        Assert.Equal(first, CliResolver.Resolve("tool", PathOf(_dirA, _dirB)).FileName);
    }

    [Fact]
    public void A_file_without_the_execute_bit_is_skipped()
    {
        File.WriteAllText(Path.Combine(_dirA, "tool"), "");
        var real = Executable(_dirB, "tool");
        Assert.Equal(real, CliResolver.Resolve("tool", PathOf(_dirA, _dirB)).FileName);
    }

    [Fact]
    public void A_directory_with_the_tool_name_is_skipped()
    {
        Directory.CreateDirectory(Path.Combine(_dirA, "tool"));
        var real = Executable(_dirB, "tool");
        Assert.Equal(real, CliResolver.Resolve("tool", PathOf(_dirA, _dirB)).FileName);
    }

    [Fact]
    public void The_usual_install_folders_are_searched_after_path()
    {
        // An app started from Finder gets launchd's short PATH, without ~/.local/bin or Homebrew.
        var fallback = Executable(_dirB, "tool");
        var r = CliResolver.Resolve("tool", PathOf(_dirA), extraDirectories: [_dirB]);
        Assert.Equal(fallback, r.FileName);
    }

    [Fact]
    public void A_missing_tool_names_where_it_looked()
    {
        var e = Assert.Throws<FileNotFoundException>(() => CliResolver.Resolve("nosuchtool", PathOf(_dirA), extraDirectories: []));
        Assert.Contains("'nosuchtool'", e.Message);
        Assert.Contains(_dirA, e.Message);
    }

    [Fact]
    public void Git_resolves_on_this_machine()
    {
        Assert.True(File.Exists(CliResolver.Resolve("git").FileName));
    }

    public void Dispose()
    {
        Directory.Delete(_dirA, recursive: true);
        Directory.Delete(_dirB, recursive: true);
    }
}
