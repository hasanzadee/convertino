using Convertino.Services;

namespace Convertino.Ui;

/// <summary>Dev: CONVERTINO_ASSIST_SHOTS=1 with CONVERTINO_HANDY_SELFTEST=outDir: the "Do it" and "Ask" windows as PNGs (needs a display; meant for a private one).</summary>
static class DevAssist
{
    public static async Task<int> Shots(string dir)
    {
        Directory.CreateDirectory(dir);
        var files = Directory.CreateDirectory(Path.Combine(dir, "files")).FullName;
        List<string> photos = [];
        foreach (var n in new[] { "IMG_2041.JPG", "IMG_2042.JPG" }) { var f = Path.Combine(files, n); File.WriteAllText(f, n); photos.Add(f); }
        var text = Path.Combine(files, "Договор аренды помещения с приложениями.txt");
        File.WriteAllText(text, "Договор");
        foreach (var (w, h, size) in new[] { (640.0, 560.0, ""), (460.0, 420.0, "-small") })
        {
            for (int i = 0; i <= AssistSamples.Requests.Length; i++)
            {
                var d = new DoWindow(photos) { Width = w, Height = h };
                d.Show();
                if (i > 0) d.DevType(AssistSamples.Requests[i - 1]);
                await Task.Delay(400);
                if (i == 2) d.DevType(AssistSamples.Requests[1], true); // the text is the same, so nothing parses it again
                await d.Snapshot(Path.Combine(dir, $"do-{i}{size}.png"));
                d.Close();
            }
            var a = new AskWindow(text) { Width = Math.Min(w + 60, 700), Height = h + 40 };
            a.Show();
            await Task.Delay(400);
            await a.Snapshot(Path.Combine(dir, $"ask-0{size}.png"));
            a.DevSetup("llm");
            await Task.Delay(400);
            await a.Snapshot(Path.Combine(dir, $"ask-server{size}.png"));
            a.DevSetup(null);
            a.DevHidden("3 sheets (Расходы за второй квартал, Зарплаты сотрудников, Старые цены), 1 214 rows, 12 columns");
            foreach (var (q, r) in AssistSamples.Talk) a.DevAdd(q, r);
            await Task.Delay(200);
            await a.Snapshot(Path.Combine(dir, $"ask-1{size}.png"));
            a.DevQuestion();
            await a.Snapshot(Path.Combine(dir, $"ask-2{size}.png"));
            a.Close();
        }
        return 0;
    }
}
