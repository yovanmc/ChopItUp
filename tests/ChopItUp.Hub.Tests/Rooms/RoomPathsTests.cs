using ChopItUp.Hub.Rooms;

namespace ChopItUp.Hub.Tests.Rooms;

public sealed class RoomPathsTests
{
    // A fabricated machine: nothing here reads the real profile.
    private static readonly RoomPathRules Rules = RoomPathRules.ForHub(
        dataDir: "/hub/data", installDir: "/hub/app", userProfile: "/Users/me");

    [Theory]
    [InlineData("/", "root of the disk")]
    [InlineData("/Users/me/../..", "root of the disk")]
    [InlineData("relative/path", "absolute path")]
    [InlineData("~/proj", "absolute path")]
    [InlineData("C:\\Projects\\x", "absolute path")]
    [InlineData("//server/share/x", "Network paths")]
    [InlineData("", "Directory is empty")]
    [InlineData("/Users/me", "user profile folder")]
    [InlineData("/users/ME/", "user profile folder")]
    [InlineData("/Users/me/Agent Projects/ChopItUp/data", "~/Agent Projects")]
    [InlineData("/Users/me/Agent Projects", "~/Agent Projects")]
    [InlineData("/hub/data/rooms/x", "the hub's data folder")]
    [InlineData("/hub/data", "the hub's data folder")]
    [InlineData("/hub/app/wwwroot", "the hub's install folder")]
    [InlineData("/Users/me/.ssh", "a credential folder (.ssh)")]
    [InlineData("/Users/me/.codex/memories", "a credential folder (.codex)")]
    [InlineData("/Users/me/.claude/projects/x", "a credential folder (.claude)")]
    [InlineData("/Users/me/Library/Application Support/x", "your Library folder")]
    [InlineData("/System/Library", "a macOS system folder (/System)")]
    [InlineData("/Applications/Foo.app", "a macOS system folder (/Applications)")]
    [InlineData("/usr/local/x", "a macOS system folder (/usr)")]
    [InlineData("/Library/x", "a macOS system folder (/Library)")]
    [InlineData("/private/etc/x", "a macOS system folder (/private/etc)")]
    public void M9_A2_refused_paths_name_the_reason(string typed, string reasonFragment)
    {
        var refusal = RoomPaths.Refusal(typed, Rules);
        Assert.NotNull(refusal);
        Assert.Contains(reasonFragment, refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Users/me/ChopItUp/rooms/lab")]
    [InlineData("/Users/me/Documents/resume")]
    [InlineData("/Users/me/Code/thing")]
    [InlineData("/hub/data2")]                  // a sibling of the data folder, not inside it
    [InlineData("/hub/application")]            // shares a prefix with /hub/app, is not under it
    [InlineData("/Users/me/proj/")]             // a trailing slash normalises
    [InlineData("/Users/me/Agent Projects2/x")] // prefix, not subtree
    [InlineData("/Volumes/External/work")]
    public void M9_A2_accepted_paths_return_null(string typed) =>
        Assert.Null(RoomPaths.Refusal(typed, Rules));

    [Theory]
    [InlineData("/foo/bar/", "/foo/bar")]
    [InlineData("/foo/bar", "/foo/bar")]
    [InlineData("/foo/../bar", "/bar")]
    [InlineData("/", "/")]
    public void M9_A2_normalize_drops_trailing_separators_except_on_the_root(string input, string expected) =>
        Assert.Equal(expected, RoomPaths.Normalize(input));

    [Fact]
    public void M9_A2_is_under_or_equal_is_case_insensitive_and_boundary_aware()
    {
        Assert.True(RoomPaths.IsUnderOrEqual("/HUB/Data/x", "/hub/data"));
        Assert.True(RoomPaths.IsUnderOrEqual("/hub/data", "/hub/data"));
        Assert.False(RoomPaths.IsUnderOrEqual("/hub/data2", "/hub/data"));
        Assert.True(RoomPaths.IsUnderOrEqual("/x", "/"));
    }

    [Fact]
    public void M9_A2_a_link_into_a_refused_place_is_refused_by_its_target_whether_it_is_the_leaf_or_an_ancestor()
    {
        var root = Path.Combine(Path.GetTempPath(), "chopitup_paths_" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var inner = Path.Combine(data, "inner");
        var link = Path.Combine(root, "link");
        Directory.CreateDirectory(inner);
        try
        {
            Directory.CreateSymbolicLink(link, inner);

            var rules = RoomPathRules.ForHub(data, Path.Combine(root, "app"), Path.Combine(root, "profile"));
            var refusal = RoomPaths.Refusal(link, rules);                            // the leaf is the link
            Assert.NotNull(refusal);
            Assert.Contains("is a link to", refusal);
            Assert.Contains("the hub's data folder", refusal);
            var below = RoomPaths.Refusal(Path.Combine(link, "sub", "deeper"), rules);   // an ancestor is the link; the leaf does not exist yet
            Assert.NotNull(below);
            Assert.Contains("is a link to", below);
            Assert.Contains("the hub's data folder", below);
            Assert.Equal(Path.Combine(inner, "sub", "deeper"), RoomPaths.ResolveLinks(Path.Combine(link, "sub", "deeper")));
            Assert.Null(RoomPaths.Refusal(Path.Combine(root, "plain"), rules));   // a sibling that is not a link, existing or not
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);   // removes the link, not its target
            Directory.Delete(root, recursive: true);
        }
    }
}
