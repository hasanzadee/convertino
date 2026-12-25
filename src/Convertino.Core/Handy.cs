using Convertino.Services;

namespace Convertino;

/// <summary>The petals that do something with the files as they are, whatever kind they are: Rename, To phone, Shelf. Last on More tools.</summary>
public static class Handy
{
    /// <summary>Off for the paging self-test, which counts the rings.</summary>
    public static bool Enabled { get; set; } = true;

    public static IEnumerable<PetalAction> Petals(IReadOnlyList<string> files)
    {
        if (!Enabled || Platform.Current is not { } os) yield break;
        PetalAction? Window(string id, string label, string icon, string verb) => os.Editor(id) is { } run ? Catalog.Tool(id, label, icon, verb, run, interactive: true) : null;
        if (DoIt.Fits(files) && Window("do", "Do it", "wand", "Say what to do, in your own words") is { } doIt) yield return doIt;
        if (Assistant.Offered && Asking.Fits(files) && Window("ask", "Ask", "ask", "Ask about the document") is { } ask) yield return ask;
        if (Window("rename", "Rename", "rename", files.Count == 1 ? L.T("Rename with a pattern") : L.T("Rename {0} files", files.Count)) is { } rename) yield return rename;
        if (files.Count <= PhoneShare.MaxFiles && files.All(f => Kinds.Of(f) != Kind.Folder) && Window("phone", "To phone", "phone", "Send to a phone (QR code)") is { } phone) yield return phone;
        if (Window("shelf", "Shelf", "shelf", "Put on the shelf") is { } shelf) yield return shelf;
    }
}

/// <summary>
/// The shelf: files collected from several folders, to open one flower for all of them, drag them out together or let them
/// go. It only remembers where they are; the files themselves stay put. Lives as long as the app runs.
/// </summary>
public static class Shelf
{
    public const int MaxFiles = 2000;
    static readonly object Gate = new();
    static readonly List<string> List = [];

    /// <summary>Raised on the thread that changed it.</summary>
    public static event Action? Changed;

    public static int Count { get { lock (Gate) return List.Count; } }

    /// <summary>What's on it; files deleted or moved away since are dropped.</summary>
    public static List<string> Files()
    {
        lock (Gate)
        {
            List.RemoveAll(f => !File.Exists(f) && !Directory.Exists(f));
            return [.. List];
        }
    }

    public static int Add(IEnumerable<string> files)
    {
        var cmp = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        int n = 0;
        lock (Gate)
            foreach (var raw in files)
            {
                if (List.Count >= MaxFiles) break;
                string f;
                try { f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw)); } catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { continue; }
                if (!File.Exists(f) && !Directory.Exists(f) || List.Contains(f, cmp)) continue;
                List.Add(f);
                n++;
            }
        if (n > 0) Changed?.Invoke();
        return n;
    }

    /// <summary>Files on it got new names (Rename, or its Undo).</summary>
    internal static void Renamed(IEnumerable<(string From, string To)> moves)
    {
        bool any = false;
        lock (Gate)
            foreach (var (i, to) in moves.Select(m => (Index: List.IndexOf(m.From), m.To)).Where(m => m.Index >= 0).ToList()) // all looked up first: names may swap
            {
                List[i] = to;
                any = true;
            }
        if (any) Changed?.Invoke();
    }

    public static void Remove(string file)
    {
        lock (Gate) List.Remove(file);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        lock (Gate) List.Clear();
        Changed?.Invoke();
    }
}
