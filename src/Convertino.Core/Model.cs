namespace Convertino;

public readonly record struct ScreenPoint(int X, int Y);

public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public enum Kind { Image, Pdf, Word, Excel, Slides, Text, Markdown, Video, Audio, Archive, Folder, Subtitles, Part, Checksum, Data, Web, Book, Comic, Mail, Font, Drawing, Model, Map, Contact, Notebook, Code, Other }

/// <summary>One petal of the flower: a conversion ("PNG") or a tool ("Crop").</summary>
public sealed class PetalAction
{
    public required string Id { get; init; }
    public required string Label { get; init { field = value; if (EnglishLabel.Length == 0) EnglishLabel = L.English(value); } }
    /// <summary>Small caption under a format label, e.g. "lossless".</summary>
    public string Hint { get; init; } = "";
    /// <summary>Icon key for tools ("crop", "compress" …); null for format petals. Each UI maps keys to glyphs.</summary>
    public string? Icon { get; init; }
    /// <summary>Full sentence, e.g. "Convert to PNG" — used for progress cards and drag captions.</summary>
    public required string Verb { get; init { field = value; if (EnglishVerb.Length == 0) EnglishVerb = L.English(value); } }
    /// <summary>Very short hub caption while hovering, e.g. "→ PNG".</summary>
    public string Short { get; init { field = value; if (EnglishShort.Length == 0) EnglishShort = L.English(value); } } = "";
    /// <summary>Opens its own window instead of running as a background job.</summary>
    public bool Interactive { get; init; }
    /// <summary>Finishes instantly (clipboard etc.) — no progress card.</summary>
    public bool Quick { get; init; }
    /// <summary>Where its results go instead of the "Save results" setting (a recipe's own choice; see <see cref="Output"/>).</summary>
    public string? Out { get; init; }
    public required Func<Job, Task> Run { get; init; }
    /// <summary>Treats every file on its own, so a big drop may be split into one job per file. Set by the catalogue from the list in <see cref="JobQueue"/>; anything else is never split.</summary>
    public bool PerFile { get; internal set; }

    // the English of Label / Verb / Short, caught as they're set (straight after L.T made them): Recent and stats.json save
    // these, so they don't split per UI language, even where two English texts share one translation.
    // Code that copies a petal into a new one passes them along (EnglishVerb = other.EnglishVerb …); set ones are kept.
    public string EnglishLabel { get; init; } = "";
    public string EnglishVerb { get; init; } = "";
    public string EnglishShort { get; init; } = "";
}

public sealed class Job
{
    public required IReadOnlyList<string> Inputs { get; init; }
    public required PetalAction Action { get; init; }
    public ScreenPoint Where { get; init; }
    public CancellationToken Token { get; init; }
    public Action<double>? OnProgress { get; init; }
    /// <summary>Where results end up ("Save results", see <see cref="Output"/>), for drops and the CLI; null leaves them beside the originals.</summary>
    public string? Place { get; init; }
    public List<string> Outputs { get; } = [];
    /// <summary>One-line result for the card, e.g. "1.2 MB → 340 KB (−72%)".</summary>
    public string? Summary { get; set; }
    /// <summary>Set when the job produced something other than files (clipboard text …).</summary>
    public string? Title { get; set; }
    /// <summary>Nothing to report (e.g. an editor was closed without saving).</summary>
    public bool Silent { get; set; }
    /// <summary>The job ran but its answer is "no" (a checksum that doesn't match): an error card, and exit code 1 on the command line.</summary>
    public bool Failed { get; set; }
    /// <summary>Overrides the "space saved" tally when the outputs aren't smaller copies of the inputs (e.g. a report).</summary>
    public long? Saved { get; set; }

    /// <summary>Ask the person something and wait: (title, text, yes, no, tip) → the answer. Null where nobody can answer (command line, watch folders, previews).</summary>
    public Func<string, string, string, string, string?, Task<bool>>? Ask { get; init; }

    /// <summary>An editor's window is up: the progress card its model download may have shown goes away.</summary>
    public Action? HideCard { get; init; }

    public void Report(double p) => OnProgress?.Invoke(p);

    /// <summary>Progress for item i of n, with fraction f inside that item.</summary>
    public void Report(int i, int n, double f = 0) => OnProgress?.Invoke((i + Math.Clamp(f, 0, 1)) / Math.Max(1, n));
}

public static class Kinds
{
    static readonly Dictionary<string, Kind> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = Kind.Image, [".jpg"] = Kind.Image, [".jpeg"] = Kind.Image, [".jfif"] = Kind.Image, [".webp"] = Kind.Image,
        [".heic"] = Kind.Image, [".heif"] = Kind.Image, [".avif"] = Kind.Image, [".bmp"] = Kind.Image, [".tif"] = Kind.Image,
        [".tiff"] = Kind.Image, [".gif"] = Kind.Image, [".ico"] = Kind.Image, [".tga"] = Kind.Image, [".psd"] = Kind.Image,
        [".svg"] = Kind.Image, [".jxl"] = Kind.Image, [".qoi"] = Kind.Image, [".dng"] = Kind.Image, [".cr2"] = Kind.Image, [".nef"] = Kind.Image, [".arw"] = Kind.Image,
        // more pictures ImageMagick reads: camera RAW, HDR, game and scientific formats
        [".cr3"] = Kind.Image, [".raf"] = Kind.Image, [".orf"] = Kind.Image, [".rw2"] = Kind.Image, [".pef"] = Kind.Image, [".srw"] = Kind.Image, [".crw"] = Kind.Image, [".mrw"] = Kind.Image, [".jp2"] = Kind.Image, [".j2k"] = Kind.Image, [".jpx"] = Kind.Image, [".exr"] = Kind.Image, [".hdr"] = Kind.Image, [".dds"] = Kind.Image, [".pcx"] = Kind.Image, [".ppm"] = Kind.Image, [".pgm"] = Kind.Image, [".pbm"] = Kind.Image, [".pnm"] = Kind.Image, [".icns"] = Kind.Image, [".cur"] = Kind.Image, [".dcm"] = Kind.Image, [".sgi"] = Kind.Image, [".xcf"] = Kind.Image, [".psb"] = Kind.Image, [".fits"] = Kind.Image, [".mng"] = Kind.Image, [".wbmp"] = Kind.Image, [".pict"] = Kind.Image,
        [".pdf"] = Kind.Pdf,
        [".dotx"] = Kind.Word, [".dotm"] = Kind.Word, [".ott"] = Kind.Word, [".fodt"] = Kind.Word, [".xltx"] = Kind.Excel, [".tsv"] = Kind.Excel, [".ots"] = Kind.Excel, [".fods"] = Kind.Excel,
        [".pptm"] = Kind.Slides, [".potx"] = Kind.Slides, [".otp"] = Kind.Slides,
        [".html"] = Kind.Web, [".htm"] = Kind.Web, [".xhtml"] = Kind.Web, [".mht"] = Kind.Web, [".mhtml"] = Kind.Web,
        [".epub"] = Kind.Book, [".fb2"] = Kind.Book, [".mobi"] = Kind.Book, [".azw"] = Kind.Book, [".azw3"] = Kind.Book, [".prc"] = Kind.Book, [".cbz"] = Kind.Comic, [".cbr"] = Kind.Comic, [".cb7"] = Kind.Comic, [".cbt"] = Kind.Comic,
        [".eml"] = Kind.Mail, [".msg"] = Kind.Mail, [".mbox"] = Kind.Mail, [".ttf"] = Kind.Font, [".otf"] = Kind.Font, [".woff"] = Kind.Font, [".woff2"] = Kind.Font, [".ttc"] = Kind.Font,
        [".dwg"] = Kind.Drawing, [".dxf"] = Kind.Drawing, [".svgz"] = Kind.Drawing, [".stl"] = Kind.Model, [".obj"] = Kind.Model, [".ply"] = Kind.Model, [".off"] = Kind.Model, [".3mf"] = Kind.Model, [".glb"] = Kind.Model, [".gltf"] = Kind.Model,
        [".gpx"] = Kind.Map, [".kml"] = Kind.Map, [".kmz"] = Kind.Map, [".geojson"] = Kind.Map, [".vcf"] = Kind.Contact, [".vcard"] = Kind.Contact, [".ics"] = Kind.Contact, [".ical"] = Kind.Contact, [".ipynb"] = Kind.Notebook,
        [".ini"] = Kind.Data, [".env"] = Kind.Data, [".properties"] = Kind.Data, [".plist"] = Kind.Data,
        [".vob"] = Kind.Video, [".ogv"] = Kind.Video, [".m2ts"] = Kind.Video, [".asf"] = Kind.Video, [".f4v"] = Kind.Video, [".mxf"] = Kind.Video, [".rm"] = Kind.Video, [".rmvb"] = Kind.Video, [".divx"] = Kind.Video, [".dv"] = Kind.Video,
        [".mka"] = Kind.Audio, [".ac3"] = Kind.Audio, [".dts"] = Kind.Audio, [".caf"] = Kind.Audio, [".ape"] = Kind.Audio, [".wv"] = Kind.Audio, [".au"] = Kind.Audio, [".mp2"] = Kind.Audio, [".tta"] = Kind.Audio, [".spx"] = Kind.Audio, [".m4b"] = Kind.Audio, [".aif"] = Kind.Audio,
        // packages that are ZIP inside
        [".jar"] = Kind.Archive, [".apk"] = Kind.Archive, [".war"] = Kind.Archive, [".ear"] = Kind.Archive, [".xpi"] = Kind.Archive, [".vsix"] = Kind.Archive, [".whl"] = Kind.Archive, [".nupkg"] = Kind.Archive,
        [".py"] = Kind.Code, [".js"] = Kind.Code, [".jsx"] = Kind.Code, [".tsx"] = Kind.Code, [".cs"] = Kind.Code, [".java"] = Kind.Code, [".c"] = Kind.Code, [".h"] = Kind.Code, [".cpp"] = Kind.Code, [".hpp"] = Kind.Code, [".go"] = Kind.Code, [".rs"] = Kind.Code, [".rb"] = Kind.Code, [".php"] = Kind.Code, [".swift"] = Kind.Code, [".kt"] = Kind.Code, [".lua"] = Kind.Code, [".r"] = Kind.Code, [".sql"] = Kind.Code, [".sh"] = Kind.Code, [".bash"] = Kind.Code, [".ps1"] = Kind.Code, [".bat"] = Kind.Code, [".cmd"] = Kind.Code, [".pl"] = Kind.Code, [".scala"] = Kind.Code, [".dart"] = Kind.Code, [".vue"] = Kind.Code, [".cfg"] = Kind.Code, [".conf"] = Kind.Code, [".diff"] = Kind.Code, [".patch"] = Kind.Code, [".tex"] = Kind.Code, [".asm"] = Kind.Code, [".vb"] = Kind.Code, [".gradle"] = Kind.Code, [".cmake"] = Kind.Code,
        [".docx"] = Kind.Word, [".doc"] = Kind.Word, [".rtf"] = Kind.Word, [".odt"] = Kind.Word, [".docm"] = Kind.Word,
        [".xlsx"] = Kind.Excel, [".xls"] = Kind.Excel, [".xlsm"] = Kind.Excel, [".ods"] = Kind.Excel, [".csv"] = Kind.Excel,
        [".pptx"] = Kind.Slides, [".ppt"] = Kind.Slides, [".odp"] = Kind.Slides, [".pps"] = Kind.Slides, [".ppsx"] = Kind.Slides,
        [".txt"] = Kind.Text, [".log"] = Kind.Text,
        [".md"] = Kind.Markdown, [".markdown"] = Kind.Markdown,
        [".json"] = Kind.Data, [".jsonl"] = Kind.Data, [".ndjson"] = Kind.Data, [".yaml"] = Kind.Data, [".yml"] = Kind.Data, [".toml"] = Kind.Data, [".xml"] = Kind.Data, [".css"] = Kind.Data,
        [".mp4"] = Kind.Video, [".mov"] = Kind.Video, [".mkv"] = Kind.Video, [".webm"] = Kind.Video, [".avi"] = Kind.Video,
        [".m4v"] = Kind.Video, [".wmv"] = Kind.Video, [".flv"] = Kind.Video, [".mpg"] = Kind.Video, [".mpeg"] = Kind.Video,
        [".ts"] = Kind.Video, [".3gp"] = Kind.Video, [".mts"] = Kind.Video,
        [".mp3"] = Kind.Audio, [".wav"] = Kind.Audio, [".flac"] = Kind.Audio, [".ogg"] = Kind.Audio, [".m4a"] = Kind.Audio,
        [".aac"] = Kind.Audio, [".opus"] = Kind.Audio, [".wma"] = Kind.Audio, [".aiff"] = Kind.Audio, [".amr"] = Kind.Audio,
        [".oga"] = Kind.Audio,
        [".zip"] = Kind.Archive, [".7z"] = Kind.Archive, [".rar"] = Kind.Archive, [".tar"] = Kind.Archive, [".tgz"] = Kind.Archive,
        [".gz"] = Kind.Archive, [".bz2"] = Kind.Archive, [".tbz2"] = Kind.Archive, [".tbz"] = Kind.Archive, [".xz"] = Kind.Archive,
        [".txz"] = Kind.Archive,
        [".001"] = Kind.Part,
        [".sha256"] = Kind.Checksum, [".sha1"] = Kind.Checksum, [".md5"] = Kind.Checksum, [".sha512"] = Kind.Checksum,
        [".sha256sum"] = Kind.Checksum, [".sha1sum"] = Kind.Checksum, [".md5sum"] = Kind.Checksum, [".sha512sum"] = Kind.Checksum,
        [".srt"] = Kind.Subtitles, [".vtt"] = Kind.Subtitles, [".ass"] = Kind.Subtitles, [".ssa"] = Kind.Subtitles, [".lrc"] = Kind.Subtitles,
    };

    /// <summary>Every known extension, with its dot.</summary>
    public static IReadOnlyCollection<string> Extensions => Map.Keys;

    public static Kind Of(string path)
    {
        if (Directory.Exists(path)) return Kind.Folder;
        if (Services.FileTools.IsChecksumList(path)) return Kind.Checksum;
        return Map.TryGetValue(Path.GetExtension(path), out var k) ? k : Kind.Other;
    }

    public static string Ext(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    public static string Badge(string path)
    {
        if (Directory.Exists(path)) return "DIR";
        var e = Ext(path).ToUpperInvariant();
        return e.Length > 4 ? e[..4] : e;
    }
}
