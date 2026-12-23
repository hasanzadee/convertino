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
        /// <summary>The other files of a model that comes in several, fetched and removed together with the first.</summary>
        public IReadOnlyList<Part> More { get; init; } = [];
        /// <summary>The whole download.</summary>
        public long Size => Bytes + More.Sum(p => p.Bytes);
        internal IEnumerable<Part> Parts => More.Prepend(new(File, Url, Sha256, Bytes));
        internal string PathOf(string file) => System.IO.Path.Combine(Folder, file);
        public bool Supported => !Onnx || !OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        public bool Installed => Supported && Parts.All(p => System.IO.File.Exists(PathOf(p.File)));
    }

    public sealed record Part(string File, string Url, string Sha256, long Bytes);

    public static string Folder => System.IO.Path.Combine(Paths.AppData, "models");

    const string WhisperCpp = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";
    const string Spleeter = "https://huggingface.co/csukuangfj/sherpa-onnx-spleeter-2stems-fp16/resolve/93ba771920ade509f8cbd6825b1a90856c797e08/";

    /// <summary>Only models whose licence lets anyone use them for anything. Url must name a fixed revision, not a moving branch, where the host has them.</summary>
    public static readonly IReadOnlyList<Model> All =
    [
        new("cutout", "birefnet-lite.onnx", "https://huggingface.co/onnx-community/BiRefNet_lite-ONNX/resolve/main/onnx/model.onnx",
            "5600024376F572A557870A5EB0AFB1E5961636BEF4E1E22132025467D0F03333", 224_005_088, "BiRefNet-lite (MIT)", "Cut out"),
        // speech: OpenAI's Whisper in whisper.cpp's format; runs on its own engine, so on Intel Macs too
        new("whisper-base", "whisper-base.bin", WhisperCpp + "ggml-base.bin", "60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE", 147_951_465, "Whisper base (MIT)", "Speech to text", Onnx: false),
        new("whisper-small", "whisper-small.bin", WhisperCpp + "ggml-small.bin", "1BE3A9B2063867B937E64E2EC7483364A79917E157FA98C5D94B5C1FFFEA987B", 487_601_967, "Whisper small (MIT)", "Speech to text", Onnx: false),
        new("whisper-large", "whisper-large-v3-turbo.bin", WhisperCpp + "ggml-large-v3-turbo-q5_0.bin", "394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2", 574_041_195, "Whisper large-v3-turbo, 5-bit (MIT)", "Speech to text", Onnx: false),
        new("voice", "deepfilternet3.onnx", "https://huggingface.co/soniqo/DeepFilterNet3-ONNX/resolve/63d8ba442ba900143c468b798e94a04009b2f0c9/deepfilter.onnx",
            "E1157049059434AE0D5857E32C812ABEA227B975E946B2EB64D001ABBCE156D3", 8_608_859, "DeepFilterNet3 (MIT)", "Clean voice"),
        new("vocals", "spleeter-vocals.onnx", Spleeter + "vocals.fp16.onnx", "24CEF84AEDCD1FE87C0B743EF3370AD34DC1FABF6C9014D6128A75A538C7B668", 19_681_017, "Spleeter 2 stems (MIT)", "Vocals and music")
        {
            More = [new("spleeter-music.onnx", Spleeter + "accompaniment.fp16.onnx", "D14CEA55793CC531A5875F5F4DA08207D1C5AB9292E8E0099A104EECB014FCC0", 19_681_024)],
        },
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
    /// <param name="agreed">The person already said yes to this download, in a window that showed its size.</param>
    public static async Task<string> Require(Job job, string id, bool agreed = false)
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
            bool yes = agreed || await job.Ask(L.T("Download the AI model for {0}?", L.T(m.For)),
                L.T("{0} once. After that it works offline, on your computer.", Paths.HumanSize(m.Size)), L.T("Download"), L.T("No"), m.Name);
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
        long before = 0;
        foreach (var p in m.Parts)
        {
            if (!File.Exists(m.PathOf(p.File))) await Fetch(p, m.PathOf(p.File), done => progress?.Invoke(before + done, m.Size), ct);
            before += p.Bytes;
        }
        Log.Info($"model {m.Id}: installed");
    }

    static async Task Fetch(Part m, string path, Action<long>? progress, CancellationToken ct)
    {
        // own name per run: the app and the command line may fetch the same model at once
        var part = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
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
                    progress?.Invoke(done);
                }
            }
            string hash;
            await using (var fs = File.OpenRead(part)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!hash.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException(L.En("model download is corrupted (SHA-256 mismatch)"));
            File.Move(part, path, overwrite: true);
        }
        finally { try { File.Delete(part); } catch { } }
    }

    public static void Remove(Model m) { foreach (var p in m.Parts) if (File.Exists(m.PathOf(p.File))) File.Delete(m.PathOf(p.File)); }
}
