using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Convertino.Editors;
using Convertino.Native;
using Convertino.Overlay;
using Convertino.Services;
using Convertino.Ui;
using Convertino.Wayland;

namespace Convertino;

public sealed class App : Application
{
    public static string[] StartupMenu = [];
    /// <summary>A Flatpak was given files it can't see.</summary>
    public static string[] StartupHidden = [];
    /// <summary>"convertino menu --shelf": open the shelf, with StartupMenu on it.</summary>
    public static bool StartupShelf;
    /// <summary>"clip" or "capture" from "convertino menu --clipboard / --capture" when it started the app.</summary>
    public static string? StartupVerb;
    X11Input? _input;
    OverlayController? _overlay;
    X11Hotkeys? _hotkeys;
    DropTab? _tab;
    ClipShortcuts? _shortcuts;
    TrayIcon? _tray;
    // one menu for the app's lifetime, refilled by BuildTray (the macOS exporter refuses a second one; keep them alike)
    readonly NativeMenu _menu = new();
    TrayPanel? _panel;
    Socket? _server;

    public override void Initialize()
    {
        // platform integrations read the application name from here (macOS showed "Avalonia" without it)
        Name = "Convertino";
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => { JobQueue.Shutdown(); RecordSession.FinishNow(); _hotkeys?.Dispose(); _input?.Dispose(); if (_server != null) { _server.Dispose(); try { File.Delete(Ipc.SocketPath); } catch { } } };
        }

        Settings.Load();
        Skin.Apply(Settings.Current.Theme);
        RequestedThemeVariant = Skin.Current.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        Skin.Changed += () => RequestedThemeVariant = Skin.Current.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        var platform = (LinuxPlatform)Platform.Current;
        platform.Ui = new LinuxJobUi();
        LinuxPlatform.Editors = EditorHost.ById;
        Images.WarmUp();
        Task.Run(Renames.Recover); // a rename the power cut in half
        Task.Run(Services.Llama.Sweep); // a model left running when the app was killed
        Task.Run(() => { HalfMade.Sweep(); Recordings.Recover((title, text) => Dispatcher.UIThread.Post(() => ClipShortcuts.Card(title, text, "record"))); }); // a recording it cut short

        _input = new X11Input(a => Dispatcher.UIThread.Post(a));
        bool x11 = _input.Start();
        if (!x11) { _input = null; Log.Info("no X display — drag+Shift disabled, menu mode only"); }
        else Session.Detect(_input.Display);
        Action<Window>? unmanaged = null;
        if (_input != null)
        {
            var display = _input.Display;
            // toasts and the panel: no window-manager frame or focus, exact position, above everything
            unmanaged = w => { if (w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.OverrideRedirect(display, h); };
            Toasts.Prepare = unmanaged;
        }
        _overlay = new OverlayController(_input) { Under = Session.Wayland ? new Underlay(_input!) : null };
        if (_overlay.Under is { } under) LinuxPlatform.BeforeClipboard = () => Dispatcher.UIThread.InvokeAsync(() => under.Open(focus: true));
        LinuxPlatform.ClipboardHost = _overlay.Host;
        Toasts.ScreensHost = _overlay.Host;
        var photo = Environment.GetEnvironmentVariable("CONVERTINO_PHOTO_SNAPSHOT");
        ShelfWindow.Flower = files => _overlay.Menu(files);
        ShelfWindow.Unseen = Reach.Card;
        var handy = Environment.GetEnvironmentVariable("CONVERTINO_HANDY_SELFTEST");
        bool selftest = (Environment.GetEnvironmentVariable("CONVERTINO_EDIT_SELFTEST") ?? Environment.GetEnvironmentVariable("CONVERTINO_PDF_SELFTEST")) is { Length: > 0 }
            || Environment.GetEnvironmentVariable("CONVERTINO_MEDIA_SNAPSHOT") is { Length: > 0 } || handy is { Length: > 0 } || photo is { Length: > 0 };
        if (!selftest)
        {
            // no drag needed: the clipboard's flower and an area capture, on global shortcuts (XGrabKey; under
            // XWayland only while an X11 window has focus, so "convertino menu --clipboard" is there to bind too)
            var overlay = _overlay;
            if (_input != null)
            {
                _hotkeys = new X11Hotkeys(a => Dispatcher.UIThread.Post(a));
                if (!_hotkeys.Start()) _hotkeys = null;
                _input.Escape += () => { RegionCapture.Active?.Cancel(); RecordSession.Active?.Escape(); };
            }
            var capInput = _input;
            LinuxRecording.Set(_input, overlay.Host, unmanaged);
            var portal = Session.Wayland ? new PortalHotkeys(a => Dispatcher.UIThread.Post(a), _hotkeys) : null;
            if (portal != null)
            {
                _tab = new DropTab(_input!, overlay) { Clicked = TogglePanel };
                WaylandGuide.Shortcuts = portal;
                WaylandGuide.TabChanged = TrayPanel.TabChanged = _tab.Apply;
                Hotkey.SettingsChanged += _tab.Apply;
            }
            _shortcuts = new ClipShortcuts((IHotkeys?)portal ?? _hotkeys, overlay.Open, () => RegionCapture.Run(capInput, overlay.Host, unmanaged), overlay.CloseIfOpen) { Change = portal != null ? () => WaylandGuide.Open() : null, NoFlower = overlay.Under is { } layer ? () => layer.Release() : null };
            if (portal != null) _ = FindShortcuts(portal);
        }
        if (!selftest)
        {
            var input = _input;
            _panel = new TrayPanel { Pointer = input != null ? () => input.Pointer : null, Thumbnail = LinuxPlatform.Thumbnail };
            _panel.SettingsChanged += BuildTray;
            RecordSession.ActiveChanged += BuildTray;
            // on Wayland a window manager has to give it the keyboard, or neither Esc nor a click elsewhere would close it
            if (Session.Unmanaged(drag: false)) unmanaged?.Invoke(_panel);
            if (_overlay.Under is { } u)
            {
                _panel.Pointer = () => u.Pointer;
                u.Dismissed += _panel.HideAnimated;
                _panel.Reopen = () => OpenPanel();
                // a window of ours with a frame: the layer would lie above it and take its first click
                Window.WindowOpenedEvent.AddClassHandler(typeof(Window), (s, _) => { if (s is Window { ShowInTaskbar: true }) u.Dismiss(); });
            }
            if (input != null)
            {
                // it never has focus (override-redirect), so a click outside and Esc are seen globally
                input.ButtonDown += p => _panel.ClickAt(p);
                input.Escape += () => _panel.HideAnimated();
                // ... and a text box in it (a recipe's name) has to ask for the keyboard
                _panel.TakeKeyboard = w => { if (w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.Focus(input.Display, h); };
            }
            BuildTray();
            platform.SetAutostart(Settings.Current.LaunchAtStartup);
            StartIpc();
            _tab?.Apply();
            Watches.StartAll();
            JobQueue.AppStarted(); // batches a crash or a restart cut short: asks, starts nothing
            Upgraded.Watch(Restart);
        }
        Log.Info($"Convertino {Cli.Version} (Linux) started; session={Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")} x11={x11}");

        if (Environment.GetEnvironmentVariable("CONVERTINO_PDF_SELFTEST") is { Length: > 0 } pdfs)
        {
            Dispatcher.UIThread.Post(async () =>
            {
                Log.Info("DEV pdf windows: " + string.Join(" | ", await PdfEditors.DevShots(pdfs)));
                (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (photo is { Length: > 0 })
        {
            Dispatcher.UIThread.Post(async () =>
            {
                Skin.Apply(photo.Split('|')[3]);
                try { await EditorHost.Snapshot(photo); }
                catch (Exception ex) { Log.Error("photo snapshot", ex); }
                (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (handy is { Length: > 0 })
        {
            Dispatcher.UIThread.Post(async () =>
            {
                int code = 1;
                try { code = await DevHandy.SelfTest(Path.GetFullPath(handy)); }
                catch (Exception ex) { Console.WriteLine("FAIL " + ex); }
                (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(code);
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }
        if (Environment.GetEnvironmentVariable("CONVERTINO_EDIT_SELFTEST") is { Length: > 0 } st)
        {
            Dispatcher.UIThread.Post(async () =>
            {
                var r = await EditorHost.DevSaveAll(st);
                Log.Info("DEV editors: " + string.Join(" | ", r));
                (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }
        if (Environment.GetEnvironmentVariable("CONVERTINO_MEDIA_SNAPSHOT")?.Split('|') is [var shots, .. { Length: > 0 } videos])
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try { if (videos is ["record"]) await RecordBar.Snapshot(shots); else await MediaWindows.Snapshot(shots, videos); }
                catch (Exception ex) { Log.Error("DEV media", ex); }
                (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }
        if (Environment.GetEnvironmentVariable("CONVERTINO_WAYLAND_SNAPSHOT") is { Length: > 0 } guide)
            Dispatcher.UIThread.Post(async () => { try { await WaylandGuide.DevShots(guide); } catch (Exception ex) { Log.Error("wayland snapshot", ex); } (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(); });
        if (Environment.GetEnvironmentVariable("CONVERTINO_PIN") is { } pin && pin.Split(',') is [var px, var py])
            Dispatcher.UIThread.Post(() => _overlay.Pin(new ScreenPoint(int.Parse(px), int.Parse(py))), DispatcherPriority.Background);
        // CONVERTINO_PANEL=1 opens the tray panel at start, =demo with two weeks of made-up activity (screenshots), =langs also unfolds the languages
        if (Environment.GetEnvironmentVariable("CONVERTINO_PANEL") is { Length: > 0 } panel)
            Dispatcher.UIThread.Post(() => OpenPanel(panel is "demo" or "langs" ? Stats.Demo() : null, langs: panel == "langs"), DispatcherPriority.Background);
        if (StartupHidden.Length > 0) Dispatcher.UIThread.Post(() => Reach.Card(StartupHidden), DispatcherPriority.Background);
        else if (StartupShelf) Dispatcher.UIThread.Post(() => ToShelf(StartupMenu), DispatcherPriority.Background);
        else if (StartupMenu.Length > 0) Dispatcher.UIThread.Post(() => _overlay.Menu(StartupMenu), DispatcherPriority.Background);
        else if (StartupVerb != null) Dispatcher.UIThread.Post(() => Verb(StartupVerb), DispatcherPriority.Background);
        else if (!Settings.Current.FirstRunDone)
        {
            Settings.Current.FirstRunDone = true;
            Settings.Current.Save();
            if (!Session.Wayland)
            {
                var t = Toasts.Create(new ScreenPoint(0, 0));
                t.SetDone(L.T("Convertino is running"), L.T("Drag any file and {0} — the flower opens under your cursor.", Settings.Current.TriggerKey.Tap()), AppIcon.Render(84), null);
                Toasts.Show(t);
            }
        }
        // also for those who used Convertino before it could do this, but not on top of a flower they asked for
        if (Session.Wayland && !selftest && !Settings.Current.WaylandNoteDone && StartupMenu.Length == 0 && StartupVerb == null && !StartupShelf)
            Dispatcher.UIThread.Post(() => WaylandGuide.Open(), DispatcherPriority.Background);
        UpdateCards.Start();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The new version of this copy instead of this one. The socket and the keys are let go first: it takes them over at once.</summary>
    void Restart()
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
        _server?.Dispose();
        _server = null;
        // the new one takes over the queue's lock and what is left of a recording
        JobQueue.Shutdown();
        RecordSession.FinishNow();
        try
        {
            File.Delete(Ipc.SocketPath);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Package.Launcher) { UseShellExecute = false, WorkingDirectory = "/" });
        }
        catch (Exception ex) { Log.Error("restart", ex); }
        (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    /// <summary>On Wayland the pointer has to be asked for, and a click elsewhere caught (<see cref="Underlay"/>).</summary>
    async void OpenPanel(Stats? stats = null, bool langs = false)
    {
        if (_panel is not { } panel) return;
        if (_overlay?.Under is { } under)
        {
            await under.Open(focus: false);
            under.Keep(panel);
        }
        panel.Open(stats, langs);
    }

    void TogglePanel()
    {
        if (_panel is not { } panel) return;
        if (panel.IsVisible || _overlay?.Under == null) panel.Toggle(); else OpenPanel();
    }

    /// <summary>The portal is asked in the background (it may have to start first); then the shortcuts move over to it.</summary>
    static async Task FindShortcuts(PortalHotkeys portal)
    {
        if (await portal.Find()) Hotkey.Changed();
        Log.Info($"global shortcuts portal: {(portal.Version > 0 ? "version " + portal.Version : "none")}");
        WaylandGuide.Refresh();
    }

    // ---------- tray ----------

    void BuildTray()
    {
        var s = Settings.Current;
        var menu = _menu;
        menu.Items.Clear();
        NativeMenuItem Check(string header, bool value, Action<bool> set)
        {
            var it = new NativeMenuItem(header) { ToggleType = MenuItemToggleType.CheckBox, IsChecked = value };
            it.Click += (_, _) => { it.IsChecked = !it.IsChecked; set(it.IsChecked); s.Save(); };
            return it;
        }
        var open = new NativeMenuItem(L.T("Open panel"));
        open.Click += (_, _) => OpenPanel();
        menu.Items.Add(open);
        var clip = new NativeMenuItem(L.T("Flower for the clipboard") + (s.ClipboardHotkeyOn ? $"  ({s.ClipboardKey.Label})" : ""));
        clip.Click += (_, _) => _shortcuts?.Clipboard();
        menu.Items.Add(clip);
        // after the menu has closed, or the frozen screen would still show it
        var area = new NativeMenuItem(L.T("Capture an area") + (s.CaptureHotkeyOn ? $"  ({s.CaptureKey.Label})" : ""));
        area.Click += (_, _) => _shortcuts?.Capture(delayMs: 250);
        menu.Items.Add(area);
        if (RecordHost.Current != null)
        {
            var record = new NativeMenuItem((RecordSession.Active is { Stage: not RecordStage.Ready } ? L.T("Stop recording") : L.T("Record an area")) + (s.RecordHotkeyOn ? $"  ({s.RecordKey.Label})" : ""));
            record.Click += (_, _) => _shortcuts?.Record(delayMs: 250);
            menu.Items.Add(record);
        }
        var shelf = new NativeMenuItem(L.T("Open the shelf"));
        shelf.Click += (_, _) => ShelfWindow.Open();
        menu.Items.Add(shelf);
        var receive = new NativeMenuItem(L.T("Receive from a phone…"));
        receive.Click += (_, _) => HandyHost.Receive();
        menu.Items.Add(receive);
        menu.Items.Add(new NativeMenuItem(L.T("Convertino — drag a file, {0}", s.TriggerKey.Tap())) { IsEnabled = false });
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(Check(L.T("Enabled"), s.Enabled, v => { s.Enabled = v; Hotkey.Changed(); }));
        var themes = new NativeMenu();
        foreach (var th in Skin.All)
        {
            var it = new NativeMenuItem(L.T(th.Name)) { ToggleType = MenuItemToggleType.Radio, IsChecked = th.Name == Skin.Current.Name };
            it.Click += (_, _) => { Skin.Choose(th.Name); BuildTray(); };
            themes.Items.Add(it);
        }
        menu.Items.Add(new NativeMenuItem(L.T("Theme")) { Menu = themes });
        var keys = new NativeMenu();
        foreach (var k in TriggerKeys.All)
        {
            var it = new NativeMenuItem(k.Label()) { ToggleType = MenuItemToggleType.Radio, IsChecked = k == s.TriggerKey };
            it.Click += (_, _) => { s.TriggerKey = k; s.Save(); BuildTray(); };
            keys.Items.Add(it);
        }
        menu.Items.Add(new NativeMenuItem(L.T("Open with")) { Menu = keys });
        var langs = new NativeMenu();
        bool auto = s.Language is null or "auto";
        foreach (var (code, name) in new[] { ((string?)null, L.T("Auto")) }.Concat(L.All.Select(l => ((string?)l.Code, l.Name))))
        {
            var it = new NativeMenuItem(name)
            {
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = code == null ? auto : !auto && string.Equals(code, s.Language, StringComparison.OrdinalIgnoreCase),
            };
            it.Click += (_, _) => { s.Language = code; s.Save(); L.Use(code); BuildTray(); };
            langs.Items.Add(it);
        }
        menu.Items.Add(new NativeMenuItem(L.T("Language")) { Menu = langs });
        menu.Items.Add(Check(L.T("Notifications"), s.Notifications, v => s.Notifications = v));
        menu.Items.Add(Check(L.T("Tell me about new versions"), s.CheckForUpdates == true, Updates.Answer));
        menu.Items.Add(Check(L.T("Start at login"), s.LaunchAtStartup, v => { s.LaunchAtStartup = v; Platform.Current.SetAutostart(v); }));
        var recent = s.Recent.Where(r => File.Exists(r.Path) || Directory.Exists(r.Path)).Take(5).ToList();
        if (recent.Count > 0)
        {
            var rm = new NativeMenu();
            foreach (var r in recent)
            {
                var it = new NativeMenuItem(Path.GetFileName(r.Path));
                it.Click += (_, _) => Platform.Current.Reveal(r.Path);
                rm.Items.Add(it);
            }
            menu.Items.Add(new NativeMenuItem(L.T("Recent")) { Menu = rm });
        }
        menu.Items.Add(new NativeMenuItemSeparator());
        var updates = new NativeMenuItem(L.T("Check for updates…"));
        updates.Click += (_, _) => UpdateCards.CheckNow();
        menu.Items.Add(updates);
        var log = new NativeMenuItem(L.T("Open log"));
        log.Click += (_, _) => Platform.Current.Open(Paths.LogFile);
        menu.Items.Add(log);
        var quit = new NativeMenuItem(L.T("Quit"));
        quit.Click += (_, _) => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        menu.Items.Add(quit);

        var tip = L.T("Convertino — drag a file, {0}", s.TriggerKey.Tap());
        if (_tray == null)
        {
            using var ms = new MemoryStream();
            AppIcon.Render(64).Save(ms, PngBitmapEncoderOptions.Default);
            ms.Position = 0;
            _tray = new TrayIcon { Icon = new WindowIcon(ms), ToolTipText = tip, Menu = menu, IsVisible = true };
            // a left click opens the panel where the desktop reports it (KDE, XFCE, GNOME's AppIndicator extension …)
            _tray.Clicked += (_, _) => TogglePanel();
            TrayIcon.SetIcons(this, [_tray]);
            return;
        }
        // later calls refresh the same icon (re-registering it could move it around the tray)
        _tray.ToolTipText = tip;
    }

    static void ToShelf(IReadOnlyList<string> files)
    {
        Shelf.Add(files);
        ShelfWindow.Open();
    }

    void Verb(string cmd)
    {
        if (cmd == "clip") _shortcuts?.Clipboard();
        else if (cmd == "record") _shortcuts?.Record();
        else if (cmd == "panel") OpenPanel();
        else if (cmd == "tab")
        {
            Settings.Current.DropTab = !Settings.Current.DropTab;
            Settings.Current.Save();
            _tab?.Apply();
        }
        else _shortcuts?.Capture(delayMs: 0);
    }

    // ---------- single instance ----------

    void StartIpc()
    {
        try
        {
            if (File.Exists(Ipc.SocketPath)) File.Delete(Ipc.SocketPath);
            _server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _server.Bind(new UnixDomainSocketEndPoint(Ipc.SocketPath));
            _server.Listen(4);
            new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        // async on purpose: on macOS, Dispose() never returns while another thread sits in a blocking Accept(),
                        // so Quit froze the app; a pending AcceptAsync is cancelled instead
                        using var c = _server.AcceptAsync().GetAwaiter().GetResult();
                        using var ns = new NetworkStream(c);
                        using var r = new StreamReader(ns, Encoding.UTF8);
                        var cmd = r.ReadLine();
                        var files = new List<string>();
                        string? line;
                        while (!string.IsNullOrEmpty(line = r.ReadLine())) files.Add(line);
                        if (cmd == "menu") Dispatcher.UIThread.Post(() => _overlay?.Menu(files));
                        else if (cmd == "shelf") Dispatcher.UIThread.Post(() => ToShelf(files));
                        else if (cmd == "hidden" && files.Count > 0) Dispatcher.UIThread.Post(() => Reach.Card(files));
                        else if (cmd is "clip" or "capture" or "record" or "panel" or "tab") Dispatcher.UIThread.Post(() => Verb(cmd));
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted) { return; }
                    catch (Exception ex) { Log.Error("ipc", ex); }
                }
            }) { IsBackground = true, Name = "Convertino IPC" }.Start();
        }
        catch (Exception ex) { Log.Error("ipc listen", ex); }
    }
}

sealed class LinuxJobUi : IJobUi
{
    public void Post(Action a) => Dispatcher.UIThread.Post(a);

    public IJobView Show(PetalAction action, IReadOnlyList<string> files, ScreenPoint where)
    {
        var t = Toasts.Create(where);
        t.SetRunning(action.Verb + "…", files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files"), action.Icon);
        Toasts.Show(t);
        return new View(t);
    }

    public IBatchView Batch(ScreenPoint where, string? icon, Action pause, Action stop) => new BatchView(where, icon, pause, stop);

    public Task<bool> Ask(ScreenPoint where, string title, string text, string? icon, string yes, string no, string? tip, CancellationToken gone = default)
    {
        var answer = new TaskCompletionSource<bool>();
        var t = Toasts.Create(where);
        t.SetChoice(title, text, icon, yes, no, a => answer.TrySetResult(a), tip);
        Toasts.Show(t);
        gone.Register(() => Post(() => { if (answer.TrySetResult(false)) t.Dismiss(); }));
        return answer.Task;
    }

    sealed class View(ToastWindow t) : IJobView
    {
        public Action? OnCancel { set => t.OnCancel = value; }
        public void Progress(double p) => t.SetProgress(p);
        public void Dismiss() => t.Dismiss();

        public async void Done(string title, string summary, IReadOnlyList<string> outputs, string? icon)
        {
            t.Outputs.AddRange(outputs);
            Bitmap? thumb = null;
            if (outputs.Count > 0)
            {
                var o = outputs[0];
                thumb = await Task.Run(() => LinuxPlatform.Thumbnail(o, 42));
            }
            t.SetDone(title, summary, thumb, icon);
        }

        public void Failed(string title, string message, string? icon) => t.SetDone(title, message, null, icon, error: true);
    }
}
