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

        if (Cli.IsCommand(args))
        {
            Settings.Load();
            return Cli.Run(args).GetAwaiter().GetResult();
        }

        if (args.Length == 2 && args[0] == "--browser-drop-selftest")
            return Overlay.AvaloniaDrag.SelfTest(Path.GetFullPath(args[1]));

        if (Package.Flatpak) args = [.. args.Select(Package.RealPath)];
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
        else if (args is ["menu", "--clipboard" or "--capture"])
        {
            // the shortcuts' actions, for desktops where only the desktop itself can bind keys (Wayland)
            var verb = args[1] == "--clipboard" ? "clip" : "capture";
            if (Ipc.Send(verb, [])) return 0;
            App.StartupVerb = verb;
        }
        else if (args is ["menu", "--shelf", ..])
        {
            var files = args.Skip(2).Select(Path.GetFullPath).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (Ipc.Send("shelf", files)) return 0;
            (App.StartupShelf, App.StartupMenu) = (true, files);
        }
        else if (args.Length > 0 && args[0] == "menu")
        {
            var files = args.Skip(1).Select(Path.GetFullPath).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (files.Length == 0 && Package.Flatpak && args.Length > 1)
            {
                // a file from a folder the Flatpak can't see: the running app, or this one, says how to let it in
                var hidden = Path.GetFullPath(args[1]);
                Console.Error.WriteLine("not visible in the Flatpak: " + hidden + "\n" + Package.LetIn(Path.GetDirectoryName(hidden) ?? hidden));
                if (Ipc.Send("hidden", [hidden])) return 1;
                App.StartupHidden = hidden;
            }
            else if (files.Length == 0) { Console.Error.WriteLine("usage: convertino menu <files…>"); return 2; }
            if (files.Length > 0 && Ipc.Send("menu", files)) return 0;
            App.StartupMenu = files;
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

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new X11PlatformOptions { WmClass = "convertino" })
        .LogToTrace();
}
