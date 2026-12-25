using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// "Do it" without a model: common requests in English, Russian, Azerbaijani and Turkish. Every word has to be accounted
/// for. One that isn't goes into <see cref="Heard.Unknown"/>, and then nothing of the request is run on a guess.
/// </summary>
static class DoWords
{
    /// <summary>What was understood: steps by the ids they may go by (the first one the files offer), and editors for what is done by hand.</summary>
    internal sealed record Want(int Order, string[] Ids);
    internal sealed record Heard(List<Want> Wants, List<string> ByHand, List<string> Unknown);

    // ---------- letters ----------

    /// <summary>
    /// Lower case, and letters people leave out brought together: "şəkli" typed as "sekli", Turkish İ and ı (which plain
    /// lower-casing gets wrong), ё. Nothing here may change how many words there are.
    /// </summary>
    internal static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormC))
        {
            char c = char.ToLowerInvariant(ch is 'İ' or 'I' or 'ı' ? 'i' : ch);
            sb.Append(c switch { 'ə' or 'ä' => 'e', 'ş' => 's', 'ç' => 'c', 'ğ' => 'g', 'ö' or 'ô' => 'o', 'ü' or 'û' => 'u', 'â' => 'a', 'î' => 'i', 'ё' => 'е', '’' or '‘' or '`' or 'ʼ' => '\'', '\u00A0' => ' ', _ => c });
        }
        return sb.ToString();
    }

    static Regex X(string s) => new(s, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // endings hung on names and numbers: "PDF-ə", "MB'tan", "JPG's"
    static readonly Regex Hung = X(@"(?<=[\p{L}\d])['-](s|[eaiuy]|y[eaiu]|n[iu]n?|[iu]n|[dt][ea]n?|l[iu]k|k[ea]|q[ea]|л|е|у|а|ом|ы)(?![\p{L}\d])");

    // expressions of several words, made into one before anything is split
    static readonly (Regex From, string To)[] Phrases =
    [
        (X(@"\bblack\s*(and|&|n|-)?\s*white\b|\bb\s*&\s*w\b|\bчерн\w*\s*[-/ ]?\s*бел\w*|(?<!\w)ч\s*/?\s*б(?!\w)|\bag\s*[- ]?\s*qara\w*|\bsiyah\s*[- ]?\s*beyaz\w*"), " =gray "),
        (X(@"\b(full\s*hd|fullhd|1080\s*p?|1920\s*[xх×]\s*1080|фулл?\s*[- ]?\s*(hd|шд|эйчди))\b"), " =hd "),
        (X(@"\b720\s*p?\b"), " =720 "),
        (X(@"\b(no|not)\s+(more|larger|bigger|heavier|over)\s+than\b|\bne\s+bolee\b|\bне\s+(больше|более|тяжелее|превыша\w*)( чем)?\b|\b(cox|artiq|boyuk|fazla|buyuk)\s+(olmasin|deyil)\b|\b(asmasin|gecmesin|kecmesin)\b"), " =limit "),
        (X(@"\b(get|getting)\s+rid\s+of\b|\btake\s+out\b"), " remove "),
        (X(@"\b(arxa|arka)\s*[- ]?\s*(fon|plan)\w*|\bзадн\w+\s+(фон|план)\w*|\bback\s+ground\b"), " =bg "),
        (X(@"\b(transparent|прозрачн\w+|seffaf\w*)\s+(=bg|background|фон\w*|fon\w*|arka)\b|\bseffaf\s+=bg"), " remove =bg "),
        (X(@"\b(page|sehife|sayfa)\s*(number|nomre|numara)\w*|\bномер\w*\s+страниц\w*|\bнумерац\w+(\s+страниц\w*)?|\bпронумер\w+(\s+страниц\w*)?"), " =numbers "),
        (X(@"\b(hidden|personal|camera|exif|location|gps|konum|mekan|yer)\s+(data|info\w*|bilgi\w*|melumat\w*|veri\w*|tag\w*)\b|\bmeta\s*[- ]?\s*(data|veri|melumat|данн)\w*|\b(данн\w+|информац\w+)\s+(о\s+)?(камер\w+|съемк\w+|мест\w+|gps|геолокац\w+)|\bмест\w*\s+съемк\w*|\bwhere\s+(it|they)\s+(was|were)\s+(taken|shot)\b|\bcekildiyi\s+yer\w*"), " =meta "),
        (X(@"\b(blur|размо\w+|размы\w+|замаж\w+|замыл\w+)\s+(out\s+|the\s+|all\s+|every\s+|все\s+)*(faces?|лиц\w*)\b|\b(uzleri|uzlerini|yuzleri|yuzlerini)\s+(bulaniq|bulanik|flu)\w*"), " =faces "),
        (X(@"\b(as\s+small\s+as\s+possible|как\s+можно\s+(меньше|легче))\b"), " smaller "),
        (X(@"\b(in\s+half|half\s+(the\s+)?size|half\s+as\s+(big|large)|twice\s+(smaller|as\s+small)|(в|на)\s+(два|2)\s+раза\s+меньше|вдвое\s+меньше|(вдвое|наполовину|в\s+половину)|(iki|2)\s+defe\s+kicik\w*|yariya\s+qeder|yari\s+yariya|yarisi\s+kadar|yariya)\b"), " =half "),
        (X(@"\b(twice\s+(as\s+(big|large)|bigger|larger)|(2|two)\s*[xх×]\s*(bigger|larger)?|в\s+(два|2)\s+раза\s+(больше|крупнее)|вдвое\s+больше|(iki|2)\s+(defe|kat|qat)\s+boyuk\w*|(2|iki)\s+kat\s+buyuk\w*)\b"), " =up2 "),
        (X(@"\b(4|four)\s*[xх×]\b|\b(four\s+times|в\s+(4|четыре)\s+раза|(4|dord|dort)\s+(defe|qat|kat))\s*(as\s+big|bigger|larger|больше|boyuk\w*|buyuk\w*)"), " =up4 "),
        (X(@"\bturn(ed)?\s+(?=(it |them |the \w+ )?(by |to )?(90|right|clockwise))"), " rotate "),
        (X(@"\b(on|to|by|into|in|as|at|from|на|в|во|из|до|с|со)\s+(the\s+)?(right|clockwise|направо|вправо)\b|\bпо\s+часовой(\s+стрелке)?\b|\bsaga\b|\bsaat\s+(eqrebi|yonunde)\w*|\bclockwise\b|\bвправо\b|\bнаправо\b"), " =right "),
        (X(@"\b(90|девяносто|doxsan|doksan)\s*(°|градус\w*|degrees?|deg|derece\w*)?"), " =90 "),
        (X(@"\bpassport\s+photo\w*|\bid\s+photo\w*|\bфото\s+на\s+паспорт\b"), " =idphoto "),
        (X(@"\bwater\s*mark\w*|\bводян\w+\s+знак\w*|\bватермар\w+|\bsu\s+nisan\w*|\bfiligran\w*"), " =watermark "),
        (X(@"\b(zehmet\s+olmasa|xahis\s+(edirem|olunur)|rica\s+ederim)\b"), " "),
        (X(@"\bsave\s+(it\s+|them\s+)?as\b"), " convert "),
        (X(@"\b(let|make)\s+sure\b|\bso\s+(that\s+)?(it|they)\b"), " "),
        (X(@"\be\s*-?\s*books?\b|\bэлектронн\w+\s+книг\w*"), " epub "),
        (X(@"\bweb\s+pages?\b|\bвеб\s*[- ]?\s*страниц\w*"), " html "),
        (X(@"\b(one|single|один|одн\w+|bir|tek|vahid)\s+(?<what>(pdf|пдф|file|document|файл|документ|fayl|dosya)\w*)"), " =one ${what} "),
    ];

    // ---------- words ----------

    enum W { Skip, Limit, Remove, Extract, Convert, Put, Size, Small, Big, Bg, Meta, Sound, Noise, Subs, Speech, Text, Find, Rotate, Right, Ninety, Merge, One, Split, Numbers, Faces, Gray, Hd, P720, Half, Up2, Up4, Square, Loud, Silence, Zip, Unzip, Translate, Tongue, Format, Megabytes, Pic, Hand, Page }

    static readonly (W Word, Regex Is)[] Words = [.. new (W, string)[]
    {
        (W.Gray, "=gray|gr[ae]y(scale)?|monochrome|обесцвет.*|сер(ым|ой|ую|ое|ые|ыми)|gri|griye"),
        (W.Hd, "=hd"), (W.P720, "=720"), (W.Limit, "=limit|under|below|within|max(imum)?|limit|fits?|максимум|предел.*|влез.*|влаз.*|помест.*|уложи.*|весил.*|sigsin|sigdir.*|sigis.*|maksimum|asagi.*|alti(na|nda)?|qeder|kadar|dek|az|yer"),
        (W.Bg, "=bg|backgrounds?|backdrop|фон(а|у|ом)?|fon(u|un|unu|lari|larini)?"), (W.Meta, "=meta|gps|metadata|exif|iptc|geotags?|geolocation|locations?|coordinates|метаданн.*|гео(данн.*|мет.*|локац.*|тег.*)|локаци.*|координат.*|местоположен.*|koordinat.*|konum.*|metamelumat.*|metaveri.*|mekan.*"),
        (W.Numbers, "=numbers"), (W.Faces, "=faces"), (W.Half, "=half"), (W.Up2, "=up2"), (W.Up4, "=up4"), (W.Right, "=right|right"), (W.Ninety, "=90"), (W.One, "=one"),
        (W.Hand, "=idphoto|=watermark"),
        (W.Remove, "remove|removing|delete|strip|erase|clear|wipe|hide|without|убер.*|убра.*|удал.*|сотр.*|стер.*|вырез.*|очист.*|скр(ой|ыть|ыв).*|без|избав.*|sil|silin|silmek|silib|cixar|cixart|cixarin|cixarmaq|gotur|goturun|goturmek|temizle|temizlemek|temizleyin|yigisdir|kaldir|kaldirin|kaldirmak|cikar|cikarin|gizlet|gizle|olmadan|yok"),
        (W.Extract, "extract|pull|get|save|вытащ.*|вытян.*|извле.*|достан.*|достать|сохран.*|saxla|kaydet|al"),
        (W.Convert, "convert(ed)?|turn(ed)?|make|export|change|transform|put|do|конверт.*|преврат.*|сдела.*|преобраз.*|перегон.*|экспорт.*|cevir|cevirin|cevirmek|cevrilsin|et|edin|ele|eyle|eleyin|etmek|yarat|donustur|donusturun|donusturmek|yap|yapin|yapmak|olsun|hazirla"),
        (W.Translate, "translate|переве(ди|сти|дите)|tercume"),
        (W.Put, "add|insert|добав.*|постав.*|налож.*|elave|qoy|qoyun|ekle|ekleyin|koy|koyun"),
        (W.Small, "small(er|est)?|compress(ed)?|shrink|reduce|lighter|lighten|squeeze|less|сжа(ть|той|тый|тое)|сожм.*|уменьш.*|поменьше|меньше|менее|полегче|легче|облегч.*|ужать|ужм.*|kicilt|kiciltmek|kiciltin|kicik|kicikdir|balaca|balacalasdir|sixisdir|sixisdirmaq|sixisdirin|sixlasdir|azalt|azaltmaq|yungul|yunguller.*|yungulles.*|kucult|kucultun|kucultmek|kucuk|sikistir|sikistirin|sikistirmak|azaltin|hafif|hafiflet|dusur|dusurun|indir"),
        (W.Big, "big(ger)?|enlarge|upscale|sharp(er)?|увелич.*|побольше|четче|резче|крупнее|boyutmek|böyüt|boyuk|boyudun|buyut|buyutun|buyuk|keskinlesdir|netlestir"),
        (W.Size, "size|weight|weigh|weighs|размер.*|вес(а|у|ом|ить)?|объем.*|olcu.*|hecm.*|ceki.*|boyut.*"),
        (W.Sound, "sound|audio|soundtrack|mute|silent|звук.*|аудио.*|ses|sesi|sesini|sessiz|audionu"), (W.Noise, "noise|hiss|шум.*|kuy|kuyu|kuyunu|gurultu.*|sesküy"),
        (W.Subs, "subtitles?|captions?|субтитр.*|сабы|subtitr.*|altyazi.*"), (W.Speech, "transcri(be|pt|ption)|расшифр.*|транскри.*|transkrip.*"),
        (W.Text, "text|текст.*|metn?i?|metnini|metne|yazi|yaziya|yazisini|metin"), (W.Find, "searchable|ocr|recogni[sz]e|распозна.*|tani|oxunan|taninsin|aranabilir"),
        (W.Rotate, "rotate|поверн.*|разверн.*|повороч.*|dondur|dondurun|firlat"),
        (W.Merge, "merge|join|combine|glue|объедин.*|склей.*|склеить|соедин.*|слей|слить|birlesdir|birlesdirin|birlesdirmek|birlestir|birlestirin|birlestirmek"),
        (W.Split, "split|раздел.*|разбей|разбить|разбейте|bol|bolun|ayir|ayirin"), (W.Page, "pages?|страниц.*|постранично|sehife.*|sayfa.*"),
        (W.Square, "square|квадрат.*|kvadrat.*|kare"), (W.Loud, "louder|loudness|volume|normali[sz]e|громк.*|громче|нормализ.*"), (W.Silence, "silence|тишин.*|пауз.*|sessizlik.*|sukut.*"),
        (W.Zip, "zip|archive|зип.*|архив(е|а|ом)?|заархив.*|запак.*|arxiv|arxive|arxivle|arsiv|arsive|arsivle"), (W.Unzip, "unzip|unpack|распак.*|разархив.*"),
        (W.Hand, "crop|обреж.*|обреза.*|кадрир.*|kirp|kirpin|sign|signature|подпиши.*|подпис.*|imzala|imza|password|парол.*|запарол.*|parol.*|sifre.*|rename|переимен.*|adjust|brighter|ярче|светлее|annotate"),
        (W.Pic, "pictures?|images?|photos?|фот.*|картин.*|изображен.*|снимк.*|снимок|sekil.*|foto.*|resim.*|resm.*|goruntu.*|sekl.*"),
        (W.Skip, "the|a|an|it|its|them|this|these|those|that|please|pls|files?|videos?|clips?|movies?|documents?|docs?|my|all|me|us|you|can|could|i|want|need|would|like|just|also|be|is|are|of|with|out|on|by|for|every|each|everything|everywhere|dan?|to|into|as|from|in|format|formats?|than|up|at|most|now|here|there|will|should|"
            + "пожалуйста|плиз|мне|нам|надо|нужно|нужен|нужны|хочу|можешь|можно|чтобы|чтоб|файл.*|видео|видос.*|ролик.*|документ.*|их|его|ее|это|эт[а-я]+|все|всех|всё|весь|из|с|со|на|для|был.?|по|от|и|а|еще|же|ка|в|во|до|формат.*|потом|затем|пусть|них|нее|него|нем|тоже|чем|дан(ные|ных)|"
            + "xahis|lutfen|fayl.*|dosya.*|video.*|sened.*|belge.*|bu|bunu|bunlari|bunlarin|bunun|onu|onlari|onlarin|hamisi.*|hepsi.*|butun|tum|men|mene|bana|isteyirem|istiyorum|lazimdir|lazim|ucun|icin|da|de|ile|bir|her|kimi|olarak|format.*|ve|sonra|hem|ici|icindeki|icinden|icerisinden|olan|dan|den|biraz|daha|bir.?az|немного|чуть|slightly|bit|little|data|info|information|melumat(i|ini|larini|lari)?|bilgi(si|sini|leri|lerini)?|информаци.*|qoyub|edib|eleyib"),
    }.Select(x => (x.Item1, X($"^({x.Item2})$")))];

    static readonly (string Ext, Regex Is)[] Formats = [.. new[]
    {
        ("pdf", "pdf|пдф"), ("jpg", "jpe?g|жпе?г|джипе?г|джейпег"), ("png", "png|пнг"), ("webp", "webp|вебп|вэбп"), ("avif", "avif|авиф"), ("gif", "gif|гиф(ку|ка)?"), ("tiff", "tiff?|тифф?"), ("bmp", "bmp|бмп"), ("ico", "ico"), ("svg", "svg"), ("heic", "heic"), ("jxl", "jxl"),
        ("docx", "docx?|word|ворд"), ("xlsx", "xlsx?|excel|[эе]ксель?"), ("html", "html?"), ("epub", "epub|епаб"), ("txt", "txt|тхт"), ("md", "md|markdown|маркдаун"), ("csv", "csv"), ("json", "json"), ("yaml", "ya?ml"), ("xml", "xml"), ("odt", "odt"), ("rtf", "rtf"),
        ("mp3", "mp3|мп3"), ("mp4", "mp4|мп4"), ("wav", "wav"), ("flac", "flac"), ("ogg", "ogg"), ("opus", "opus"), ("m4a", "m4a"), ("mkv", "mkv"), ("mov", "mov"), ("webm", "webm|вебм"), ("avi", "avi|ави"), ("srt", "srt"), ("vtt", "vtt"), ("7z", "7z"),
    }.Select(x => (x.Item1, X($"^({x.Item2})(s|e|a|i|u|y[eaiu]|[dt][ea]n?|[iu]n|л|у|е|а|ы|ом|ов|и|я|ю|ку)?$")))];

    static readonly (string Code, Regex Is)[] Tongues = [.. new[]
    {
        ("en", "english|английск.*|англ|ingilis.*|ingiliz.*"), ("ru", "russian|русск.*|rus|rusca.*|rusc.*"), ("az", "azerbaijani|azeri(ce)?|азербайджан.*|azerbaycan.*"), ("tr", "turkish|турецк.*|turk(ce.*|c.*)?"),
        ("de", "german|немецк.*|alman.*"), ("fr", "french|французск.*|fransiz.*"), ("es", "spanish|испанск.*|ispan.*"), ("it", "italian|итальянск.*|italyan.*"), ("uk", "ukrainian|украинск.*|ukrayn.*"), ("ar", "arabic|арабск.*|ereb.*|arap.*"),
        ("ka", "georgian|грузинск.*|gurcu.*"), ("pl", "polish|польск.*|polyak.*|lehce.*"), ("pt", "portuguese|португальск.*|portuqal.*|portekiz.*"), ("fa", "persian|farsi|персидск.*|fars.*"), ("zh", "chinese|китайск.*|cin(ce.*|li.*)"), ("ja", "japanese|японск.*|yapon.*|japon.*"),
    }.Select(x => (x.Item1, X($"^({x.Item2})$")))];
    static readonly Regex TongueWord = X("^(language|язык.*|dil(e|i|ine|ini)?)$");

    static readonly Regex Amount = X(@"(?<![\d.,])(\d{1,5}(?:[.,]\d{1,3})?)\s*(m(ega)?b(ayte?|yte)?s?|mega|meqabayt|мб|мегабайт\w*|мег\w?|мегов|k(ilo)?b(ayte?|yte)?s?|кб|килобайт\w*|gb|гб)(?=$|[^\p{L}\d]|[ea]\b|y[ea]\b|[dt][ea]n?\b|l[iu]k\b)([ea]\b|y[ea]\b|[dt][ea]n?\b|l[iu]k\b)?");
    static readonly Regex Clauses = X(@"[,;.!?\n+&]+|\s-\s|\b(?:and|then|plus|и|потом|затем|а|ve|sonra|hem|hemcinin|ayrica|also|также)\b");

    sealed record Token(string Text, string Raw, W? Word, string? Value);

    static string Number(double mb) => mb.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>What this request asks of files of one kind.</summary>
    public static Heard Hear(string request, Kind kind, IReadOnlyCollection<string> exts)
    {
        var wants = new List<Want>();
        var hand = new List<string>();
        var unknown = new List<string>();
        // "böyüt" (enlarge) and "boyut" (size) are told apart by the letters folding takes away
        var s = Fold(Regex.Replace(request, @"[bB][öÖ]y[üÜ](t|d)\w*", " enlarge "));
        double? limit = null;
        s = Amount.Replace(s, m =>
        {
            if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return m.Value;
            var unit = m.Groups[2].Value;
            v *= unit[0] is 'k' or 'к' ? .001 : unit[0] is 'g' or 'г' ? 1000 : 1;
            return $" =mb{Number(v)} ";
        });
        s = Hung.Replace(s, "");
        foreach (var (from, to) in Phrases) s = from.Replace(s, to);
        // "2.5" is no end of a sentence; the numbers left by now belong to a size anyway
        s = Regex.Replace(s, @"(=mb\d+)\.(\d+)", "$1_$2");

        bool removing = false, asked = false;
        foreach (var clause in Clauses.Split(s))
        {
            var tokens = Regex.Matches(clause, @"=?[\p{L}\p{M}\d_]+").Select(m => Read(m.Value)).ToList();
            if (tokens.Count == 0) continue;
            asked = true;
            Clause(tokens);
        }
        if (!asked) unknown.Add(request.Trim());
        // a size to fit into is smaller already, and comes after everything that changes the size
        if (limit is { } mb)
        {
            wants.RemoveAll(w => w.Ids[0] == "compress");
            wants.Add(new(60, ["fit-" + Number(mb)]));
        }
        return new([.. wants.GroupBy(w => w.Ids[0]).Select(g => g.First()).OrderBy(w => w.Order)], [.. hand.Distinct()], [.. unknown.Distinct()]);

        void Clause(List<Token> all)
        {
            bool Has(W w) => all.Any(t => t.Word == w);
            var used = new HashSet<Token>(all.Where(t => t.Word is W.Skip));
            void Use(params W[] words) { foreach (var t in all) if (t.Word is { } w && words.Contains(w)) used.Add(t); }
            void Add(int order, params string[] ids) => wants.Add(new(order, ids));

            // "remove the GPS and the background": the verb holds for the next part when that has none of its own
            bool verb = all.Any(t => t.Word is W.Remove or W.Extract or W.Convert or W.Put or W.Translate or W.Small or W.Big or W.Rotate or W.Merge or W.Split or W.Find or W.Speech);
            bool remove = Has(W.Remove) || !verb && removing && all.All(t => t.Word is null or W.Skip or W.Bg or W.Meta or W.Sound or W.Noise or W.Silence or W.Pic);
            removing = remove;
            int objects = 0;

            foreach (var t in all.Where(t => t.Word == W.Megabytes))
            {
                var v = double.Parse(t.Value!, CultureInfo.InvariantCulture);
                if (limit != null || Has(W.Big) || remove || v is < FitSize.MinMb or > FitSize.MaxMb) continue; // "over 5 MB", two sizes: not for guessing
                limit = v;
                used.Add(t);
                Use(W.Limit, W.Small, W.Size, W.Convert);
            }
            if (remove)
            {
                if (Has(W.Bg)) { Add(10, "cutout"); Use(W.Bg); objects++; }
                if (Has(W.Meta)) { Add(15, "meta", "clean"); Use(W.Meta); objects++; }
                if (Has(W.Noise)) { Add(26, "denoise", "cleanvoice"); Use(W.Noise, W.Sound); objects++; }
                else if (Has(W.Sound)) { Add(25, "mute"); Use(W.Sound); objects++; }
                if (Has(W.Silence)) { Add(27, "trim"); Use(W.Silence); objects++; }
                if (objects > 0) Use(W.Remove, W.Convert, W.Pic);
            }
            else if (all.Any(t => t.Text is "mute" or "silent" or "sessiz")) { Add(25, "mute"); Use(W.Sound, W.Convert); }

            if (Has(W.Faces)) { Add(12, "blurfaces"); Use(W.Faces); }
            if (Has(W.Gray)) { Add(20, "gray"); Use(W.Gray, W.Convert); }
            if (Has(W.Up2) || Has(W.Up4)) { Add(21, Has(W.Up4) ? "upscale4" : "upscale2"); Use(W.Up2, W.Up4, W.Big, W.Convert, W.Size); }
            else if (Has(W.Big) && !Has(W.Megabytes) && kind == Kind.Image) { Add(21, "upscale2"); Use(W.Big, W.Convert, W.Size); }
            if (Has(W.Half)) { Add(22, "half"); Use(W.Half, W.Small, W.Convert, W.Size); }
            if (Has(W.Hd)) { Add(23, "fithd"); Use(W.Hd, W.Convert, W.Small, W.Size); }
            if (Has(W.P720)) { Add(23, "720p"); Use(W.P720, W.Convert, W.Small, W.Size); }
            if (Has(W.Square)) { Add(24, "square"); Use(W.Square, W.Convert); }
            if (Has(W.Loud) && !remove) { Add(27, "normalize"); Use(W.Loud, W.Sound, W.Convert); }
            if (Has(W.Numbers) && !remove) { Add(45, "pagenum"); Use(W.Numbers, W.Put, W.Convert); }
            if (Has(W.Rotate))
            {
                if (kind == Kind.Pdf) Add(28, "rotate"); else hand.Add("adjust");
                Use(W.Rotate, W.Right, W.Ninety, W.Page);
            }
            if (Has(W.Speech)) { Add(40, "to-txt"); Use(W.Speech, W.Sound, W.Text, W.Convert); }
            if (Has(W.Unzip)) { Add(5, "extract"); Use(W.Unzip, W.Zip); }
            if (Has(W.Split) && !remove) { Add(65, "split"); Use(W.Split, W.Page); }

            var tongues = all.Where(t => t.Word == W.Tongue).ToList();
            var formats = all.Where(t => t.Word == W.Format).ToList();
            if (tongues.Count == 1 && !remove) // in Azerbaijani and Turkish "turn into" is "translate" too: the language says which
            {
                Add(35, "translate-" + tongues[0].Value);
                Use(W.Tongue, W.Translate, W.Convert, W.Text);
            }
            // "from JPG to PDF": the one the files are in already isn't what is asked for
            if (formats.Count > 1 && formats.Where(f => !exts.Contains(f.Value!)).ToList() is { Count: 1 } other) { foreach (var f in formats) used.Add(f); formats = other; }
            bool one = Has(W.Merge) || Has(W.One);
            if (formats.Count == 1 && !remove)
            {
                var f = formats[0].Value!;
                bool bound = f == "pdf" && one && kind != Kind.Image; // several pictures make one PDF as it is
                if (bound) Add(30, kind == Kind.Pdf ? ["merge"] : ["mergepdf", "merge"]);
                else if (one && f != "pdf") return; // one JPG out of several: no petal
                else Add(40, "to-" + f);
                Use(W.Format, W.Convert, W.Merge, W.One, W.Extract, W.Pic, W.Page, W.Text);
                if (tongues.Count == 0) Use(W.Translate);
            }
            else if (one && formats.Count == 0 && !remove) { Add(30, kind == Kind.Image ? "to-pdf" : "merge", "mergepdf"); if (kind is Kind.Image or Kind.Pdf) Use(W.Merge, W.One, W.Pic, W.Page, W.Convert); }

            if (Has(W.Zip) && !Has(W.Unzip) && !remove) { Add(70, "zip"); Use(W.Zip, W.Convert, W.Put, W.Extract, W.Small); }
            if (Has(W.Subs) && !remove && formats.Count == 0) { Add(40, Has(W.Extract) ? "subtitles" : "to-srt"); Use(W.Subs, W.Extract, W.Convert); }
            if (Has(W.Find) && kind is Kind.Pdf or Kind.Image) { Add(46, "searchable"); Use(W.Find, W.Text, W.Convert); }
            else if (Has(W.Text) && !remove && formats.Count == 0 && tongues.Count == 0 && (Has(W.Extract) || Has(W.Convert)) && kind != Kind.Image) { Add(40, "to-txt"); Use(W.Text, W.Extract, W.Convert); }
            // the sound of a video, the pages of a document
            if (Has(W.Sound) && !remove && formats.Count == 0 && kind == Kind.Video && (Has(W.Extract) || Has(W.Convert))) { Add(40, "to-mp3"); Use(W.Sound, W.Extract, W.Convert); }
            if (Has(W.Pic) && !remove && formats.Count == 0 && kind is not (Kind.Image or Kind.Video or Kind.Audio))
            {
                if (Has(W.Extract)) { Add(65, "pdfimages"); Use(W.Pic, W.Extract); }
                else if (Has(W.Convert)) { Add(40, "to-jpg", "to-png"); Use(W.Pic, W.Convert, W.Page); }
            }
            else if (kind == Kind.Image) Use(W.Pic);
            // plain "smaller", unless a size, "half" or a resolution took it
            if (all.Any(t => t.Word == W.Small && !used.Contains(t))) { Add(50, "compress", "vcompress"); Use(W.Small, W.Convert, W.Size); }

            foreach (var t in all.Where(t => t.Word == W.Hand))
            {
                if (remove) continue;
                hand.Add(ByHand(t.Text, kind));
                used.Add(t);
                Use(W.Put, W.Convert);
            }
            // a bare "convert" beside something understood says nothing more; alone it is a question
            if (used.Any(t => t.Word is not W.Skip)) Use(W.Convert);
            unknown.AddRange(all.Where(t => !used.Contains(t)).Select(t => t.Raw));
        }
    }

    static string ByHand(string word, Kind kind) => Regex.IsMatch(word, "^(crop|обр|кадр|kirp)") ? kind is Kind.Video or Kind.Audio ? "cutvideo" : "crop" : Regex.IsMatch(word, "^(sign|подпис|подпиш|imza)") ? "sign"
        : Regex.IsMatch(word, "^(password|парол|запарол|parol|sifre)") ? "lock" : Regex.IsMatch(word, "^(rename|переимен)") ? "rename" : word == "=watermark" ? "watermark" : word == "=idphoto" ? "idphoto" : word == "annotate" ? "annotate" : "adjust";

    static Token Read(string raw)
    {
        var shown = raw.TrimStart('=');
        if (raw.StartsWith("=mb", StringComparison.Ordinal)) { var v = raw[3..].Replace('_', '.'); return new(raw, v + " MB", W.Megabytes, v); }
        if (raw is not ("move" or "moves" or "wave" or "waves" or "words")) foreach (var (ext, rx) in Formats) if (rx.IsMatch(raw)) return new(raw, shown, W.Format, ext);
        foreach (var (code, rx) in Tongues) if (rx.IsMatch(raw)) return new(raw, shown, W.Tongue, code);
        if (TongueWord.IsMatch(raw)) return new(raw, shown, W.Skip, null);
        foreach (var (w, rx) in Words) if (rx.IsMatch(raw)) return new(raw, shown, w, null);
        return new(raw, shown, null, null);
    }
}
