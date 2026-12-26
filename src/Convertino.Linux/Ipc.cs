using System.Net.Sockets;
using System.Text;
using Convertino.Services;

namespace Convertino;

/// <summary>Single instance: later launches ("convertino menu files…") hand their request to the running app over a Unix socket.</summary>
public static class Ipc
{
    public static string SocketPath
    {
        get
        {
            // a LaunchAgent and a Terminal don't share $TMPDIR on macOS; the settings folder is stable
            if (OperatingSystem.IsMacOS()) return Path.Combine(Paths.AppData, "convertino.sock");
            var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            // every "flatpak run" gets a runtime folder of its own, except this one, which all copies of the app share
            if (Package.Flatpak && !string.IsNullOrEmpty(dir)) dir = Path.Combine(dir, "app", Package.AppId);
            // never in /tmp itself: somebody else could be listening there first, and would be told the files
            if (string.IsNullOrEmpty(dir) || !OwnFolder.Ours(dir)) dir = Paths.Temp;
            return Path.Combine(dir, $"convertino-{Environment.UserName}.sock");
        }
    }

    /// <summary>Hand a request to the running instance. False when none is running.</summary>
    public static bool Send(string cmd, IEnumerable<string> files)
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            var payload = cmd + "\n" + string.Join("\n", files) + "\n\n";
            s.Send(Encoding.UTF8.GetBytes(payload));
            return true;
        }
        catch { return false; }
    }
}
