using Convertino.Native;
using Convertino.Services;

namespace Convertino.Ui;

/// <summary>The cards behind <see cref="Updates"/>: the one-time question, "x.y.z is out", and the manual check's answer.</summary>
public static class UpdateCards
{
    static string Glyph => Icons.Glyph("update")!;

    public static void Start()
    {
        if (Updates.ShouldAsk) Ask();
        Updates.StartDaily(r => Offer(Updates.AnnounceTitle(r), Updates.AnnounceText, r));
    }

    static void Ask()
    {
        var t = Toasts.Create(Win32.Cursor);
        t.SetChoice(Updates.AskTitle, Updates.AskText, Glyph, L.T("Yes"), L.T("No"), Updates.Answer, Updates.AskTip);
        Toasts.Show(t);
    }

    /// <summary>"Check for updates…" in the tray menu and the panel footer.</summary>
    public static async void CheckNow()
    {
        var (title, text, r) = await Updates.CheckNow();
        if (r != null) Offer(title, text, r); else Show(title, text, null);
    }

    /// <summary>A new version: Update installs it here when this copy can, otherwise the card opens the release page.</summary>
    static void Offer(string title, string text, Updates.Release r)
    {
        if (!Updates.CanInstall(r)) { Show(title, text, r.Url); return; }
        var t = Toasts.Create(Win32.Cursor);
        t.SetChoice(title, Updates.InstallText, Glyph, L.T("Update"), L.T("Later"), yes => { if (yes) Install(r); }, Updates.ReleaseUrl(r.Version.ToString()));
        Toasts.Show(t);
    }

    static async void Install(Updates.Release r)
    {
        Show(L.T("Downloading Convertino {0}…", r.Version.ToString()), Updates.InstallText, null);
        try { await Task.Run(() => Updates.Install(r)); }
        catch (Exception ex)
        {
            Log.Error("update", ex);
            Show(L.T("Couldn't update"), Jobs.Friendly(ex), r.Url);
        }
    }

    static void Show(string title, string text, string? url)
    {
        var t = Toasts.Create(Win32.Cursor);
        if (url != null) t.OnClick = () => Shell.Open(url);
        t.SetDone(title, text, null, Glyph);
        Toasts.Show(t);
    }
}
