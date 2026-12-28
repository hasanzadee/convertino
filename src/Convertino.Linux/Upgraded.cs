using Avalonia.Controls;
using Avalonia.Threading;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino;

/// <summary>
/// A package manager replaces the program under a running Convertino. What is loaded stays the old version, but a library needed for
/// the first time would come from the new one, and the two may not fit. So it starts again as soon as nobody is using it; a
/// package may not do that itself (root would have to reach into every user's session).
/// </summary>
static class Upgraded
{
    static readonly string Program = Path.Combine(AppContext.BaseDirectory, "convertino.dll");

    /// <param name="restart">Called once, on the UI thread, when the new version is all there and nothing of ours is open.</param>
    public static void Watch(Action restart)
    {
        // an AppImage and a Flatpak keep the files they were started from; install.sh stops and starts the app itself
        if (Package.Current is not (Package.Form.Deb or Package.Form.System) || OwnFolder.Inode(Program) is not { } mine) return;
        ulong? last = mine;
        bool said = false;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("CI") == "true" ? 2 : 15) };
        t.Tick += (_, _) =>
        {
            var now = OwnFolder.Inode(Program);
            bool settled = now == last; // or the package manager may be in the middle of it
            last = now;
            if (!settled || now == null || now == mine) return;
            if (!InUse) { t.Stop(); Log.Info("a new version was installed: starting it"); restart(); return; }
            if (said) return;
            said = true;
            var card = Toasts.Create(new ScreenPoint(0, 0));
            card.SetDone(L.T("Convertino was updated"), L.T("The new version starts by itself once its windows are closed"), null, "download", seconds: 8);
            Toasts.Show(card);
        };
        t.Start();
    }

    /// <summary>A window, a petal at work (its card may be closed), files on the shelf, a queue, a recording or a watched folder at work.</summary>
    static bool InUse => Shelf.Count > 0 || Watches.Busy || Jobs.Working || JobQueue.Working || RecordSession.Active != null
        || Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
            && d.Windows.Any(w => w.IsVisible && w is not { Tag: Wayland.DropTab });
}
