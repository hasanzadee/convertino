using System.Runtime.InteropServices;

namespace Convertino.Services;

/// <summary>
/// A folder for one user. /tmp belongs to everybody: whoever comes first can make a folder, or a link, under a name another
/// user's Convertino is going to use, and would then read what lands there. So on Linux the name holds the user's number, and a
/// folder counts only when it is a real one, ours, and shut to the others.
/// </summary>
public static class OwnFolder
{
    const UnixFileMode Mine = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>For working files: temp/convertino (Windows and macOS give every user a temp folder of their own).</summary>
    public static string Temp()
    {
        if (!OperatingSystem.IsLinux())
        {
            var dir = Path.Combine(Path.GetTempPath(), "convertino");
            if (!OperatingSystem.IsMacOS()) return Directory.CreateDirectory(dir).FullName;
            // the temporary folder of a Mac is the user's own already, unless TMPDIR says otherwise
            var made = Directory.CreateDirectory(dir, Mine);
            if ((made.UnixFileMode & ~Mine) != 0) try { made.UnixFileMode = Mine; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return made.FullName;
        }
        return Make(Path.Combine(Path.GetTempPath(), "convertino-" + geteuid()));
    }

    /// <summary><paramref name="dir"/>, private to the user; when somebody else holds that name, a folder in the user's own cache.</summary>
    public static string Make(string dir)
    {
        if (Ready(dir)) return dir;
        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        var own = Path.Combine(cache, "convertino", "tmp");
        if (Ready(own)) return own;
        throw new IOException(L.En("No folder for temporary files: {0} belongs to somebody else", dir));
    }

    static bool Ready(string dir)
    {
        try { Directory.CreateDirectory(dir, Mine); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // a file or a dead link of that name
        if (!Ours(dir, out var mode)) return false;
        // from an older version, or made by hand
        if ((mode & 0x3F) != 0) try { File.SetUnixFileMode(dir, Mine); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return true;
    }

    /// <summary>A real folder (not a link to one) that belongs to this user.</summary>
    public static bool Ours(string dir) => Ours(dir, out _);

    static bool Ours(string dir, out int mode)
    {
        // struct statx is laid out the same on every processor, unlike struct stat: uid at 20, mode at 28
        var b = new byte[256];
        mode = 0;
        if (statx(-100 /* AT_FDCWD */, Path.TrimEndingDirectorySeparator(dir), 0x100 /* AT_SYMLINK_NOFOLLOW */, 0x7FF, b) != 0) return false;
        mode = BitConverter.ToUInt16(b, 28);
        return (mode & 0xF000) == 0x4000 && BitConverter.ToUInt32(b, 20) == geteuid();
    }

    /// <summary>Which file this is, whatever its name and date say: a package manager puts a new one in its place. Null when there is none.</summary>
    public static ulong? Inode(string path)
    {
        var b = new byte[256];
        return OperatingSystem.IsLinux() && statx(-100, path, 0, 0x7FF, b) == 0 ? BitConverter.ToUInt64(b, 32) : null;
    }

    [DllImport("libc")] static extern uint geteuid();
    [DllImport("libc")] static extern int statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, byte[] buf);
}
