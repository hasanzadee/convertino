using Avalonia;
using Convertino.Services;

namespace Convertino;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Platform.Current = new LinuxPlatform();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("domain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("task", e.Exception); e.SetObserved(); };

        if (Package.Flatpak) args = [.. args.Select(Package.RealPath)];
        if (Cli.IsCommand(args))
        {
            // a result can't be put there; files that simply aren't visible the command itself names
            if (Package.Flatpak && args.Where(Package.Behind).ToList() is { Count: > 0 } unseen) return Unseen(unseen);
            Settings.Load();
            return Cli.Run(args).GetAwaiter().GetResult();
        }

        if (args.Length == 2 && args[0] == "--browser-drop-selftest")
            return Overlay.AvaloniaDrag.SelfTest(Path.GetFullPath(args[1]));

        // "Open with Convertino", or a file dropped on its icon
        if (args.Length > 0 && !args[0].StartsWith('-') && args[0] != "menu" && args.All(a => File.Exists(a) || Directory.Exists(a) || Package.Flatpak && a[0] == '/')) args = ["menu", .. args];

        if (args is ["menu", "--tab"])
        {
            // the drop tab on or off, for a key bound by hand
            if (Ipc.Send("tab", [])) return 0;
            Settings.Load();
            Settings.Current.DropTab = true;
            Settings.Current.Save();
        }
        else if (args is ["menu", "--clipboard" or "--capture" or "--record"])
        {
            // the shortcuts' actions, for desktops where only the desktop itself can bind keys (Wayland)
            var verb = args[1] == "--clipboard" ? "clip" : args[1][2..];
            if (Ipc.Send(verb, [])) return 0;
            App.StartupVerb = verb;
        }
        else if (args is ["menu", "--shelf", ..])
        {
            var files = args.Skip(2).Select(Path.GetFullPath).ToArray();
            if (Missing(files) is { } code) return code;
            if (Ipc.Send("shelf", files)) return 0;
            (App.StartupShelf, App.StartupMenu) = (true, files);
        }
        else if (args.Length > 0 && args[0] == "menu")
        {
            var files = args.Skip(1).Select(Path.GetFullPath).ToArray();
            if (files.Length == 0) { Console.Error.WriteLine("usage: convertino menu <files…>"); return 2; }
            if (Missing(files) is { } code) return code;
            if (App.StartupHidden.Length == 0)
            {
                if (Ipc.Send("menu", files)) return 0;
                App.StartupMenu = files;
            }
        }
        else if ((Environment.GetEnvironmentVariable("CONVERTINO_EDIT_SELFTEST") ?? Environment.GetEnvironmentVariable("CONVERTINO_PDF_SELFTEST")) == null && Environment.GetEnvironmentVariable("CONVERTINO_HANDY_SELFTEST") == null && Ipc.Send("panel", []))
        {
            // some desktops have no tray: starting it again is then the way to its panel
            Console.WriteLine("Convertino is already running: this opens its panel.");
            return 0;
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Error("fatal", ex);
            Console.Error.WriteLine("Convertino couldn't start a desktop session: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// Files that aren't there are named, and nothing goes on with the rest as if they were all. The exit code, or null to go on:
    /// all is well, or this start has to show the card itself, as no other copy runs.
    /// </summary>
    static int? Missing(string[] files)
    {
        if (Package.Hidden(files) is { Count: > 0 } hidden)
        {
            Unseen(hidden);
            if (Ipc.Send("hidden", hidden)) return 1;
            App.StartupHidden = [.. hidden];
            return null;
        }
        var gone = files.Where(f => !File.Exists(f) && !Directory.Exists(f)).ToList();
        foreach (var f in gone) Console.Error.WriteLine("no such file: " + f);
        return gone.Count > 0 ? 1 : null;
    }

    static int Unseen(List<string> hidden)
    {
        foreach (var f in hidden) Console.Error.WriteLine("not visible in the Flatpak: " + f);
        Console.Error.WriteLine(Package.LetIn(hidden));
        return 1;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new X11PlatformOptions { WmClass = "convertino" })
        .LogToTrace();
}
