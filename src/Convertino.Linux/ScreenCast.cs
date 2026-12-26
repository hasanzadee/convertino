using System.Diagnostics;
using System.Runtime.InteropServices;
using Convertino.Services;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace Convertino;

/// <summary>
/// Recording on Wayland, where no program may read the screen: the desktop's ScreenCast portal asks the user for a screen
/// or a window and hands out a PipeWire stream, which the user's own GStreamer turns into plain pictures. Its connection
/// is the permission: closing it ends the cast and the sign the desktop shows for it.
/// </summary>
sealed class ScreenCast : IScreenSource
{
    const string Bus = "org.freedesktop.portal.Desktop", Root = "/org/freedesktop/portal/desktop", Iface = "org.freedesktop.portal.ScreenCast";
    [DllImport("libc", SetLastError = true)] static extern int fcntl(int fd, int command, int value);

    readonly DBusConnection _bus;
    readonly ObjectPath _session;
    Process? _p;
    Thread? _thread;
    readonly object _gate = new();
    readonly ManualResetEventSlim _first = new(false);
    /// <summary>A picture as it came: Y, U and V planes, each as large as the picture.</summary>
    sealed record Planes(int W, int H, byte[] Data);
    Planes? _new;
    byte[]? _spare;
    volatile bool _fresh, _end, _ended;
    string _err = "";

    public int Width { get; private set; }
    public int Height { get; private set; }

    static string? Launch => Paths.Which("gst-launch-1.0");

    /// <summary>Null when this desktop and computer can do it, otherwise why not (stored text).</summary>
    public static async Task<string?> Problem()
    {
        var need = L.En("Recording the screen on Wayland needs GStreamer with its PipeWire plugin (gstreamer1.0-tools, gstreamer1.0-plugins-good and gstreamer1.0-pipewire, or your distribution's names for them)");
        if (Launch == null) return need;
        try
        {
            if (Paths.Which("gst-inspect-1.0") is { } inspect) foreach (var part in new[] { "pipewiresrc", "y4menc", "videoconvert" })
            {
                using var p = Process.Start(new ProcessStartInfo(inspect, part) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
                p.ErrorDataReceived += (_, _) => { };
                p.BeginErrorReadLine();
                await p.StandardOutput.ReadToEndAsync();
                await p.WaitForExitAsync();
                if (p.ExitCode != 0) return need;
            }
            if (DBusAddress.Session is not { } address) return L.En("This desktop has no way for programs to record the screen (its ScreenCast portal is missing)");
            using var bus = new DBusConnection(new DBusConnectionOptions(address));
            await bus.ConnectAsync();
            if (await Property(bus, "version") == 0) return L.En("This desktop has no way for programs to record the screen (its ScreenCast portal is missing)");
            return null;
        }
        catch (Exception ex) { Log.Info($"screencast: {ex.Message}"); return L.En("This desktop has no way for programs to record the screen (its ScreenCast portal is missing)"); }
    }

    static async Task<uint> Property(DBusConnection bus, string name)
    {
        try
        {
            return await bus.CallMethodAsync(Message(bus, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString(Iface); w.WriteString(name); }),
                (m, _) => m.GetBodyReader().ReadVariantValue().GetUInt32()).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (DBusExceptionBase ex) { Log.Info($"screencast: {name}: {ex.Message}"); return 0; }
    }

    delegate void Write(ref MessageWriter w);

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

    /// <summary>Portal methods answer later, through an object whose address follows from our name and token.</summary>
    static async Task<Dictionary<string, VariantValue>> Ask(DBusConnection bus, string method, string signature, Func<Dictionary<string, VariantValue>, Write> write, Dictionary<string, VariantValue> options)
    {
        var token = "convertino" + Guid.NewGuid().ToString("N");
        options["handle_token"] = token;
        var path = $"{Root}/request/{bus.UniqueName!.TrimStart(':').Replace('.', '_')}/{token}";
        var answer = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = Bus, Path = path, Interface = "org.freedesktop.portal.Request", Member = "Response" },
            (m, _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue()); },
            (Notification<(uint, Dictionary<string, VariantValue>)> n) => { if (n.HasValue) answer.TrySetResult(n.Value); else if (n.Exception != null) answer.TrySetException(n.Exception); }, false);
        await bus.CallMethodAsync(Message(bus, Iface, method, signature, write(options)));
        // the user may take a while to choose
        var (code, results) = await answer.Task.WaitAsync(TimeSpan.FromMinutes(5));
        return code switch { 0 => results, 1 => throw new OperationCanceledException(), _ => throw new IOException(L.En("The desktop couldn't share the screen")) };
    }

    /// <summary>Lets the user choose and waits for the first picture. Not for the thread of the windows.</summary>
    public static ScreenCast Open(bool pointer) => Choose(pointer).GetAwaiter().GetResult();

    static async Task<ScreenCast> Choose(bool pointer)
    {
        var bus = new DBusConnection(new DBusConnectionOptions(DBusAddress.Session!));
        try
        {
            await bus.ConnectAsync();
            var made = await Ask(bus, "CreateSession", "a{sv}", o => (ref MessageWriter w) => w.WriteDictionary(o), new() { ["session_handle_token"] = "convertino" + Guid.NewGuid().ToString("N") });
            // text by the letter of the interface, an object path from some
            var handle = made["session_handle"];
            var session = new ObjectPath(handle.Type == VariantValueType.ObjectPath ? handle.GetObjectPathAsString() : handle.GetString());
            const uint monitor = 1, window = 2, hidden = 1, embedded = 2;
            uint kinds = await Property(bus, "AvailableSourceTypes") & (monitor | window), modes = await Property(bus, "AvailableCursorModes");
            var options = new Dictionary<string, VariantValue> { ["types"] = kinds == 0 ? monitor : kinds, ["multiple"] = false };
            uint mode = pointer ? embedded : hidden;
            if ((modes & mode) != 0) options["cursor_mode"] = mode;
            await Ask(bus, "SelectSources", "oa{sv}", o => (ref MessageWriter w) => { w.WriteObjectPath(session); w.WriteDictionary(o); }, options);
            var started = await Ask(bus, "Start", "osa{sv}", o => (ref MessageWriter w) => { w.WriteObjectPath(session); w.WriteString(""); w.WriteDictionary(o); }, []);
            if (!started.TryGetValue("streams", out var streams) || streams.Count == 0) throw new IOException(L.En("The desktop couldn't share the screen"));
            uint node = streams.GetItem(0).GetItem(0).GetUInt32();
            var cast = new ScreenCast(bus, session);
            try { await cast.Run(node); return cast; }
            catch { cast.Dispose(); throw; }
        }
        catch { bus.Dispose(); throw; }
    }

    ScreenCast(DBusConnection bus, ObjectPath session) => (_bus, _session) = (bus, session);

    /// <summary>GStreamer reading the stream over a connection of its own, which it inherits from us.</summary>
    async Task<Process> Gst(uint node, params string[] rest)
    {
        using var fd = await _bus.CallMethodAsync(Message(_bus, Iface, "OpenPipeWireRemote", "oa{sv}", (ref MessageWriter w) => { w.WriteObjectPath(_session); w.WriteDictionary(new Dictionary<string, VariantValue>()); }),
            (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()) ?? throw new IOException(L.En("The desktop couldn't share the screen"));
        int n = (int)fd.DangerousGetHandle();
        const int setFlags = 2, closeOnExec = 1;
        fcntl(n, setFlags, 0);
        try
        {
            var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            // the shell only waits: our end of its input closes when we end, however that happens, and nothing goes on reading the screen
            const string tied = "\"$@\" </dev/null & p=$!; exec >/dev/null 2>&1; cat; kill -9 $p";
            foreach (var a in (string[])["-c", tied, "convertino", Launch!, "-q", "pipewiresrc", $"fd={n}", $"path={node}", "always-copy=true", "!", .. rest, "!", "fdsink", "fd=1", "sync=false"]) psi.ArgumentList.Add(a);
            var p = Process.Start(psi)!;
            p.ErrorDataReceived += (_, e) => { if (e.Data != null && _err.Length < 500) _err += e.Data + " "; };
            p.BeginErrorReadLine();
            return p;
        }
        finally { fcntl(n, setFlags, closeOnExec); }
    }

    /// <summary>
    /// One reading of the stream, since a desktop may end it when its first reader leaves. Y4M says how large its pictures
    /// are, which nobody knows before (the portal's size is the one before scaling), and says it again when a window is resized.
    /// </summary>
    async Task Run(uint node)
    {
        var p = _p = await Gst(node, "queue", "leaky=downstream", "max-size-buffers=2", "!", "videoconvert", "!", "video/x-raw,format=Y444,colorimetry=bt709", "!", "y4menc");
        _thread = new Thread(() => Listen(p.StandardOutput.BaseStream)) { IsBackground = true, Name = "Convertino screencast" };
        _thread.Start();
        bool came = await Task.Run(() => _first.Wait(20_000));
        lock (_gate)
        {
            if (!came || _new == null)
            {
                Log.Info("screencast: gstreamer said " + _err);
                throw new IOException(L.En("No picture came from the desktop"));
            }
            (Width, Height) = (Recorder.Even(_new.W), Recorder.Even(_new.H));
        }
        Log.Info($"screencast: {Width}×{Height}");
    }

    void Listen(Stream from)
    {
        try
        {
            using var s = new BufferedStream(from, 1 << 16);
            int w = 0, h = 0;
            while (!_end)
            {
                var line = Line(s);
                if (line.StartsWith("YUV4MPEG2 ", StringComparison.Ordinal))
                {
                    (w, h) = (0, 0);
                    foreach (var word in line.Split(' '))
                    {
                        if (word.StartsWith('W')) int.TryParse(word.AsSpan(1), out w);
                        if (word.StartsWith('H')) int.TryParse(word.AsSpan(1), out h);
                    }
                    if (!line.Contains(" C444") || w is < 32 or > 16384 || h is < 32 or > 16384) throw new InvalidDataException(line);
                    continue;
                }
                if (w == 0 || !line.StartsWith("FRAME", StringComparison.Ordinal)) throw new InvalidDataException("not a picture");
                byte[]? data;
                lock (_gate) (data, _spare) = (_spare, null);
                if (data?.Length != w * h * 3) data = new byte[w * h * 3];
                s.ReadExactly(data);
                lock (_gate) { _spare = _new?.Data; _new = new Planes(w, h, data); _fresh = true; }
                _first.Set();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or InvalidDataException) { if (!_end) Log.Info($"screencast ended ({ex.Message}) {_err}"); }
        finally { _ended = true; _first.Set(); }
    }

    static string Line(Stream s)
    {
        var text = new System.Text.StringBuilder();
        for (int c; (c = s.ReadByte()) != '\n'; text.Append((char)c))
        {
            if (c < 0) throw new EndOfStreamException();
            if (text.Length > 300) throw new InvalidDataException("no line");
        }
        return text.ToString();
    }

    public bool Ended => _ended;

    public bool Grab(byte[] bgra)
    {
        lock (_gate)
        {
            if (!_fresh || _new is not { } p) return false;
            ToBgra(p, bgra, Width, Height);
            _fresh = false;
            return true;
        }
    }

    /// <summary>BT.709 to BGRA. A window that has another size by now is fitted, with black around it, into the size it began with.</summary>
    static void ToBgra(Planes p, byte[] bgra, int width, int height)
    {
        // an odd last row or column is left out, not squeezed in
        bool same = Recorder.Even(p.W) == width && Recorder.Even(p.H) == height;
        double scale = same ? 1 : Math.Min((double)width / p.W, (double)height / p.H);
        int w = same ? width : Math.Clamp((int)(p.W * scale), 1, width), h = same ? height : Math.Clamp((int)(p.H * scale), 1, height);
        int left = (width - w) / 2, top = (height - h) / 2, plane = p.W * p.H;
        if (!same) for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (0, 0, 0, 255);
        var data = p.Data;
        Parallel.For(0, h, y =>
        {
            int row = (same ? y : Math.Min(p.H - 1, (int)(y / scale))) * p.W, at = ((top + y) * width + left) * 4;
            for (int x = 0; x < w; x++, at += 4)
            {
                int i = row + (same ? x : Math.Min(p.W - 1, (int)(x / scale)));
                int c = 76309 * (data[i] - 16) + 32768, u = data[plane + i] - 128, v = data[2 * plane + i] - 128;
                bgra[at] = (byte)Math.Clamp((c + 138438 * u) >> 16, 0, 255);
                bgra[at + 1] = (byte)Math.Clamp((c - 13975 * u - 34925 * v) >> 16, 0, 255);
                bgra[at + 2] = (byte)Math.Clamp((c + 117489 * v) >> 16, 0, 255);
                bgra[at + 3] = 255;
            }
        });
    }

    public void Dispose()
    {
        _end = true;
        if (_p is { } p)
        {
            try { p.Kill(true); p.WaitForExit(3000); } catch (InvalidOperationException) { }
            _thread?.Join(3000);
            p.Dispose();
        }
        _bus.Dispose();
    }
}
