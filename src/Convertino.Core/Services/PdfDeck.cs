using Convertino.Services.RawPdf;
using ImageMagick;

namespace Convertino.Services;

/// <summary>A PDF whose pages are being arranged. Only what the window shows is kept; the file is read again for saving.</summary>
public sealed class PageSource
{
    public string Path { get; private init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    /// <summary>Size as displayed in points, and the number printed on it.</summary>
    public IReadOnlyList<(double W, double H, string Label)> Pages { get; private init; } = [];
    public bool Signed { get; private init; }
    public bool Encrypted { get; private init; }
    /// <summary>It can't be opened without a password (else only some things are forbidden).</summary>
    public bool Locked { get; private init; }
    /// <summary>What was wrong with it, for the person to look at the pages before saving; null when nothing was.</summary>
    public string? Trouble { get; private init; }
    /// <summary>Things that exist once per document, so those of an added file have no place in the new one.</summary>
    internal bool Tagged, Scripts, Threads;

    string? _password;
    (long, DateTime) _stamp;
    // what no renderer opens from the file itself (locked, damaged) is rendered from pages written out one by one: not parsed again for each
    Doc? _open;

    static (long, DateTime) Stamp(string path) { var f = new FileInfo(path); return (f.Length, f.LastWriteTimeUtc); }

    /// <exception cref="PdfPasswordException">It needs a password, or another one.</exception>
    /// <param name="look">Only to be looked at: the author's restrictions on changes don't matter.</param>
    public static PageSource Open(string path, string? password = null, bool look = false)
    {
        path = System.IO.Path.GetFullPath(path);
        var stamp = Stamp(path);
        Doc doc;
        try { doc = Doc.Open(path, password); }
        catch (PasswordNeeded ex) { throw new PdfPasswordException(path, ex.Message, ex.Wrong); }
        if (!look && doc.Crypt is { } c && !c.Allows(4, 11))
            throw new PdfPasswordException(path, string.IsNullOrEmpty(password) ? L.En("Its author allows no changes without a password") : L.En("This password only opens the PDF. Its author set another one for changes, and that one is needed here"), !string.IsNullOrEmpty(password));
        var pages = doc.Pages();
        if (pages.Count == 0) throw new IOException(L.En("This PDF has no pages"));
        var labels = Mix.LabelsOf(doc, pages.Count);
        long said = doc.Get(doc.DictAt(doc.Root.At("Pages"))?.At("Count")) is long n ? n : pages.Count;
        var name = System.IO.Path.GetFileName(path);
        var trouble = doc.Repaired ? L.T("{0} is damaged, and its pages were gathered again. Check that none is missing or in the wrong place", name)
            : doc.Unread > 0 || said != pages.Count ? L.T("{0} should have {1} pages, but {2} could be read. Check that none is missing", name, Math.Max(said, pages.Count + doc.Unread), pages.Count) : null;
        bool Script(object? v) => doc.DictAt(v)?.At("S") is Name { V: "JavaScript" };
        return new()
        {
            Path = path, _password = password, _stamp = stamp, Encrypted = doc.Crypt != null, Locked = doc.Crypt is { OpensFreely: false }, Trouble = trouble, Signed = Seals.Any(doc),
            Tagged = doc.DictAt(doc.Root.At("StructTreeRoot"))?.At("K") != null, Threads = doc.Get(doc.Root.At("Threads")) is Arr { Count: > 0 },
            Scripts = doc.DictAt(doc.Root.At("Names"))?.At("JavaScript") != null || doc.Root.ContainsKey("AA") || Script(doc.Root.At("OpenAction")),
            // another program may count the pages of a file like this differently
            _open = doc.Crypt != null || trouble != null || pages.Where(p => p.Id != null).Select(p => p.Id).Distinct().Count() < pages.Count(p => p.Id != null) ? doc : null,
            Pages = [.. pages.Select((p, i) => { var f = doc.Frame(p.All); return (f.ViewW, f.ViewH, labels[i].Text); })],
        };
    }

    internal Doc Read()
    {
        if (Stamp(Path) != _stamp) throw new IOException(L.En("{0} was changed by another program meanwhile: open it again", Name));
        return Doc.Open(Path, _password);
    }

    /// <summary>The password for the result, so a protected document doesn't come out bare.</summary>
    internal (string, string, int)? Lock(Doc doc) => doc.Crypt is { } c ? (c.OpensFreely ? "" : _password ?? "",
        // who only had the password for opening doesn't get around the author's restrictions this way
        c.Owner && !string.IsNullOrEmpty(_password) ? _password : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)), c.Permissions) : null;

    /// <summary>One page as a PNG, about this many pixels on its long side.</summary>
    /// <param name="page">Counted from 0.</param>
    public async Task<byte[]> Render(int page, int pixels, CancellationToken ct)
    {
        var (w, h, _) = Pages[page];
        if (_open == null)
        {
            try { return await PdfPages.Render(Path, page + 1, (w, h), pixels, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Info($"pdf page {page + 1}: {ex.Message}; trying it on its own"); _open = Read(); }
        }
        var tmp = System.IO.Path.Combine(Paths.Temp, $"page-{Guid.NewGuid():N}.pdf");
        try
        {
            await Task.Run(() =>
            {
                var o = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var f = new FileStream(tmp, o);
                lock (_open) Mix.Write([new(_open, page, 0)], f, false, null, null, ct);
            }, ct);
            return await PdfPages.Render(tmp, 1, (w, h), pixels, ct);
        }
        finally { try { File.Delete(tmp); } catch (Exception ex) { Log.Error("pdf page", ex); } }
    }
}

/// <summary>A PDF that needs a password; the message says which.</summary>
public sealed class PdfPasswordException(string path, string message, bool wrong) : IOException(message)
{
    public string Path => path;
    public bool Wrong => wrong;
}

/// <summary>One page of the new document. Never changed: an edit makes another one, which is what makes undo simple.</summary>
/// <param name="Source">Which file it comes from; -1: a blank page or a picture.</param>
/// <param name="Page">Counted from 0.</param>
/// <param name="Turn">0, 90, 180 or 270 clockwise, on top of how the page was.</param>
/// <param name="W">Its size before that turn, in points.</param>
public sealed record PageItem(int Source, int Page, int Turn, double W, double H, string? Picture = null)
{
    static long _last;
    public long Id { get; private init; } = Interlocked.Increment(ref _last);
    public double ViewW => Turn is 90 or 270 ? H : W;
    public double ViewH => Turn is 90 or 270 ? W : H;
    public bool Blank => Source < 0 && Picture == null;
    public PageItem Turned(int by) => this with { Turn = ((Turn + by) % 360 + 360) % 360 };
    public PageItem Copy() => this with { Id = Interlocked.Increment(ref _last) };
}

/// <summary>The pages of the window "Pages": their order, what is selected, undo and redo, and what each key does. Knows no UI toolkit.</summary>
public sealed class PageDeck
{
    readonly record struct State(PageItem[] Items, long[] Selected, int Caret);
    readonly List<State> _undo = [], _redo = [];
    readonly State _first;
    int _anchor;

    public List<PageSource> Sources { get; }
    public IReadOnlyList<PageItem> Items { get; private set; } = [];
    public HashSet<long> Selected { get; private set; } = [];
    /// <summary>The page the keyboard is on.</summary>
    public int Caret { get; private set; }
    public event Action? Changed;

    public PageDeck(IEnumerable<PageSource> sources)
    {
        Sources = [.. sources];
        Items = [.. Sources.SelectMany((_, s) => All(s))];
        _first = Now;
    }

    IEnumerable<PageItem> All(int s) => Sources[s].Pages.Select((p, i) => new PageItem(s, i, 0, p.W, p.H));
    State Now => new([.. Items], [.. Selected], Caret);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>Something is different from the files as they were opened.</summary>
    public bool Edited => !Items.SequenceEqual(_first.Items);
    /// <summary>Where new pages go: after the last selected one, else after the caret.</summary>
    public int InsertAt => Items.Count == 0 ? 0 : Selected.Count > 0 ? Indexes()[^1] + 1 : Items.Count;
    public List<int> Indexes() => [.. Enumerable.Range(0, Items.Count).Where(i => Selected.Contains(Items[i].Id))];

    void Set(State s) { Items = s.Items; Selected = [.. s.Selected]; Caret = Math.Clamp(s.Caret, 0, Math.Max(0, Items.Count - 1)); _anchor = Caret; Changed?.Invoke(); }

    void Edit(IEnumerable<PageItem> items, IEnumerable<long> selected, int caret)
    {
        _undo.Add(Now);
        if (_undo.Count > 200) _undo.RemoveAt(0);
        _redo.Clear();
        Set(new([.. items], [.. selected], caret));
    }

    public void Undo() { if (_undo.Count == 0) return; _redo.Add(Now); var s = _undo[^1]; _undo.RemoveAt(_undo.Count - 1); Set(s); }
    public void Redo() { if (_redo.Count == 0) return; _undo.Add(Now); var s = _redo[^1]; _redo.RemoveAt(_redo.Count - 1); Set(s); }
    /// <summary>Back to the files as they were; that can be undone too.</summary>
    public void Reset() { if (Edited) Edit(_first.Items, [], 0); else { Selected.Clear(); Changed?.Invoke(); } }

    // ---------- selecting ----------

    public void Click(int i, bool add, bool range)
    {
        if (i < 0 || i >= Items.Count) { if (!add && !range) Clear(); return; }
        if (range) { if (!add) Selected.Clear(); for (int k = Math.Min(_anchor, i); k <= Math.Max(_anchor, i); k++) Selected.Add(Items[k].Id); }
        else
        {
            if (!add) Selected.Clear();
            if (!Selected.Add(Items[i].Id)) Selected.Remove(Items[i].Id);
            _anchor = i;
        }
        Caret = i;
        Changed?.Invoke();
    }

    public void Clear() { Selected.Clear(); Changed?.Invoke(); }
    public void SelectAll() { Selected = [.. Items.Select(i => i.Id)]; Changed?.Invoke(); }

    /// <summary>Everything between two corners of a rubber band.</summary>
    public void Select(IEnumerable<int> indexes, bool add)
    {
        if (!add) Selected.Clear();
        foreach (int i in indexes) Selected.Add(Items[i].Id);
        Changed?.Invoke();
    }

    /// <summary>The selected pages, or the one the keyboard is on.</summary>
    List<int> Meant() => Selected.Count > 0 ? Indexes() : Items.Count > 0 ? [Caret] : [];

    // ---------- changing ----------

    /// <summary>The selected pages, together, to the gap before page <paramref name="to"/>.</summary>
    public void MoveTo(int to)
    {
        var what = Indexes();
        if (what.Count == 0) return;
        var part = what.Select(i => Items[i]).ToList();
        var rest = Items.Where(i => !Selected.Contains(i.Id)).ToList();
        int at = to - what.Count(i => i < to);
        rest.InsertRange(Math.Clamp(at, 0, rest.Count), part);
        if (!rest.SequenceEqual(Items)) Edit(rest, Selected, Math.Clamp(at, 0, rest.Count - 1));
    }

    /// <summary>By the keyboard: the selected pages gather and go one step (or a row) on.</summary>
    public void Shift(int by)
    {
        if (Selected.Count == 0 && Items.Count > 0) Selected.Add(Items[Caret].Id);
        var what = Indexes();
        if (what.Count == 0) return;
        MoveTo(by < 0 ? Math.Max(0, what[0] + by) : Math.Min(Items.Count, what[^1] + 1 + by));
    }

    public void Delete()
    {
        var what = Meant();
        if (what.Count == 0) return;
        var gone = what.Select(i => Items[i].Id).ToHashSet();
        Edit(Items.Where(i => !gone.Contains(i.Id)), [], what[0]);
    }

    public void Rotate(int by)
    {
        var what = Meant().ToHashSet();
        if (what.Count > 0) Edit(Items.Select((p, i) => what.Contains(i) ? p.Turned(by) : p), Selected, Caret);
    }

    public void Duplicate()
    {
        var what = Meant();
        if (what.Count == 0) return;
        Insert(what[^1] + 1, [.. what.Select(i => Items[i].Copy())]);
    }

    public void Insert(int at, IReadOnlyList<PageItem> pages)
    {
        var list = Items.ToList();
        at = Math.Clamp(at, 0, list.Count);
        list.InsertRange(at, pages);
        Edit(list, pages.Select(p => p.Id), at);
    }

    (double W, double H) SizeNear(int at) => Items.Count == 0 ? (595.28, 841.89) : Items[Math.Clamp(at - 1, 0, Items.Count - 1)] is var p ? (p.ViewW, p.ViewH) : default;

    public void InsertBlank(int at) { var (w, h) = SizeNear(at); Insert(at, [new(-1, 0, 0, w, h)]); }

    /// <summary>All pages of another file (or only some of them).</summary>
    public void InsertPdf(int at, PageSource source, IEnumerable<int>? pages = null)
    {
        int s = Sources.FindIndex(x => ReferenceEquals(x, source));
        if (s < 0) { s = Sources.Count; Sources.Add(source); }
        var all = All(s).ToList();
        Insert(at, pages == null ? all : [.. pages.Select(p => all[p])]);
    }

    /// <summary>A picture as a page of its own shape, as big as fits the page before it.</summary>
    public void InsertPicture(int at, string file)
    {
        var info = new MagickImageInfo(file);
        // a camera held upright: the picture lies on its side, with a note to turn it
        double pw = info.Width, ph = info.Height;
        if ((int)info.Orientation is >= 5 and <= 8) (pw, ph) = (ph, pw);
        if (pw < 1 || ph < 1) throw new IOException(L.En("This image format isn't supported"));
        var (w, h) = SizeNear(at);
        // a wide picture after an upright page: as if the paper was turned
        if (pw > ph != w > h) (w, h) = (h, w);
        double k = Math.Min(w / pw, h / ph);
        Insert(at, [new(-1, 0, 0, pw * k, ph * k, System.IO.Path.GetFullPath(file))]);
    }

    // ---------- keyboard ----------

    /// <summary>What a key does. The names are those WPF and Avalonia share.</summary>
    /// <param name="command">Ctrl, or ⌘ on a Mac.</param>
    /// <returns>False when it isn't one of ours.</returns>
    public bool Key(string key, bool command, bool shift, bool alt, int columns, int rows)
    {
        int step = key switch { "Left" => -1, "Right" => 1, "Up" => -columns, "Down" => columns, "PageUp" or "Prior" => -columns * Math.Max(1, rows), "PageDown" or "Next" => columns * Math.Max(1, rows), "Home" => -1_000_000, "End" => 1_000_000, _ => 0 };
        if (step != 0)
        {
            if (Items.Count == 0) return true;
            if (alt || command) { Shift(step); return true; }
            Caret = Math.Clamp(Caret + step, 0, Items.Count - 1);
            Selected.Clear();
            if (shift) for (int k = Math.Min(_anchor, Caret); k <= Math.Max(_anchor, Caret); k++) Selected.Add(Items[k].Id);
            else { _anchor = Caret; Selected.Add(Items[Caret].Id); }
            Changed?.Invoke();
            return true;
        }
        switch (key)
        {
            case "Delete" or "Back": Delete(); return true;
            case "A" when command: SelectAll(); return true;
            case "Z" when command: if (shift) Redo(); else Undo(); return true;
            case "Y" when command: Redo(); return true;
            case "D" when command: Duplicate(); return true;
            case "R": Rotate(shift ? -90 : 90); return true;
            default: return false;
        }
    }

    // ---------- saving ----------

    /// <summary>What the person should know before saving, or null.</summary>
    public string? Warning
    {
        get
        {
            var used = Items.Where(i => i.Source >= 0).Select(i => i.Source).Distinct().Select(i => Sources[i]).ToList();
            var say = used.Select(s => s.Trouble).OfType<string>().ToList();
            if (used.Any(s => s.Signed)) say.Add(L.T("This PDF is digitally signed. The new file can't keep that: its signature is taken out, only its look stays"));
            if (used.Any(s => s.Locked)) say.Add(L.T("The new file is protected with the password you entered"));
            if (Left(Items) is { Count: > 0 } left) say.Add(L.T("The new file won't have: {0}", string.Join(", ", left)));
            return say.Count > 0 ? string.Join("\n", say) : null;
        }
    }

    /// <summary>What of the files used for these pages finds no place in the new one.</summary>
    List<string> Left(IEnumerable<PageItem> items)
    {
        var used = items.Where(i => i.Source >= 0).Select(i => i.Source).Distinct().Order().Select(i => Sources[i]).ToList();
        var o = new List<string>();
        if (used.Skip(1).Any(s => s.Tagged)) o.Add(L.T("the tags for screen readers of added files"));
        if (used.Skip(1).Any(s => s.Scripts)) o.Add(L.T("the scripts of added files"));
        if (used.Any(s => s.Threads)) o.Add(L.T("article threads"));
        return o;
    }

    /// <summary>"2-5, 9": the selected pages, for the name of a file made of them.</summary>
    public static string Ranges(IReadOnlyList<int> indexes)
    {
        var parts = new List<string>();
        for (int i = 0; i < indexes.Count;)
        {
            int j = i;
            while (j + 1 < indexes.Count && indexes[j + 1] == indexes[j] + 1) j++;
            parts.Add(i == j ? $"{indexes[i] + 1}" : $"{indexes[i] + 1}-{indexes[j] + 1}");
            i = j + 1;
        }
        var s = string.Join(",", parts);
        return s.Length > 40 ? L.T("selection") : s;
    }

    /// <summary>The whole document as it is arranged now, beside the first file.</summary>
    public Task Save(Job job, Action<double>? progress = null) => Write(job, Items, "(pages)", true, progress);

    /// <summary>The selected pages as a PDF of their own.</summary>
    /// <param name="name">What goes into the file's name; else the places of the pages now.</param>
    public Task Extract(Job job, string? name = null)
    {
        var what = Indexes();
        if (what.Count == 0) throw new IOException(L.En("Select the pages first"));
        return Write(job, [.. what.Select(i => Items[i])], $"({name ?? Ranges(what)})", false, null);
    }

    async Task Write(Job job, IReadOnlyList<PageItem> items, string suffix, bool whole, Action<double>? progress)
    {
        if (items.Count == 0) throw new IOException(L.En("There are no pages left to save"));
        if (whole && !Edited && Sources.Count == 1) throw new IOException(L.En("Nothing is changed yet"));
        var from = Sources[0].Path;
        var dst = Paths.Beside(from, "pdf", suffix);
        var report = await Task.Run(() => Save(items, dst, whole, progress, job.Token));
        job.Outputs.Insert(0, dst);
        var say = new List<string> { L.N(items.Count, "{0} page", "{0} pages") + " · " + Paths.HumanSize(Paths.SizeOf(dst)) };
        if (report.Signatures > 0) say.Add(L.T("the digital signature was taken out"));
        if (report.Links > 0) say.Add(L.N(report.Links, "{0} link to a deleted page removed", "{0} links to deleted pages removed"));
        if (report.Attachments > 0) say.Add(L.N(report.Attachments, "{0} attached file left out", "{0} attached files left out"));
        if (report.Xfa) say.Add(L.T("the form keeps its plain fields only"));
        if (Left(items) is { Count: > 0 } left) say.Add(L.T("left out: {0}", string.Join(", ", left)));
        job.Summary = string.Join(" · ", say);
        job.Saved = 0;
    }

    Mix.Report Save(IReadOnlyList<PageItem> items, string dst, bool whole, Action<double>? progress, CancellationToken ct)
    {
        var docs = new Dictionary<int, Doc>();
        var temp = new List<string>();
        try
        {
            // the first file that is still in it lends its metadata and settings; pictures and blank pages have none
            foreach (int s in items.Select(i => i.Source).Where(i => i >= 0).Distinct().Order()) docs[s] = Sources[s].Read();
            var pictures = new Dictionary<string, Doc>();
            Doc? blank = null;
            var picks = new List<Mix.Pick>();
            foreach (var i in items)
            {
                ct.ThrowIfCancellationRequested();
                if (i.Source >= 0) { picks.Add(new(docs[i.Source], i.Page, i.Turn)); continue; }
                if (i.Picture == null) { picks.Add(new(blank ??= new Doc(Empty()), 0, i.Turn, (i.W, i.H))); continue; }
                if (!pictures.TryGetValue(i.Picture, out var doc))
                {
                    var tmp = System.IO.Path.Combine(Paths.Temp, $"picture-{Guid.NewGuid():N}.pdf");
                    temp.Add(tmp);
                    Pdfs.WriteImagesPdf([i.Picture], tmp, new Job { Inputs = [i.Picture], Action = new PetalAction { Id = "pages", Label = "", Verb = "", Run = _ => Task.CompletedTask }, Token = ct });
                    pictures[i.Picture] = doc = Doc.Open(tmp);
                }
                picks.Add(new(doc, 0, i.Turn, (i.W, i.H)));
            }
            var guard = docs.OrderBy(d => d.Key).Select(d => Sources[d.Key].Lock(d.Value)).FirstOrDefault(l => l != null);
            var first = docs.Count > 0 ? docs[docs.Keys.Min()] : null;
            var half = dst + ".part";
            try
            {
                Mix.Report report;
                using (var f = new FileStream(half, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) report = Mix.Write(picks, f, whole, guard, progress, ct, first);
                File.Move(half, dst);
                return report;
            }
            catch { try { File.Delete(half); } catch (Exception ex) { Log.Error("half a PDF", ex); } throw; }
        }
        finally { foreach (var t in temp) try { File.Delete(t); } catch (Exception ex) { Log.Error("pages", ex); } }
    }

    static byte[] Empty()
    {
        using var ms = new MemoryStream();
        var o = new NewPdf(ms, "1.4", false, null);
        int pages = o.Reserve(), page = o.Reserve();
        o.Write(page, new Dict { ["Type"] = new Name("Page"), ["Parent"] = new Ref(pages, 0), ["MediaBox"] = new Arr([0L, 0L, 595L, 842L]), ["Resources"] = new Dict() });
        o.Write(pages, new Dict { ["Type"] = new Name("Pages"), ["Count"] = 1L, ["Kids"] = new Arr([new Ref(page, 0)]) });
        o.Finish(new Dict { ["Root"] = o.Add(new Dict { ["Type"] = new Name("Catalog"), ["Pages"] = new Ref(pages, 0) }) }, null, null);
        return ms.ToArray();
    }
}
