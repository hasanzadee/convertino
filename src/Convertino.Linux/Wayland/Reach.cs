using System.Text;
using Avalonia.Input;
using Convertino.Overlay;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Wayland;

/// <summary>What a Flatpak can't see: files from a folder outside its permissions look as if they weren't there, so say which ones and how to let it in.</summary>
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
                .Select(l => Uri.TryCreate(l, UriKind.Absolute, out var u) && u.IsFile ? Package.RealPath(u.LocalPath) : null).OfType<string>().Where(p => !p.Any(char.IsControl));
            if (Package.Hidden(hidden) is { Count: > 0 } h) Card(h);
        }
        catch (Exception ex) { Log.Info($"drop outside the sandbox: {ex.Message}"); }
    }

    public static void Card(IReadOnlyList<string> files)
    {
        _said = Environment.TickCount64;
        Log.Info($"not visible in the sandbox: {string.Join(" · ", files)}");
        var t = Toasts.Create(new ScreenPoint(0, 0));
        var command = Package.LetIn(files);
        var name = Path.GetFileName(files[0]);
        t.SetChoice(L.T("Folder not visible"), files.Count == 1 ? L.T("The Flatpak can't see “{0}”. Copy the command that lets it in?", name)
            : L.T("The Flatpak can't see “{0}” and {1} more. Copy the command that lets it in?", name, files.Count - 1), "lock", L.T("Copy"), L.T("Close"),
            yes => { if (yes) try { Platform.Current.SetClipboardText(command); } catch (Exception ex) { Log.Error("copy command", ex); } }, string.Join("\n", files.Take(12)) + (files.Count > 12 ? "\n…" : "") + "\n\n" + command);
        Toasts.Show(t);
    }
}
