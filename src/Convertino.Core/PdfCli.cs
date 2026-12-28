using System.Globalization;
using System.Text;
using System.Text.Json;
using Convertino.Services;

namespace Convertino;

/// <summary>What the PDF windows do, for the command line: convertino pdf lock | unlock | sign | watermark | form.</summary>
static class PdfCli
{
    public const string PasswordVariable = "CONVERTINO_PDF_PASSWORD";

    public const string Usage = $"""
        usage: convertino pdf lock <files…>          a password on it (AES-256)
               convertino pdf unlock <files…>        take it off again (needs the password)
                   the password comes from {PasswordVariable} or the first line of standard input, never from an argument
               convertino pdf sign <file> --image <png|jpg> [--page <n|all|last>] [--at <x,y,width>] [--keep-background]
                   a picture of a signature or stamp; --at in percent of the page, from its top left (default 60,82,28)
               convertino pdf watermark <PDFs or images…> --text <text> | --logo <picture> [--opacity 25] [--size 50]
                   [--place center|tiled|tl|tr|bl|br] [--color #808080]
               convertino pdf form <file>            list the fields
               convertino pdf form <file> [--set <field>=<value>]… [--values <json file>] [--flatten]
                   check boxes take yes or no; --flatten turns the form into plain page content
        """;

    static readonly string[] Ids = ["lock", "unlock", "sign", "watermark", "fillform", "pages", "certsign"];

    /// <summary>For "convertino run sign …": what to type instead.</summary>
    public static string? Instead(string id) => id == "speak" ? "'speak' opens a window in the desktop app; here it's: convertino speak <files…> (see: convertino speak --help)" : id == "translate" ? "'translate' opens a window in the desktop app; here it's: convertino translate <files…> --to ru (see: convertino translate --help)" : Ids.Contains(id) ? $"'{id}' opens a window in the desktop app; here it's: convertino pdf {(id switch { "fillform" => "form", "certsign" => "sign --cert <file.p12>", _ => id })} (see: convertino pdf --help)" : null;

    public static async Task<int> Run(string[] a, TextWriter o, Func<IEnumerable<string>, List<string>?> find, Func<PetalAction, List<string>, Task<int>> run)
    {
        string verb = a.FirstOrDefault() ?? "";
        if (verb == "fillform") verb = "form";
        if (await PdfPagesCli.Run(a, o, find, run) is { } done) return done;
        if (verb is not ("lock" or "unlock" or "sign" or "watermark" or "form")) { o.WriteLine(Usage + PdfPagesCli.Usage); return verb is "--help" or "-h" or "help" ? 0 : 2; }
        var opts = new Dictionary<string, string>();
        var sets = new List<string>();
        var paths = new List<string>();
        for (int i = 1; i < a.Length; i++)
        {
            if (!a[i].StartsWith("--")) { paths.Add(a[i]); continue; }
            var name = a[i][2..];
            if (name is "password" or "pass" or "pw") { o.WriteLine($"a password in an argument can be seen by every program on the computer: put it in {PasswordVariable} or send it to standard input"); return 2; }
            if (name is "flatten" or "keep-background") { opts[name] = "1"; continue; }
            bool known = verb switch { "sign" => name is "image" or "page" or "at", "watermark" => name is "text" or "logo" or "opacity" or "size" or "place" or "color", "form" => name is "set" or "values", _ => false };
            if (!known || i + 1 >= a.Length) { o.WriteLine(known ? $"--{name} needs a value" : $"unknown option --{name}"); o.WriteLine(Usage); return 2; }
            if (name == "set") sets.Add(a[++i]); else opts[name] = a[++i];
        }
        if (find(paths) is not { } files) return 2;
        if (files.FirstOrDefault(f => Kinds.Of(f) != Kind.Pdf && !(verb == "watermark" && Kinds.Of(f) == Kind.Image)) is { } odd) { o.WriteLine($"not a PDF: {odd}"); return 2; }
        if (verb is "sign" or "form" && files.Count > 1) { o.WriteLine("one PDF at a time"); return 2; }

        double? Percent(string key, double min)
        {
            if (!opts.TryGetValue(key, out var s)) return null;
            if (!double.TryParse(s.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < min || v > 100) throw new ArgumentException($"--{key} takes a number from {min} to 100");
            return v / 100;
        }

        Func<Job, Task> work;
        switch (verb)
        {
            case "lock" or "unlock":
            {
                if (Password(twice: verb == "lock") is not { Length: > 0 } pw) { o.WriteLine($"no password: put it in {PasswordVariable} or send it to standard input"); return 2; }
                work = j => PdfLock.Run(j, pw, verb == "lock");
                break;
            }
            case "sign":
            {
                if (!opts.TryGetValue("image", out var image)) { o.WriteLine(Usage); return 2; }
                if (find([image]) is not [var pic]) return 2;
                var at = opts.GetValueOrDefault("at", "60,82,28").Split(',').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v / 100 : double.NaN).ToArray();
                if (at.Length != 3 || at.Any(v => !(v >= 0 && v <= 1)) || at[2] < .01) { o.WriteLine("--at takes three percentages: x,y,width"); return 2; }
                var where = opts.GetValueOrDefault("page", "last");
                int page = 1;
                if (where is not ("all" or "last") && (!int.TryParse(where, out page) || page < 1)) { o.WriteLine("--page takes a number, all or last"); return 2; }
                work = async j =>
                {
                    byte[] png_ = [];
                    RectD at_ = default;
                    int home_ = 1, count = 1;
                    await Task.Run(() =>
                    {
                        var png = Signatures.Prepare(pic, !opts.ContainsKey("keep-background") && Signatures.Opaque(pic));
                        var info = new ImageMagick.MagickImageInfo(png);
                        var (pages, frames) = PdfPages.Sizes(files[0]);
                        int home = where == "last" ? pages : where == "all" ? 1 : page;
                        if (home > pages) throw new ArgumentException($"this PDF has {pages} pages");
                        var (pw, ph) = frames[home - 1];
                        double h = at[2] * pw * info.Height / info.Width / ph;
                        at_ = new RectD(Math.Min(at[0], 1 - at[2]), Math.Clamp(at[1], 0, Math.Max(0, 1 - h)), at[2], h);
                        (png_, home_, count) = (png, home, pages);
                    });
                    await Signatures.Run(j, png_, home_, at_, where == "all" ? Signatures.On.All : Signatures.On.This, count);
                };
                break;
            }
            case "watermark":
            {
                var look = new WatermarkLook { Text = opts.GetValueOrDefault("text", ""), Opacity = Percent("opacity", 2) ?? .25, Size = Percent("size", 5) ?? .5, Place = opts.GetValueOrDefault("place", "center"), Color = opts.GetValueOrDefault("color", "#808080") };
                if (opts.TryGetValue("logo", out var logo)) { if (find([logo]) is not [var file]) return 2; (look.Logo, look.UseLogo) = (file, true); }
                if (!WatermarkLook.Places.Contains(look.Place)) { o.WriteLine("--place takes " + string.Join(", ", WatermarkLook.Places)); return 2; }
                if (!System.Text.RegularExpressions.Regex.IsMatch(look.Color, "^#[0-9A-Fa-f]{6}$")) { o.WriteLine("--color takes #RRGGBB"); return 2; }
                if (!look.Ready) { o.WriteLine(Usage); return 2; }
                work = j => Watermark.Run(j, look);
                break;
            }
            default:
            {
                var fields = PdfForms.Read(files[0]);
                if (fields.Count == 0) { o.WriteLine("this PDF has no form to fill in"); return 2; }
                if (sets.Count == 0 && !opts.ContainsKey("values") && !opts.ContainsKey("flatten"))
                {
                    foreach (var f in fields)
                        o.WriteLine($"{f.Name}  [{f.Kind.ToString().ToLowerInvariant()}{(f.ReadOnly ? ", read-only" : "")}]  page {f.Places[0].Page + 1}  = {(f.Password ? new string('*', f.Value.Length) : f.Value.Replace("\n", " | "))}"
                            + (f.Options.Count > 0 ? $"   ({string.Join(", ", f.Options.Take(20).Select(x => x.Value == x.Label ? x.Value : $"{x.Value}: {x.Label}"))}{(f.Options.Count > 20 ? ", …" : "")})" : ""));
                    return 0;
                }
                var want = new List<(string Name, string Value)>();
                if (opts.TryGetValue("values", out var json))
                {
                    if (find([json]) is not [var file]) return 2;
                    using var d = JsonDocument.Parse(File.ReadAllText(file));
                    if (d.RootElement.ValueKind != JsonValueKind.Object) { o.WriteLine("--values takes a JSON file like {\"field\": \"value\"}"); return 2; }
                    foreach (var p in d.RootElement.EnumerateObject())
                        want.Add((p.Name, p.Value.ValueKind == JsonValueKind.Array ? string.Join('\n', p.Value.EnumerateArray().Select(v => v.ToString())) : p.Value.ValueKind == JsonValueKind.Null ? "" : p.Value.ToString()));
                }
                foreach (var s in sets)
                {
                    int eq = s.IndexOf('=');
                    if (eq < 1) { o.WriteLine("--set takes field=value"); return 2; }
                    want.Add((s[..eq], s[(eq + 1)..]));
                }
                var values = new Dictionary<int, string>();
                foreach (var (name, value) in want)
                {
                    int i = fields.FindIndex(f => f.Name == name);
                    if (i < 0) { o.WriteLine($"no field called {name} - see: convertino pdf form <file>"); return 2; }
                    var f = fields[i];
                    var v = value;
                    if (f.Kind == PdfForms.FieldKind.Check) v = v.ToLowerInvariant() is "" or "no" or "off" or "false" or "0" ? "" : "on";
                    else if (f.Kind == PdfForms.FieldKind.Radio || f.Kind == PdfForms.FieldKind.Choice && !f.Editable)
                    {
                        var picked = new List<string>();
                        foreach (var part in v.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                            if (f.Options.FirstOrDefault(x => x.Value == part || x.Label == part) is { Value: not null } hit) picked.Add(hit.Value);
                            else { o.WriteLine($"{name} takes one of: {string.Join(", ", f.Options.Select(x => x.Value))}"); return 2; }
                        v = string.Join('\n', picked);
                    }
                    values[i] = v;
                }
                work = j => PdfForms.Run(j, values, opts.ContainsKey("flatten"));
                break;
            }
        }
        return await run(new PetalAction { Id = verb == "form" ? "fillform" : verb, Label = verb, Verb = verb, Short = verb, Run = work }, files);
    }

    /// <summary>From the variable, a pipe, or typed without showing it.</summary>
    internal static string? Password(bool twice, string variable = PasswordVariable)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } env) return env;
        if (Console.IsInputRedirected)
        {
            using var r = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            return r.ReadLine();
        }
        string? Ask(string label)
        {
            Console.Error.Write(label);
            var sb = new StringBuilder();
            while (Console.ReadKey(true) is var k && k.Key != ConsoleKey.Enter)
                if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; } else if (k.KeyChar >= ' ') sb.Append(k.KeyChar);
            Console.Error.WriteLine();
            return sb.ToString();
        }
        try
        {
            var one = Ask("Password: ");
            if (twice && one is { Length: > 0 } && Ask("Once more: ") != one) throw new ArgumentException(L.En("The two passwords are different"));
            return one;
        }
        catch (InvalidOperationException) { return null; } // no console to ask on
    }
}
