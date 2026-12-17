using ChopItUp.Hub.Rooms;

namespace ChopItUp.Hub.Tests.Rooms;

public sealed class FinalPathTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "chopitup_final_" + Guid.NewGuid().ToString("N"));

    public FinalPathTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void A_plain_file_names_itself()
    {
        var file = Path.Combine(_dir, "a.png");
        File.WriteAllText(file, "x");
        using var handle = FinalPath.OpenFile(file, followLinks: false, out var error);
        Assert.Equal(0, error);
        Assert.Equal(file, FinalPath.Of(handle!));
    }

    [Fact]
    public void A_link_at_the_last_step_is_not_opened_unless_followed()
    {
        var target = Path.Combine(_dir, "target.png");
        File.WriteAllText(target, "x");
        var link = Path.Combine(_dir, "link.png");
        File.CreateSymbolicLink(link, target);

        Assert.Null(FinalPath.OpenFile(link, followLinks: false, out var error));
        Assert.Equal(FinalPath.TooManyLinks, error);
        using var followed = FinalPath.OpenFile(link, followLinks: true, out _);
        Assert.Equal(target, FinalPath.Of(followed!));
    }

    [Fact]
    public void A_link_on_the_way_is_resolved_in_the_final_path()
    {
        var real = Path.Combine(_dir, "real");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "a.png"), "x");
        var link = Path.Combine(_dir, "via");
        Directory.CreateSymbolicLink(link, real);

        Assert.Equal(real, FinalPath.OfDirectory(link));
        using var handle = FinalPath.OpenFile(Path.Combine(link, "a.png"), followLinks: false, out _);
        Assert.Equal(Path.Combine(real, "a.png"), FinalPath.Of(handle!));
    }

    [Fact]
    public void A_missing_file_says_so()
    {
        Assert.Null(FinalPath.OpenFile(Path.Combine(_dir, "nope.png"), followLinks: false, out var error));
        Assert.Equal(FinalPath.NoSuchEntry, error);
        Assert.Null(FinalPath.OfDirectory(Path.Combine(_dir, "nope")));
    }

    [Fact]
    public void A_path_longer_than_a_short_buffer_is_named_whole()
    {
        var deep = _dir;
        for (var i = 0; i < 8; i++) deep = Path.Combine(deep, new string((char)('a' + i), 60));
        Directory.CreateDirectory(deep);
        var file = Path.Combine(deep, "a.png");
        File.WriteAllText(file, "x");
        using var handle = FinalPath.OpenFile(file, followLinks: false, out _);
        Assert.Equal(file, FinalPath.Of(handle!));
    }

    public void Dispose() => TestDirs.DeleteTree(_dir);
}
