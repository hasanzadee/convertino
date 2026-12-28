using System.Net;
using ImageMagick;
using Convertino.Services;

namespace Convertino.Ui;

/// <summary>Dev (CONVERTINO_HANDY_SELFTEST=folder): the Rename, phone and shelf windows, driven from inside and drawn into PNGs. The same checks as on Windows.</summary>
static class DevHandy
{
    public static async Task<int> SelfTest(string dir)
    {
        if (Environment.GetEnvironmentVariable("CONVERTINO_ASSIST_SHOTS") == "1") return await DevAssist.Shots(dir);
        int failed = 0;
        void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }
        string Shot(string name) => Path.Combine(dir, name + ".png");
        if (Directory.Exists(Path.Combine(dir, "files"))) Directory.Delete(Path.Combine(dir, "files"), true); // our own, from the last run
        var src = Directory.CreateDirectory(Path.Combine(dir, "files")).FullName;
        List<string> files = [];
        foreach (var n in new[] { "IMG_2041.JPG", "IMG_2042.JPG", "IMG_2043.JPG", "Отпуск – лист дел.txt", "invoice (final) final.pdf" })
        {
            var f = Path.Combine(src, n);
            File.WriteAllText(f, n);
            File.SetLastWriteTime(f, new DateTime(2026, 7, 14, 9, 30, files.Count));
            files.Add(f);
        }
        string Names() => string.Join("|", new DirectoryInfo(src).GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal));
        var before = Names();

        var w = new RenameWindow(files);
        w.Show();
        var plan = await w.DevPlan("same");
        Check("one name for all: refused", plan.All(r => Path.GetExtension(r.Path) != ".JPG" || r.Problem != null) && !w.DevCanGo);
        await w.Snapshot(Shot("rename-conflict"));
        plan = await w.DevPlan("{modified}_{name}", "IMG_", "Baku ");
        Check("list: " + plan[0].NewName, plan[0].NewName == "2026-07-14_Baku 2041.JPG" && w.DevCanGo);
        await w.Snapshot(Shot("rename"));
        Check("looking at it renames nothing", Names() == before);
        await w.DevGo();
        Check("renamed", w.Renamed == 5 && Names() != before && File.Exists(Path.Combine(src, "2026-07-14_Baku 2041.JPG")));
        var again = new RenameWindow(plan.Select(r => r.Target).ToList());
        again.Show();
        await again.DevPlan("{name}");
        await again.Snapshot(Shot("rename-undo"));
        await again.DevUndo();
        Check("undo", Names() == before);
        again.Close();

        var phone = new PhoneWindow([files[3], files[0]], receive: true, IPAddress.Loopback);
        phone.Show();
        await phone.Snapshot(Shot("phone"));
        string url = phone.Share!.Url;
        using (var shot = new MagickImage(Shot("phone")))
        {
            shot.Crop(new MagickGeometry(0, 0, shot.Width, 275));
            shot.ResetPage();
            shot.Write(Path.Combine(dir, "qr.png"));
        }
        Check("the QR code in the window reads as its address", Qr.Decode(Path.Combine(dir, "qr.png")).Contains(url));
        using (var http = new HttpClient())
        {
            Check("the page opens", (await http.GetStringAsync(url)).Contains("IMG_2041.JPG"));
            phone.Close();
            bool gone = false;
            try { await http.GetStringAsync(url); } catch (HttpRequestException) { gone = true; }
            Check("closing the window stops the share", phone.Share.Closed && gone);
        }

        var empty = new ShelfWindow();
        empty.Show();
        await empty.Snapshot(Shot("shelf-empty"));
        empty.Close();
        Shelf.Add(files);
        Shelf.Add(files); // twice is once
        Check("shelf counts", Shelf.Count == 5);
        var shelf = new ShelfWindow();
        shelf.Show();
        await shelf.Snapshot(Shot("shelf"));
        shelf.Close();
        File.Delete(files[4]);
        Check("a deleted file leaves the shelf", Shelf.Files().Count == 4);
        Renames.Apply(Renames.Plan([files[0]], new RenameSpec { Pattern = "moved" }));
        Check("a renamed file stays on it", Shelf.Files().Any(f => Path.GetFileName(f) == "moved.JPG"));
        Shelf.Clear();
        Check("clearing the shelf leaves the files", Shelf.Count == 0 && Directory.GetFiles(src).Length == 4);
        Console.WriteLine(failed == 0 ? "ALL OK" : $"{failed} FAILED");
        return failed == 0 ? 0 : 1;
    }
}
