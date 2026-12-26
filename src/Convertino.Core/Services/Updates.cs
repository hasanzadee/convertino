using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Convertino.Services;

/// <summary>
/// Is there a newer release on GitHub? The check is one anonymous GET of the latest release (drafts and pre-releases are
/// excluded there). Nothing is downloaded until the user presses Update on the card; then the release's own installer does it. The automatic check runs only
/// after the user said yes on the one-time card (<see cref="Settings.CheckForUpdates"/>).
/// </summary>
public static class Updates
{
    public const string ReleasesPage = "https://github.com/hasanzadee/convertino/releases/latest";

    /// <summary>The notes of one release (the panel's version badge).</summary>
    public static string ReleaseUrl(string version) => $"https://github.com/hasanzadee/convertino/releases/tag/v{version}";
    const string Api = "https://api.github.com/repos/hasanzadee/convertino/releases/latest";
    static readonly TimeSpan Every = TimeSpan.FromDays(1);

    public sealed record Release(Version Version, string Url, string? Package = null, string? Sha256 = null);

    static string PackageName => OperatingSystem.IsWindows() ? "convertino-win-x64.zip" : OperatingSystem.IsMacOS()
        ? $"convertino-macos-{(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64")}.zip" : "convertino-linux-x64.tar.gz";

    /// <summary>Where the installers put the app. A copy run from somewhere else (portable, a build, a package manager's) isn't replaced.</summary>
    static string Home => OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Convertino")
        : OperatingSystem.IsMacOS() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", "Convertino.app", "Contents", "MacOS")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "convertino");

    /// <summary>Not /tmp on Linux: everyone can write there, and what's checked here is run a moment later.</summary>
    static string Work => OperatingSystem.IsLinux()
        ? Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "convertino", "update")
        : Path.Combine(Paths.Temp, "update");

    static void Clean() { try { if (Directory.Exists(Work)) Directory.Delete(Work, true); } catch { } }

    public static bool CanInstall(Release r) => !Packaged.Is && Services.Package.Current == Services.Package.Form.Own && r.Package != null && r.Sha256 != null
        && string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), Home, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public static string InstallText => L.T("Installs in a minute and starts again; settings stay");

    /// <summary>Download the release, check it against the SHA-256 GitHub lists for it, and hand over to its installer, which closes and restarts the app.</summary>
    public static async Task Install(Release r, Action<double>? progress = null, CancellationToken ct = default)
    {
        if (!CanInstall(r) || !r.Package!.StartsWith("https://github.com/hasanzadee/convertino/releases/download/", StringComparison.Ordinal)) throw new InvalidOperationException(L.En("This copy can't update itself"));
        Clean();
        var dir = Path.Combine(Work, r.Version.ToString());
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
        else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var file = Path.Combine(dir, PackageName);
        using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Convertino/{Cli.Version}");
            using var resp = await http.GetAsync(r.Package, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long size = resp.Content.Headers.ContentLength ?? 0, got = 0;
            if (size > 1L << 30) throw new IOException(L.En("The update doesn't look right"));
            await using var from = await resp.Content.ReadAsStreamAsync(ct);
            await using var to = File.Create(file);
            var buf = new byte[1 << 17];
            for (int n; (n = await from.ReadAsync(buf, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(60), ct)) > 0;)
            {
                await to.WriteAsync(buf.AsMemory(0, n), ct);
                if ((got += n) > 1L << 30) throw new IOException(L.En("The update doesn't look right"));
                if (size > 0) progress?.Invoke(.9 * got / size);
            }
        }
        await using (var s = File.OpenRead(file))
            if (!System.Convert.ToHexString(await SHA256.HashDataAsync(s, ct)).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException(L.En("The update doesn't match its checksum; nothing was changed"));
        Log.Info($"update {r.Version}: checksum ok, installing");
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            await Task.Run(() => ZipFile.ExtractToDirectory(file, dir), ct);
            psi = new("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(dir, "install.ps1") }) psi.ArgumentList.Add(a);
        }
        else
        {
            // unpacked by the system's own tools: they keep permissions and, on a Mac, the app's signature
            psi = new(OperatingSystem.IsMacOS() ? "/usr/bin/ditto" : "tar") { UseShellExecute = false, WorkingDirectory = dir };
            foreach (var a in OperatingSystem.IsMacOS() ? new[] { "-x", "-k", file, dir } : ["-xzf", file, "-C", dir]) psi.ArgumentList.Add(a);
            using (var p = Process.Start(psi)!) { await p.WaitForExitAsync(ct); if (p.ExitCode != 0) throw new IOException(L.En("The update doesn't look right")); }
            // in a session of its own: the installer has to outlive the app it's about to close, and launchd ends a login item's whole process group
            var sh = Path.Combine(dir, "convertino", "install.sh");
            var setsid = OperatingSystem.IsLinux() ? Paths.Which("setsid") : null;
            string[] run = OperatingSystem.IsMacOS() ? ["/usr/bin/perl", "-MPOSIX", "-e", "fork and exit; POSIX::setsid(); exec @ARGV", "/bin/bash", sh] : setsid != null ? [setsid, "--fork", "/bin/bash", sh] : ["/usr/bin/nohup", "/bin/bash", sh];
            psi = new(run[0]) { UseShellExecute = false, WorkingDirectory = dir };
            foreach (var a in run[1..]) psi.ArgumentList.Add(a);
        }
        progress?.Invoke(1);
        Process.Start(psi);
    }

    /// <summary>The Store's copy asks nobody and can't replace itself.</summary>
    public static string StoreText => L.T("This copy is from the Microsoft Store, which keeps it up to date");

    // the one-time question, the same on every platform
    public static string AskTitle => L.T("Notify about updates?");
    public static string AskText => L.T("Checks GitHub once a day; nothing else is sent.");
    public static string AskTip => L.T("Let Convertino tell you when a new version is out? It checks GitHub once a day; nothing else is sent.");

    /// <summary>Ask on start until answered (quitting without an answer asks again next time). Not in CI (screenshots).</summary>
    public static bool ShouldAsk => !Packaged.Is && Settings.Current.CheckForUpdates == null && Environment.GetEnvironmentVariable("CI") != "true";

    static readonly SemaphoreSlim Wake = new(0);

    public static void Answer(bool yes)
    {
        Settings.Current.CheckForUpdates = yes;
        Settings.Current.Save();
        Log.Info($"update check {(yes ? "on" : "off")}");
        if (yes) Wake.Release(); // check now rather than within the hour
    }

    public static string AnnounceTitle(Release r) => L.T("Convertino {0} is out", r.Version.ToString());
    public static string AnnounceText => Services.Package.HowToUpdate ?? L.T("You have {0} · click to open the release", Current.ToString());

    public static Version Current => Parse(Cli.Version) ?? new Version(0, 0, 0);

    /// <summary>"v1.2.0", "1.2" → 1.2.0; anything else → null.</summary>
    public static Version? Parse(string? tag)
    {
        if (!Version.TryParse(tag?.Trim().TrimStart('v', 'V'), out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>The latest release; null when its tag isn't a version. Throws when GitHub can't be reached.</summary>
    public static async Task<Release?> Latest(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Convertino/{Cli.Version}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var doc = JsonDocument.Parse(await http.GetStringAsync(Api, ct));
        var root = doc.RootElement;
        var v = Parse(root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null);
        if (v == null) return null;
        var url = root.TryGetProperty("html_url", out var u) && u.GetString() is { Length: > 0 } s ? s : ReleasesPage;
        string? pkg = null, sha = null;
        if (root.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
                if (a.GetProperty("name").GetString() == PackageName)
                {
                    pkg = a.GetProperty("browser_download_url").GetString();
                    if (a.TryGetProperty("digest", out var d) && d.GetString() is { } s2 && s2.StartsWith("sha256:", StringComparison.Ordinal)) sha = s2[7..];
                }
        return new Release(v, url, pkg, sha);
    }

    /// <summary>"Check for updates…": always answers, including when offline.</summary>
    public static async Task<(string Title, string Text, Release? New)> CheckNow()
    {
        if (Packaged.Is) return ("Convertino " + Current, StoreText, null);
        try
        {
            var r = await Task.Run(() => Latest());
            if (r != null && r.Version > Current) return (AnnounceTitle(r), AnnounceText, r);
            return (L.T("You're up to date"), L.T("Convertino {0} is the latest version", Current.ToString()), null);
        }
        catch (Exception ex)
        {
            Log.Info($"update check failed: {ex.Message}");
            return (L.T("Couldn't check for updates"), L.T("GitHub didn't answer · try again later"), null);
        }
    }

    /// <summary>
    /// Background check while the app runs: at most once a day, only with the user's yes, silent on any failure,
    /// and each new version is announced once. <paramref name="announce"/> runs on the UI thread.
    /// </summary>
    public static void StartDaily(Action<Release> announce)
    {
        _ = Task.Run(async () =>
        {
            // what the last update left behind; a moment later, its installer may still be finishing
            await Task.Delay(TimeSpan.FromMinutes(1));
            Clean();
            while (true)
            {
                try
                {
                    if (await Due() is { } r) Platform.Current.Ui.Post(() => announce(r));
                }
                catch (Exception ex) { Log.Info($"update check skipped: {ex.Message}"); }
                await Wake.WaitAsync(TimeSpan.FromHours(1));
            }
        });
    }

    static async Task<Release?> Due()
    {
        var s = Settings.Current;
        if (Packaged.Is || s.CheckForUpdates != true || DateTime.Now - s.LastUpdateCheck < Every) return null;
        s.LastUpdateCheck = DateTime.Now;
        s.Save();
        var r = await Latest();
        if (r == null || r.Version <= Current || r.Version.ToString() == s.LastNotifiedVersion) return null;
        s.LastNotifiedVersion = r.Version.ToString();
        s.Save();
        return r;
    }
}
