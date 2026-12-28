using System.Runtime.InteropServices;
using Convertino.Services;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace Convertino.Wayland;

/// <summary>
/// xdg-desktop-portal: what the desktop does for an app that may not do it itself (global shortcuts, a screenshot,
/// showing a file in its folder, starting at login). One connection, because a portal knows an app by its connection.
/// </summary>
public static class Portal
{
    const string Bus = "org.freedesktop.portal.Desktop", Root = "/org/freedesktop/portal/desktop";
    static readonly SemaphoreSlim Gate = new(1, 1);
    static DBusConnection? _bus;
    static bool _known;
    static int _token;

    public static async Task<DBusConnection?> Connect()
    {
        await Gate.WaitAsync();
        try
        {
            if (_bus != null || DBusAddress.Session is not { } address) return _bus;
            var bus = new DBusConnection(new DBusConnectionOptions(address) { AutoConnect = false });
            await bus.ConnectAsync();
            // outside a sandbox the portal can't know who is calling; this has to come before anything else. An older
            // portal has no such interface, and without a .desktop file of ours it says no: it then guesses
            _known = Package.Flatpak || HasEntry && await Register(bus);
            return _bus = bus;
        }
        catch (Exception ex) { Log.Info($"portal: no session bus ({ex.Message})"); return null; }
        finally { Gate.Release(); }
    }

    static async Task<bool> Register(DBusConnection bus)
    {
        try
        {
            await bus.CallMethodAsync(Message(bus, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}", (ref MessageWriter w) => { w.WriteString(Package.AppId); w.WriteDictionary(new Dictionary<string, VariantValue>()); }));
            return true;
        }
        catch (DBusExceptionBase ex) { Log.Info($"portal: not registered as {Package.AppId} ({ex.Message})"); return false; }
    }

    static string DataHome => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    static string Entry => Path.Combine(DataHome, "applications", Package.AppId + ".desktop");
    // one of a copy that is gone is as good as none: the portal turns it down
    static bool HasEntry => File.Exists(Entry) && !(Package.MayReplace(Entry) && !File.ReadAllText(Entry).Contains($"TryExec={Package.Launcher}\n", StringComparison.Ordinal)) || (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share").Split(':').Any(p => File.Exists(Path.Combine(p, "applications", Package.AppId + ".desktop")));

    /// <summary>
    /// Shortcuts belong to an app the desktop knows by its .desktop file. Ours is called convertino.desktop, which won't do
    /// (<see cref="Package.AppId"/>), so where no package brought one, a second, hidden one is written the first time it is needed.
    /// </summary>
    public static async Task Introduce()
    {
        if (await Connect() == null || _known) return;
        if (!HasEntry)
        {
            var exe = Package.Launcher;
            Directory.CreateDirectory(Path.GetDirectoryName(Entry)!);
            File.WriteAllText(Entry, $"""
                [Desktop Entry]
                Type=Application
                Name=Convertino
                Exec="{exe}"
                TryExec={exe}
                Icon=convertino
                NoDisplay=true

                """);
        }
        // a connection that has already asked for something can't be introduced any more; the portal may take a moment to see the file
        for (int i = 0; i < 6 && !_known; i++)
        {
            _bus?.Dispose();
            _bus = null;
            if (i > 0) await Task.Delay(400);
            await Connect();
        }
    }

    /// <summary>The portal was restarted: it has forgotten who we are, and tells a connection only once.</summary>
    public static async Task Forget()
    {
        await Gate.WaitAsync();
        try
        {
            _bus?.Dispose();
            (_bus, _known) = (null, false);
        }
        finally { Gate.Release(); }
    }

    public delegate void Write(ref MessageWriter w);

    static MessageBuffer Message(DBusConnection bus, string iface, string method, string signature, Write write)
    {
        var w = bus.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(Bus, Root, iface, method, signature);
            write(ref w);
            return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }

    /// <summary>The version of a portal interface, 0 when this desktop has none.</summary>
    public static async Task<uint> Version(string iface)
    {
        try
        {
            if (await Connect() is not { } bus) return 0;
            return await bus.CallMethodAsync(Message(bus, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString(iface); w.WriteString("version"); }),
                (m, _) => m.GetBodyReader().ReadVariantValue().GetUInt32()).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) { Log.Info($"portal: {iface} isn't there ({ex.Message})"); return 0; }
    }

    /// <summary>
    /// Call a method that answers through a Request object. The answer is listened for first, at the address the portal
    /// makes from our name and token. Null: the user said no.
    /// </summary>
    public static async Task<Dictionary<string, VariantValue>?> Ask(string iface, string method, string signature, Func<Dictionary<string, VariantValue>, Write> write, Dictionary<string, VariantValue> options, TimeSpan patience)
    {
        var bus = await Connect() ?? throw new IOException(L.En("The desktop portal doesn't answer"));
        var token = $"convertino{Interlocked.Increment(ref _token)}";
        options["handle_token"] = token;
        var path = $"{Root}/request/{bus.UniqueName!.TrimStart(':').Replace('.', '_')}/{token}";
        var answer = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = Bus, Path = path, Interface = "org.freedesktop.portal.Request", Member = "Response" },
            (m, _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue()); },
            (Notification<(uint, Dictionary<string, VariantValue>)> n) => { if (n.HasValue) answer.TrySetResult(n.Value); else if (n.Exception != null) answer.TrySetException(n.Exception); }, false);
        await bus.CallMethodAsync(Message(bus, iface, method, signature, write(options)));
        var (code, results) = await answer.Task.WaitAsync(patience);
        return code switch { 0 => results, 1 => null, _ => throw new IOException(L.En("The desktop portal couldn't do it")) };
    }

    public static async Task Call(string iface, string method, string signature, Write write)
    {
        var bus = await Connect() ?? throw new IOException(L.En("The desktop portal doesn't answer"));
        await bus.CallMethodAsync(Message(bus, iface, method, signature, write)).WaitAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>The desktop's own screenshot window. The picture's path, or null when the user closed it.</summary>
    public static async Task<string?> Screenshot()
    {
        var r = await Ask("org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}", o => (ref MessageWriter w) => { w.WriteString(""); w.WriteDictionary(o); },
            new() { ["interactive"] = true, ["modal"] = true }, TimeSpan.FromMinutes(3));
        return r != null && r.TryGetValue("uri", out var u) && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;
    }

    /// <summary>Show a file in its folder. The portal takes an open file, so it can tell which one is meant from inside a sandbox.</summary>
    public static async Task<bool> Reveal(string path)
    {
        try
        {
            if (await Version("org.freedesktop.portal.OpenURI") < 3) return false;
            using var fd = Open(path);
            if (fd.IsInvalid) return false;
            await Ask("org.freedesktop.portal.OpenURI", "OpenDirectory", "sha{sv}", o => (ref MessageWriter w) => { w.WriteString(""); w.WriteHandle(fd); w.WriteDictionary(o); }, [], TimeSpan.FromSeconds(20));
            return true;
        }
        catch (Exception ex) { Log.Info($"portal: OpenDirectory {ex.Message}"); return false; }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)] static extern int COpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    static SafeFileHandle Open(string path) => new(COpen(path, 0x80000 /* O_RDONLY | O_CLOEXEC */), true);

    /// <summary>Start at login, for a Flatpak: its own autostart folder is one the desktop never looks into.</summary>
    public static async Task Autostart(bool on)
    {
        try
        {
            var r = await Ask("org.freedesktop.portal.Background", "RequestBackground", "sa{sv}", o => (ref MessageWriter w) => { w.WriteString(""); w.WriteDictionary(o); },
                new() { ["reason"] = L.T("Convertino waits in the background for a drag or a shortcut"), ["autostart"] = on, ["commandline"] = VariantValue.Array(new[] { "convertino" }) }, TimeSpan.FromMinutes(3));
            Log.Info($"portal: start at login {(on ? "on" : "off")}: {(r != null && r.TryGetValue("autostart", out var a) ? a.GetBool() : "refused")}");
        }
        catch (Exception ex) { Log.Info($"portal: start at login: {ex.Message}"); }
    }
}
