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
/// <param name="args">Its arguments for a file, which has to be among them: by its number, its program and that path it is known again.</param>
public sealed class CommandRecording(string program, Func<string, IEnumerable<string>> args, RecordOptions options, TimeSpan? limit = null) : IRecording
{
    [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);
    const int Interrupt = 2;
    internal const string PartExt = ".part.mov";

    // The ends of its lines are set where it is used: from a checkout with CRLF the shell would find no "done".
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
              kill -INT $me; i=0; all=0; was=
              while mine && [ $i -lt 30 ] && [ $all -lt 600 ]; do
                sleep 1; i=$((i+1)); all=$((all+1)); now=$(wc -c < "$file")
                if [ "$now" != "$was" ]; then was=$now; i=0; fi
              done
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
    /// <summary>The stretches that are being finished.</summary>
    readonly List<Task> _ends = [];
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
        foreach (var a in (string[])["-c", Watch.ReplaceLineEndings("\n"), "convertino-recording", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), most.ToString(CultureInfo.InvariantCulture), part, program, .. args(part)]) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info(Path.GetFileName(program) + ": " + e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => { lock (_gate) if (_p == p && !_paused) { _clock.Stop(); _ended.TrySetResult(); } };
        _p = p;
        _note.Began(p.Id, program);
        _clock.Start();
    }

    /// <summary>It ends on Ctrl+C and writes the file then.</summary>
    static void End(Process p, string file)
    {
        if (!p.HasExited) Finish(p.Id, file, () => p.HasExited);
    }

    /// <summary>Asks it to end and gives it the time it needs: a long stretch takes a while to be finished. Ended by force only when it writes nothing for a minute.</summary>
    static void Finish(int pid, string file, Func<bool> gone)
    {
        kill(pid, Interrupt);
        long was = -1;
        Stopwatch still = Stopwatch.StartNew(), all = Stopwatch.StartNew();
        while (!gone())
        {
            Thread.Sleep(250);
            long now = File.Exists(file) ? new FileInfo(file).Length : 0;
            if (now != was) { was = now; still.Restart(); }
            if (still.Elapsed.TotalSeconds < 60 && all.Elapsed.TotalMinutes < 10) continue;
            if (!gone()) { Log.Info($"recording: {pid} doesn't end, so it is stopped"); kill(pid, 9); }
            return;
        }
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
            var part = _note.Parts[^1];
            _ends.Add(Task.Run(() => End(p, part)));
        }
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
        Task.Run(() => { try { if (p != null) End(p, _note.Parts[^1]); } finally { _ended.TrySetResult(); } });
    }

    public async Task<string> Save(CancellationToken ct = default)
    {
        Stop();
        await Ended;
        // a paused stretch may still be writing its last pictures: however long that takes, it belongs to the video
        await Task.WhenAll(_ends).WaitAsync(ct);
        foreach (var p in _note.Parts) Recordings.Shut(p);
        var (path, note) = await Recordings.Join(_note, ct);
        Note = RecordSession.Both(Note, note);
        if (!options.Gif || note != null && path.EndsWith(".mov", StringComparison.Ordinal) || !Media.Available) return path;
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
        await Task.WhenAll(_ends);
        foreach (var p in _note.Parts) Media.TryDelete(p);
        _note.Drop();
    }

    /// <summary>
    /// At the start: a program that still records for an app that is gone. The loop beside it should have ended it; this is for
    /// when that was killed, too. Only the very process a note names is touched, and only while it is that program with that file.
    /// </summary>
    internal static void StopLeft(IEnumerable<RecordingNote> left)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var n in left)
            foreach (var (pid, by) in n.Runs)
                if (n.Parts.FirstOrDefault(f => Is(pid, by, f)) is { } file) { Log.Info($"recording: ends a leftover, {pid}"); Finish(pid, file, () => !Is(pid, by, file)); }
    }

    /// <summary>Is this process the program, not only something with its file among the arguments (an editor, tail, a player)?</summary>
    static bool Is(int pid, string program, string file)
    {
        var id = pid.ToString(CultureInfo.InvariantCulture);
        if (!Ps("-ww", "-o", "command=", "-p", id).Contains(file, StringComparison.Ordinal)) return false;
        static string Real(string path) { try { return File.ResolveLinkTarget(path, true)?.FullName ?? path; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }
        var runs = OperatingSystem.IsLinux() ? Real($"/proc/{id}/exe") : Ps("-o", "comm=", "-p", id);
        return runs.Length > 0 && (runs == program || runs == Real(program));
    }

    static string Ps(params string[] args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/bin/ps", args) { UseShellExecute = false, RedirectStandardOutput = true })!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return text.Trim();
        }
        catch (System.ComponentModel.Win32Exception e) { Log.Info("ps: " + e.Message); return ""; }
    }
}
