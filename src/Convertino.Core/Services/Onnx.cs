using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace Convertino.Services;

/// <summary>
/// One optional model on ONNX Runtime: opened on the first run, on the GPU where DirectML has one (Windows) and else on
/// the CPU, one run at a time, closed again after a few idle minutes. Hold <see cref="Enter"/> around a job's runs.
/// </summary>
public sealed class OnnxModel
{
    readonly string _id;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Timer _idle;
    InferenceSession? _session;
    readonly double _minutes;
    readonly bool _noGpu;
    bool _cpuOnly;
    int _gpuFailures;

    /// <param name="gpu">False for small models, where moving the data costs more than the work, or that the GPU can't run.</param>
    /// <param name="minutes">How long it stays open unused.</param>
    public OnnxModel(string id, bool gpu = true, double minutes = 3)
    {
        _id = id;
        _minutes = minutes;
        _cpuOnly = _noGpu = !gpu || !OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CONVERTINO_CUTOUT_CPU") == "1";
        _idle = new(_ => Unload());
    }

    public bool Installed => Models.Get(_id).Installed;
    public string Device { get; private set; } = "";

    sealed class Lease(OnnxModel m) : IDisposable
    {
        public void Dispose()
        {
            m._idle.Change(TimeSpan.FromMinutes(m._minutes), Timeout.InfiniteTimeSpan);
            m._gate.Release();
        }
    }

    public async Task<IDisposable> Enter(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        return new Lease(this);
    }

    /// <summary>Open it ahead of the first run (a window that will need it is up).</summary>
    public async Task Load(CancellationToken ct)
    {
        using var lease = await Enter(ct);
        await Task.Run(Open, ct);
    }

    /// <summary>Every output by name. A GPU that fails, or answers with NaN, is given up for the CPU.</summary>
    public Dictionary<string, float[]> Run(CancellationToken ct, params (string Name, float[] Data, long[] Shape)[] inputs)
    {
        try
        {
            var r = RunOn(Open(), inputs, ct);
            if (Device != "GPU" || !r.Values.Any(v => v.Length > 0 && !float.IsFinite(v[0] + v[v.Length / 2] + v[^1]))) return r;
            Log.Info($"{_id}: the GPU answered with NaN, using the CPU");
            _gpuFailures = 3; // that won't change
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (OnnxRuntimeException ex) when (Device == "GPU") { _gpuFailures++; Log.Error($"{_id}: GPU run failed, using the CPU", ex); }
        _session?.Dispose();
        _session = null;
        _cpuOnly = true;
        try { return RunOn(Open(), inputs, ct); }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
    }

    static Dictionary<string, float[]> RunOn(InferenceSession s, (string Name, float[] Data, long[] Shape)[] inputs, CancellationToken ct)
    {
        var values = new Dictionary<string, OrtValue>();
        try
        {
            foreach (var (name, data, shape) in inputs) values[name] = OrtValue.CreateTensorValueFromMemory(data, shape);
            using var ro = new RunOptions();
            using var reg = ct.Register(() => ro.Terminate = true);
            var names = s.OutputMetadata.Keys.ToList();
            using var outs = s.Run(ro, values, names);
            var r = new Dictionary<string, float[]>();
            for (int i = 0; i < names.Count; i++) r[names[i]] = outs[i].GetTensorDataAsSpan<float>().ToArray();
            return r;
        }
        finally { foreach (var v in values.Values) v.Dispose(); }
    }

    InferenceSession Open()
    {
        if (_session != null) return _session;
        var sw = Stopwatch.StartNew();
        var path = Models.Get(_id).Path;
        if (!_cpuOnly)
        {
            try
            {
                using var o = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
                o.AppendExecutionProvider_DML(0);
                _session = new InferenceSession(path, o);
                Device = "GPU";
            }
            catch (Exception ex) { Log.Error($"{_id}: DirectML unavailable, using the CPU", ex); }
        }
        if (_session == null)
        {
            using var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            _session = new InferenceSession(path, o);
            Device = "CPU";
        }
        Log.Info($"{_id}: model loaded on {Device} in {sw.ElapsedMilliseconds} ms");
        return _session;
    }

    void Unload()
    {
        if (!_gate.Wait(0)) return; // busy: the running job re-arms the timer
        try
        {
            if (_session == null) return;
            _session.Dispose();
            _session = null;
            _cpuOnly = _noGpu || _gpuFailures > 2; // the GPU may only have been short of memory: next time it gets another chance, but not for ever
            Log.Info($"{_id}: model unloaded");
        }
        finally { _gate.Release(); }
    }
}
