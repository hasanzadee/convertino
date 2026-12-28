using System.Runtime.InteropServices;
using Convertino.Services;

namespace Convertino.Native;

/// <summary>
/// Draws PDF pages with PDFium, which comes with the app: for the AppImage and the Flatpak, where poppler (GPL) can't be
/// shipped, and for desktops without poppler-utils. PDFium isn't thread-safe, so everything is under one lock.
/// </summary>
static unsafe class Pdfium
{
    const string Lib = "pdfium";
    const int MaxSide = 20_000;
    const double MaxPixels = 120e6;
    static readonly Lock Gate = new();
    static bool? _ready;

    public static bool Available
    {
        get
        {
            lock (Gate)
            {
                if (_ready is { } r) return r;
                try { FPDF_InitLibrary(); _ready = true; }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { Log.Info($"pdfium: {ex.Message}"); _ready = false; }
                return _ready.Value;
            }
        }
    }

    /// <summary>Pages <paramref name="first"/> (from 0) and on, at most <paramref name="max"/>, as PNGs: the crop box, on white, with form fields and notes.</summary>
    public static List<byte[]> Render(string path, int first, int max, double dpi, CancellationToken ct, Action<double>? progress)
    {
        var list = new List<byte[]>();
        IntPtr doc, form = 0;
        // version 1 and no callbacks: nothing here is interactive. The struct has room for all of them and must outlive the form
        var info = (int*)NativeMemory.AllocZeroed(1024);
        *info = 1;
        try
        {
            lock (Gate)
            {
                doc = FPDF_LoadDocument(path, null);
                if (doc == 0) throw new IOException(FPDF_GetLastError() == 4 ? L.En("This PDF is password-protected: use Unlock first") : L.En("This PDF can't be read"));
                form = FPDFDOC_InitFormFillEnvironment(doc, info);
            }
            try
            {
                int count;
                lock (Gate) count = FPDF_GetPageCount(doc);
                int last = (int)Math.Min(count, (long)first + max);
                if (first >= count) throw new IOException(L.En("This PDF can't be read"));
                for (int i = first; i < last; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] px;
                    int w, h;
                    lock (Gate) px = Draw(doc, form, i, dpi, out w, out h);
                    list.Add(Captures.BgraToPng(px, w, h));
                    progress?.Invoke((i + 1.0 - first) / (last - first));
                }
            }
            finally
            {
                lock (Gate)
                {
                    if (form != 0) FPDFDOC_ExitFormFillEnvironment(form);
                    FPDF_CloseDocument(doc);
                }
            }
        }
        finally { NativeMemory.Free(info); }
        return list;
    }

    static byte[] Draw(IntPtr doc, IntPtr form, int index, double dpi, out int w, out int h)
    {
        var page = FPDF_LoadPage(doc, index);
        if (page == 0) throw new IOException(L.En("This PDF can't be read"));
        try
        {
            double pw = FPDF_GetPageWidthF(page) / 72, ph = FPDF_GetPageHeightF(page) / 72;
            if (!(pw > 0 && ph > 0)) throw new IOException(L.En("This PDF can't be read"));
            // a page may claim to be kilometres wide: fewer dots then
            dpi = Math.Min(dpi, Math.Min(MaxSide / Math.Max(pw, ph), Math.Sqrt(MaxPixels / (pw * ph))));
            w = Math.Clamp((int)Math.Round(pw * dpi), 1, MaxSide);
            h = Math.Clamp((int)Math.Round(ph * dpi), 1, MaxSide);
            var px = new byte[w * h * 4];
            fixed (byte* p = px)
            {
                var bmp = FPDFBitmap_CreateEx(w, h, 4 /* BGRA */, p, w * 4);
                if (bmp == 0) throw new OutOfMemoryException();
                try
                {
                    FPDFBitmap_FillRect(bmp, 0, 0, w, h, 0xFFFFFFFF);
                    if (form != 0) FORM_OnAfterLoadPage(page, form);
                    FPDF_RenderPageBitmap(bmp, page, 0, 0, w, h, 0, 1 /* annotations */);
                    if (form != 0)
                    {
                        FPDF_SetFormFieldHighlightAlpha(form, 0); // or every field would be drawn as if it were being filled in
                        FPDF_FFLDraw(form, bmp, page, 0, 0, w, h, 0, 1);
                        FORM_OnBeforeClosePage(page, form);
                    }
                }
                finally { FPDFBitmap_Destroy(bmp); }
            }
            return px;
        }
        finally { FPDF_ClosePage(page); }
    }

    [DllImport(Lib)] static extern void FPDF_InitLibrary();
    [DllImport(Lib)] static extern IntPtr FPDF_LoadDocument([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Lib)] static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Lib)] static extern nuint FPDF_GetLastError();
    [DllImport(Lib)] static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Lib)] static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [DllImport(Lib)] static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Lib)] static extern float FPDF_GetPageWidthF(IntPtr page);
    [DllImport(Lib)] static extern float FPDF_GetPageHeightF(IntPtr page);
    [DllImport(Lib)] static extern IntPtr FPDFBitmap_CreateEx(int w, int h, int format, byte* scan, int stride);
    [DllImport(Lib)] static extern int FPDFBitmap_FillRect(IntPtr bmp, int l, int t, int w, int h, nuint color);
    [DllImport(Lib)] static extern void FPDFBitmap_Destroy(IntPtr bmp);
    [DllImport(Lib)] static extern void FPDF_RenderPageBitmap(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
    [DllImport(Lib)] static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr doc, int* info);
    [DllImport(Lib)] static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
    [DllImport(Lib)] static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr form);
    [DllImport(Lib)] static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr form);
    [DllImport(Lib)] static extern void FPDF_SetFormFieldHighlightAlpha(IntPtr form, byte alpha);
    [DllImport(Lib)] static extern void FPDF_FFLDraw(IntPtr form, IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
}
