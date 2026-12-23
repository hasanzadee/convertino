using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Convertino.Services;

/// <summary>
/// The optional AI models. None ships with the app and none is fetched on its own: a petal that needs one asks first
/// ("Download 214 MB?"), then works offline for good. The file is checked against a pinned SHA-256.
/// </summary>
public static class Models
{
    /// <param name="Id">For the command line: <c>convertino model install &lt;id&gt;</c>.</param>
    /// <param name="Name">The model and its licence, e.g. "BiRefNet-lite (MIT)"; not translated.</param>
    /// <param name="For">What it is for, in English (translated where it's shown), e.g. "Cut out".</param>
    /// <param name="Onnx">Runs on ONNX Runtime, which has no native library for Intel Macs.</param>
    public sealed record Model(string Id, string File, string Url, string Sha256, long Bytes, string Name, string For, bool Onnx = true)
    {
        public string Path => System.IO.Path.Combine(Folder, File);
        public bool Supported => !Onnx || !OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        public bool Installed => Supported && System.IO.File.Exists(Path);
    }

    public static string Folder => System.IO.Path.Combine(Paths.AppData, "models");

    /// <summary>Only models whose licence lets anyone use them for anything. Url must name a fixed revision, not a moving branch, where the host has them.</summary>
    public static readonly IReadOnlyList<Model> All =
    [
        new("cutout", "birefnet-lite.onnx", "https://huggingface.co/onnx-community/BiRefNet_lite-ONNX/resolve/main/onnx/model.onnx",
            "5600024376F572A557870A5EB0AFB1E5961636BEF4E1E22132025467D0F03333", 224_005_088, "BiRefNet-lite (MIT)", "Cut out"),
    ];

    public static Model Get(string id) => All.First(m => m.Id == id);
    public static Model? Find(string id) => All.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Show a petal that needs this model: it's here already, or the user keeps AI petals on and may be asked for it.</summary>
    public static bool Offered(string id) => Get(id) is { Supported: true } m && (m.Installed || Settings.Current.AiPetals);

    static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    /// <summary>
    /// The model's path, after asking and downloading if it isn't here yet. The answer "No" cancels the job quietly;
    /// where nobody can be asked (command line, watch folders, recipes run there) it fails with the command that installs it.
    /// </summary>
    public static async Task<string> Require(Job job, string id)
    {
        var m = Get(id);
        if (!m.Supported) throw new NotSupportedException(L.En("This needs a Mac with Apple silicon"));
        if (m.Installed) return m.Path;
        if (job.Ask == null) throw new InvalidOperationException(L.En("Needs a one-time download: convertino model install {0}", id));
        var gate = Gates.GetOrAdd(id, _ => new(1, 1));
        await gate.WaitAsync(job.Token);
        try
        {
            if (m.Installed) return m.Path;   // another drop fetched it while this one waited
            bool yes = await job.Ask(L.T("Download the AI model for {0}?", L.T(m.For)),
                L.T("{0} once. After that it works offline, on your computer.", Paths.HumanSize(m.Bytes)), L.T("Download"), L.T("No"), m.Name);
            if (!yes) throw new OperationCanceledException();
            await Download(m, (done, total) => job.Report((double)done / Math.Max(1, total)), job.Token);
            job.Report(0);
            return m.Path;
        }
        finally { gate.Release(); }
    }

    public static async Task Download(Model m, Action<long, long>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Folder);
        // own name per run: the app and the command line may fetch the same model at once
        var part = m.Path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(60) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Convertino/" + Cli.Version);
                using var resp = await http.GetAsync(m.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(part);
                var buf = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buf, ct)) > 0)
                {
                    done += read;
                    if (done > m.Bytes) break;   // not the file we pinned
                    await output.WriteAsync(buf.AsMemory(0, read), ct);
                    progress?.Invoke(done, m.Bytes);
                }
            }
            string hash;
            await using (var fs = File.OpenRead(part)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!hash.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException(L.En("model download is corrupted (SHA-256 mismatch)"));
            File.Move(part, m.Path, overwrite: true);
            Log.Info($"model {m.Id}: installed");
        }
        finally { try { File.Delete(part); } catch { } }
    }

    public static void Remove(Model m) { if (File.Exists(m.Path)) File.Delete(m.Path); }
}
