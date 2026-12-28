using System.IO;
using Microsoft.Win32;

namespace Convertino.Services;

/// <summary>
/// "Convertino ▸" in Explorer's classic right-click menu: the flower, and the conversions used most for that type of file.
/// Windows 11 keeps classic entries under "Show more options" (Shift+F10); its short menu only takes an IExplorerCommand
/// from a package signed by a certificate the computer already trusts, which this project doesn't have.
/// Everything is under HKEY_CURRENT_USER, off until the user turns it on, and taken out again by <see cref="Remove"/>.
/// </summary>
public static class ExplorerMenu
{
    public const string Classes = @"Software\Classes";
    const string Verb = "Convertino", Store = "Convertino.Menu.", Marker = "ConvertinoMade";
    const int Picks = 5;

    /// <summary>Bring the registry in line with the setting; called at start and when something the menu shows changes.</summary>
    public static void Sync()
    {
        // the Store copy's registry is its own, Explorer wouldn't see it; its manifest puts Convertino under "Open with" instead
        if (Packaged.Is) return;
        // a copy running on settings of its own (tests) mustn't touch the user's menu
        if (Environment.GetEnvironmentVariable("CONVERTINO_APPDATA") is { Length: > 0 }) return;
        try
        {
            using (var mine = Registry.CurrentUser.OpenSubKey($@"{Classes}\Directory\shell\{Verb}"))
                if (mine == null && !Settings.Current.ExplorerMenu) return; // never was there
            if (Settings.Current.ExplorerMenu) Add(Classes, Environment.ProcessPath!); else Remove(Classes);
            Native.Win32.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
        }
        catch (Exception ex) { Log.Error("explorer menu", ex); }
    }

    /// <summary>Write it afresh below <paramref name="root"/> of HKEY_CURRENT_USER (the self-test uses a key of its own).</summary>
    public static int Add(string root, string exe)
    {
        Remove(root);
        using var classes = Registry.CurrentUser.CreateSubKey(root);
        var stats = Stats.Load();
        // types with the same choices share one submenu
        var stores = new Dictionary<string, string>();
        int types = 0;
        foreach (var ext in Kinds.Extensions.Append(null))
        {
            var picks = MenuPicks.For(ext, Picks, stats);
            var ids = string.Join(' ', picks.Select(a => a.Id));
            if (!stores.TryGetValue(ids, out var store))
            {
                stores[ids] = store = $"{Store}{stores.Count + 1}";
                WriteStore(classes, store, picks, exe);
            }
            var at = ext == null ? "Directory" : $@"SystemFileAssociations\{ext}";
            // keys made here are marked, so that taking the menu out leaves no empty ones and touches nobody else's
            bool made = !Exists(classes, at), madeShell = !Exists(classes, at + @"\shell");
            using var k = classes.CreateSubKey($@"{at}\shell\{Verb}");
            k.SetValue("MUIVerb", "Convertino");
            k.SetValue("Icon", $"\"{exe}\"");
            k.SetValue("ExtendedSubCommandsKey", store);
            k.SetValue("MultiSelectModel", "Player"); // up to 100 files; one process each, collected by the running app
            if (made || madeShell) k.SetValue(Marker, made ? 2 : 1, RegistryValueKind.DWord);
            types++;
        }
        return types;
    }

    static bool Exists(RegistryKey classes, string path) { using var k = classes.OpenSubKey(path); return k != null; }

    static void WriteStore(RegistryKey classes, string store, List<PetalAction> picks, string exe)
    {
        void Item(int n, string text, string id, bool line)
        {
            using var k = classes.CreateSubKey($@"{store}\shell\{n:00}");
            k.SetValue("MUIVerb", text.Replace("&", "&&"));
            k.SetValue("MultiSelectModel", "Player");
            if (line) k.SetValue("CommandFlags", 0x20, RegistryValueKind.DWord); // ECF_SEPARATORBEFORE
            using var c = k.CreateSubKey("command");
            c.SetValue(null, $"\"{exe}\" menu --do {id} \"%1\"");
        }
        Item(0, L.T("Open the flower"), "flower", false);
        for (int i = 0; i < picks.Count; i++) Item(i + 1, picks[i].Verb, picks[i].Id, i == 0);
    }

    /// <summary>Take out everything <see cref="Add"/> wrote, and nothing else.</summary>
    public static void Remove(string root = Classes)
    {
        using var classes = Registry.CurrentUser.OpenSubKey(root, writable: true);
        if (classes == null) return;
        foreach (var name in classes.GetSubKeyNames().Where(n => n.StartsWith(Store, StringComparison.Ordinal))) classes.DeleteSubKeyTree(name, false);
        var places = new List<string> { "Directory" };
        using (var sfa = classes.OpenSubKey("SystemFileAssociations")) if (sfa != null) places.AddRange(sfa.GetSubKeyNames().Select(n => $@"SystemFileAssociations\{n}"));
        foreach (var at in places)
        {
            int made;
            using (var k = classes.OpenSubKey($@"{at}\shell\{Verb}")) { if (k == null) continue; made = k.GetValue(Marker) as int? ?? 0; }
            classes.DeleteSubKeyTree($@"{at}\shell\{Verb}", false);
            if (made >= 1) DropEmpty(classes, at + @"\shell");
            if (made >= 2) DropEmpty(classes, at);
        }
    }

    static void DropEmpty(RegistryKey classes, string path)
    {
        using (var k = classes.OpenSubKey(path)) if (k == null || k.SubKeyCount > 0 || k.ValueCount > 0) return;
        classes.DeleteSubKey(path, false);
    }

    /// <summary>Dev: write and remove it below a key of its own, never the real Software\Classes.</summary>
    public static int SelfTest(TextWriter o)
    {
        var top = $@"Software\Convertino-Test-{Guid.NewGuid():N}";
        var root = top + @"\Classes";
        int failed = 0;
        void Check(string what, bool ok) { o.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }
        object? Value(string path, string? name) { using var k = Registry.CurrentUser.OpenSubKey($@"{root}\{path}"); return k?.GetValue(name); }
        try
        {
            using (var other = Registry.CurrentUser.CreateSubKey($@"{root}\SystemFileAssociations\.png\shell\SomebodyElse")) other.SetValue(null, "keep me");
            string exe = @"C:\Program Files\Some where\Convertino.exe";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int types = Add(root, exe);
            o.WriteLine($"     {types} types in {sw.ElapsedMilliseconds} ms");
            Check("every known type and folders", types == Kinds.Extensions.Count + 1);
            foreach (var (at, wants) in new[] { (@"SystemFileAssociations\.png", "to-jpg"), (@"SystemFileAssociations\.docx", "to-pdf"), (@"SystemFileAssociations\.mp4", "to-"), ("Directory", "") })
            {
                var store = Value($@"{at}\shell\Convertino", "ExtendedSubCommandsKey") as string;
                using var items = Registry.CurrentUser.OpenSubKey($@"{root}\{store}\shell");
                var lines = items?.GetSubKeyNames().Order().Select(n => (Text: Value($@"{store}\shell\{n}", "MUIVerb") as string, Command: Value($@"{store}\shell\{n}\command", null) as string)).ToList() ?? [];
                o.WriteLine($"     {at}: {string.Join(" | ", lines.Select(l => l.Text))}");
                Check($"{at}: the flower first, a quoted path", lines.Count > 0 && lines[0].Command == $"\"{exe}\" menu --do flower \"%1\"");
                Check($"{at}: its conversions", wants.Length == 0 || lines.Skip(1).Any(l => l.Command!.Contains($"--do {wants}")));
                Check($"{at}: at most {Picks} of them", lines.Count <= Picks + 1);
            }
            int n = Count(root);
            Add(root, exe);
            Check("writing it again adds nothing", Count(root) == n);
            Remove(root);
            Check("another program's entry is left alone", Value(@"SystemFileAssociations\.png\shell\SomebodyElse", null) as string == "keep me");
            Check("nothing else is left behind", Count(root) == 4); // SystemFileAssociations, .png, shell, SomebodyElse
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(top, false); }
        o.WriteLine(failed == 0 ? "ALL OK" : $"{failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    static int Count(string path)
    {
        using var k = Registry.CurrentUser.OpenSubKey(path);
        return k?.GetSubKeyNames().Sum(n => 1 + Count($@"{path}\{n}")) ?? 0;
    }
}
