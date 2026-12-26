using Convertino.Services;
using Convertino.Ui;
using Tmds.DBus.Protocol;

namespace Convertino.Wayland;

/// <summary>
/// Global shortcuts where the desktop hands them out: the GlobalShortcuts portal (KDE, GNOME 48 and later, Hyprland).
/// The desktop asks the user, may give other keys than we wished for, and remembers; so this binds only after a yes in our
/// own window, and the panel shows the keys the desktop says. On Hyprland the keys are written into its config by hand.
/// Until then, and where there is no such portal, <paramref name="x11"/>'s grabs are kept: they work while an X11 window has the keyboard.
/// </summary>
public sealed class PortalHotkeys(Action<Action> post, IHotkeys? x11) : IHotkeys
{
    const string Iface = "org.freedesktop.portal.GlobalShortcuts";
    readonly Dictionary<string, (Hotkey Key, Action Run)> _wanted = [];
    readonly Dictionary<string, string> _shown = [];
    string? _session;
    IDisposable? _pressed, _changed, _owner;
    bool _queued, _busy;

    /// <summary>The interface's version here, 0 for none.</summary>
    public uint Version { get; private set; }
    /// <summary>The desktop answered and gave us our shortcuts.</summary>
    public bool Bound => _session != null;
    public event Action? Changed;

    public async Task<bool> Find() => (Version = await Portal.Version(Iface)) > 0;

    static string Id(Hotkey key) => key == Settings.Current.CaptureKey ? "capture" : key == Settings.Current.RecordKey ? "record" : "clipboard";

    public string? Register(Hotkey key, Action action)
    {
        if (!Settings.Current.PortalShortcuts || Version == 0) return x11?.Register(key, action);
        _wanted[Id(key)] = (key, action);
        if (_queued || _session != null) return null;
        _queued = true;
        post(() => { _queued = false; _ = Bind(); });
        return null;
    }

    public void Clear() { _wanted.Clear(); x11?.Clear(); }

    public string? Shown(string id) => _shown.GetValueOrDefault(id);

    /// <summary>"LOGO+SHIFT+x", the way the shortcuts specification writes them.</summary>
    internal static string Trigger(Hotkey k) => string.Concat(
        k.Mods.HasFlag(HotMods.Super) ? "LOGO+" : "", k.Mods.HasFlag(HotMods.Ctrl) ? "CTRL+" : "", k.Mods.HasFlag(HotMods.Alt) ? "ALT+" : "", k.Mods.HasFlag(HotMods.Shift) ? "SHIFT+" : "",
        k.Key.Length == 1 ? k.Key.ToLowerInvariant() : k.Key);

    /// <summary>Ask the desktop for our shortcuts. It shows its window only for ones it doesn't know yet. Null: fine; otherwise why not.</summary>
    public async Task<string?> Bind()
    {
        if (_busy || _session != null) return null;
        _busy = true;
        try
        {
            if (Version == 0) return L.En("this desktop has no global shortcuts for apps");
            await Portal.Introduce();
            var bus = await Portal.Connect();
            var made = await Portal.Ask(Iface, "CreateSession", "a{sv}", o => (ref MessageWriter w) => w.WriteDictionary(o), new() { ["session_handle_token"] = "convertino" + Environment.TickCount64 }, TimeSpan.FromSeconds(30));
            if (made == null || !made.TryGetValue("session_handle", out var h)) return L.En("the desktop refused");
            var session = h.Type == VariantValueType.ObjectPath ? h.GetObjectPathAsString() : h.GetString();
            _pressed?.Dispose();
            _changed?.Dispose();
            _pressed = await bus!.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.portal.Desktop", Interface = Iface, Member = "Activated" },
                (m, _) => { var r = m.GetBodyReader(); return (r.ReadObjectPathAsString(), r.ReadString()); },
                (Notification<(string Session, string Id)> n) => { if (n.HasValue && n.Value.Session == session) { var id = n.Value.Id; post(() => { Log.Info($"shortcut {id} (portal)"); if (_wanted.TryGetValue(id, out var k)) k.Run(); }); } }, false);
            _changed = await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.portal.Desktop", Interface = Iface, Member = "ShortcutsChanged" },
                (m, _) => { var r = m.GetBodyReader(); var at = r.ReadObjectPathAsString(); return (at, List(ref r)); },
                (Notification<(string Session, Dictionary<string, string> Keys)> n) => { if (n.HasValue && n.Value.Session == session) { var keys = n.Value.Keys; post(() => Show(keys)); } }, false);
            _owner?.Dispose();
            _owner = await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = "org.freedesktop.portal.Desktop" },
                (m, _) => { var r = m.GetBodyReader(); r.ReadString(); return r.ReadString(); },
                (Notification<string> n) => { if (n.HasValue && n.Value.Length > 0) post(() => { if (_session == session) _ = Again(); }); }, false);
            var s = Settings.Current;
            Dictionary<string, VariantValue>? bound = null;
            try
            {
                bound = await Portal.Ask(Iface, "BindShortcuts", "oa(sa{sv})sa{sv}", o => (ref MessageWriter w) =>
                {
                    w.WriteObjectPath(session);
                    var a = w.WriteArrayStart(DBusType.Struct);
                    foreach (var (id, text, key) in new[] { ("clipboard", L.T("Flower for the clipboard"), s.ClipboardKey), ("capture", L.T("Capture an area"), s.CaptureKey), ("record", L.T("Record an area"), s.RecordKey) })
                    {
                        w.WriteStructureStart();
                        w.WriteString(id);
                        w.WriteDictionary(new Dictionary<string, VariantValue> { ["description"] = text, ["preferred_trigger"] = Trigger(key) });
                    }
                    w.WriteArrayEnd(a);
                    w.WriteString("");
                    w.WriteDictionary(o);
                }, [], TimeSpan.FromMinutes(10));
            }
            catch (IOException ex) { Log.Info($"portal: BindShortcuts {ex.Message}"); }
            // GNOME 48's portal answers with a number it never set, also after a yes: what it lists is what counts
            if (bound?.ContainsKey("shortcuts") != true)
                bound = await Portal.Ask(Iface, "ListShortcuts", "oa{sv}", o => (ref MessageWriter w) => { w.WriteObjectPath(session); w.WriteDictionary(o); }, [], TimeSpan.FromSeconds(20));
            if (bound == null || !bound.TryGetValue("shortcuts", out var given) || given.Count == 0) { await Close(session); return L.En("nothing was set up"); }
            _session = session;
            Show(List(given));
            Log.Info("shortcuts from the desktop: " + string.Join(", ", _shown.Select(k => $"{k.Key}={k.Value}")));
            return null;
        }
        catch (Exception ex) { Log.Error("portal shortcuts", ex); return L.En("the desktop refused"); }
        finally { _busy = false; }
    }

    /// <summary>The portal went away (an update, a crash) and our session with it: ask the next one. It knows our keys and shows no window.</summary>
    async Task Again()
    {
        var old = _session!;
        _session = null;
        Log.Info("portal: gone, asking for the shortcuts again");
        foreach (var wait in new[] { 1, 3, 10, 30, 120 })
        {
            await Task.Delay(TimeSpan.FromSeconds(wait));
            if (_session != null || !Settings.Current.PortalShortcuts) return;
            await Portal.Forget();
            // GNOME's half of the portal is a process of its own: when it stayed, it holds our keys for the session nobody hears any more
            if (Session.Kind == Session.Desktop.Gnome) await Close(old, "org.freedesktop.impl.portal.desktop.gnome", "org.freedesktop.impl.portal.Session");
            if (await Find() && await Bind() == null && _session != null) return;
        }
        post(() => { _shown.Clear(); Changed?.Invoke(); });
    }

    /// <summary>The desktop's own window for changing the keys (portal version 2); false when it has none.</summary>
    public async Task<bool> Configure()
    {
        if (Version < 2 || _session is not { } session) return false;
        try
        {
            await Portal.Call(Iface, "ConfigureShortcuts", "osa{sv}", (ref MessageWriter w) => { w.WriteObjectPath(session); w.WriteString(""); w.WriteDictionary(new Dictionary<string, VariantValue>()); });
            return true;
        }
        catch (Exception ex) { Log.Info($"portal: ConfigureShortcuts {ex.Message}"); return false; }
    }

    static async Task Close(string session, string at = "org.freedesktop.portal.Desktop", string iface = "org.freedesktop.portal.Session")
    {
        try
        {
            if (await Portal.Connect() is not { } bus) return;
            MessageBuffer m;
            using (var w = bus.GetMessageWriter())
            {
                w.WriteMethodCallHeader(at, session, iface, "Close", null);
                m = w.CreateMessage();
            }
            await bus.CallMethodAsync(m);
        }
        catch (Exception ex) { Log.Info($"portal: session close {ex.Message}"); }
    }

    void Show(Dictionary<string, string> keys)
    {
        _shown.Clear();
        // KDE says "Meta+Shift+X", GNOME "Press <Shift><Super>x"
        foreach (var (id, k) in keys) _shown[id] = k.StartsWith("Press <", StringComparison.Ordinal) ? string.Join('+', k[6..].Split(['<', '>'], StringSplitOptions.RemoveEmptyEntries).Select(p => p.Length == 1 ? p.ToUpperInvariant() : p)) : k;
        Changed?.Invoke();
    }

    // a(sa{sv}): the id and, among the rest, the keys in words
    static Dictionary<string, string> List(ref Reader r)
    {
        var d = new Dictionary<string, string>();
        var end = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(end))
        {
            r.AlignStruct();
            var id = r.ReadString();
            d[id] = r.ReadDictionaryOfStringToVariantValue().TryGetValue("trigger_description", out var t) ? t.GetString() : "";
        }
        return d;
    }

    static Dictionary<string, string> List(VariantValue list)
    {
        var d = new Dictionary<string, string>();
        for (int i = 0; i < list.Count; i++)
        {
            var one = list.GetItem(i);
            var about = one.GetItem(1).GetDictionary<string, VariantValue>();
            d[one.GetItem(0).GetString()] = about.TryGetValue("trigger_description", out var t) ? t.GetString() : "";
        }
        return d;
    }
}
