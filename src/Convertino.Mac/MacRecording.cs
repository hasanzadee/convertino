using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Convertino.Native;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino;

/// <summary>
/// Recording an area on macOS with the system's own screencapture, as area captures are taken. It has no pause, so each
/// stretch is a file of its own and ffmpeg joins them, nothing encoded again; without ffmpeg there is no pause and the
/// file stays a MOV.
/// </summary>
sealed class MacRecording(Spot area, RecordOptions options) : IRecording
{
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGPreflightScreenCaptureAccess();
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGRequestScreenCaptureAccess();
    [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);

    const string PartMark = ".part";

    static Action? _cancelPick;

    public static void Set(TopLevel host)
    {
        RecordHost.Current = new RecordHost
        {
            Pick = () =>
            {
                Allowed();
                return AreaPicker.Pick(host, w => MacWindow.Float(w, MacWindow.PopUpMenuLevel), cancel => _cancelPick = cancel);
            },
            Open = (area, o) => new MacRecording(area, o),
            CanMic = true, // screencapture has no way to take what the computer plays
            Prepare = w => w.Opened += (_, _) => { MacWindow.Float(w, MacWindow.StatusLevel); Hide(w); },
        };
    }

    public static void CancelPick() => _cancelPick?.Invoke();

    /// <summary>Left out of recordings by the versions of macOS that still listen to it; the bar stays beside the area anyway.</summary>
    static void Hide(Window w)
    {
        try { if (MacWindow.NSWindow(w) is { } ns && ns != IntPtr.Zero) ObjC.Send(ns, "setSharingType:", (nint)0); }
        catch (Exception ex) { Log.Error("recording: bar", ex); }
    }

    /// <summary>Without the permission macOS records an empty desktop; its own question comes once, later only the settings help.</summary>
    static void Allowed()
    {
        try { if (CGPreflightScreenCaptureAccess() || CGRequestScreenCaptureAccess()) return; }
        catch (EntryPointNotFoundException) { return; }
        throw new InvalidOperationException(L.En("Allow Convertino in System Settings → Privacy & Security → Screen Recording, then open Convertino again"));
    }

    /// <summary>What a crash left: finished stretches play, so they are kept; the rest goes.</summary>
    public static void Sweep()
    {
        try
        {
            if (!Directory.Exists(Recordings.Place)) return;
            foreach (var f in new DirectoryInfo(Recordings.Place).EnumerateFiles("*" + PartMark + "*.mov"))
            {
                if (f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-1)) continue;
                if (Recordings.Whole(f.FullName)) f.MoveTo(Paths.Unique(f.DirectoryName!, f.Name[..f.Name.IndexOf(PartMark, StringComparison.Ordinal)], "mov")); else f.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("sweep recordings", ex); }
    }

    readonly Stopwatch _clock = new();
    readonly List<string> _parts = [];
    readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly string _path = Captures.NewPath("Screen recording", "mov", Recordings.Folder);
    readonly object _gate = new();
    Process? _p;
    Timer? _limit;
    bool _paused, _stopping;

    public TimeSpan Elapsed => _clock.Elapsed;
    public bool CanPause => Media.Available;
    public string? Note { get; private set; }
    public Task Ended => _ended.Task;

    public void Start()
    {
        if (Recordings.Free(Recordings.Folder) < 500L << 20) throw new IOException(L.En("There isn't enough free space on the disk to record"));
        lock (_gate) Next();
        _limit = new Timer(_ => Check(), null, 2000, 2000);
    }

    void Next()
    {
        var part = _path[..^4] + PartMark + (_parts.Count + 1) + ".mov";
        var psi = new ProcessStartInfo("/usr/sbin/screencapture") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-v", "-x", "-R", FormattableString.Invariant($"{area.X},{area.Y},{area.W},{area.H}") }) psi.ArgumentList.Add(a);
        if (options.Pointer) psi.ArgumentList.Add("-C");
        if (options.Mic) psi.ArgumentList.Add("-g");
        psi.ArgumentList.Add(part);
        var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info("screencapture: " + e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => { lock (_gate) if (_p == p && !_paused) { _clock.Stop(); _ended.TrySetResult(); } };
        _parts.Add(part);
        _p = p;
        _clock.Start();
    }

    /// <summary>It ends on Ctrl+C and writes the file then.</summary>
    static void End(Process p)
    {
        if (p.HasExited) return;
        kill(p.Id, 2);
        if (!p.WaitForExit(15_000)) p.Kill();
    }

    void Check()
    {
        var most = options.Gif ? Recorder.MostGif : Recorder.MostVideo;
        if (_clock.Elapsed >= most) Note = options.Gif ? L.En("A GIF ends after {0} minutes", (int)most.TotalMinutes) : L.En("A recording ends after {0} hours", (int)most.TotalHours);
        else if (Recordings.Free(Recordings.Folder) < 200L << 20) Note = L.En("The disk is almost full, so the recording stopped");
        else return;
        Stop();
    }

    public void Pause()
    {
        Process? p;
        lock (_gate)
        {
            if (_paused || _stopping || _p == null) return;
            _paused = true;
            _clock.Stop();
            (p, _p) = (_p, null);
        }
        Task.Run(() => End(p));
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (!_paused || _stopping) return;
            _paused = false;
            Next();
        }
    }

    public void Stop()
    {
        Process? p;
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            _clock.Stop();
            _limit?.Dispose();
            (p, _p) = (_p, null);
        }
        Task.Run(() => { try { if (p != null) End(p); } finally { _ended.TrySetResult(); } });
    }

    public async Task<string> Save(CancellationToken ct = default)
    {
        Stop();
        await Ended;
        // a paused stretch may still be writing its last pictures
        for (int i = 0; i < 100 && _parts.Any(p => !Recordings.Whole(p)); i++) await Task.Delay(100, ct);
        var good = _parts.Where(Recordings.Whole).ToList();
        foreach (var bad in _parts.Except(good)) Media.TryDelete(bad);
        if (good.Count == 0) throw new IOException(L.En("Nothing was recorded"));
        if (!Media.Available) { File.Move(good[0], _path); return _path; }
        var mp4 = Paths.Unique(Recordings.Folder, Path.GetFileNameWithoutExtension(_path), "mp4");
        var list = Path.Combine(Paths.Temp, $"recording-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(list, good.Select(p => $"file '{p.Replace("'", @"'\''")}'"), ct);
            await Media.Run(["-f", "concat", "-safe", "0", "-i", list, "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-movflags", "+faststart", mp4], 0, null, ct);
        }
        finally { Media.TryDelete(list); }
        foreach (var p in good) Media.TryDelete(p);
        if (!options.Gif) return mp4;
        var gif = Path.ChangeExtension(mp4, "gif");
        try { await Recordings.ToGif(mp4, gif, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("recording: gif", ex);
            Note = L.En("It couldn't become a GIF, so it is a video");
            return mp4;
        }
        Media.TryDelete(mp4);
        return gif;
    }

    public async Task Discard()
    {
        Stop();
        await Ended;
        foreach (var p in _parts) Media.TryDelete(p);
    }
}
