using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// Hands one HTML page and the files it uses to the browser over the loopback, for as long as it takes to print.
/// Opened straight from the disk, a page may point at file://some-server/share, and Windows would answer with the user's
/// sign-in; from here the browser refuses every file: address. The page itself runs in an origin of its own (sandbox), so its
/// scripts can show the pictures and styles around it but not read them. A random path keeps other programs out.
/// </summary>
sealed class PageServer : IDisposable
{
    readonly TcpListener _tcp = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _stop = new();
    readonly string _root, _key = System.Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    readonly string _page;

    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html", [".htm"] = "text/html", [".xhtml"] = "application/xhtml+xml", [".css"] = "text/css", [".js"] = "text/javascript", [".mjs"] = "text/javascript", [".json"] = "application/json",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp", [".avif"] = "image/avif", [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon", [".bmp"] = "image/bmp",
        [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".otf"] = "font/otf",
    };

    public string Url { get; }

    public PageServer(string page)
    {
        _page = Path.GetFullPath(page);
        // the whole drive, as with file:, so that ../css/site.css works; only the kinds of file a page is made of
        _root = Path.GetPathRoot(_page)!;
        _tcp.Start();
        var path = string.Join('/', Path.GetRelativePath(_root, _page).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Select(Uri.EscapeDataString));
        Url = $"http://127.0.0.1:{((IPEndPoint)_tcp.LocalEndpoint).Port}/{_key}/{path}";
        _ = Accept();
    }

    async Task Accept()
    {
        try { while (true) _ = Answer(await _tcp.AcceptTcpClientAsync(_stop.Token)); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    async Task Answer(TcpClient c)
    {
        using var _ = c;
        try
        {
            var s = c.GetStream();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            var buf = new byte[16384];
            int n = 0;
            while (n < buf.Length && buf.AsSpan(0, n).IndexOf("\r\n\r\n"u8) < 0)
            {
                int got = await s.ReadAsync(buf.AsMemory(n), limit.Token);
                if (got == 0) return;
                n += got;
            }
            var first = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0].Split(' ');
            var file = first.Length > 1 && first[0] == "GET" ? Find(first[1]) : null;
            if (file == null)
            {
                await s.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), limit.Token);
                return;
            }
            await using var f = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var type = Types[Path.GetExtension(file)];
            // fonts are the one thing a page of another origin has to be let read
            var head = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {f.Length}\r\nCache-Control: no-store\r\nContent-Security-Policy: sandbox allow-scripts\r\n"
                + (type.StartsWith("font/", StringComparison.Ordinal) ? "Access-Control-Allow-Origin: *\r\n" : "") + "Connection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head), limit.Token);
            await f.CopyToAsync(s, limit.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    string? Find(string target)
    {
        var path = target.Split('?', '#')[0];
        if (!path.StartsWith($"/{_key}/", StringComparison.Ordinal)) return null;
        var rel = Uri.UnescapeDataString(path[(_key.Length + 2)..]);
        // no other drive, server, device or alternate stream
        if (rel.StartsWith('/') || rel.StartsWith('\\') || OperatingSystem.IsWindows() && rel.Contains(':') || rel.Contains('\0')) return null;
        var full = Path.GetFullPath(Path.Combine(_root, rel));
        return full.StartsWith(_root, StringComparison.OrdinalIgnoreCase) && Types.ContainsKey(Path.GetExtension(full)) && File.Exists(full) ? full : null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _tcp.Stop();
    }
}
