using System.Diagnostics;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Convertino.Services;

/// <summary>
/// HTML → PDF with the browser that's already there (Edge, Chrome, Chromium, Brave …) running headless in a throw-away
/// profile. Documents, mail, books and drawings are turned into HTML first (<see cref="Docs"/>) and printed the same way,
/// so text stays text and drawings stay vectors. A Mac without such a browser falls back to its own text system.
/// </summary>
public static class HtmlPdf
{
    static readonly Lazy<string?> Found = new(Find);
    static readonly SemaphoreSlim Gate = new(3, 3);

    /// <summary>A real browser: needed wherever layout matters (slides, drawings).</summary>
    public static string? Browser => Found.Value;
    public static bool Available => Browser != null || MacText.Find() != null;

    static string? Find()
    {
        if (Environment.GetEnvironmentVariable("CONVERTINO_BROWSER") is { Length: > 0 } own) return File.Exists(own) ? own : null;
        if (OperatingSystem.IsWindows())
        {
            string[] roots = [.. new[] { "ProgramFiles", "ProgramFiles(x86)", "LocalAppData" }.Select(Environment.GetEnvironmentVariable).OfType<string>()];
            string[] apps = [@"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe", @"BraveSoftware\Brave-Browser\Application\brave.exe",
                @"Chromium\Application\chrome.exe", @"Vivaldi\Application\vivaldi.exe"];
            return apps.SelectMany(a => roots.Select(r => Path.Combine(r, a))).FirstOrDefault(File.Exists);
        }
        if (OperatingSystem.IsMacOS())
        {
            string[] roots = ["/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications")];
            string[] apps = ["Google Chrome", "Microsoft Edge", "Brave Browser", "Chromium", "Vivaldi"];
            return apps.SelectMany(a => roots.Select(r => $"{r}/{a}.app/Contents/MacOS/{a}")).FirstOrDefault(File.Exists);
        }
        return new[] { "google-chrome-stable", "google-chrome", "chromium", "chromium-browser", "microsoft-edge-stable", "microsoft-edge", "brave-browser", "vivaldi" }
            .Select(Paths.Which).FirstOrDefault(p => p != null);
    }

    /// <summary>A work folder the browser can read: Chromium from a snap sees neither /tmp nor hidden folders.</summary>
    public static string Work()
    {
        var root = Paths.Temp;
        if (OperatingSystem.IsLinux() && Browser is { } b)
        {
            string real = b;
            try { real = File.ResolveLinkTarget(b, true)?.FullName ?? b; } catch { }
            if (real.Contains("/snap", StringComparison.Ordinal) || b.StartsWith("/snap/", StringComparison.Ordinal) || File.Exists("/snap/bin/chromium") && Path.GetFileName(b).StartsWith("chromium", StringComparison.Ordinal))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "snap", "chromium", "common");
        }
        var d = Path.Combine(root, "convertino-web-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static void Drop(string work)
    {
        // the browser's helpers let go of the profile a moment after it exits
        for (int i = 0; i < 6 && Directory.Exists(work); i++)
            try { Directory.Delete(work, true); } catch { Thread.Sleep(120); }
    }

    /// <summary>Print a page. <paramref name="offline"/>: everything we generate or get from a stranger (mail, books) may not touch the network.</summary>
    public static async Task Print(string html, string pdf, bool offline, CancellationToken ct)
    {
        var work = Work();
        bool entered = false;
        try
        {
            if (Browser is not { } exe)
            {
                File.Move(await MacText.Make(html, "pdf", work, ct), pdf);
                return;
            }
            await Gate.WaitAsync(ct);
            entered = true;
            var made = Path.Combine(work, "out.pdf");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync",
                "--disable-background-networking", "--disable-component-update", "--mute-audio", "--hide-scrollbars", "--no-pdf-header-footer",
                "--user-data-dir=" + Path.Combine(work, "profile"), "--virtual-time-budget=10000", "--print-to-pdf=" + made }) psi.ArgumentList.Add(a);
            // an address nothing listens on: every request fails at once
            if (offline) { psi.ArgumentList.Add("--proxy-server=127.0.0.1:9"); psi.ArgumentList.Add("--proxy-bypass-list=<-loopback>"); }
            // a page of the user's own comes from a small loopback server: see PageServer for why not from the disk
            using var server = offline ? null : new PageServer(html);
            psi.ArgumentList.Add(server?.Url ?? new Uri(Path.GetFullPath(html)).AbsoluteUri);
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync(ct);
            _ = p.StandardOutput.ReadToEndAsync(ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(3));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                ct.ThrowIfCancellationRequested();
                throw new IOException(L.En("The page took too long to print"));
            }
            if (!File.Exists(made) || new FileInfo(made).Length == 0)
            {
                Log.Error($"browser print exit {p.ExitCode}: {(await err).Trim()}");
                throw new IOException(L.En("The browser couldn't print this page"));
            }
            File.Move(made, pdf);
        }
        finally
        {
            if (entered) Gate.Release();
            Drop(work);
        }
    }

    /// <summary>One PDF out of several, each starting with a bookmark.</summary>
    public static void Join(IReadOnlyList<(string Pdf, string Title)> parts, string dst)
    {
        using var all = new PdfDocument();
        foreach (var (pdf, title) in parts)
        {
            using var one = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
            for (int i = 0; i < one.PageCount; i++)
            {
                var page = all.AddPage(one.Pages[i]);
                if (i == 0) all.Outlines.Add(title, page);
            }
        }
        all.Save(dst);
    }

    /// <summary>Anything <see cref="Docs"/> can turn into HTML → a PDF beside it, or all of them as one PDF.</summary>
    public static async Task Convert(Job job, bool merge)
    {
        // merged in the order the names count: "page 2" before "page 10"
        var inputs = merge ? [.. job.Inputs.OrderBy(f => Path.GetFileName(f), Docs.NaturalOrder.Instance)] : job.Inputs;
        int n = inputs.Count;
        var parts = new List<(string, string)>();
        var work = Work();
        try
        {
            for (int i = 0; i < n; i++)
            {
                job.Token.ThrowIfCancellationRequested();
                job.Report(i, n, 0.1);
                var src = inputs[i];
                var pdf = Path.Combine(work, $"{i}.pdf");
                await One(src, pdf, job.Token);
                if (merge) { parts.Add((pdf, Path.GetFileNameWithoutExtension(src))); continue; }
                var dst = Paths.Beside(src, "pdf");
                File.Move(pdf, dst);
                job.Outputs.Add(dst);
            }
            if (merge)
            {
                var first = inputs[0];
                var stem = Path.GetFileNameWithoutExtension(first);
                var dst = Paths.Unique(Path.GetDirectoryName(first)!, n == 1 ? stem : $"{stem} +{n - 1}", "pdf");
                await Task.Run(() => Join(parts, dst), job.Token);
                job.Outputs.Add(dst);
            }
            job.Summary = Images.SizeSummary(job);
        }
        finally { Drop(work); }
    }

    /// <summary>Document → page images.</summary>
    public static async Task ToImages(Job job, string ext)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Report(i, job.Inputs.Count, 0.1);
            var work = Work();
            try
            {
                var pdf = Path.Combine(work, "p.pdf");
                await One(job.Inputs[i], pdf, job.Token);
                await Pdfs.SaveImages(job, job.Inputs[i], pdf, ext, 170);
            }
            finally { Drop(work); }
        }
    }

    static async Task One(string src, string pdf, CancellationToken ct)
    {
        // the user's own page: with the pictures and styles around it, as when it's opened (an MHTML file carries its own)
        if (Docs.IsPage(src)) { await Print(src, pdf, offline: Kinds.Ext(src) is "mht" or "mhtml", ct); return; }
        var work = Work();
        try
        {
            var html = Path.Combine(work, "doc.html");
            await File.WriteAllTextAsync(html, await Task.Run(() => Docs.ToHtml(src, Browser != null), ct), new UTF8Encoding(false), ct);
            await Print(html, pdf, offline: true, ct);
        }
        finally { Drop(work); }
    }
}
