using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Convertino.Input;
using Convertino.Native;
using Convertino.Overlay;

namespace Convertino;

/// <summary>Developer helper: render the flower to a PNG without a live drag.</summary>
static class Dev
{
    /// <summary>Run one action headless: Convertino.exe --run &lt;actionId&gt; file…  → results in the log.</summary>
    public static async Task Run(string id, string[] files)
    {
        files = files.Select(Path.GetFullPath).ToArray();
        var all = Catalog.All(files).ToList();
        var action = all.FirstOrDefault(a => a.Id == id);
        if (action == null)
        {
            Log.Info($"DEV run: no action '{id}'. Available: {string.Join(", ", all.Select(a => a.Id))}");
            return;
        }
        var job = new Job { Inputs = files, Action = action, Token = CancellationToken.None };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await Task.Run(() => action.Run(job));
            Log.Info($"DEV run {id} OK {sw.ElapsedMilliseconds} ms → {string.Join(" | ", job.Outputs)} :: {job.Title} :: {job.Summary}");
        }
        catch (Exception ex) { Log.Error($"DEV run {id} FAILED", ex); }
    }

    /// <summary>
    /// Convertino.exe --snapshot out.png [theme] [img|tools|more|formats|pdf|video] [hover] [quick|exact] [file]: one ring of the flower as a PNG.
    /// img, tools, more and formats are the four rings of an image (Convert, Tools, More tools, More formats);
    /// quick / exact also run the live preview first (estimates and the hub's look, or the full runs' exact sizes).
    /// </summary>
    public static void Snapshot(string outPath, string kind, int hover, string? ahead = null, string? file = null)
    {
        var sample = file ?? kind switch
        {
            "pdf" => @"C:\Windows\Help\sample.pdf",
            "video" => @"C:\x\clip.mp4",
            _ => @"C:\Windows\Web\Wallpaper\Windows\img0.jpg",
        };
        var pages = Catalog.For([sample]);
        var view = new FlowerView { Width = RadialWindow.SizeDip, Height = RadialWindow.SizeDip };
        view.HubTitle = "1.1 MB";
        view.HubSub = Path.GetFileName(sample);
        view.HubBadge = Kinds.Badge(sample);
        view.Appear();
        view.SetMode(HubMode.Info);
        var rings = pages.Rings.ToList();
        string name = kind switch { "tools" => "Tools", "tools2" => "Tools 2", "more" => "More tools", "formats" => "More formats", "recipes" => "Recipes", _ => "Convert" };
        int page = Math.Max(0, rings.FindIndex(r => r.Key == name));
        view.SetPages(rings.Count, page);
        view.SetPetals(rings[page].Petals, 1);
        Preview? pv = null;
        if (ahead is "quick" or "exact") Settings.Current.LivePreview = true;
        if (ahead is "quick" or "exact" && (pv = Preview.For([sample])) != null)
        {
            Task.Run(() => pv.Settle(rings[page].Petals, ahead == "exact")).GetAwaiter().GetResult(); // not on the dispatcher: Settle awaits
            view.Ahead = pv;
        }
        view.SetHover(hover);
        Render(view, outPath);
        pv?.Dispose();
        pv?.Closed.Wait(10_000);
    }

    /// <summary>The flower over a fake warm wallpaper (like the macOS demo), at 2×, animations settled.</summary>
    internal static void Render(FlowerView view, string outPath)
    {
        var size = new Size(RadialWindow.SizeDip, RadialWindow.SizeDip);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
        {
            var lg = new LinearGradientBrush(Color.FromRgb(0xf7, 0x9d, 0x3c), Color.FromRgb(0xe8, 0x3a, 0x5a), 60);
            dc.DrawRectangle(lg, null, new Rect(size));
            var rg = new RadialGradientBrush(Color.FromArgb(180, 0x8a, 0x7c, 0xf0), Colors.Transparent) { Center = new Point(.8, .9), GradientOrigin = new Point(.8, .9), RadiusX = .6, RadiusY = .6 };
            dc.DrawRectangle(rg, null, new Rect(size));
        }
        var bgBmp = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bgBmp.Render(bg);
        var blurred = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        var blurHost = new System.Windows.Controls.Image { Source = bgBmp, Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 30 } };
        blurHost.Measure(size); blurHost.Arrange(new Rect(size));
        blurred.Render(blurHost);
        view.Backdrop = blurred;

        view.Settle();
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();

        var scale = 2.0;
        var rtb = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var root = new DrawingVisual();
        using (var dc = root.RenderOpen()) dc.DrawImage(bgBmp, new Rect(size));
        rtb.Render(root);
        rtb.Render(view);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }

    /// <summary>
    /// Convertino.exe --browser-drop-selftest outDir: drags laid out the way Chrome, Edge and Firefox lay them out (virtual
    /// files as HGLOBAL or IStream, DownloadURL, x-moz-url, CF_HTML, their CF_HDROP temp copies, raw PNG / DIB) handed to WPF
    /// as foreign OLE data objects, read by the overlay's own code and dropped on petals against a local web server
    /// (<see cref="WebSelfTest"/>). Nothing is shown, nothing leaves localhost, results go to outDir\Downloads. Returns the failures.
    /// </summary>
    public static Task<int> BrowserDropSelfTest(string outDir) => WebSelfTest.Run(outDir, "windows", c =>
    {
        var data = new DataObject(new FakeBrowserDrag(c));
        return (new ComDrag(data), OverlayController.DevFiles(data));
    });

    /// <summary>
    /// Convertino.exe --paging-selftest outDir: feeds the real hook callbacks (GlobalInput) the WM_MOUSEWHEEL, VK_TAB and Shift
    /// data Windows sends mid-drag and checks that the real overlay (OverlayController) cycles every ring, that Tab and the
    /// wheel over the flower are swallowed and nothing else is (Alt/Win/Ctrl+Tab, the wheel elsewhere, half a Tab press). Touches nothing on the desktop: no hooks are installed, no
    /// input is injected, the flower window is never shown. Writes results.txt and one PNG per ring (from the overlay's own view).
    /// </summary>
    public static void PagingSelfTest(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Settings.Current.LivePreview = false; // paging only: no background runs for the sample picture
        const int VK_LSHIFT = 0xA0, VK_LCONTROL = 0xA2, VK_CONTROL = 0x11, VK_LWIN = 0x5B, VK_TAB = 0x09, VK_ESCAPE = 0x1B;
        var input = new GlobalInput(Application.Current.Dispatcher); // never started: no hooks
        var held = new HashSet<int>();
        input.IsKeyDown = held.Contains; // modifiers as the hook would see them, not the real keyboard
        var overlay = new OverlayController(input);
        var at = new RECT { Left = 100, Top = 100, Right = 560, Bottom = 560 };
        var report = new List<string>();
        int failed = 0;
        Recipes.Enabled = Handy.Enabled = false; // the sample picture's four rings, whatever recipes.json holds

        void Pump() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        void Step(string what, Func<IntPtr> act, bool swallowed, string ring, int pauseMs = 260)
        {
            Thread.Sleep(pauseMs); // wheel bursts end after 220 ms, Tab repeats after 140 ms
            var r = act();
            Pump();
            bool ok = (r != IntPtr.Zero) == swallowed && overlay.DevRing.StartsWith(ring, StringComparison.Ordinal);
            if (!ok) failed++;
            report.Add($"{(ok ? "PASS" : "FAIL")}  {what,-36} → {overlay.DevRing,-16}  {(r != IntPtr.Zero ? "swallowed" : "passed on")}" +
                       (ok ? "" : $"   (expected {ring}…, {(swallowed ? "swallowed" : "passed on")})"));
        }
        void Shot(string name) => Render(overlay.DevView, Path.Combine(outDir, name + ".png"));
        IntPtr Both(Func<IntPtr> a, Func<IntPtr> b) { var r = a(); Pump(); return r | b(); }
        IntPtr Tab(bool alt = false) => Both(() => input.DevKey(VK_TAB, false, alt), () => input.DevKey(VK_TAB, true, alt));
        IntPtr Held(int vk, Func<IntPtr> act) { held.Add(vk); try { return act(); } finally { held.Remove(vk); } }
        void Open()
        {
            Thread.Sleep(300); Pump(); Pump(); // let an earlier close finish
            overlay.DevBloom([@"C:\Windows\Web\Wallpaper\Windows\img0.jpg"], at);
            Pump();
        }

        Open();
        // the swallow area is the window's real rect (in pixels, so it scales with the DPI)
        var area = input.Paging ?? at;
        var inside = new POINT((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2);
        var outside = new POINT(area.Right + 200, inside.Y);
        report.Add($"      open an image mid-drag                 → {overlay.DevRing}  (swallow area {area.Left},{area.Top} {area.Width}×{area.Height})");
        Shot("ring1");
        Step("wheel down over the flower", () => input.DevWheel(inside, -120), true, "2/");
        Step("wheel down again, same burst", () => input.DevWheel(inside, -120), true, "2/", pauseMs: 40);
        Shot("ring2"); // after the burst: rendering takes longer than the burst gap
        Step("Tab (down + up)", () => Tab(), true, "3/");
        Shot("ring3");
        Step("Tab held (key repeat)", () => Both(() => input.DevKey(VK_TAB, false), () => input.DevKey(VK_TAB, false)), true, "4/");
        Step("Tab up", () => input.DevKey(VK_TAB, true), true, "4/", pauseMs: 40);
        Shot("ring4");
        Step("wheel down: the last page", () => input.DevWheel(inside, -120), true, "5/");
        Step("wheel down: wraps to Convert", () => input.DevWheel(inside, -120), true, "1/");
        Step("wheel up: wraps back", () => input.DevWheel(inside, 120), true, "5/");
        Step("Shift down", () => input.DevKey(VK_LSHIFT, false), false, "5/");
        Step("  + Tab: previous", () => Tab(), true, "4/");
        Step("  Shift up: no extra flip", () => input.DevKey(VK_LSHIFT, true), false, "4/");
        Step("Shift tapped: next", () => Both(() => input.DevKey(VK_LSHIFT, false), () => input.DevKey(VK_LSHIFT, true)), false, "5/");
        Step("Shift down", () => input.DevKey(VK_LSHIFT, false), false, "5/");
        Step("  + wheel down: next", () => input.DevWheel(inside, -120), true, "1/");
        Step("  Shift up: no extra flip", () => input.DevKey(VK_LSHIFT, true), false, "1/");
        Step("wheel off the flower", () => input.DevWheel(outside, -120), false, "1/");
        // system chords are the system's, unless the modifier is the trigger key
        Step("Alt+Tab", () => Tab(alt: true), false, "1/");
        Step("Win+Tab", () => Held(VK_LWIN, () => Tab()), false, "1/");
        Step("Ctrl+Tab", () => Held(VK_CONTROL, () => Tab()), false, "1/");
        Settings.Current.TriggerKey = TriggerKey.Ctrl; // in memory only, never saved
        Step("trigger Ctrl: Ctrl down", () => input.DevKey(VK_LCONTROL, false), false, "1/");
        Step("  + Tab: next", () => Held(VK_CONTROL, () => Tab()), true, "2/");
        Step("  Ctrl up: no extra flip", () => input.DevKey(VK_LCONTROL, true), false, "2/");
        Settings.Current.TriggerKey = TriggerKey.Alt;
        Step("trigger Alt: Alt+Tab pages", () => Tab(alt: true), true, "3/");
        Settings.Current.TriggerKey = TriggerKey.Shift;
        // a Tab press belongs to whoever saw it go down: no app gets half of one
        Step("Tab down", () => input.DevKey(VK_TAB, false), true, "4/");
        Step("  Esc closes the flower", () => Both(() => input.DevKey(VK_ESCAPE, false), () => input.DevKey(VK_ESCAPE, true)), false, "");
        Step("  Tab repeat after closing", () => input.DevKey(VK_TAB, false), true, "", pauseMs: 40);
        Step("  Tab up after closing", () => input.DevKey(VK_TAB, true), true, "", pauseMs: 40);
        Step("Tab while closed", () => Tab(), false, "");
        Step("wheel while closed", () => input.DevWheel(inside, -120), false, "");
        Step("Tab down while closed", () => input.DevKey(VK_TAB, false), false, "");
        Open();
        Step("  flower opens, Tab repeat", () => input.DevKey(VK_TAB, false), false, "1/", pauseMs: 40);
        Step("  Tab up", () => input.DevKey(VK_TAB, true), false, "1/", pauseMs: 40);
        Step("next Tab is the flower's", () => Tab(), true, "2/");

        // typing: letters are the flower's while it's open, and only then
        IntPtr Type(int vk) => Both(() => input.DevKey(vk, false), () => input.DevKey(vk, true));
        void Search(string what, Func<IntPtr> act, bool swallowed, string hub, string petals)
        {
            var r = act();
            Pump();
            bool ok = (r != IntPtr.Zero) == swallowed && overlay.DevHub == hub && (petals.Length == 0 || overlay.DevPetals == petals);
            if (!ok) failed++;
            report.Add($"{(ok ? "PASS" : "FAIL")}  {what,-36} → {overlay.DevHub}: {overlay.DevPetals}  {(r != IntPtr.Zero ? "swallowed" : "passed on")}" + (ok ? "" : $"   (expected {hub}: {petals})"));
        }
        L.Use("en");
        input.CharOf = (vk, _) => vk is >= 'A' and <= 'Z' ? (char)(vk + 32) : '\0';
        Step("next Tab", () => Tab(), true, "3/");
        string info = overlay.DevHub;
        Search("type P", () => Type('P'), true, "“p”", "");
        Shot("search");
        Search("type N: PNG from another ring", () => Type('N'), true, "“pn”", "to-png");
        Search("type Q: nothing has it", () => Type('Q'), true, "“pn”", "to-png");
        Search("Ctrl+C isn't typing", () => Held(VK_CONTROL, () => Type('C')), false, "“pn”", "to-png");
        Search("a comma isn't a letter here", () => Type(0xBC), false, "“pn”", "to-png");
        Search("Backspace", () => Type(0x08), true, "“p”", "");
        Search("Backspace: all of them again", () => Type(0x08), true, info, "");
        Step("  on the ring it started from", () => IntPtr.Zero, false, "3/");
        L.Use("ru");
        input.CharOf = (vk, _) => vk == 'J' ? 'о' : vk is >= 'A' and <= 'Z' ? PetalSearch.ByPosition((char)(vk + 32), "ru") : '\0';
        Open();
        Search("Russian keys: the П,Т,П keys → PNG", () => Both(() => Type('P'), () => Both(() => Type('N'), () => Type('G'))), true, "“png”", "to-png");
        Open();
        Search("Russian: оч → Очистить (jx: JXL)", () => Both(() => Type('J'), () => Type('X')), true, "“оч”", "meta to-jxl");
        Shot("search-ru");
        L.Use(Settings.Current.Language);
        Both(() => input.DevKey('A', false), () => Both(() => input.DevKey(VK_ESCAPE, false), () => input.DevKey(VK_ESCAPE, true)));
        Search("held letter let go after closing", () => input.DevKey('A', true), true, overlay.DevHub, "");
        Thread.Sleep(400); Pump(); Pump();
        Search("typing while closed", () => Type('P'), false, overlay.DevHub, "");

        // a list longer than Pages.MaxPetals carries on in a second ring of the same name, spread evenly
        var many = Enumerable.Range(1, 23).Select(i => Catalog.Tool($"t{i}", $"T{i}", "tag", "test", _ => Task.CompletedTask)).ToList();
        var split = new Pages([], many, "", "").Rings;
        string got = string.Join(" · ", split.Select(r => $"{r.Key} ({r.Petals.Count})"));
        bool splitOk = got == "Tools (8) · Tools 2 (8) · Tools 3 (7)";
        if (!splitOk) failed++;
        report.Add($"{(splitOk ? "PASS" : "FAIL")}  {"23 tools",-36} → {got}");

        // your recipes get a ring of their own, one flip from Convert
        var mine = new Pages([.. many.Take(2)], [.. many.Take(3)], "", "") { Recipes = [.. many.Take(1)], More = [.. many.Take(1)] }.Rings;
        got = string.Join(" · ", mine.Select(r => r.Key));
        bool mineOk = got == "Convert · Recipes · Tools · More tools";
        if (!mineOk) failed++;
        report.Add($"{(mineOk ? "PASS" : "FAIL")}  {"recipes ring",-36} → {got}");

        report.Add(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
        File.WriteAllLines(Path.Combine(outDir, "results.txt"), report);
        Log.Info("DEV paging selftest: " + (failed == 0 ? "all pass" : $"{failed} failed"));
    }
}
