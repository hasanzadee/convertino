using System.Text;
using Avalonia.Input;
using Convertino.Overlay;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Wayland;

/// <summary>What a Flatpak can't see: a drop from a folder outside its permissions looks like no files at all, so say which folder and how to open it.</summary>
public static class Reach
{
    static long _said;

    public static void Explain(IDataTransfer data)
    {
        if (!Package.Flatpak || Environment.TickCount64 - _said < 4000 && _said != 0) return;
        try
        {
            if (new AvaloniaDrag(data).Bytes("text/uri-list", 1 << 20) is not { } raw) return;
            var hidden = Encoding.UTF8.GetString(raw).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(l => Uri.TryCreate(l, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : null).OfType<string>().FirstOrDefault(p => !p.Any(char.IsControl) && !File.Exists(p) && !Directory.Exists(p));
            if (hidden != null) Card(hidden);
        }
        catch (Exception ex) { Log.Info($"drop outside the sandbox: {ex.Message}"); }
    }

    public static void Card(string path)
    {
        _said = Environment.TickCount64;
        var dir = Path.GetDirectoryName(path) ?? path;
        Log.Info($"not visible in the sandbox: {path}");
        var t = Toasts.Create(new ScreenPoint(0, 0));
        var command = Command(dir);
        t.SetChoice(L.T("This Flatpak can't see that folder"), L.T("Copy a command that lets it into “{0}”?", Path.GetFileName(dir) is { Length: > 0 } n ? n : dir), "lock", L.T("Copy"), L.T("Close"),
            yes => { if (yes) try { Platform.Current.SetClipboardText(command); } catch (Exception ex) { Log.Error("copy command", ex); } }, command);
        Toasts.Show(t);
    }

    /// <summary>For the user's own terminal: the folder is quoted for the shell, whatever is in its name.</summary>
    internal static string Command(string dir) => $"flatpak override --user --filesystem='{dir.Replace("'", "'\\''").Replace(":", "\\:")}' {Package.AppId}";
}
