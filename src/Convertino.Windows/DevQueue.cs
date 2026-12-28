using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Convertino.Ui;

namespace Convertino;

/// <summary>Convertino.exe --queue-snapshot &lt;folder&gt; [theme] [language]: a batch's card in each state and the question at the start, drawn but not shown.</summary>
static class DevQueue
{
    public static void Snapshot(string dir)
    {
        Directory.CreateDirectory(dir);
        void Shot(string name, Action<ToastWindow> set)
        {
            var t = new ToastWindow();
            set(t);
            var root = (FrameworkElement)t.Content;
            t.Content = null;
            var size = new Size(ToastWindow.CardW + ToastWindow.Margin_ * 2, ToastWindow.CardH + ToastWindow.Margin_ * 2);
            root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)size.Width * 2, (int)size.Height * 2, 192, 192, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x40, 0x48, 0x60)), null, new Rect(size));
            bmp.Render(bg);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(dir, name + ".png"));
            enc.Save(f);
        }
        void Running(ToastWindow t, bool paused)
        {
            t.SetRunning("", " ", Icons.Glyph("picture")!);
            t.SetBatch(() => { });
            t.Update(new(L.T("Convert to {0}", "WEBP") + "…", string.Join(" · ", "1234/5678", paused ? L.T("paused") : L.T("{0} h {1} min left", 12, 34), L.T("failed: {0}", 12), "IMG_20260814_123456.jpg"), .42, paused));
        }
        Shot("running", t => Running(t, false));
        Shot("paused", t => Running(t, true));
        Shot("failed", t =>
        {
            Running(t, false);
            t.SetDone(L.T("failed: {0}", 12) + "/5678", "IMG_20260814_123456.jpg: " + L.T("The file has changed since the drop"), null, "\uE7BA", error: true);
            t.SetRetry(L.T("Retry"), () => { });
        });
        Shot("keep", t => t.SetChoice(L.T("Stopped"), L.N(1234, "Keep the {0} file that is ready?", "Keep the {0} files that are ready?"), Icons.Glyph("picture")!, L.T("Keep"), L.T("Delete"), _ => { }));
        Shot("kept", t =>
        {
            Running(t, false);
            t.SetDone(L.N(1234, "{0} file kept", "{0} files kept"), L.T("Changed since: {0}", "IMG_20260814_123456.jpg, IMG_20260814_123457.jpg, …"), null, "\uE73E");
        });
        Shot("start", t => t.SetChoice(L.T("Queue"), L.N(4444, "Go on with {0} file?", "Go on with {0} files?"), Icons.Glyph("picture")!, L.T("Continue"), L.T("Not now"), _ => { }));
    }
}
