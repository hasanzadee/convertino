using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Convertino.Services;

/// <summary>
/// A recording made by a program of the system (macOS' screencapture), which knows no pause: each stretch is a file of its own
/// and ffmpeg joins them; without ffmpeg there is no pause and the file stays as it is. The program is another process, so
/// it must never outlive this one: a small shell loop beside it ends it when Convertino is gone or the time is up.
/// </summary>
/// <param name="program">Full path.</param>
/// <param name="args">Its arguments for a file, which has to be among them: by that path, which nothing else has, it is known again.</param>
public sealed class CommandRecording(string program, Func<string, IEnumerable<string>> args, RecordOptions options, TimeSpan? limit = null) : IRecording
{
    [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);
    const int Interrupt = 2;
    internal const string PartExt = ".part.mov";

    // $$ stays the same through exec, so the loop watches the program itself. It looks at the command line before each signal:
    // a number can pass to another process, the path of the file can't
    const string Watch = """
        me=$$; app=$1; limit=$2; file=$3; shift 3
        (
          exec </dev/null >/dev/null 2>&1
          mine() { case "$(ps -ww -o command= -p $me)" in *"$file"*) return 0;; esac; return 1; }
          n=0
          while mine; do
            if [ "$(ps -o ppid= -p $me | tr -d ' ')" != "$app" ] || [ $n -ge $limit ]; then
              kill -INT $me; i=0
              while mine && [ $i -lt 10 ]; do sleep 1; i=$((i+1)); done
              if mine; then kill -KILL $me; fi
              exit 0
            fi
            sleep 1; n=$((n+1))
          done
        ) &
        exec "$@"
        """;

    readonly Stopwatch _clock = new();
    readonly RecordingNote _note = RecordingNote.New(Path.GetFileNameWithoutExtension(Captures.NewPath("Screen recording", "mov", Recordings.Folder)));
    readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object _gate = new();
    readonly TimeSpan _most = limit ?? (options.Gif ? Recorder.MostGif : Recorder.MostVideo);
    Process? _p;
    Timer? _check;
    bool _paused, _stopping;

    public TimeSpan Elapsed => _clock.Elapsed;
    public bool CanPause => Media.Available;
    public string? Note { get; private set; }
    public Task Ended => _ended.Task;
    /// <summary>For the tests.</summary>
    internal int Pid => _p?.Id ?? 0;

    public void Start()
    {
        try
        {
            if (Recordings.Free(Recordings.Folder) < 500L << 20) throw new IOException(L.En("There isn't enough free space on the disk to record"));
            lock (_gate) Next();
        }
        catch { _note.Drop(); throw; }
        _check = new Timer(_ => Check(), null, 1000, 1000);
    }

    void Next()
    {
        var part = _note.Part(PartExt);
        // a little more than the app allows itself: it is there for when the app hangs
        int most = (int)Math.Ceiling((_most - _clock.Elapsed).TotalSeconds) + 5;
        // standard input stays open and empty: some of these programs stop at the first key
        var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in (string[])["-c", Watch, "convertino-recording", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), most.ToString(CultureInfo.InvariantCulture), part, program, .. args(part)]) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info(Path.GetFileName(program) + ": " + e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => { lock (_gate) if (_p == p && !_paused) { _clock.Stop(); _ended.TrySetResult(); } };
        _p = p;
        _clock.Start();
    }

    /// <summary>It ends on Ctrl+C and writes the file then.</summary>
    static void End(Process p)
    {
        if (p.HasExited) return;
        kill(p.Id, Interrupt);
        if (!p.WaitForExit(15_000)) p.Kill();
    }

    void Check()
    {
        if (_clock.Elapsed >= _most) Note = options.Gif ? L.En("A GIF ends after {0} minutes", (int)_most.TotalMinutes) : L.En("A recording ends after {0} hours", (int)_most.TotalHours);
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
            _check?.Dispose();
            (p, _p) = (_p, null);
        }
        Task.Run(() => { try { if (p != null) End(p); } finally { _ended.TrySetResult(); } });
    }

    public async Task<string> Save(CancellationToken ct = default)
    {
        Stop();
        await Ended;
        // a paused stretch may still be writing its last pictures
        for (int i = 0; i < 100 && _note.Parts.Any(p => !Recordings.Whole(p)); i++) await Task.Delay(100, ct);
        foreach (var p in _note.Parts) Recordings.Shut(p);
        var (path, note) = await Recordings.Join(_note, ct);
        Note = RecordSession.Both(Note, note);
        if (!options.Gif || note != null || !Media.Available) return path;
        try { path = await Recordings.GifOf(path, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("recording: gif", ex);
            Note = RecordSession.Both(Note, L.En("It couldn't become a GIF, so it is a video"));
        }
        return path;
    }

    public async Task Discard()
    {
        Stop();
        await Ended;
        foreach (var p in _note.Parts) Media.TryDelete(p);
        _note.Drop();
    }

    /// <summary>
    /// At the start: a program that still records for an app that is gone. The loop beside it should have ended it; this is for
    /// when that was killed, too. Only a process whose command line names a file from one of our own notes is touched.
    /// </summary>
    internal static void StopLeft(IEnumerable<RecordingNote> left)
    {
        if (OperatingSystem.IsWindows()) return;
        var files = left.SelectMany(n => n.Parts).Where(p => p.EndsWith(PartExt, StringComparison.Ordinal)).ToList();
        if (files.Count == 0) return;
        foreach (int signal in new[] { Interrupt, 9 })
        {
            for (int tries = 0; tries < 10; tries++)
            {
                var ours = Running().Where(r => files.Any(f => r.Command.Contains(f, StringComparison.Ordinal))).ToList();
                if (ours.Count == 0) return;
                if (tries == 0) foreach (var r in ours) { Log.Info($"recording: ended a leftover, {r.Pid}"); kill(r.Pid, signal); }
                Thread.Sleep(500);
            }
        }
    }

    static List<(int Pid, string Command)> Running()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/bin/ps", ["-axww", "-o", "pid=,command="]) { UseShellExecute = false, RedirectStandardOutput = true })!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return [.. text.Split('\n').Select(l => l.Trim().Split(' ', 2)).Where(l => l.Length == 2 && int.TryParse(l[0], out _)).Select(l => (int.Parse(l[0]), l[1]))];
        }
        catch (System.ComponentModel.Win32Exception e) { Log.Info("ps: " + e.Message); return []; }
    }
}
