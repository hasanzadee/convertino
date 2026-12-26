using System.Windows;
using System.Windows.Threading;
using Convertino.Editors;
using Convertino.Native;
using Convertino.Services;
using Convertino.Ui;
using Windows.Storage;
using Windows.Storage.Streams;
using WinPdf = Windows.Data.Pdf;

namespace Convertino;

/// <summary>Windows implementation of the core's platform services.</summary>
public sealed class WinPlatform : IPlatform
{
    readonly Lazy<IOffice?> _office = new(() => (IOffice?)MsOfficeConverter.Find() ?? LibreOffice.Find());

    public IOffice? Office => _office.Value;
    public IJobUi Ui { get; } = new WinJobUi();

    public async Task<List<byte[]>> RenderPdf(string path, double dpi, CancellationToken ct, Action<double>? progress = null, int maxPages = int.MaxValue)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var doc = await WinPdf.PdfDocument.LoadFromFileAsync(file);
        var list = new List<byte[]>();
        uint n = (uint)Math.Min(doc.PageCount, maxPages);
        for (uint i = 0; i < n; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(i / (double)n);
            list.Add(await Render(doc, i, dpi));
        }
        return list;
    }

    public async Task<byte[]> RenderPdfPage(string path, int page, double dpi, CancellationToken ct)
    {
        var doc = await WinPdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        ct.ThrowIfCancellationRequested();
        return await Render(doc, (uint)page - 1, dpi);
    }

    static async Task<byte[]> Render(WinPdf.PdfDocument doc, uint index, double dpi)
    {
        using var page = doc.GetPage(index);
        using var ras = new InMemoryRandomAccessStream();
        var opts = new WinPdf.PdfPageRenderOptions
        {
            // page size is in DIPs (1/96 in)
            DestinationWidth = (uint)Math.Max(1, page.Size.Width * dpi / 96.0),
            BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
        };
        await page.RenderToStreamAsync(ras, opts);
        var bytes = new byte[ras.Size];
        using var reader = new DataReader(ras.GetInputStreamAt(0));
        await reader.LoadAsync((uint)ras.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    public Task<OcrResult> Ocr(byte[] image) => WinOcr.Recognize(image);

    public void SetClipboardText(string text) => Clip.SetText(text);
    public void SetClipboardFiles(IEnumerable<string> files) => Clip.SetFiles(files);
    public void SetClipboardImage(byte[] png) => Clip.SetPng(png);
    public Task<ClipContent?> ReadClipboard() => ClipReader.ReadClipboard();

    public Func<Job, Task>? Editor(string id) => id switch
    {
        "crop" => EditorHost.Crop,
        "adjust" => EditorHost.Adjust,
        "annotate" => EditorHost.Annotate,
        "addbg" => EditorHost.Background,
        "redact" => EditorHost.Redact,
        "erase" => EditorHost.Erase,
        "pickfaces" => EditorHost.PickFaces,
        "idphoto" => EditorHost.IdPhoto,
        "scan" => EditorHost.Scan,
        "sign" or "watermark" or "lock" or "unlock" or "fillform" or "pages" or "certsign" => PdfEditors.ById(id),
        _ => MediaWindows.ById(id) ?? HandyHost.ById(id),
    };

    public ISystemVoices? Voices => WinVoices.Instance;

    public void Reveal(string path) => Shell.Reveal(path);
    public void Open(string path) => Shell.Open(path);
    public void SetAutostart(bool on) => AutoStart.Apply(on);
}

sealed class WinJobUi : IJobUi
{
    public void Post(Action a) => Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, a);

    public IJobView Show(PetalAction action, IReadOnlyList<string> files, ScreenPoint where)
    {
        var t = Toasts.Create(new POINT(where.X, where.Y));
        t.SetRunning(action.Verb + "…", files.Count == 1 ? System.IO.Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files"), Icons.Glyph(action.Icon) ?? "");
        Toasts.Show(t);
        return new View(t);
    }

    public IBatchView Batch(ScreenPoint where, string? icon, Action pause, Action stop) => new BatchView(where, icon, pause, stop);

    public Task<bool> Ask(ScreenPoint where, string title, string text, string? icon, string yes, string no, string? tip, CancellationToken gone = default)
    {
        var answer = new TaskCompletionSource<bool>();
        var t = Toasts.Create(new POINT(where.X, where.Y));
        t.SetChoice(title, text, Icons.Glyph(icon) ?? "", yes, no, a => answer.TrySetResult(a), tip);
        Toasts.Show(t);
        gone.Register(() => Post(() => { if (answer.TrySetResult(false)) t.Dismiss(); }));
        return answer.Task;
    }

    sealed class View(ToastWindow t) : IJobView
    {
        public Action? OnCancel { set => t.OnCancel = value; }
        public void Progress(double p) => t.SetProgress(p);
        public void Dismiss() => t.Dismiss();

        public async void Done(string title, string summary, IReadOnlyList<string> outputs, string? icon)
        {
            t.Outputs.AddRange(outputs);
            System.Windows.Media.Imaging.BitmapSource? thumb = null;
            if (outputs.Count > 0)
            {
                var o = outputs[0];
                thumb = await Task.Run(() => Shell.Thumbnail(o, 96));
            }
            t.SetDone(title, summary, thumb, Icons.Glyph(icon) ?? "");
        }

        public void Failed(string title, string message, string? icon) => t.SetDone(title, message, null, Icons.Glyph(icon) ?? "", error: true);
    }
}
