using System.IO;
using System.Runtime.InteropServices;
using Convertino.Native;
using Convertino.Services;
using Windows.Graphics;
using Windows.Graphics.Capture;

namespace Convertino;

static class DevRecord
{
    [StructLayout(LayoutKind.Sequential)] struct QueueOptions { public int Size, Thread, Apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions options, out IntPtr controller);

    /// <summary>Convertino.exe --record-snapshot outDir [theme]: the bar at every step as a PNG; its window exists but is never shown.</summary>
    public static async Task Snapshot(string dir, string theme)
    {
        Directory.CreateDirectory(dir);
        Recordings.FolderOverride = Path.Combine(dir, "videos");
        Ui.Theme.Apply(theme);
        Task Shot(Overlay.RecordBar bar, string name)
        {
            var view = bar.View();
            System.Windows.Documents.TextElement.SetFontFamily(view, bar.FontFamily);
            return Draw(view, bar.MaxWidth, name);
        }
        async Task Draw(System.Windows.FrameworkElement view, double most, string name)
        {
            view.Measure(new(most, double.PositiveInfinity));
            view.Arrange(new(view.DesiredSize));
            view.UpdateLayout();
            await Task.Delay(300);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(view.DesiredSize.Width * 1.5), (int)Math.Ceiling(view.DesiredSize.Height * 1.5), 144, 144, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(view);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(dir, name + ".png"));
            png.Save(f);
        }
        int n = 0;
        foreach (var (title, text, icon, ask) in RecordTest.Cards())
        {
            var t = Ui.Toasts.Create(default);
            t.Outputs.Add("x");
            if (ask) t.SetChoice(title, text, Ui.Icons.Glyph(icon) ?? "", L.T("Download"), L.T("No"), _ => { });
            else t.SetDone(title, text, null, Ui.Icons.Glyph(icon) ?? "");
            await Draw((System.Windows.FrameworkElement)t.Content, t.Width, "card-" + ++n);
            t.Close();
        }
        var session = RecordTest.Session(new Spot(0, 0, 1280, 720));
        var bar = new Overlay.RecordBar(session);
        session.Set(gif: false, sound: false);
        await Shot(bar, "1-ready");
        session.Set(gif: true);
        await Shot(bar, "2-gif");
        session.Set(gif: false, sound: true, mic: true);
        await Shot(bar, "3-mic");
        session.Start();
        await Task.Delay(300);
        await Shot(bar, "4-countdown");
        while (session.Stage == RecordStage.Countdown) await Task.Delay(50);
        await Task.Delay(1500);
        await Shot(bar, "5-recording");
        session.PauseOrResume();
        await Shot(bar, "6-paused");
        session.Stop();
        while (session.Stage == RecordStage.Paused) await Task.Delay(1);
        await Shot(bar, "7-saving");
        await session.Done;
        bar.Close();
    }

    /// <summary>
    /// Convertino.exe --record-selftest outDir: the real capture path (Direct3D, Windows.Graphics.Capture, recorder, both
    /// encoders) over a drawing that is on no screen, in ordinary and in HDR form; sound devices are opened, not listened to, and only with CONVERTINO_SOUND_DEVICES=1.
    /// </summary>
    public static async Task<bool> RecordSelfTest(string dir)
    {
        Directory.CreateDirectory(dir);
        Recordings.FolderOverride = dir;
        var report = new List<string>();
        int failed = 0;
        void Check(bool ok, string what) { report.Add((ok ? "PASS " : "FAIL ") + what); if (!ok) failed++; }
        try
        {
            ComPtr.Check(CreateDispatcherQueueController(new QueueOptions { Size = 12, Thread = 2, Apartment = 0 }, out var queue));
            var compositor = new Windows.UI.Composition.Compositor();
            var root = compositor.CreateContainerVisual();
            root.Size = new(400, 300);
            var back = compositor.CreateSpriteVisual();
            back.Size = root.Size;
            back.Brush = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(255, 40, 120, 200));
            var mark = compositor.CreateSpriteVisual();
            mark.Size = new(100, 100);
            mark.Offset = new(100, 50, 0);
            var brush = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(255, 255, 160, 0));
            mark.Brush = brush;
            root.Children.InsertAtTop(back);
            root.Children.InsertAtTop(mark);

            static uint At(byte[] px, int w, int x, int y) => BitConverter.ToUInt32(px, (y * w + x) * 4) & 0xffffff;
            static bool Near(uint a, uint b, int by = 3) => Enumerable.Range(0, 3).All(i => Math.Abs((int)(a >> i * 8 & 255) - (int)(b >> i * 8 & 255)) <= by);
            // a drawing on no monitor comes with white at 160 nits when it is asked for as light
            foreach (var white in new double?[] { null, 2 })
            {
                var item = GraphicsCaptureItem.CreateFromVisual(root);
                // an area of 200×100 from 80,40, put at 10,20 of a picture 300 wide: the mark then starts at 30,30
                using var s = new GraphicsSource(item, new RectInt32(80, 40, 200, 100), 10, 20, 300, true, white);
                await Task.Run(s.WaitForPicture);
                var px = new byte[300 * 200 * 4];
                bool got = s.Grab(px);
                Check(got && Near(At(px, 300, 12, 22), 0x2878c8) && Near(At(px, 300, 31, 31), 0xffa000) && Near(At(px, 300, 28, 28), 0x2878c8) && At(px, 300, 5, 5) == 0 && At(px, 300, 211, 60) == 0,
                    $"{(white == null ? "ordinary" : "HDR")} picture cut and placed: {At(px, 300, 12, 22):x6} {At(px, 300, 31, 31):x6}");
                Check(!s.Grab(px), "nothing changed: no new picture");
                brush.Color = Windows.UI.Color.FromArgb(255, 0, 200, 80);
                await Task.Delay(300);
                Check(s.Grab(px) && Near(At(px, 300, 31, 31), 0x00c850), $"a change is seen: {At(px, 300, 31, 31):x6}");
                brush.Color = Windows.UI.Color.FromArgb(255, 255, 160, 0);
                await Task.Delay(200);
            }
            var light = GraphicsSource.Light(2.5);
            Check(light[BitConverter.HalfToUInt16Bits((Half)2.5)] == 255 && light[BitConverter.HalfToUInt16Bits((Half)9)] == 255 && Math.Abs(light[BitConverter.HalfToUInt16Bits((Half)(2.5 * .2140))] - 128) <= 1 && light[0] == 0,
                "HDR white at 200 nits becomes 255, half grey 128, brighter stays white");

            foreach (var builtIn in Media.Available ? new[] { true, false } : [true])
            {
                var source = new GraphicsSource(GraphicsCaptureItem.CreateFromVisual(root), new RectInt32(0, 0, 400, 300), 0, 0, 400, true, null);
                await Task.Run(source.WaitForPicture);
                var r = new Recorder(source, 400, 300, new RecordOptions(), null, builtIn);
                r.Start();
                for (int i = 0; i < 20; i++) { mark.Offset = new(i * 10, 50, 0); await Task.Delay(50); }
                r.Stop();
                double seconds = r.Elapsed.TotalSeconds;
                var file = await r.Save();
                Check(new FileInfo(file).Length > 1000 && Math.Abs(r.Pictures - seconds * Recorder.Fps) <= 1, $"{(builtIn ? "Media Foundation" : "ffmpeg")}: {r.Pictures} pictures in {seconds:0.00} s → {Path.GetFileName(file)}");
            }
            // only when asked for: opening a microphone lights its lamp and shows in the tray
            foreach (var mic in Environment.GetEnvironmentVariable("CONVERTINO_SOUND_DEVICES") == "1" ? new[] { false, true } : [])
                try { using var s = new SoundSource(mic); report.Add("     " + (mic ? "microphone" : "computer sound") + " opens"); }
                catch (InvalidOperationException ex) { report.Add("     " + ex.Message); }
            report.Add("     monitors: " + string.Join(", ", Displays.All().Select(d => $"{d.Rect.Width}×{d.Rect.Height}{(Displays.White(d.Name) is { } w ? $" {(w.Hdr ? "HDR" : "SDR")} white {w.White}" : "")}")));
        }
        catch (Exception ex) { Check(false, ex.ToString()); }
        report.Add(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
        File.WriteAllLines(Path.Combine(dir, "results.txt"), report);
        foreach (var line in report) Console.WriteLine(line);
        return failed == 0;
    }
}
