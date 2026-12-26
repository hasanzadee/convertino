using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// llama.cpp's own server, run for the assistant on this computer only: loopback, a random port, a key made up for each run
/// (handed over in the environment, since other users can read command lines), no web page, no tools, no downloads of its own. It
/// stops when nothing has been asked for a while and when the app ends, however it ends.
/// </summary>
public sealed partial class Llama
{
    /// <summary>The id of the program among <see cref="Models"/>; the language models are entries of their own.</summary>
    public const string Runtime = "llama";
    const string Build = "b13171"; // the last official build with a version for Intel Macs too
    const int Context = 8192, IdleSeconds = 180;

    // with Vulkan where there is a build: it has the processor's code too, and even a laptop's built-in graphics read a page ten times faster
    static (string Asset, string Sha256, long Bytes) Package => (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "mac" : "linux", RuntimeInformation.ProcessArchitecture) switch
    {
        ("win", Architecture.Arm64) => ("win-cpu-arm64.zip", "ce9979d10ef19cda45ffcec16fe32ccb390ab25b3316ddf2ccf4246cbbd12c98", 13_681_975),
        ("win", _) => ("win-vulkan-x64.zip", "71436f810fce3195ce5f90603184cc14da31f5401c60d1624ef8c723ff74a0cd", 39_010_051),
        ("mac", Architecture.Arm64) => ("macos-arm64.tar.gz", "2aabc6be47f7287c30c734c6af2118a765b8e1db17bde84af3a34c134561d84b", 17_281_988),
        ("mac", _) => ("macos-x64.tar.gz", "bae9cd399cb4d676a85c736edbc7c0ef4e186a5be615efd0b8d17bdaaff04b86", 12_864_698),
        (_, Architecture.Arm64) => ("ubuntu-arm64.tar.gz", "3e4742f96a224d3e28f5eddb9e35dbe69927e63f9abde50fd42231038c4e237d", 19_460_825),
        _ => ("ubuntu-vulkan-x64.tar.gz", "40233e459624654c2d05cc4e43df51c3072be4ac255e3d83e69380fe1a2708b0", 36_947_787),
    };

    internal static IEnumerable<Models.Model> Catalog()
    {
        var (asset, sha, bytes) = Package;
        yield return new(Runtime, $"llama-{Build}-{asset}", $"https://github.com/ggml-org/llama.cpp/releases/download/{Build}/llama-{Build}-bin-{asset}", sha, bytes, $"llama.cpp {Build} (MIT)", L.En("Assistant"), Onnx: false);
        yield return new(Assistant.Small, "qwen3.5-2b-q4_k_m.gguf", "https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/resolve/f6d5376be1edb4d416d56da11e5397a961aca8ae/Qwen3.5-2B-Q4_K_M.gguf",
            "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223", 1_280_835_840, "Qwen3.5 2B (Apache-2.0)", L.En("Assistant"), Onnx: false);
        yield return new(Assistant.Better, "qwen3.5-4b-q4_k_m.gguf", "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/Qwen3.5-4B-Q4_K_M.gguf",
            "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", 2_740_937_888, "Qwen3.5 4B (Apache-2.0)", L.En("Assistant"), Onnx: false);
    }

    readonly Process _process;
    int _busy;
    DateTime _used = DateTime.UtcNow;
    readonly string _model;

    internal Wire Wire { get; }
    internal string Key { get; }
    public string Name { get; }

    Llama(Process p, Wire wire, string key, Models.Model m, bool graphics) => (_process, Wire, Key, _model, Name, _graphics) = (p, wire, key, m.Id, Regex.Replace(m.Name, @"\s*\(.*\)$", ""), graphics);

    /// <summary>It ended in the middle of an answer: with the graphics card the next one goes without.</summary>
    internal bool Fell()
    {
        try { if (!_process.HasExited) return false; } catch (InvalidOperationException) { }
        if (_graphics) _noGraphics = true;
        return true;
    }

    static readonly SemaphoreSlim Gate = new(1, 1);
    static Llama? _now;
    static Timer? _idle;
    // a graphics driver that brought the server down once isn't trusted again in this run
    static bool _noGraphics;
    readonly bool _graphics;
    static bool Graphics => Settings.Current.Assistant.Graphics && !_noGraphics;

    /// <summary>Held while a question is being answered: the idle clock starts after it.</summary>
    internal IDisposable Busy()
    {
        Interlocked.Increment(ref _busy);
        return new Done(() => { _used = DateTime.UtcNow; Interlocked.Decrement(ref _busy); });
    }

    sealed class Done(Action end) : IDisposable { Action? _end = end; public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke(); }

    /// <summary>The server with this model, started if it isn't up. One at a time: two would share the same memory and processor.</summary>
    internal static async Task<Llama> Start(Models.Model model, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (_now is { } up && up._model == model.Id && up._graphics == Graphics && !up._process.HasExited) { up._used = DateTime.UtcNow; return up; }
            // someone else's question to the other model is let finish
            while (_now is { _busy: > 0 } other && !other._process.HasExited) await Task.Delay(200, ct);
            Stop();
            if (Room(model) is { } lack) throw new InvalidOperationException(lack);
            // a second or two, and the file is in memory for the model afterwards: one changed byte in the middle gives nonsense, not an error
            if (!await Task.Run(() => Models.Whole(model, ct), ct)) throw Damaged(model);
            var exe = await Task.Run(() => Unpacked(ct), ct);
            Sweep();
            for (int attempt = 0; ; attempt++)
            {
                bool graphics = Graphics;
                try { return _now = await Launch(exe, model, graphics, ct); }
                catch (PortTaken) when (attempt < 2) { }
                catch (IOException) when (graphics) { _noGraphics = true; Log.Info("llama: once more without the graphics card"); }
            }
        }
        finally { Gate.Release(); }
    }

    sealed class PortTaken : Exception;

    /// <summary>A file that isn't what was downloaded is put away, so the next use asks for it again instead of failing the same way.</summary>
    static IOException Damaged(Models.Model m)
    {
        Models.Remove(m);
        return new(L.En("The file of the AI model was damaged and has been removed. The next use downloads it again ({0}).", Paths.HumanSize(m.Size)));
    }

    /// <summary>What a model takes to work: itself, what it keeps of the text, and some for everybody else.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong Total, Available, TotalCommit, AvailableCommit, TotalVirtual, AvailableVirtual, Extended; }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    static long Takes(Models.Model m) => m.Bytes * 5 / 4 + (512L << 20);

    /// <summary>Null when there is memory for it now, else a sentence about how much is missing. What is free counts, not what is built in.</summary>
    internal static string? Room(Models.Model m)
    {
        if (_now is { } up && up._model == m.Id && !up._process.HasExited) return null;
        // the figures are those of the last collection, so there has to be one
        GC.Collect(0);
        var info = GC.GetGCMemoryInfo();
        long all = info.TotalAvailableMemoryBytes, free = all - info.MemoryLoadBytes;
        // Windows turns an allocation down when what all programs were promised is used up, however much is still free
        if (OperatingSystem.IsWindows() && new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() } is var now && GlobalMemoryStatusEx(ref now)) free = Math.Min(free, (long)Math.Min(now.AvailableCommit, long.MaxValue));
        if (int.TryParse(Environment.GetEnvironmentVariable("CONVERTINO_FREE_MB"), out int mb)) free = (long)mb << 20; // for trying this out
        // the other model makes room when it goes
        if (_now is { } other && !other._process.HasExited) try { free += other._process.WorkingSet64; } catch (InvalidOperationException) { }
        if (all <= 0 || free >= Takes(m)) return null;
        return L.En("{0} needs {1} of free memory and {2} is free now.", Regex.Replace(m.Name, @"\s*\(.*\)$", ""), Paths.HumanSize(Takes(m)), Paths.HumanSize(Math.Max(0, free)));
    }

    static async Task<Llama> Launch(string exe, Models.Model model, bool graphics, CancellationToken ct)
    {
        int port;
        using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)) { s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); port = ((IPEndPoint)s.LocalEndPoint!).Port; }
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var a in new[]
        {
            "--model", model.Path, "--host", "127.0.0.1", "--port", port.ToString(), "--ctx-size", Context.ToString(), "--parallel", "1", "--threads", Math.Clamp(Environment.ProcessorCount / 2, 2, 8).ToString(),
            "--reasoning", "off", "--cache-ram", "0", "--no-ui", "--no-slots", "--offline", "--sleep-idle-seconds", IdleSeconds.ToString(), "--log-verbosity", "1",
        }.Concat(graphics ? [] : ["--device", "none", "--gpu-layers", "0"])) psi.ArgumentList.Add(a);
        // its options can come from variables too, and some of those would open it up (tools, other addresses)
        foreach (var v in psi.Environment.Keys.Where(k => k.StartsWith("LLAMA", StringComparison.OrdinalIgnoreCase) || k.StartsWith("GGML", StringComparison.OrdinalIgnoreCase) || k.StartsWith("HF_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CONVERTINO", StringComparison.OrdinalIgnoreCase)).ToList()) psi.Environment.Remove(v);
        psi.Environment["LLAMA_API_KEY"] = key;
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception ex) { throw new IOException(L.En("The AI model couldn't be started: {0}", ex.Message), ex); }
        Tie(p);
        var tail = new Queue<string>();
        void Keep(string? line) { if (line != null) lock (tail) { tail.Enqueue(line); while (tail.Count > 12) tail.Dequeue(); } }
        p.ErrorDataReceived += (_, e) => Keep(e.Data);
        p.OutputDataReceived += (_, e) => Keep(e.Data);
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try
        {
            // at its usual priority: a lower one starves on a busy computer (no answer in four minutes), and half the cores stay free anyway
            var wire = await Wire.To($"http://127.0.0.1:{port}/v1", ct);
            var root = await Wire.To($"http://127.0.0.1:{port}", ct);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (p.HasExited)
                {
                    string said;
                    lock (tail) said = string.Join(" | ", tail);
                    Log.Error($"llama: exit {p.ExitCode}: {said}");
                    if (said.Contains("bind", StringComparison.OrdinalIgnoreCase)) throw new PortTaken();
                    if (Regex.IsMatch(said, @"failed to allocate|unable to allocate|out of memory|OutOfDeviceMemory|ErrorOutOf", RegexOptions.IgnoreCase))
                        throw new IOException(L.En("There wasn't enough memory for the AI model. Close some programs and try again, or use the smaller model."));
                    var why = Regex.Match(said, @"[^|]*(error|failed|cannot|not found)[^|]*", RegexOptions.IgnoreCase).Value.Trim();
                    throw new IOException(L.En("The AI model couldn't be started: {0}", why.Length > 0 ? why[..Math.Min(160, why.Length)] : "exit code " + p.ExitCode));
                }
                // "ok" only once the model is loaded; our own process has to be alive then, or another program took the port
                try { if ((await root.Once(HttpMethod.Get, "/health", null, _ => { }, "llama", 4096, 5, ct)).Code == 200 && !p.HasExited) break; }
                catch (IOException) { }
                if (clock.Elapsed > TimeSpan.FromMinutes(4)) throw new IOException(L.En("The AI model couldn't be started: {0}", "no answer"));
                await Task.Delay(250, ct);
            }
            Log.Info($"llama: {model.Id} ready in {clock.ElapsedMilliseconds} ms");
            _idle ??= new Timer(_ => Rest(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
            return new(p, wire, key, model, graphics);
        }
        catch
        {
            Kill(p);
            throw;
        }
    }

    /// <summary>Stop it once it has been idle long enough.</summary>
    static void Rest()
    {
        if (!Gate.Wait(0)) return;
        try { if (_now is { _busy: 0 } s && s._used < DateTime.UtcNow.AddSeconds(-IdleSeconds)) Stop(); }
        finally { Gate.Release(); }
    }

    /// <summary>End it now (the app closes, the model is removed).</summary>
    public static void Stop()
    {
        if (Interlocked.Exchange(ref _now, null) is { } s) { Kill(s._process); Log.Info("llama: stopped"); }
    }

    static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(true); p.WaitForExit(3000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        try { File.Delete(Note); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---------- the program ----------

    static string Home => Path.Combine(Models.Folder, "llama-" + Build);
    static string Exe => Path.Combine(Home, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");

    /// <summary>The program's folder goes with its archive.</summary>
    internal static void Forget()
    {
        Stop();
        try { if (Directory.Exists(Home)) Directory.Delete(Home, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("llama: remove", ex); }
    }

    static string Unpacked(CancellationToken ct)
    {
        if (File.Exists(Exe)) return Exe;
        var m = Models.Get(Runtime);
        using (var f = File.OpenRead(m.Path)) // it may have lain here for months
            if (!Convert.ToHexString(SHA256.HashData(f)).Equals(m.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException(L.En("model download is corrupted (SHA-256 mismatch)"));
        var temp = Home + "." + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(temp);
        try
        {
            Unpack(m.Path, temp, ct);
            if (!File.Exists(Path.Combine(temp, Path.GetFileName(Exe)))) throw new InvalidDataException(L.En("model download is corrupted (SHA-256 mismatch)"));
            try { Directory.Move(temp, Home); }
            catch (IOException) when (File.Exists(Exe)) { } // the app and the command line at once: the other one was first
            return Exe;
        }
        finally { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("llama: cleanup", ex); } }
    }

    // the server, its libraries and the licences; not the dozen other programs (one of them opens a tunnel to the internet)
    [GeneratedRegex(@"^(llama-server(\.exe)?|[\w.+-]+\.(dll|dylib|metal)|lib[\w.+-]+\.so(\.\d+)*|LICENSE[\w.+-]*)$")]
    private static partial Regex Wanted();

    /// <summary>
    /// Everything into one flat folder by bare name, so no entry can name a place outside it. Links are kept only to another
    /// bare name of the same archive (that is how the libraries' versions are laid out). Files are never overwritten.
    /// </summary>
    internal static void Unpack(string archive, string to, CancellationToken ct)
    {
        const long Most = 400L << 20;
        long total = 0;
        int count = 0;
        void Copy(Stream from, string name)
        {
            using var o = new FileStream(Path.Combine(to, name), FileMode.CreateNew);
            var buf = new byte[1 << 16];
            for (int n; (n = from.Read(buf)) > 0;)
            {
                ct.ThrowIfCancellationRequested();
                if ((total += n) > Most) throw new InvalidDataException(L.En("model download is corrupted (SHA-256 mismatch)"));
                o.Write(buf, 0, n);
            }
        }
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var e in zip.Entries)
                if (Wanted().IsMatch(e.Name) && ++count < 500) { using var s = e.Open(); Copy(s, e.Name); }
            return;
        }
        using var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        while (tar.GetNextEntry() is { } e)
        {
            var name = e.Name[(e.Name.LastIndexOf('/') + 1)..];
            if (!Wanted().IsMatch(name) || ++count >= 500) continue;
            if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && e.DataStream is { } data)
            {
                Copy(data, name);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(to, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            else if (e.EntryType == TarEntryType.SymbolicLink && Wanted().IsMatch(e.LinkName) && e.LinkName != name && !OperatingSystem.IsWindows())
                File.CreateSymbolicLink(Path.Combine(to, name), e.LinkName);
        }
    }

    // ---------- it never outlives the app ----------

    // which process belongs to which app, for the next start to clean up after a crash (Windows ends it by itself, below)
    static string Note => Path.Combine(Models.Folder, $"llama-{Environment.ProcessId}.pid");

    static void Tie(Process p)
    {
        if (OperatingSystem.IsWindows()) Win.Tie(p);
        try { File.WriteAllText(Note, p.Id.ToString()); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("llama: note", ex); }
        if (Interlocked.Exchange(ref _hooked, 1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
        // logging out and "kill" end the app without that event; it still ends by itself after this
        if (!OperatingSystem.IsWindows()) _signals = [PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => Stop()), PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => Stop())];
    }

    static PosixSignalRegistration[]? _signals; // kept, or they stop listening

    static int _hooked;

    /// <summary>Servers left behind by an app that was killed: only a process that still runs our own file is ended.</summary>
    public static void Sweep()
    {
        if (!Directory.Exists(Models.Folder)) return;
        foreach (var note in Directory.EnumerateFiles(Models.Folder, "llama-*.pid"))
            try
            {
                if (!int.TryParse(Regex.Match(Path.GetFileName(note), @"^llama-(\d+)\.pid$").Groups[1].Value, out int owner) || owner == Environment.ProcessId || Alive(owner, null)) continue;
                if (int.TryParse(File.ReadAllText(note), out int id) && Alive(id, Exe)) { using var p = Process.GetProcessById(id); p.Kill(); Log.Info("llama: ended one left behind"); }
                File.Delete(note);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { Log.Error("llama: sweep", ex); }
    }

    static bool Alive(int id, string? exe)
    {
        try { using var p = Process.GetProcessById(id); return !p.HasExited && (exe == null || p.MainModule?.FileName is { } f && Path.GetFullPath(f) == Path.GetFullPath(exe)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>A job object that ends its processes when the last handle to it goes, which is when the app does.</summary>
    static class Win
    {
        static nint _job;

        public static void Tie(Process p)
        {
            if (_job == 0)
            {
                _job = CreateJobObjectW(0, null);
                var info = new Extended { Basic = { LimitFlags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (_job != 0 && !SetInformationJobObject(_job, 9, ref info, Marshal.SizeOf<Extended>())) Log.Error($"llama: job object {Marshal.GetLastPInvokeError()}");
            }
            if (_job == 0 || !AssignProcessToJobObject(_job, p.Handle)) Log.Error($"llama: job object {Marshal.GetLastPInvokeError()}");
        }

        [StructLayout(LayoutKind.Sequential)] struct Basic { public long PerProcess, PerJob; public uint LimitFlags; public nuint Min, Max; public uint Active; public nuint Affinity; public uint Priority, Scheduling; }
        [StructLayout(LayoutKind.Sequential)] struct Extended { public Basic Basic; public ulong R1, R2, R3, R4, R5, R6; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateJobObjectW(nint security, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetInformationJobObject(nint job, int kind, ref Extended info, int size);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool AssignProcessToJobObject(nint job, nint process);
    }
}
