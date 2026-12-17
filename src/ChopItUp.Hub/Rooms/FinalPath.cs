using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ChopItUp.Hub.Rooms;

/// <summary>Opens a file or folder and asks the kernel where the open descriptor really is. A path
/// that passes through a symbolic link reports the link's target, so a fence checked against this
/// path cannot be stepped around by a link on the way.</summary>
public static partial class FinalPath
{
    public const int NoSuchEntry = 2;       // ENOENT
    public const int AccessDenied = 13;     // EACCES
    public const int NotADirectory = 20;    // ENOTDIR
    public const int TooManyLinks = 62;     // ELOOP: what O_NOFOLLOW answers for a link at the last step

    private const int ReadOnly = 0;
    private const int NoFollow = 0x100;
    private const int Directory = 0x100000;
    private const int CloseOnExec = 0x1000000;

    private const int ProcPidFdVnodePathInfo = 2;  // PROC_PIDFDVNODEPATHINFO
    private const int VnodePathInfoSize = 1200;    // sizeof(struct vnode_fdinfowithpath)
    private const int VnodePathOffset = 176;       // pvip.vip_path, MAXPATHLEN bytes
    private const int MaxPath = 1024;

    // open(2) is variadic, but its mode is read only with O_CREAT, which is never passed here, so the
    // two fixed arguments are all it reads.
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenRaw(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int proc_pidfdinfo(int pid, int fd, int flavor, nint buffer, int bufferSize);

    /// <summary>A read descriptor on the file itself. With <paramref name="followLinks"/> false, a link
    /// at the last step is not opened at all and the error is <see cref="TooManyLinks"/>, so it is
    /// refused before anything reads through it. Null with the errno when the open fails.</summary>
    public static SafeFileHandle? OpenFile(string path, bool followLinks, out int error) =>
        Open(path, ReadOnly | (followLinks ? 0 : NoFollow), out error);

    /// <summary>The final path of an existing folder, or null when it cannot be opened or named.</summary>
    public static string? OfDirectory(string path) => OfDirectory(path, out _);

    /// <summary>As <see cref="OfDirectory(string)"/>, with the errno when the open fails
    /// (<see cref="AccessDenied"/> for a folder this user may not read).</summary>
    public static string? OfDirectory(string path, out int error)
    {
        using var handle = Open(path, ReadOnly | Directory, out error);
        return handle is null ? null : Of(handle);
    }

    private static SafeFileHandle? Open(string path, int flags, out int error)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = NoSuchEntry;
            return null;
        }
        var fd = OpenRaw(full, flags | CloseOnExec);
        if (fd < 0)
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }
        error = 0;
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    /// <summary>The descriptor's full path with every link resolved, or null when the kernel cannot
    /// name it.</summary>
    public static string? Of(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(VnodePathInfoSize);
        var added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            var fd = (int)handle.DangerousGetHandle();
            if (proc_pidfdinfo(Environment.ProcessId, fd, ProcPidFdVnodePathInfo, buffer, VnodePathInfoSize) != VnodePathInfoSize) return null;
            var raw = new byte[MaxPath];
            Marshal.Copy(buffer + VnodePathOffset, raw, 0, MaxPath);
            var length = Array.IndexOf(raw, (byte)0);
            if (length <= 0) return null;
            return Encoding.UTF8.GetString(raw, 0, length);
        }
        finally
        {
            if (added) handle.DangerousRelease();
            Marshal.FreeHGlobal(buffer);
        }
    }
}
