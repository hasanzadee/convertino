using System.Globalization;
using System.Text.RegularExpressions;
using Convertino.Services;

namespace Convertino;

/// <summary>Arranging pages and real signatures on the command line: convertino pdf pages | sign --cert | certificate | verify.</summary>
static class PdfPagesCli
{
    public const string CertVariable = "CONVERTINO_CERT_PASSWORD";

    public const string Usage = $"""

               convertino pdf pages <PDFs…>          list the pages
               convertino pdf pages <PDFs…> [--order "3,1,5-9"] [--delete 4] [--rotate "2:90,5-7:180"] [--blank 3]
                   [--insert <pdf or picture>@3]…
                   arranges them into a new PDF. Numbers are always those of the pages as they are now, several PDFs counted
                   through; "last" works, "9-5" goes backwards. --order keeps only what it names, --insert and --blank go
                   before that page (@end: last), "other.pdf[2-4]@3" takes some pages of it
               convertino pdf pages <PDF> --extract 2-4    these pages as a PDF of their own
               convertino pdf certificate <new file.p12> --name <your name> [--years 5]
                   a self-made certificate: it shows that a file wasn't changed, not who you are
               convertino pdf sign <file> --cert <file.p12> [--reason <text>] [--place <text>] [--timestamp <server>]
                   [--image <png|jpg>] [--visible] [--page <n|last>] [--at <x,y,width[,height]>] [--field <name>]
                   a digital signature (PAdES), appended so earlier ones stay valid. Unseen on the page without --image or
                   --visible. --store <name or thumbprint> takes the certificate from Windows or the macOS keychain (Windows
                   asks for a smart card's PIN itself), --store list shows them. --timestamp sends the signature's
                   fingerprint, not the document, to that server
                   the certificate's password comes from {CertVariable} or the first line of standard input,
                   a protected PDF's from {PdfCli.PasswordVariable}
               convertino pdf verify <PDFs…> [--revocation [--agree]]
                   who signed, whether anything changed since, and whether this computer trusts the certificate; ends with 1
                   unless every signature is valid. --revocation asks the issuers over the internet if a certificate was withdrawn: it says
                   whom, and does it with --agree
        """;

    static readonly string[] Verbs = ["pages", "certificate", "verify"];

    /// <summary>Null when it isn't ours: a picture as a signature, passwords, forms.</summary>
    public static async Task<int?> Run(string[] a, TextWriter o, Func<IEnumerable<string>, List<string>?> find, Func<PetalAction, List<string>, Task<int>> run)
    {
        string verb = a.FirstOrDefault() ?? "";
        if (verb == "checksigs") verb = "verify";
        if (!Verbs.Contains(verb) && !(verb == "sign" && a.Any(x => x is "--cert" or "--store"))) return null;
        var opts = new Dictionary<string, string>();
        var inserts = new List<string>();
        var paths = new List<string>();
        for (int i = 1; i < a.Length; i++)
        {
            if (!a[i].StartsWith("--")) { paths.Add(a[i]); continue; }
            var name = a[i][2..];
            if (name is "password" or "pass" or "pw" or "pin") { o.WriteLine($"a password in an argument can be seen by every program on the computer: put it in {(verb == "sign" || verb == "certificate" ? CertVariable : PdfCli.PasswordVariable)} or send it to standard input"); return 2; }
            if (name is "visible" && verb == "sign" || name is ("revocation" or "agree") && verb == "verify") { opts[name] = "1"; continue; }
            bool known = verb switch
            {
                "pages" => name is "order" or "delete" or "rotate" or "blank" or "insert" or "extract",
                "certificate" => name is "name" or "years",
                "sign" => name is "cert" or "store" or "reason" or "place" or "timestamp" or "image" or "page" or "at" or "field",
                _ => false,
            };
            if (!known || i + 1 >= a.Length) { o.WriteLine(known ? $"--{name} needs a value" : $"unknown option --{name}"); o.WriteLine(PdfCli.Usage + Usage); return 2; }
            if (name is "insert") inserts.Add(a[++i]); else opts[name] = a[++i];
        }

        if (verb == "certificate")
        {
            if (paths is not [var file] || !opts.TryGetValue("name", out var who)) { o.WriteLine(PdfCli.Usage + Usage); return 2; }
            if (Path.GetExtension(file).ToLowerInvariant() is not (".p12" or ".pfx")) { o.WriteLine("the new file's name has to end in .p12 or .pfx"); return 2; }
            if (File.Exists(file)) { o.WriteLine($"{file} is there already: certificates aren't overwritten"); return 2; }
            int years = 5;
            if (opts.TryGetValue("years", out var y) && (!int.TryParse(y, out years) || years is < 1 or > 20)) { o.WriteLine("--years takes a number from 1 to 20"); return 2; }
            if (PdfCli.Password(true, CertVariable) is not { Length: > 0 } pw) { o.WriteLine($"no password: put it in {CertVariable} or send it to standard input"); return 2; }
            try { Certs.Create(who, pw, Path.GetFullPath(file), years); }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { o.WriteLine(ex.Message); return 1; }
            o.WriteLine(Path.GetFullPath(file));
            o.WriteLine(L.T("Self-made: it shows that a file wasn't changed since you signed it. It doesn't prove who you are"));
            return 0;
        }
        if (verb == "sign" && opts.GetValueOrDefault("store") == "list")
        {
            var all = Certs.FromStore();
            foreach (var c in all) o.WriteLine($"{c.Thumbprint}  {Certs.About(c)}");
            if (all.Count == 0) o.WriteLine(Certs.HasStore ? "no certificate here can sign" : "this system has no certificate store: use --cert <file.p12>");
            return all.Count == 0 ? 1 : 0;
        }

        if (find(paths) is not { } files) return 2;
        if (files.FirstOrDefault(f => Kinds.Of(f) != Kind.Pdf) is { } odd) { o.WriteLine($"not a PDF: {odd}"); return 2; }
        if (files.Count == 0) { o.WriteLine(PdfCli.Usage + Usage); return 2; }
        try
        {
            return verb switch { "pages" => await Pages(files, opts, inserts, o, find, run), "verify" => Verify(files, opts.ContainsKey("revocation"), opts.ContainsKey("agree"), o), _ => await Sign(files, opts, o, find, run) };
        }
        catch (PdfPasswordException ex) { o.WriteLine($"{Path.GetFileName(ex.Path)}: {ex.Message}{(ex.Wrong ? "" : $". Put it in {PdfCli.PasswordVariable} or send it to standard input")}"); return 1; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { Log.Error("pdf " + verb, ex); o.WriteLine(ex.Message); return ex is ArgumentException ? 2 : 1; }
    }

    static string? _typed;
    /// <summary>With the password from the variable or, only when one is needed, from standard input.</summary>
    static T With<T>(Func<string?, T> open)
    {
        try { return open(Environment.GetEnvironmentVariable(PdfCli.PasswordVariable) is { Length: > 0 } v ? v : _typed); }
        catch (PdfPasswordException) when (_typed == null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PdfCli.PasswordVariable)) && PdfCli.Password(false) is { Length: > 0 } typed) { return open(_typed = typed); }
    }

    // ---------- pages ----------

    /// <summary>"3,1,5-9,last": page numbers counted from 0, in that order.</summary>
    static List<int> List(string s, int count, string option)
    {
        int One(string t) => t == "last" ? count - 1 : int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 ? n <= count ? n - 1 : throw new ArgumentException($"--{option}: there are {count} pages, not {n}") : throw new ArgumentException($"--{option} takes page numbers like 3,1,5-9");
        var list = new List<int>();
        foreach (var part in s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2) throw new ArgumentException($"--{option} takes page numbers like 3,1,5-9");
            int from = One(ends[0]), to = One(ends[^1]);
            for (int p = from; ; p += Math.Sign(to - from)) { list.Add(p); if (p == to) break; }
            if (list.Count > 200_000) throw new ArgumentException($"--{option}: too many pages");
        }
        return list.Count > 0 ? list : throw new ArgumentException($"--{option} takes page numbers like 3,1,5-9");
    }

    static async Task<int> Pages(List<string> files, Dictionary<string, string> opts, List<string> inserts, TextWriter o, Func<IEnumerable<string>, List<string>?> find, Func<PetalAction, List<string>, Task<int>> run)
    {
        PageSource Open(string f) => With(pw => PageSource.Open(f, pw));
        var deck = new PageDeck(files.Select(Open).ToList());
        if (opts.Count == 0 && inserts.Count == 0 && files.Count == 1)
        {
            int no = 0;
            foreach (var s in deck.Sources)
                foreach (var (w, h, label) in s.Pages) o.WriteLine($"{++no}  {w * 25.4 / 72:0} x {h * 25.4 / 72:0} mm{(label == no.ToString() ? "" : $"  \"{label}\"")}");
            return 0;
        }
        var was = deck.Items.ToList();
        int n = was.Count;
        var turn = new int[n];
        if (opts.TryGetValue("rotate", out var turns))
            foreach (Match m in Regex.Matches(turns + ",", @"([^:]+):\s*([+\-]?\d+)\s*(?:,|$)|(.+)"))
            {
                if (!m.Groups[2].Success || !int.TryParse(m.Groups[2].Value, out var by) || by % 90 != 0) throw new ArgumentException("--rotate takes pages and an angle of 90, 180 or 270, like \"2:90,5-7:180\"");
                foreach (var p in List(m.Groups[1].Value, n, "rotate")) turn[p] += by;
            }
        PageItem Item(int p) => turn[p] % 360 == 0 ? was[p].Copy() : was[p].Copy().Turned(turn[p]);
        async Task<int> Save(Func<Job, Task> work) => await run(new PetalAction { Id = "pages", Label = "pages", Verb = "pages", Short = "pages", Run = work }, files);
        void Warn() { if (deck.Warning is { } w) o.WriteLine(w); }

        if (opts.TryGetValue("extract", out var some))
        {
            if (opts.Keys.Any(k => k is not ("extract" or "rotate")) || inserts.Count > 0) throw new ArgumentException("--extract goes with --rotate only");
            var part = List(some, n, "extract");
            var named = part.ToHashSet().Order().ToList();
            // in the order asked for, under the numbers asked for
            deck.Insert(n, []);
            deck.SelectAll(); deck.Delete();
            deck.Insert(0, [.. part.Select(Item)]);
            Warn();
            return await Save(j => deck.Extract(j, PageDeck.Ranges(named)));
        }

        var order = opts.TryGetValue("order", out var list) ? List(list, n, "order") : [.. Enumerable.Range(0, n)];
        if (opts.TryGetValue("delete", out var gone)) { var out_ = List(gone, n, "delete").ToHashSet(); order.RemoveAll(out_.Contains); }
        var before = new Dictionary<int, List<PageItem>>();
        List<PageItem> At(string where, string option)
        {
            int p = where is "end" or "" ? n : List(where, n, option)[0];
            if (p < n && !order.Contains(p)) throw new ArgumentException($"--{option}: page {p + 1} isn't in the result");
            return before.TryGetValue(p, out var l) ? l : before[p] = [];
        }
        foreach (var s in inserts)
        {
            var m = Regex.Match(s, @"^(.+?)(?:@(\d+|last|end))?$", RegexOptions.Singleline);
            var file = m.Groups[1].Value;
            string? pages = null;
            if (!File.Exists(file) && Regex.Match(file, @"^(.+)\[([\d,\-\slast]+)\]$", RegexOptions.Singleline) is { Success: true } b) (file, pages) = (b.Groups[1].Value, b.Groups[2].Value);
            if (find([file]) is not [var path]) return 2;
            var to = At(m.Groups[2].Success ? m.Groups[2].Value : "end", "insert");
            // the deck puts it at the end; from there it goes where it belongs
            int had = deck.Items.Count;
            if (Kinds.Of(path) == Kind.Pdf) { var src = Open(path); deck.InsertPdf(had, src, pages == null ? null : List(pages, src.Pages.Count, "insert")); }
            else if (Kinds.Of(path) == Kind.Image) deck.InsertPicture(had, path);
            else throw new ArgumentException($"not a PDF or a picture: {path}");
            to.AddRange(deck.Items.Skip(had));
        }
        if (opts.TryGetValue("blank", out var blanks))
            foreach (var p in blanks.Split(',', StringSplitOptions.TrimEntries)) { deck.InsertBlank(p is "end" ? n : List(p, n, "blank")[0] + 1); At(p, "blank").Add(deck.Items[deck.Indexes()[0]]); }
        var result = new List<PageItem>();
        var done = new HashSet<int>();
        foreach (var p in order)
        {
            if (done.Add(p) && before.TryGetValue(p, out var l)) result.AddRange(l);
            result.Add(Item(p));
        }
        if (before.TryGetValue(n, out var last)) result.AddRange(last);
        deck.SelectAll(); deck.Delete();
        deck.Insert(0, result);
        Warn();
        return await Save(j => deck.Save(j, j.Report));
    }

    // ---------- signatures ----------

    static async Task<int> Sign(List<string> files, Dictionary<string, string> opts, TextWriter o, Func<IEnumerable<string>, List<string>?> find, Func<PetalAction, List<string>, Task<int>> run)
    {
        if (files.Count > 1) { o.WriteLine("one PDF at a time"); return 2; }
        var look = new SealLook { Reason = opts.GetValueOrDefault("reason", ""), Place = opts.GetValueOrDefault("place", ""), Field = opts.GetValueOrDefault("field"), Clock = opts.GetValueOrDefault("timestamp"), Visible = opts.ContainsKey("visible") || opts.ContainsKey("image") };
        if (look.Clock != null) Seals.ClockAt(look.Clock);
        var at = opts.GetValueOrDefault("at", "55,84,38,9").Split(',').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v / 100 : double.NaN).ToList();
        if (at.Count is < 3 or > 4 || at.Any(v => !(v >= 0 && v <= 1)) || at[2] < .01) { o.WriteLine("--at takes percentages: x,y,width or x,y,width,height"); return 2; }
        if (!look.Visible && look.Field == null && (opts.ContainsKey("at") || opts.ContainsKey("page"))) { o.WriteLine("--at and --page need --visible or --image"); return 2; }
        if (opts.TryGetValue("image", out var image))
        {
            if (find([image]) is not [var pic]) return 2;
            look.Picture = Signatures.Prepare(pic, Signatures.Opaque(pic));
        }
        var facts = With(pw => (Look: Seals.Look(files[0], pw), Password: pw));
        var pages = facts.Look.Pages;
        var where = opts.GetValueOrDefault("page", "last");
        if (where == "last") look.Page = pages.Count;
        else if (!int.TryParse(where, out var p) || p < 1) { o.WriteLine("--page takes a number or last"); return 2; }
        else if (p > pages.Count) { o.WriteLine($"this PDF has {pages.Count} pages"); return 2; }
        else look.Page = p;
        look.At = new RectD(Math.Min(at[0], 1 - at[2]), at[1], at[2], at.Count > 3 ? at[3] : Math.Min(.3, at[2] * pages[look.Page - 1].W / 3.6 / pages[look.Page - 1].H));

        Certs.Id id;
        if (opts.TryGetValue("store", out var wanted))
        {
            var hits = Certs.FromStore().Where(c => c.Thumbprint.Equals(wanted.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) || Certs.Name(c).Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count != 1) { o.WriteLine(hits.Count == 0 ? $"no certificate called {wanted} here: see --store list" : "several certificates have this name: use the thumbprint from --store list"); return 2; }
            id = new(hits[0], []);
        }
        else
        {
            if (find([opts["cert"]]) is not [var file]) return 2;
            // an empty password is one, too
            id = Certs.FromFile(file, PdfCli.Password(false, CertVariable) ?? "");
        }
        using (id)
        {
            if (Certs.Problem(id.Cert) is { } bad) { o.WriteLine(bad); return 1; }
            return await run(new PetalAction { Id = "certsign", Label = "sign", Verb = "sign", Short = "sign", Run = j => Seals.Run(j, id, look, facts.Password) }, files);
        }
    }

    static int Verify(List<string> files, bool online, bool agreed, TextWriter o)
    {
        List<string>? hosts = null;
        if (online)
        {
            hosts = files.SelectMany(f => With(pw => Seals.Hosts(f, pw))).Distinct().ToList();
            if (hosts.Count == 0) { o.WriteLine(L.T("The certificates don't say whom to ask if they were withdrawn")); hosts = null; }
            else if (!agreed) { o.WriteLine(L.T("These servers would learn which certificates you are checking: {0}", string.Join(", ", hosts)) + ". --agree"); return 2; }
        }
        bool good = true;
        foreach (var f in files)
        {
            if (files.Count > 1) o.WriteLine($"{Path.GetFileName(f)}:");
            List<Seals.Seal> seals;
            // one that can't be opened doesn't keep the others from being checked
            try { seals = With(pw => Seals.CheckFile(f, pw, hosts)); }
            catch (Exception ex) when (files.Count > 1 && ex is IOException or UnauthorizedAccessException && ex is not PdfPasswordException) { Log.Error("pdf verify", ex); o.WriteLine("  ! " + ex.Message); good = false; continue; }
            if (seals.Count == 0) { o.WriteLine(L.T("There is no digital signature in this PDF")); good = false; }
            foreach (var s in seals)
            {
                good &= s.Verdict == Seals.Verdict.Good;
                o.WriteLine(Seals.Report(s));
            }
        }
        return good ? 0 : 1;
    }
}
