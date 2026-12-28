using System.Windows;
using System.Windows.Threading;
using Convertino.Input;
using Convertino.Native;
using Convertino.Overlay;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino;

public partial class App : Application
{
    Mutex? _mutex;
    EventWaitHandle? _wake;
    GlobalInput? _input;
    OverlayController? _overlay;
    Shortcuts? _shortcuts;
    TrayIcon? _tray;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool AttachConsole(int pid);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Platform.Current = new WinPlatform();
        Recorder.BuiltIn = (path, w, h, sound) => new MfWriter(path, w, h, sound);

        if (Cli.IsCommand(e.Args))
        {
            // print into the terminal that launched us (we are a GUI-subsystem exe)
            AttachConsole(-1);
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Settings.Load();
            Console.WriteLine();
            int code = await Cli.Run(e.Args);
            Shutdown(code);
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--write-pngs")
        {
            System.IO.Directory.CreateDirectory(e.Args[1]);
            foreach (var px in new[] { 64, 128, 256, 512 })
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(e.Args[1], $"convertino-{px}.png"), AppIcon.Png(px));
            // a soft "Sonoma" wallpaper for demo recordings
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawDrawing(Convertino.Editors.BackgroundEditor.Backdrops[0].Paint(new Rect(0, 0, 1600, 1000), null));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(1600, 1000, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(System.IO.Path.Combine(e.Args[1], "wallpaper.png"))) enc.Save(fs);
            Shutdown();
            return;
        }

        if (e.Args.Length == 3 && e.Args[0] == "--packaged-selftest") // from, to: what a first start of the Store copy takes over
        {
            AttachConsole(-1);
            Console.WriteLine($"packaged {Packaged.Is}, real {Packaged.Real}, imported {Packaged.FirstStart(System.IO.Path.GetFullPath(e.Args[1]), System.IO.Path.GetFullPath(e.Args[2]))}");
            Console.WriteLine($"says: {Packaged.AboutOtherCopy(System.IO.Path.GetFullPath(e.Args[2]), false)}");
            Console.WriteLine($"panel: {Packaged.NotTakenThere(System.IO.Path.GetFullPath(e.Args[2]))}");
            Shutdown();
            return;
        }

        if (e.Args.Length == 3 && e.Args[0] == "--set" && Environment.GetEnvironmentVariable("CONVERTINO_APPDATA") is { Length: > 0 }) // a setting changed as the panel does it
        {
            Settings.Load();
            var p = typeof(Settings).GetProperty(e.Args[1])!;
            p.SetValue(Settings.Current, System.ComponentModel.TypeDescriptor.GetConverter(p.PropertyType).ConvertFromInvariantString(e.Args[2]));
            Settings.Current.Save();
            Shutdown();
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--write-icon")
        {
            AppIcon.WriteIco(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--paging-selftest")
        {
            Theme.Apply("Mocha");
            Dev.PagingSelfTest(System.IO.Path.GetFullPath(e.Args[1]));
            Shutdown();
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--browser-drop-selftest")
        {
            AttachConsole(-1);
            Shutdown(await Dev.BrowserDropSelfTest(System.IO.Path.GetFullPath(e.Args[1])));
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--clip-selftest")
        {
            Settings.Load();
            Theme.Apply("Mocha");
            DevClip.ClipSelfTest(System.IO.Path.GetFullPath(e.Args[1]));
            Shutdown();
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--capture-selftest")
        {
            Theme.Apply("Mocha");
            DevClip.CaptureSelfTest(System.IO.Path.GetFullPath(e.Args[1]));
            Shutdown();
            return;
        }

        // the setup's uninstaller takes the right-click menu out with this
        if (e.Args.Length >= 2 && e.Args[0] == "--record-snapshot")
        {
            Settings.Load();
            await DevRecord.Snapshot(System.IO.Path.GetFullPath(e.Args[1]), e.Args.Length > 2 ? e.Args[2] : "Mocha");
            Shutdown();
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--record-selftest")
        {
            AttachConsole(-1);
            Shutdown(await DevRecord.RecordSelfTest(System.IO.Path.GetFullPath(e.Args[1])) ? 0 : 1);
            return;
        }

        if (e.Args is ["--explorer-menu", "remove" or "selftest"])
        {
            AttachConsole(-1);
            int code = 0;
            if (e.Args[1] == "selftest") code = ExplorerMenu.SelfTest(Console.Out);
            else try { ExplorerMenu.Remove(); } catch (Exception ex) { Log.Error("explorer menu", ex); code = 1; }
            Shutdown(code);
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--handy-selftest")
        {
            AttachConsole(-1);
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Settings.Load();
            Theme.Apply(e.Args.Length > 2 ? e.Args[2] : "Mocha");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = 1;
            try { code = await DevHandy.SelfTest(System.IO.Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) { Console.WriteLine("FAIL " + ex); }
            Shutdown(code);
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--assist-snapshot")
        {
            Settings.Load();
            L.Use(Settings.Current.Language);
            Theme.Apply(e.Args.Length > 2 ? e.Args[2] : "Mocha");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { await DevAssist.Shots(System.IO.Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) { Log.Error("DEV assist", ex); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--snapshot")
        {
            Settings.Load();
            Theme.Apply(e.Args.Length > 2 ? e.Args[2] : "Mocha");
            Dev.Snapshot(e.Args[1], e.Args.Length > 3 ? e.Args[3] : "img", e.Args.Length > 4 ? int.Parse(e.Args[4]) : 2,
                e.Args.Length > 5 ? e.Args[5] : null, e.Args.Length > 6 ? e.Args[6] : null);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--queue-snapshot")
        {
            Settings.Load();
            Theme.Apply(e.Args.Length > 2 ? e.Args[2] : Settings.Current.Theme);
            if (e.Args.Length > 3) L.Use(e.Args[3]);
            DevQueue.Snapshot(System.IO.Path.GetFullPath(e.Args[1]));
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--panel")
        {
            Settings.Load();
            Theme.Apply(e.Args.Length > 2 ? e.Args[2] : Settings.Current.Theme);
            Flyout.Snapshot(e.Args[1], e.Args.Length > 3 && e.Args[3] == "demo" ? Stats.Demo() : Stats.Load(),
                e.Args.FirstOrDefault(a => a is "recipes" or "builder" or "petals" or "plugins"), langs: e.Args.Contains("langs"),
                plugin: e.Args.FirstOrDefault(a => a.StartsWith("plugin="))?["plugin=".Length..]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--run")
        {
            Settings.Load();
            Theme.Apply(Settings.Current.Theme);
            Settings.Current.Recent.Clear();
            var id = e.Args[1];
            var files = e.Args.Skip(2).ToArray();
            Dev.Run(id, files).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }

        if (e.Args.Length == 2 && e.Args[0] == "--edit-selftest")
        {
            Settings.Load();
            Theme.Apply(Settings.Current.Theme);
            Convertino.Editors.EditorHost.DevSaveAll(System.IO.Path.GetFullPath(e.Args[1])).ContinueWith(t =>
            {
                Log.Info("DEV editors: " + string.Join(" | ", t.Result));
                Dispatcher.BeginInvoke(() => Shutdown());
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }

        // --pdf-selftest <out folder> <pdf> <pdf with a form> <picture> <signature> [theme] [language] [width] [height]: the PDF windows, drawn but not shown
        if (e.Args.Length >= 6 && e.Args[0] == "--pdf-selftest")
        {
            Settings.Load();
            Theme.Apply(e.Args.Length > 6 ? e.Args[6] : Settings.Current.Theme);
            if (e.Args.Length > 7) L.Use(e.Args[7]);
            var size = e.Args.Length > 9 ? new Size(double.Parse(e.Args[8]), double.Parse(e.Args[9])) : new Size(1100, 700);
            var shots = System.IO.Path.GetFullPath(e.Args[1]);
            Convertino.Editors.PdfEditors.DevShots(shots, [.. e.Args[2..6].Select(System.IO.Path.GetFullPath)], size).ContinueWith(t =>
            {
                System.IO.File.WriteAllLines(System.IO.Path.Combine(shots, "log.txt"), t.IsFaulted ? [t.Exception!.ToString()] : t.Result);
                Dispatcher.BeginInvoke(() => Shutdown());
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }

        if (e.Args.Length >= 4 && e.Args[0] == "--media-snapshot")
        {
            Settings.Load();
            Theme.Apply(e.Args[2]);
            Convertino.Editors.MediaWindows.Snapshot(System.IO.Path.GetFullPath(e.Args[1]), [.. e.Args.Skip(3).Select(System.IO.Path.GetFullPath)]).ContinueWith(t =>
            {
                if (t.Exception != null) Log.Error("DEV media", t.Exception);
                Dispatcher.BeginInvoke(() => Shutdown());
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }

        if (e.Args.Length >= 4 && e.Args[0] == "--photo-snapshot")
        {
            string A(int i, string or) => e.Args.Length > i ? e.Args[i] : or;
            Settings.Load();
            Theme.Apply(A(4, Settings.Current.Theme));
            Convertino.Editors.EditorHost.Snapshot(System.IO.Path.GetFullPath(e.Args[1]), System.IO.Path.GetFullPath(e.Args[2]), int.Parse(e.Args[3]),
                double.Parse(A(5, "900")), double.Parse(A(6, "630")), A(7, "") == "v").ContinueWith(t =>
            {
                if (t.Exception != null) Log.Error("photo snapshot", t.Exception);
                Dispatcher.BeginInvoke(() => Shutdown(t.Exception == null ? 0 : 1));
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--edit")
        {
            Settings.Load();
            Theme.Apply(e.Args.Length > 3 ? e.Args[3] : Settings.Current.Theme);
            var pages = Catalog.For([System.IO.Path.GetFullPath(e.Args[2])]);
            var act = pages.Tools.First(a => a.Id == e.Args[1]);
            var c = Win32.Cursor;
            var (work, _, _) = Win32.MonitorAt(c);
            var mid = new POINT((work.Left + work.Right) / 2, (work.Top + work.Bottom) / 2);
            Jobs.Start(act, [System.IO.Path.GetFullPath(e.Args[2])], new ScreenPoint(mid.X, mid.Y))
                .ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }

        _mutex = new Mutex(true, @"Local\Convertino.Singleton", out bool first);
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Convertino.Wake");
        string[] menuFiles = e.Args.Length > 0 && e.Args[0] == "menu"
            ? e.Args.Skip(1).Select(System.IO.Path.GetFullPath).Where(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p)).ToArray()
            : [];
        // "Convertino.exe menu --clipboard" / "--capture": the same as the shortcuts, for launchers and mouse buttons
        if (e.Args is ["menu", "--clipboard" or "--capture" or "--record"]) menuFiles = [e.Args[1]];
        // "menu --shelf [files]" and, from Explorer's right-click menu, "menu --do <petal> <file>"
        else if (e.Args is ["menu", "--shelf", ..]) menuFiles = ["--shelf", .. menuFiles];
        else if (e.Args is ["menu", "--do", var petal, ..]) menuFiles = menuFiles.Length > 0 ? ["--do", petal, .. menuFiles] : [];
        if (!first && menuFiles.Length > 0)
        {
            MenuPipe.Send(menuFiles);
            Shutdown();
            return;
        }
        if (!first)
        {
            // at sign-in both a normal copy and the Store's may start: the second one leaves without opening the panel
            if (!StoreStart.AtSignIn()) _wake.Set(); // already running: just pop the flyout there
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("ui", ex.Exception);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Error("domain", ex.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("task", ex.Exception); ex.SetObserved(); };

        Settings.Load();
        Theme.Apply(Settings.Current.Theme);
        Log.Info($"Convertino {Cli.Version} starting{(Packaged.Is ? " (Store)" : "")}");
        Images.WarmUp();
        Task.Run(Renames.Recover); // a rename the power cut in half
        _ = Task.Run(Services.Llama.Sweep); // a model left running when the app was killed
        _ = Task.Run(() => { HalfMade.Sweep(); Recordings.Recover((title, text) => Dispatcher.BeginInvoke(() => Shortcuts.Card(title, text, "record"))); }); // a recording it cut short

        _input = new GlobalInput(Dispatcher);
        _input.Start();
        _overlay = new OverlayController(_input);
        _shortcuts = new Shortcuts(_overlay, _input);
        MenuPipe.Listen(files => Dispatcher.BeginInvoke(() => Menu(files)));
        if (menuFiles.Length > 0) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Menu(menuFiles));
        _tray = new TrayIcon();
        _tray.Attach(_input);
        ShelfWindow.Flower = files => _overlay.Menu(files);
        Watches.StartAll();
        Task.Run(ExplorerMenu.Sync); // the program may have moved, the most used conversions changed
        L.Changed += () => Task.Run(ExplorerMenu.Sync);
        AutoStart.Apply(Settings.Current.LaunchAtStartup);

        var wakeThread = new Thread(() =>
        {
            while (_wake.WaitOne())
                Dispatcher.BeginInvoke(() => _tray?.ShowFlyout());
        }) { IsBackground = true };
        wakeThread.Start();

        if (!Settings.Current.FirstRunDone)
        {
            Settings.Current.FirstRunDone = true;
            Settings.Current.Save();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var t = Toasts.Create(Win32.Cursor);
                t.SetDone(L.T("Convertino is running"), L.T("Drag any file and {0} — the flower opens under your cursor.", Settings.Current.TriggerKey.Tap()), AppIcon.Render(84), "");
                Toasts.Show(t);
            });
        }
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, UpdateCards.Start);
        JobQueue.AppStarted(); // batches a crash or a restart cut short: asks, starts nothing
        if (Packaged.Is && Packaged.NormalCopyThere && Packaged.AboutOtherCopy(Paths.AppData, Settings.Current.OtherCopySaid) is { } about)
        {
            if (Packaged.OtherCopySaid(Paths.AppData))
            {
                Settings.Current.OtherCopySaid = true;
                Settings.Current.Save();
            }
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var t = Toasts.Create(Win32.Cursor);
                t.OnClick = () => Shell.Open("ms-settings:appsfeatures");
                t.SetDone(L.T("Two copies of Convertino"), about, AppIcon.Render(84), "");
                t.Wrap();
                Toasts.Show(t);
            });
        }
    }

    void Menu(IReadOnlyList<string> files)
    {
        if (files is ["--clipboard"]) _shortcuts?.Clipboard();
        else if (files is ["--capture"]) _shortcuts?.Capture(delayMs: 0);
        else if (files is ["--record"]) _shortcuts?.Record();
        else if (files is ["--shelf", ..]) { Shelf.Add(files.Skip(1)); ShelfWindow.Open(); }
        else if (files is ["--do", var id, ..]) Gather(id, files.Skip(2));
        else _overlay?.Menu(files);
    }

    readonly Dictionary<string, (List<string> Files, DispatcherTimer Timer)> _gathering = [];

    /// <summary>Explorer starts one process per selected file: wait until no more come, then do it once for all of them.</summary>
    void Gather(string id, IEnumerable<string> files)
    {
        if (!_gathering.TryGetValue(id, out var g))
        {
            g = _gathering[id] = ([], new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) });
            g.Timer.Tick += (_, _) =>
            {
                g.Timer.Stop();
                _gathering.Remove(id);
                if (id != "flower" && MenuPicks.Find(id, g.Files) is { } petal) Jobs.Start(petal, g.Files, new ScreenPoint(Win32.Cursor.X, Win32.Cursor.Y));
                else _overlay?.Menu(g.Files); // asked for, or that conversion doesn't fit all of them
            };
        }
        g.Files.AddRange(files.Where(f => !g.Files.Contains(f)));
        g.Timer.Stop();
        g.Timer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        JobQueue.Shutdown();
        RecordSession.FinishNow();
        _shortcuts?.Dispose();
        _input?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Hands "menu" requests from a second instance to the running one.</summary>
static class MenuPipe
{
    static string Name => $"Convertino.Menu.{Environment.UserName}";

    public static void Send(string[] files)
    {
        try
        {
            using var c = new System.IO.Pipes.NamedPipeClientStream(".", Name, System.IO.Pipes.PipeDirection.Out);
            c.Connect(files is ["--do", ..] ? 15_000 : 1500); // a whole selection queues up here, maybe while the app is still starting
            using var w = new System.IO.StreamWriter(c);
            foreach (var f in files) w.WriteLine(f);
        }
        catch (Exception ex) { Log.Error("menu pipe send", ex); }
    }

    public static void Listen(Action<List<string>> onMenu) => new Thread(() =>
    {
        while (true)
        {
            try
            {
                using var s = new System.IO.Pipes.NamedPipeServerStream(Name, System.IO.Pipes.PipeDirection.In);
                s.WaitForConnection();
                using var r = new System.IO.StreamReader(s);
                var files = new List<string>();
                string? line;
                while ((line = r.ReadLine()) != null) if (line.Length > 0) files.Add(line);
                if (files.Count > 0) onMenu(files);
            }
            catch (Exception ex) { Log.Error("menu pipe", ex); Thread.Sleep(500); }
        }
    }) { IsBackground = true, Name = "Convertino menu pipe" }.Start();
}
