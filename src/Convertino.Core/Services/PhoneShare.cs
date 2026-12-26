using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// Files to and from a phone over the local network: a small web server on this computer's LAN address, a page behind a
/// long random link (shown as a QR code) and nothing else. It hands out exactly the files it was given, by number; no
/// path ever comes from the request. Receiving is off unless asked for, and everything received goes into one folder under
/// a cleaned name. It ends with its window, or ten quiet minutes. Plain HTTP: a phone would refuse a home-made certificate.
/// </summary>
public sealed class PhoneShare : IDisposable
{
    public const int MaxFiles = 500;
    const int MaxConnections = 24, HeadBytes = 16384;
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);
    /// <summary>For one received file, and for all of them together.</summary>
    public const long MaxUpload = 2L << 30, MaxUploads = 8L << 30;

    readonly IReadOnlyList<string> _files;
    readonly string[] _names;
    readonly byte[] _key;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _slots = new(MaxConnections);
    readonly TimeSpan _quiet;
    readonly long _cap;
    readonly object _gate = new();
    readonly HashSet<int> _sent = [];
    readonly List<string> _received = [];
    TcpListener _tcp;
    long _lastUse = Environment.TickCount64, _receivedBytes;
    int _busy;
    volatile bool _receive, _closed;

    /// <summary>Raised on a worker thread: something was fetched or received, or it stopped.</summary>
    public event Action? Changed;

    public string Key { get; } = System.Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public IPAddress Address { get; private set; }
    public int Port { get; private set; }
    public string Url => $"http://{Address}:{Port}/{Key}/";
    public IReadOnlyList<string> Files => _files;
    /// <summary>How many of the files the phone has fetched to the end.</summary>
    public int Sent { get { lock (_sent) return _sent.Count; } }
    public IReadOnlyList<string> Received { get { lock (_received) return [.. _received]; } }
    public string ReceiveDir { get; }
    public bool Receive { get => _receive; set { _receive = value; Touch(); } }
    public bool Closed => _closed;
    public string? LastProblem { get; private set; }

    /// <summary>Time until it stops by itself; a transfer in progress keeps it open.</summary>
    public TimeSpan Left => Volatile.Read(ref _busy) > 0 ? _quiet : TimeSpan.FromMilliseconds(Math.Max(0, _quiet.TotalMilliseconds - (Environment.TickCount64 - Interlocked.Read(ref _lastUse))));

    public PhoneShare(IReadOnlyList<string> files, IPAddress address, bool receive = false, string? receiveDir = null, TimeSpan? quiet = null, long cap = MaxUpload)
    {
        _files = [.. files.Select(Path.GetFullPath).Where(File.Exists).Take(MaxFiles)];
        // two photo.jpg from different folders: the phone would mix them up
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _names = [.. _files.Select(f =>
        {
            string name = Path.GetFileName(f), n = name;
            for (int i = 2; !taken.Add(n); i++) n = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            return n;
        })];
        _key = Encoding.ASCII.GetBytes(Key);
        _receive = receive;
        // only made once something arrives
        ReceiveDir = receiveDir ?? Path.Combine(Fetch.DownloadsDir(), "Convertino");
        _quiet = quiet ?? Quiet;
        _cap = cap;
        Address = address;
        _tcp = Listen(address);
        _ = Watch();
    }

    TcpListener Listen(IPAddress address)
    {
        // only this one address, never "all interfaces": not reachable through a VPN or a second network card
        var tcp = new TcpListener(address, 0);
        tcp.Start(MaxConnections);
        Port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        _ = Accept(tcp);
        return tcp;
    }

    /// <summary>The same share on another of this computer's addresses (the QR code changes).</summary>
    public void Use(IPAddress address)
    {
        lock (_gate)
        {
            if (_closed || address.Equals(Address)) return;
            var old = _tcp;
            _tcp = Listen(address);
            Address = address;
            old.Stop();
        }
        Touch();
    }

    void Touch() => Interlocked.Exchange(ref _lastUse, Environment.TickCount64);

    async Task Watch()
    {
        try
        {
            while (Left > TimeSpan.Zero) await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_quiet.TotalSeconds / 20, 0.05, 5)), _stop.Token);
            Dispose();
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _stop.Cancel();
            _tcp.Stop();
        }
        Log.Info("phone share closed");
        Changed?.Invoke();
    }

    // ---------- addresses ----------

    /// <summary>This computer's addresses on local networks, the likeliest first: a real card with a gateway before virtual switches and VPNs.</summary>
    public static List<(IPAddress Address, string Name)> Addresses()
    {
        var list = new List<(IPAddress Address, string Name, int Rank)>();
        string[] madeUp = ["virtual", "vethernet", "hyper-v", "vmware", "virtualbox", "docker", "veth", "br-", "virbr", "wsl", "tap", "tun", "vpn", "wireguard", "wintun", "utun", "tailscale", "zerotier", "netbird", "bluetooth", "awdl", "llw", "bridge"];
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
                var ip = nic.GetIPProperties();
                bool gateway = false;
                try { gateway = ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)); }
                catch (PlatformNotSupportedException) { }
                string what = (nic.Name + " " + nic.Description).ToLowerInvariant();
                int rank = (gateway ? 0 : 4) + (madeUp.Any(what.Contains) ? 8 : 0) + (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1);
                foreach (var u in ip.UnicastAddresses)
                    // only home and office networks: never on an address the whole internet may reach
                    if (IsPrivate(u.Address)) list.Add((u.Address, nic.Name, rank));
            }
        }
        catch (NetworkInformationException ex) { Log.Error("network addresses", ex); }
        return [.. list.OrderBy(x => x.Rank).Select(x => (x.Address, x.Name)).DistinctBy(x => x.Address)];
    }

    static bool IsPrivate(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32;
    }

    // ---------- server ----------

    async Task Accept(TcpListener tcp)
    {
        try
        {
            while (true)
            {
                TcpClient c;
                try { c = await tcp.AcceptTcpClientAsync(_stop.Token); }
                // whoever knocked was gone before the door opened: the next one is still welcome. A stopped listener says so with another exception
                catch (SocketException) { await Task.Delay(20, _stop.Token); continue; }
                if (_slots.Wait(0)) { _ = Task.Run(() => Seated(c)); continue; }
                // full: a few may wait for a place, the rest are turned away, so nobody can pile up connections
                if (Interlocked.Increment(ref _waiting) > MostWaiting) { Interlocked.Decrement(ref _waiting); c.Dispose(); continue; }
                _ = Task.Run(async () =>
                {
                    bool place = false;
                    try { place = await Place(); }
                    catch (OperationCanceledException) { }
                    finally { Interlocked.Decrement(ref _waiting); }
                    if (place) { await Seated(c); return; }
                    using (c) try { await Head(c.GetStream(), 503, "Retry-After: 5\r\nContent-Length: 0\r\n").WaitAsync(TimeSpan.FromSeconds(2)); }
                        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
                });
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException) { }
    }

    const int MostWaiting = 24;
    int _waiting;
    /// <summary>Those who are in but have asked for nothing yet, and since when.</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<CancellationTokenSource, long> _silent = new();

    async Task Seated(TcpClient c) { try { await Answer(c); } finally { _slots.Release(); } }

    /// <summary>Waits for a place, twenty seconds at most. Whoever has been in for two seconds without a word makes room.</summary>
    async Task<bool> Place()
    {
        for (int i = 0; i < 80; i++)
        {
            if (await _slots.WaitAsync(250, _stop.Token)) return true;
            var idle = _silent.OrderBy(x => x.Value).FirstOrDefault();
            if (idle.Key != null && Environment.TickCount64 - idle.Value > 2000 && _silent.TryRemove(idle.Key, out _)) try { idle.Key.Cancel(); } catch (ObjectDisposedException) { }
        }
        return false;
    }

    sealed record Request(string Method, string Path, Dictionary<string, string> Headers, byte[] Rest);

    static async Task<Request?> Read(NetworkStream s, CancellationToken ct)
    {
        var buf = new byte[HeadBytes];
        int n = 0, end;
        while ((end = buf.AsSpan(0, n).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (n == buf.Length) return null;
            int got = await s.ReadAsync(buf.AsMemory(n), ct);
            if (got == 0) return null;
            n += got;
        }
        var lines = Encoding.ASCII.GetString(buf, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(1))
            if (l.IndexOf(':') is > 0 and var at) headers[l[..at].Trim()] = l[(at + 1)..].Trim();
        return new(first[0], first[1], headers, buf[(end + 4)..n]);
    }

    async Task Answer(TcpClient c)
    {
        using var _ = c;
        bool ours = false;
        try
        {
            c.NoDelay = true;
            var s = c.GetStream();
            Request? r;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                _silent[limit] = Environment.TickCount64;
                try { r = await Read(s, limit.Token); }
                finally { _silent.TryRemove(limit, out long _); }
            }
            if (r == null) return;
            // the same answer for a wrong key and a wrong path: nothing tells how close a guess was
            var parts = r.Path.Split('?', '#')[0].Split('/');
            if (parts.Length < 3 || parts[0].Length != 0 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[1]), _key))
            {
                await Plain(s, 404, "Not found");
                return;
            }
            ours = true;
            Interlocked.Increment(ref _busy);
            bool head = r.Method == "HEAD", get = head || r.Method == "GET";
            if (get && parts.Length == 3 && parts[2] == "") await Page(s, head);
            else if (get && parts.Length == 3 && parts[2] == "all.zip" && _files.Count > 1) await Zip(s, head);
            else if (get && parts.Length is 4 or 5 && parts[2] == "f" && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < _files.Count) await One(s, r, i, head);
            else if (r.Method == "POST" && parts.Length == 3 && parts[2] == "up") await Upload(s, r);
            else await Plain(s, get || r.Method == "POST" ? 404 : 405, "Not found");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException or UnauthorizedAccessException) { }
        catch (Exception ex) { Log.Error("phone share", ex); }
        finally { if (ours) { Interlocked.Decrement(ref _busy); Touch(); } }
    }

    const string Common = "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n";

    static string Reason(int code) => code switch
    {
        200 => "OK", 206 => "Partial Content", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 411 => "Length Required",
        413 => "Content Too Large", 415 => "Unsupported Media Type", 416 => "Range Not Satisfiable", 503 => "Service Unavailable", 507 => "Insufficient Storage", _ => "Error",
    };

    Task Head(NetworkStream s, int code, string headers) => Send(s, Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {Reason(code)}\r\n{headers}{Common}\r\n"));

    /// <summary>Write with a limit on standing still, not on the whole: a big file may take long, a phone that left may not hold a slot.</summary>
    async Task Send(NetworkStream s, ReadOnlyMemory<byte> data)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        await s.WriteAsync(data, limit.Token);
    }

    async Task Plain(NetworkStream s, int code, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        await Head(s, code, $"Content-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\n");
        await Send(s, body);
    }

    /// <summary>RFC 6266: a plain name for old clients, the real one in UTF-8 beside it.</summary>
    static string Disposition(string name)
    {
        var plain = new string([.. name.Select(ch => ch is >= ' ' and < (char)127 and not ('"' or '\\' or '%' or ';') ? ch : '_')]);
        var full = Uri.EscapeDataString(new string([.. name.Where(ch => ch >= ' ')])).Replace("'", "%27").Replace("(", "%28").Replace(")", "%29").Replace("*", "%2A");
        return $"attachment; filename=\"{plain}\"; filename*=UTF-8''{full}";
    }

    static string Mime(string file) => Kinds.Ext(file) switch
    {
        "jpg" or "jpeg" => "image/jpeg", "png" => "image/png", "gif" => "image/gif", "webp" => "image/webp", "heic" => "image/heic", "avif" => "image/avif",
        "pdf" => "application/pdf", "mp4" or "m4v" => "video/mp4", "mov" => "video/quicktime", "webm" => "video/webm", "mp3" => "audio/mpeg", "m4a" => "audio/mp4", "wav" => "audio/wav",
        "txt" => "text/plain", "zip" => "application/zip", "epub" => "application/epub+zip", "apk" => "application/vnd.android.package-archive",
        "docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    /// <summary>"bytes=0-99", "bytes=100-", "bytes=-100" → from, to (inclusive); null: send the whole file, unless <paramref name="impossible"/>.</summary>
    static (long From, long To)? Range(string? header, long size, out bool impossible)
    {
        impossible = false;
        if (header == null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(',')) return null;
        var p = header[6..].Split('-');
        if (p.Length != 2) return null;
        string a = p[0].Trim(), b = p[1].Trim();
        long? Num(string t) => long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
        long? from = Num(a), to = Num(b);
        if (a.Length > 0 && from == null || b.Length > 0 && to == null || from == null && to == null) return null;
        if (from == null)
        {
            impossible = to == 0 || size == 0;
            return impossible ? null : (Math.Max(0, size - to!.Value), size - 1);
        }
        if (to < from) return null;
        impossible = from >= size;
        return impossible ? null : (from.Value, Math.Min(to ?? size - 1, size - 1));
    }

    async Task One(NetworkStream s, Request r, int index, bool head)
    {
        FileStream f;
        // FileShare.Delete: sending a file mustn't stop the user from moving it
        try { f = new FileStream(_files[index], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Plain(s, 404, "Not found"); return; }
        await using var __ = f;
        long size = f.Length;
        var tag = $"\"{size:x}-{File.GetLastWriteTimeUtc(_files[index]).Ticks:x}\"";
        // the file changed since the first half was fetched: start over instead of gluing two versions
        var ask = r.Headers.TryGetValue("If-Range", out var same) && same != tag ? null : r.Headers.GetValueOrDefault("Range");
        var range = Range(ask, size, out bool impossible);
        if (impossible) { await Head(s, 416, $"Content-Range: bytes */{size}\r\nContent-Length: 0\r\n"); return; }
        long from = range?.From ?? 0, left = range is { } g ? g.To - g.From + 1 : size;
        bool toEnd = from + left == size;
        await Head(s, range == null ? 200 : 206, $"Content-Type: {Mime(_names[index])}\r\nContent-Length: {left}\r\nAccept-Ranges: bytes\r\nETag: {tag}\r\n"
            + (range is { } x ? $"Content-Range: bytes {x.From}-{x.To}/{size}\r\n" : "") + $"Content-Disposition: {Disposition(_names[index])}\r\n");
        if (head) return;
        f.Position = from;
        var buf = new byte[1 << 16];
        while (left > 0)
        {
            int n = await f.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), _stop.Token);
            if (n == 0) return; // it got shorter: the phone sees a broken download, not a wrong file
            await Send(s, buf.AsMemory(0, n));
            left -= n;
        }
        if (toEnd) { lock (_sent) _sent.Add(index); Changed?.Invoke(); }
    }

    async Task Zip(NetworkStream s, bool head)
    {
        // all of them have to be there before the phone is told "OK"
        foreach (var file in _files)
            try { using var probe = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastProblem = L.T("{0} isn't there any more", Path.GetFileName(file));
                Changed?.Invoke();
                await Plain(s, 404, LastProblem);
                return;
            }
        await Head(s, 200, $"Content-Type: application/zip\r\nContent-Disposition: {Disposition("Convertino.zip")}\r\n");
        if (head) return;
        s.WriteTimeout = 60_000;
        // written as it goes, nothing on the disk; stored, not squeezed: phones send photos and videos around
        try
        {
            await Task.Run(Write);
        }
        catch
        {
            // a reset, not a normal end: otherwise the phone keeps a ZIP with files missing and thinks it's whole
            s.Socket.LingerState = new LingerOption(true, 0);
            s.Socket.Close();
            throw;
        }
        lock (_sent) for (int i = 0; i < _files.Count; i++) _sent.Add(i);
        Changed?.Invoke();

        void Write()
        {
            var zip = new ZipArchive(s, ZipArchiveMode.Create, leaveOpen: true); // closed only when everything is in: that writes the list of files
            var buf = new byte[1 << 16];
            for (int i = 0; i < _files.Count; i++)
            {
                using var f = new FileStream(_files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var e = zip.CreateEntry(_names[i], CompressionLevel.NoCompression).Open();
                for (int n; (n = f.Read(buf)) > 0;) { _stop.Token.ThrowIfCancellationRequested(); e.Write(buf, 0, n); }
            }
            zip.Dispose();
        }
    }

    async Task Upload(NetworkStream s, Request r)
    {
        async Task No(int code, string why)
        {
            LastProblem = why;
            Changed?.Invoke();
            await Plain(s, code, why);
            await Drain(s);
        }
        if (!_receive) { await Plain(s, 403, L.T("Receiving is off")); await Drain(s); return; }
        if (!long.TryParse(r.Headers.GetValueOrDefault("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out long size)) { await Plain(s, 411, "Content-Length"); return; }
        if (size > _cap) { await No(413, L.T("Too big ({0}; {1} at most)", Paths.HumanSize(size), Paths.HumanSize(_cap))); return; }
        if (Interlocked.Add(ref _receivedBytes, size) > MaxUploads)
        {
            Interlocked.Add(ref _receivedBytes, -size);
            await No(413, L.T("That's enough for one go: open a new window to receive more"));
            return;
        }
        bool done = false;
        try { done = await Take(s, r, size, No); }
        finally { if (!done) Interlocked.Add(ref _receivedBytes, -size); } // only what was kept counts
    }

    async Task<bool> Take(NetworkStream s, Request r, long size, Func<int, string, Task> no)
    {
        string sent;
        try { sent = Uri.UnescapeDataString(r.Headers.GetValueOrDefault("X-Name") ?? ""); } catch (UriFormatException) { sent = ""; }
        Directory.CreateDirectory(ReceiveDir);
        // left by a crash
        foreach (var old in Directory.GetDirectories(ReceiveDir, ".receiving-*"))
            try { if (Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(old, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("phone share cleanup", ex); }
        try
        {
            if (new DriveInfo(ReceiveDir).AvailableFreeSpace < size + (200L << 20)) { await no(507, L.T("Not enough space on the disk")); return false; }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        // a folder of its own until the name is settled, so nothing half-received shows up among the files
        var work = Path.Combine(ReceiveDir, $".receiving-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            var part = Path.Combine(work, "part");
            byte[] first;
            await using (var f = new FileStream(part, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true))
            {
                int early = (int)Math.Min(size, r.Rest.Length);
                await f.WriteAsync(r.Rest.AsMemory(0, early), _stop.Token);
                long left = size - early;
                var buf = new byte[1 << 16];
                while (left > 0)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(60));
                    int n = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), limit.Token);
                    if (n == 0) return false; // the phone went away: no half file
                    await f.WriteAsync(buf.AsMemory(0, n), _stop.Token);
                    left -= n;
                }
                first = new byte[Math.Min(4096, size)];
                f.Position = 0;
                await f.ReadExactlyAsync(first, _stop.Token);
            }
            string name;
            // the same cleaning as a download from the web: no paths, no device names, nothing that runs under a harmless name
            try { name = Fetch.FinalName(sent, null, first, null); }
            catch (Fetch.Refused) { await no(415, L.T("That's a program with another file's name: not kept")); return false; }
            var named = Path.Combine(work, "f");
            Directory.CreateDirectory(named);
            File.Move(part, Path.Combine(named, name));
            var kept = Fetch.Keep(Path.Combine(named, name), ReceiveDir, null);
            lock (_received) _received.Add(kept);
            LastProblem = null;
            Log.Info($"phone share: received {Paths.HumanSize(size)}");
            Changed?.Invoke();
            try { await Plain(s, 200, Path.GetFileName(kept)); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { } // it's here all the same
            return true;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("phone share cleanup", ex); }
        }
    }

    /// <summary>Take in a little more of a refused upload, or the phone sees a cut connection instead of the reason.</summary>
    async Task Drain(NetworkStream s)
    {
        var buf = new byte[1 << 16];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try { for (int i = 0; i < 400 && await s.ReadAsync(buf, limit.Token) > 0; i++) { } }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
    }

    // ---------- the page ----------

    const string Css = """
        :root{color-scheme:light dark;--bg:#eff1f5;--card:#fff;--t:#4c4f69;--s:#6c6f85;--a:#8839ef;--at:#fff}
        @media(prefers-color-scheme:dark){:root{--bg:#1e1e2e;--card:#313244;--t:#cdd6f4;--s:#a6adc8;--a:#cba6f7;--at:#11111b}}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--t);font:16px/1.45 system-ui,sans-serif}
        main{max-width:560px;margin:0 auto;padding:20px 16px 40px}h1{font-size:20px;margin:4px 0 14px}h2{font-size:16px;margin:26px 0 10px}
        .f{display:flex;gap:12px;align-items:center;background:var(--card);border-radius:14px;padding:12px 14px;margin:8px 0;color:inherit;text-decoration:none}
        .f div{flex:1;min-width:0;overflow-wrap:anywhere}.f small{color:var(--s);display:block}
        .b{display:inline-block;background:var(--a);color:var(--at);border:0;border-radius:10px;padding:9px 16px;font:600 15px system-ui,sans-serif}
        .w{display:block;width:100%;text-align:center;text-decoration:none;padding:13px;margin:14px 0}p{color:var(--s);font-size:14px}input{position:absolute;opacity:0;width:1px;height:1px}
        """;

    // names travel percent-encoded in a header; each file is its own request, so its size is known ahead
    const string Script = """
        const l=document.getElementById('l'),q=[];let on=0;
        document.getElementById('i').onchange=e=>{for(const f of e.target.files){const d=document.createElement('div');d.className='f';const n=document.createElement('div');n.textContent=f.name;const p=document.createElement('small');p.textContent='…';n.append(p);d.append(n);l.append(d);q.push([f,p])}e.target.value='';go()};
        function go(){if(on||!q.length)return;on=1;const[f,p]=q.shift(),x=new XMLHttpRequest();x.open('POST','up');x.setRequestHeader('X-Name',encodeURIComponent(f.name));x.setRequestHeader('Content-Type','application/octet-stream');
        x.upload.onprogress=e=>{p.textContent=Math.round(100*e.loaded/Math.max(1,e.total))+' %'};x.onload=()=>{p.textContent=(x.status==200?'✓ ':'✕ ')+x.responseText;on=0;go()};x.onerror=()=>{p.textContent='✕';on=0;go()};x.send(f)}
        """;

    async Task Page(NetworkStream s, bool head)
    {
        static string E(string t) => WebUtility.HtmlEncode(t);
        var nonce = System.Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var b = new StringBuilder($"<!doctype html><html lang=\"{E(L.Code)}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Convertino</title><style nonce=\"{nonce}\">{Css}</style></head><body><main><h1>Convertino</h1>");
        for (int i = 0; i < _files.Count; i++)
            b.Append($"<a class=\"f\" download href=\"f/{i}/{E(Uri.EscapeDataString(_names[i]))}\"><div>{E(_names[i])}<small>{E(Paths.HumanSize(Paths.SizeOf(_files[i])))}</small></div><span class=\"b\">{E(L.T("Save"))}</span></a>");
        if (_files.Count > 1) b.Append($"<a class=\"b w\" download href=\"all.zip\">{E(L.T("All of them as .zip"))}</a>");
        if (_receive)
            b.Append($"<h2>{E(L.T("Send to the computer"))}</h2><label class=\"b w\">{E(L.T("Choose files"))}<input id=\"i\" type=\"file\" multiple></label><div id=\"l\"></div><script nonce=\"{nonce}\">{Script}</script>");
        b.Append($"<p>{E(L.T("This page works on the same network only, until its window on the computer is closed. The connection isn't encrypted."))}</p></main></body></html>");
        var body = Encoding.UTF8.GetBytes(b.ToString());
        await Head(s, 200, $"Content-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nContent-Security-Policy: default-src 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n");
        if (!head) await Send(s, body);
    }

    // ---------- command line ----------

    internal const string Usage = """
        usage: convertino send <files…> [--receive] [--address <ip>] [--minutes 10]
               convertino receive [--to <folder>] [--address <ip>] [--minutes 10]
        """;

    public static async Task<int> Command(string[] a, TextWriter o)
    {
        bool receive = a[0] == "receive";
        var files = new List<string>();
        string? to = null;
        IPAddress? ip = null;
        double minutes = Quiet.TotalMinutes;
        for (int i = 1; i < a.Length; i++)
        {
            string? next = i + 1 < a.Length ? a[i + 1] : null;
            if (a[i] == "--receive") receive = true;
            else if (a[i] == "--to" && next != null) { to = Path.GetFullPath(next); i++; }
            else if (a[i] == "--address" && IPAddress.TryParse(next, out ip) && (IsPrivate(ip) || IPAddress.IsLoopback(ip))) i++;
            else if (a[i] == "--minutes" && double.TryParse(next, CultureInfo.InvariantCulture, out minutes) && minutes is > 0 and <= 240) i++;
            else if (a[i].StartsWith("--")) { o.WriteLine(Usage); return 2; }
            else if (File.Exists(a[i])) files.Add(a[i]);
            else { o.WriteLine(Directory.Exists(a[i]) ? $"{a[i]} is a folder: zip it first (convertino run zip …)" : $"not found: {a[i]}"); return 2; }
        }
        if (files.Count == 0 && !receive) { o.WriteLine(Usage); return 2; }
        if (files.Count > MaxFiles) { o.WriteLine($"at most {MaxFiles} files at once"); return 2; }
        ip ??= Addresses().Select(x => x.Address).FirstOrDefault();
        if (ip == null) { o.WriteLine("this computer isn't on a local network"); return 1; }
        using var share = new PhoneShare(files, ip, receive, to, TimeSpan.FromMinutes(minutes));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int seen = 0;
        share.Changed += () =>
        {
            lock (o) for (var got = share.Received; seen < got.Count; seen++) { o.WriteLine($"received {got[seen]}"); o.Flush(); }
            if (share.Closed) done.TrySetResult();
        };
        o.WriteLine(share.Url);
        if (!Console.IsOutputRedirected) o.WriteLine(Qr.Text(share.Url));
        o.WriteLine($"open it on a phone in the same network (not encrypted); stops after {minutes.ToString("0.##", CultureInfo.InvariantCulture)} quiet minutes, or Ctrl+C");
        o.Flush();
        ConsoleCancelEventHandler h = (_, e) => { e.Cancel = true; done.TrySetResult(); };
        Console.CancelKeyPress += h;
        await done.Task;
        Console.CancelKeyPress -= h;
        return 0;
    }
}
