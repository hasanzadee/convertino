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
        // the weights are the authors' own (all 101 tensors of their realesr-general-x4v3.pth, unchanged)
        new("upscale", "realesr-general-x4v3.onnx", "https://huggingface.co/CoderViking/realesr-general-x4v3-onnx/resolve/c6a971706797c7502945a2b4c4274fce4900d4ab/realesr-general-x4v3.onnx",
            "1940A93EE08283A0A7286183186357B1688FE9FA8EDE74604B424586AADDF112", 4_866_417, "Real-ESRGAN general x4v3 (BSD-3-Clause)", L.En("Upscale")),
        new("erase", "lama-2025jan.onnx", "https://huggingface.co/opencv/inpainting_lama/resolve/aee6d22f0a13e5e35af1c9a1c3afd62841fc6f3f/inpainting_lama_2025jan.onnx",
            "7DF918AC3921D3DAF0AAE1D219776CF0DC4E4935F035AF81841B40ADCF74FDF2", 92_591_623, "LaMa, OpenCV Zoo (Apache-2.0)", L.En("Erase an object")),
        new("faces", "yunet-2023mar.onnx", "https://huggingface.co/opencv/face_detection_yunet/resolve/3cc26e7f1014a5ee5d74a42acee58bafc9d0a310/face_detection_yunet_2023mar.onnx",
            "8F2383E4DD3CFBB4553EA8718107FC0423210DC964F9F4280604804ED2552FA4", 232_589, "YuNet, OpenCV Zoo (MIT)", L.En("Find faces")),
        new("plates", "lpd-yunet-2023mar.onnx", "https://huggingface.co/opencv/license_plate_detection_yunet/resolve/962e8d8849878106cb84039dab61cf97bb683b31/license_plate_detection_lpd_yunet_2023mar.onnx",
            "6D4978A7B6D25514D5E24811B82BFB511D166BDD8CA3B03AA63C1623D4D039C7", 4_146_213, "LPD-YuNet, OpenCV Zoo (Apache-2.0)", L.En("Find number plates")),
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

    /// <summary>Several small models for one thing: asked about once, together. <paramref name="purpose"/> is English.</summary>
    public static async Task Require(Job job, string purpose, params string[] ids)
    {
        var missing = ids.Select(Get).Where(m => !m.Installed).ToList();
        if (missing.Count == 0) return;
        if (missing.Count == 1 || job.Ask == null || missing.Any(m => !m.Supported)) { foreach (var m in missing) await Require(job, m.Id); return; }
        long total = missing.Sum(m => m.Bytes), before = 0;
        bool yes = await job.Ask(L.T("Download the AI model for {0}?", L.T(purpose)),
            L.T("{0} once. After that it works offline, on your computer.", Paths.HumanSize(total)), L.T("Download"), L.T("No"), string.Join(", ", missing.Select(m => m.Name)));
        if (!yes) throw new OperationCanceledException();
        foreach (var m in missing)
        {
            var gate = Gates.GetOrAdd(m.Id, _ => new(1, 1));
            await gate.WaitAsync(job.Token);
            try { if (!m.Installed) await Download(m, (done, _) => job.Report((before + done) / (double)total), job.Token); }
            finally { gate.Release(); }
            before += m.Bytes;
        }
        job.Report(0);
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
