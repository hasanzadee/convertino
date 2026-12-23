using System.IO;
using System.Net;
using System.Net.Http;
using ImageMagick;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino;

/// <summary>Dev: the Rename, phone and shelf windows, driven from inside and drawn into PNGs without being shown.</summary>
static class DevHandy
{
    /// <summary>Convertino.exe --handy-selftest &lt;folder&gt; [theme]</summary>
    public static async Task<int> SelfTest(string dir)
    {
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

        // rename: list, conflict, apply, undo
        var w = new RenameWindow(files);
        var plan = await w.DevPlan("same");
        Check("one name for all: refused", plan.All(r => r.Extension() != ".JPG" || r.Problem != null) && !w.DevCanGo);
        w.Snapshot(Shot("rename-conflict"));
        plan = await w.DevPlan("{modified}_{name}", "IMG_", "Baku ");
        Check("list: " + plan[0].NewName, plan[0].NewName == "2026-07-14_Baku 2041.JPG" && w.DevCanGo);
        w.Snapshot(Shot("rename"));
        Check("looking at it renames nothing", Names() == before);
        await w.DevGo();
        Check("renamed", w.Renamed == 5 && Names() != before && File.Exists(Path.Combine(src, "2026-07-14_Baku 2041.JPG")));
        var again = new RenameWindow(plan.Select(r => r.Target).ToList());
        await again.DevPlan("{name}");
        again.Snapshot(Shot("rename-undo"));
        await again.DevUndo();
        Check("undo", Names() == before);

        // phone: what the QR code says is where the file is
        var phone = new PhoneWindow([files[3], files[0]], receive: true, IPAddress.Loopback);
        phone.Snapshot(Shot("phone"));
        string url = phone.Share!.Url;
        using (var shot = new MagickImage(Shot("phone")))
        {
            shot.Crop(new MagickGeometry(0, 60, shot.Width, 400));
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

        // shelf
        var empty = new ShelfWindow();
        empty.Snapshot(Shot("shelf-empty"));
        Shelf.Add(files);
        Shelf.Add(files); // twice is once
        Check("shelf counts", Shelf.Count == 5);
        var shelf = new ShelfWindow();
        shelf.Snapshot(Shot("shelf"));
        File.Delete(files[4]);
        Check("a deleted file leaves the shelf", Shelf.Files().Count == 4);
        Renames.Apply(Renames.Plan([files[0]], new RenameSpec { Pattern = "moved" }));
        Check("a renamed file stays on it", Shelf.Files().Any(f => Path.GetFileName(f) == "moved.JPG"));
        Shelf.Clear();
        Check("clearing the shelf leaves the files", Shelf.Count == 0 && Directory.GetFiles(src).Length == 4);
        Console.WriteLine(failed == 0 ? "ALL OK" : $"{failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    static string Extension(this RenameRow r) => Path.GetExtension(r.Path);
}
