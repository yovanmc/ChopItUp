using System.Runtime.CompilerServices;

namespace ChopItUp.Hub.Tests;

/// <summary>On macOS the temp folder is under <c>/var</c>, which is a link to <c>/private/var</c>.
/// The hub refuses links on purpose, so every fixture under the unresolved path would be refused.
/// Pointing TMPDIR at the resolved folder keeps the link checks strict and the fixtures plain.</summary>
internal static class TempRoot
{
    [ModuleInitializer]
    internal static void Resolve()
    {
        // The link sits on an ancestor (/var), not on the temp folder itself: resolve every step.
        var temp = Path.GetTempPath().TrimEnd('/');
        var real = RealPath(temp);
        if (real != temp) Environment.SetEnvironmentVariable("TMPDIR", real + "/");
    }

    internal static string RealPath(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = "/";
        foreach (var part in parts)
        {
            var next = Path.Combine(current, part);
            var target = new FileInfo(next).LinkTarget;
            current = target is null ? next : Path.GetFullPath(target, current);
        }
        return current;
    }
}
