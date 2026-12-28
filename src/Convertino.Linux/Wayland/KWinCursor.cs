using Convertino.Services;
using Tmds.DBus.Protocol;

namespace Convertino.Wayland;

/// <summary>
/// Where the pointer is, from KWin itself. A new window under a resting pointer isn't told about it there until the mouse
/// moves, so X11 keeps the old place. KWin runs small scripts for its user; this one sends the position back to us.
/// </summary>
static class KWinCursor
{
    const string Name = "convertino-pointer", At = "/convertino/pointer", Iface = "io.github.hasanzadee.Convertino";
    static readonly SemaphoreSlim Gate = new(1, 1);
    static bool _refused;

    /// <summary>The pointer and the size of the desktop, in KWin's units; null when it can't be asked (other desktop, sandbox, older KWin).</summary>
    public static async Task<(double X, double Y, double Width)?> Ask()
    {
        if (_refused || Session.Kind != Session.Desktop.Kde || Package.Flatpak) return null;
        await Gate.WaitAsync();
        var file = Path.Combine(Paths.AppData, "pointer.js");
        try
        {
            if (await Portal.Connect() is not { } bus) return null;
            var said = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bus.AddMethodHandler(new Ear(said));
            try
            {
                File.WriteAllText(file, $"callDBus('{bus.UniqueName}', '{At}', '{Iface}', 'At', workspace.cursorPos.x + ' ' + workspace.cursorPos.y + ' ' + workspace.virtualScreenSize.width);");
                await Call(bus, "/Scripting", "org.kde.kwin.Scripting", "unloadScript", "s", (ref MessageWriter w) => w.WriteString(Name)); // one left by a crash
                await Call(bus, "/Scripting", "org.kde.kwin.Scripting", "loadScript", "ss", (ref MessageWriter w) => { w.WriteString(file); w.WriteString(Name); });
                await Call(bus, "/Scripting", "org.kde.kwin.Scripting", "start", null, null);
                var p = (await said.Task.WaitAsync(TimeSpan.FromMilliseconds(400))).Split(' ').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                return p is [var x, var y, > 0 and var width] ? (x, y, width) : null;
            }
            finally
            {
                bus.RemoveMethodHandler(At);
                await Call(bus, "/Scripting", "org.kde.kwin.Scripting", "unloadScript", "s", (ref MessageWriter w) => w.WriteString(Name));
            }
        }
        catch (Exception ex) { Log.Info($"kwin pointer: {ex.Message}"); _refused = ex is not TimeoutException; return null; }
        finally { try { File.Delete(file); } catch { } Gate.Release(); }
    }

    static async Task Call(DBusConnection bus, string path, string iface, string method, string? signature, Portal.Write? write)
    {
        MessageBuffer Make()
        {
            var w = bus.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader("org.kde.KWin", path, iface, method, signature);
                write?.Invoke(ref w);
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
        await bus.CallMethodAsync(Make()).WaitAsync(TimeSpan.FromSeconds(1));
    }

    sealed class Ear(TaskCompletionSource<string> said) : IPathMethodHandler
    {
        public string Path => At;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.Request.InterfaceAsString == Iface && context.Request.MemberAsString == "At" && context.Request.SignatureAsString == "s")
            {
                said.TrySetResult(context.Request.GetBodyReader().ReadString());
                using var w = context.CreateReplyWriter(null);
                context.Reply(w.CreateMessage());
            }
            return default;
        }
    }
}
