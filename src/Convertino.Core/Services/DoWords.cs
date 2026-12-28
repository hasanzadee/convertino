using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// "Do it" without a model: common requests in English, Russian, Azerbaijani and Turkish. Every word has to be accounted
/// for. One that isn't goes into <see cref="Heard.Unknown"/>, and then nothing of the request is run on a guess.
/// A verb or a "without" holds for its whole list, until another verb takes over: <see cref="Groups"/> finds out what belongs
/// to what, <see cref="Hear"/> turns each group into steps. What a request speaks against is kept too (<see cref="Heard.Against"/>).
/// </summary>
static class DoWords
{
    /// <summary>What was understood: steps by the ids they may go by (the first one the files offer), and editors for what is done by hand.</summary>
    internal sealed record Want(int Order, string[] Ids);
    /// <summary>Against: steps the request says not to do, or whose subject it wants gone. No plan may have them, the model's neither.</summary>
    internal sealed record Heard(List<Want> Wants, List<string> ByHand, List<string> Unknown, HashSet<string> Against);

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

    // endings hung on names and numbers: "PDF-ə", "MB'tan", "JPG's". "From" and "without" mean something, the others don't
    static readonly Regex HungFrom = X(@"(?<=[\p{L}\d])['-]([dt][ea]n)(?![\p{L}\d])");
    static readonly Regex Hung = X(@"(?<=[\p{L}\d])['-](s|[eaiuy]|y[eaiu]|n[iu]n?|[iu]n|[dt][ea]|l[iu]k|k[ea]|q[ea]|л|е|у|а|ом|ы)(?![\p{L}\d])");
    static readonly Regex Without = X(@"(?<![\p{L}\d])(?<what>[\p{L}\d]{2,}?)['-]?s[iu]z(?![\p{L}\d])");

    const string Alone = @"(?<![\w.\-'""«“„@/\\]|\b(as|to|in|into|with|named|called|translate|в|на|с|как|переведи|not|не)\s+)", Ended = @"(?![\w\-'""»”@/\\]|\.\w)";

    // expressions of several words, made into one before anything is split
    static readonly (Regex From, string To)[] Phrases =
    [
        // a greeting, thanks, haste: they ask for nothing. Not where they may be a name ("save as hello"), "hi res", or, with "daha tez", a speed
        (X(Alone + @"(((many|большое|огромное|cox|cok)\s+)?(thanks|thank\s+you|thx|спасибо|спс|благодарю|tesekkur(ler)?(\s+(edirem|edirik|ederim|ederiz))?|sag\s*ol(un)?)(\s+(a\s+lot|very\s+much|so\s+much|in\s+advance|заранее|(большое|огромное)(?=\s*($|[.,!;]))))?|заранее\s+спасибо)" + Ended), " "),
        (X(Alone + @"(hello|hey|good\s+(morning|afternoon|evening|day)|привет(ик)?|здравствуй(те)?|добр(ый|ое)\s+(день|вечер|утро)|salam|selam|merhaba(lar)?|gunaydin|ok|okay|ок|окей|kindly|просто)" + Ended), " "),
        (X(@"^\W*hi(?=\s*($|[,!.]|there\b)|\s+(?!\s*(res|def|fi\b|qual|bit|hd|speed|key|контр)))(\s+there\b)?"), " "),
        (X(Alone + @"(as\s+(quickly|soon)\s+as\s+(possible|you\s+can)|quickly|asap|urgently|immediately|быстро|быстренько|срочно|сразу|tecili|derhal|hemen|(?<!\b(daha|en|cox|cok|bir\s+az|biraz)\s+)(tez|tezce)(?!\s+(et|ele|eyle|olsun|ol)))" + Ended), " "),
        (X(@"\bblack\s*(and|&|n|-)?\s*white\b|\bb\s*&\s*w\b|\bчерн\w*\s*[-/ ]?\s*бел\w*|(?<!\w)ч\s*/?\s*б(?!\w)|\bag\s*[- ]?\s*qara\w*|\bsiyah\s*[- ]?\s*beyaz\w*"), " =gray "),
        (X(@"\b(full\s*hd|fullhd|1080\s*p?|1920\s*[xх×]\s*1080|фулл?\s*[- ]?\s*(hd|шд|эйчди))\b"), " =hd "),
        (X(@"\b720\s*p?\b"), " =720 "),
        (X(@"\b(no|not)\s+(more|larger|bigger|heavier|over)\s+than\b|\bne\s+bolee\b|\bне\s+(больше|более|тяжелее|превыша\w*)( чем)?\b|\b(cox|artiq|boyuk|fazla|buyuk)\s+(olmasin|deyil)\b|\b(asmasin|gecmesin|kecmesin)\b"), " =limit "),
        (X(@"\b(or|and)\s+(less|smaller|under)\b|\bили\s+(меньше|менее)\b|\b(ve\s*ya|veya)\s+(daha\s+)?(az|kicik|kucuk)\b|\bat\s+most\b|\bless\s+than\b|\bsmaller\s+than\b|\blighter\s+than\b|\bup\s+to\b|\b(меньше|менее|легче)\s+чем\b|<=?|≤"), " =limit "),
        (X(@"\b(no|not)\s+(less|smaller|lighter|under|below)(\s+than)?\b|\bat\s+least\b|\bне\s+(меньше|менее|легче|ниже)( чем)?\b|\b(az|kicik|kucuk)\s+(olmasin|deyil|degil)\b|\b(more|larger|bigger|heavier|greater)\s+than\b|\bbolee\b|\bбольше\s+чем\b|\ben\s+az\b|>=?|≥"), " =more "),
        (X(@"\bтолько\s+не\b"), " не "), (X(@"\bw/o\b|\bwith\s+no\b"), " without "), (X(@"\b(do|does|did|should|must|need|can|would)\s*n[o']?t\b|\bcannot\b"), " not "),
        (X(@"\b(get|getting)\s+rid\s+of\b|\b(take|cut)\s+out\b"), " remove "),
        (X(@"\b(arxa|arka)\s*[- ]?\s*(fon|plan)\w*|\bзадн\w+\s+(фон|план)\w*|\bback\s+ground\b"), " =bg "),
        (X(@"(=bg|\bbackground|\bфон\w*|\bfon\w*)\s+(transparent|прозрачн\w+|seffaf\w*)\b"), " remove =bg "),
        (X(@"\b(transparent|прозрачн\w+|seffaf\w*)\s+(=bg|background|фон\w*|fon\w*|arka)\b|\bseffaf\s+=bg"), " remove =bg "),
        (X(@"\b(page|sehife|sayfa)\s*(number|nomre|numara)\w*|\bномер\w*\s+страниц\w*|\bнумерац\w+(\s+страниц\w*)?|\bпронумер\w+(\s+страниц\w*)?|\bnumber\s+(the\s+|all\s+|its\s+)*pages\b"), " =numbers "),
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
        (X(@"\b(single|separate|individual)\s+(?=pages\b)|\b(отдельн|одиночн)\w+\s+(?=страниц)|\b(ayri\s+ayri|ayri|tek\s+tek)\s+(?=(sehife|sayfa))|\b(bundan|bunlardan)\b"), " "),
        (X(@"\b(сдела\w*|делай)\s+(мне\s+)?из\s+(этого|этих|него|них|нее)\s+(?=\S+\s*($|[.,!?;]|и\b))"), " convert "), // the next word is what it should become, not what it is
        (X(@"\b\d{2,5}\s*(px|pixels?|пикс\w*|piksel\w*)(\s+(wide|high|tall|in\s+(width|height)|(в\s+)?(ширин|высот)\w*|(en|hundurluy|genislig|yuksekli)\w*))?(?!\w)"), " =px "),
        (X(@"\b(let|make)\s+sure\b|\bso\s+(that\s+)?(it|they)\b"), " "),
        (X(@"\be\s*-?\s*books?\b|\bэлектронн\w+\s+книг\w*"), " epub "),
        (X(@"\bweb\s+pages?\b|\bвеб\s*[- ]?\s*страниц\w*"), " html "),
        (X(@"\b(one|single|один|одн\w+|bir|tek|vahid)\s+(?<what>(pdf|пдф|file|document|файл|документ|fayl|dosya)\w*)"), " =one ${what} "),
    ];

    // ---------- words ----------

    enum W
    {
        Skip, Limit, More, Not, No, Sans, Or, To, From, By, With, The, Bit, Thing,
        Remove, Extract, Save, Convert, Put, Size, Small, Big, Bg, Meta, Sound, Mute, Noise, Subs, Speech, Text, Find, Rotate, Right, Ninety, Merge, One, Split, Numbers, Faces, Gray, Hd, P720, Half, Up2, Up4, Square, Loud, Silence, Zip, Unzip, Translate, Tongue, Format, Megabytes, Pic, Hand, Page
    }

    static readonly (W Word, Regex Is)[] Words = [.. new (W, string)[]
    {
        (W.Gray, "=gray|gr[ae]y(scale)?|monochrome|обесцвет.*|сер(ым|ой|ую|ое|ые|ыми)|gri|griye"),
        (W.Hd, "=hd"), (W.P720, "=720"), (W.More, "=more|over|above|exceed.*|minimum|свыше|больше|более|cox|artiq|fazla"),
        (W.Limit, "=limit|under|below|within|max(imum)?|limit|fits?|до|под|максимум|предел.*|влез.*|влаз.*|помест.*|уложи.*|весил.*|sigsin|sigdir(in)?|sigis(sin|dir)?|maksimum|asagi.*|alti(na|nda)?|qeder|kadar|dek|az"),
        (W.Not, "not|dont|don|never|не|ни|нельзя"), (W.No, "no|without|без"), (W.Sans, "=sans|olmadan|olmasin|yok|yox"), (W.Or, "=or|or|nor|или|либо|yaxud|veya|yoxsa"),
        (W.Bg, "=bg|backgrounds?|backdrop|фон(а|у|ом)?|fon(u|un|unu|lari|larini)?"), (W.Meta, "=meta|gps|metadata|exif|iptc|geotags?|geolocation|locations?|coordinates|метаданн.*|гео(данн.*|мет.*|локац.*|тег.*)|локаци.*|координат.*|местоположен.*|koordinat.*|konum.*|metamelumat.*|metaveri.*|mekan.*"),
        (W.Numbers, "=numbers"), (W.Faces, "=faces"), (W.Half, "=half"), (W.Up2, "=up2"), (W.Up4, "=up4"), (W.Right, "=right|right"), (W.Ninety, "=90"), (W.One, "=one"),
        (W.Hand, "=idphoto|=watermark|=px"),
        (W.Remove, "remove|removing|removal|delete|deleting|strip|erase|clear|wipe|hide|убер.*|убир.*|убра.*|удал.*|сотр.*|стер.*|выре[зж].*|очист.*|скр(ой|ыть|ыв).*|избав.*|sil|silin|silmek|silib|silerek|cixar|cixart|cixarin|cixarmaq|cixarib|goturun|gotur|goturmek|temizle|temizlemek|temizleyin|yigisdir|kaldir|kaldirin|kaldirmak|cikar|cikarin|gizlet|gizle"),
        (W.Extract, "extract|pull|get|read|прочита.*|прочти|вытащ.*|вытян.*|извле.*|достан.*|достать|al|oxu|oku"), (W.Save, "save|сохран.*|saxla|saxlayin|kaydet|kaydedin"),
        (W.Convert, "convert(ed|ing)?|conversion|turn(ed|ing)?|resiz(e|ing)|mak(e|ing)|export(ing)?|change|changing|transform|put|do|doing|конверт.*|преврат.*|сдела.*|преобраз.*|перегон.*|экспорт.*|cevir|cevirin|cevirmek|cevrilsin|cevirib|et|edin|ele|eyle|eleyin|etmek|yarat|donustur|donusturun|donusturmek|yap|yapin|yapmak|olsun|hazirla"),
        (W.Translate, "translat(e|ion|ing)|переве(ди|сти|дите)|перевод.*|tercume"),
        (W.Put, "add|insert|set|добав.*|постав.*|налож.*|elave|qoy|qoyun|ekle|ekleyin|koy|koyun"),
        (W.Small, "small(er|est)?|compress(ed|ing|ion)?|shrink(ing)?|reduc(e|ing|tion)|lighter|lighten|squeeze|less|сжа(ть|той|тый|тое|ти[еяю]|тием)|сжим.*|сожм.*|уменьш.*|поменьше|меньше|меньш(ий|его|им)|менее|полегче|легче|облегч.*|ужать|ужм.*|ужим.*|kicilt|kiciltmek|kiciltin|kicik|kicikdir|balaca|balacalasdir|sixisdir|sixisdirmaq|sixisdirin|sixlasdir|six|azalt|azaltmaq|yungul|yungulles(dir|dirmek|dirin)?|kucult|kucultun|kucultmek|kucuk|sikistir|sikistirin|sikistirmak|azaltin|hafif|hafiflet|dusur|dusurun|indir"),
        (W.Big, "big(ger)?|enlarg(e|ing|ement)|upscal(e|ing)|sharp(er)?|увелич.*|побольше|четче|резче|крупнее|boyutmek|boyut_|boyuk|boyudun|buyut|buyutun|buyuk|keskinlesdir|netlestir"),
        (W.Size, "size|weight|weigh|weighs|размер.*|вес(а|у|ом|ить)?|объем.*|olcu.*|hecm.*|ceki.*|boyut.*"),
        (W.Mute, "mute|silent|беззвучн.*"), (W.Sound, "sound|audio|soundtrack|звук.*|аудио.*|ses|sesi|sesini|sesin|audionu"), (W.Noise, "noise|hiss|шум.*|kuy|kuyu|kuyunu|gurultu.*|seskuy"),
        (W.Subs, "subtitles?|captions?|субтитр.*|сабы|subtitr.*|altyazi.*"), (W.Speech, "transcri(be|pt|ption)|расшифр.*|транскри.*|transkrip.*"),
        (W.Text, "text|текст.*|metn?i?|metnini|metne|yazi|yaziya|yazisini|metin"), (W.Find, "searchable|ocr|recogni[sz]e|распозна.*|tani|oxunan|taninsin|aranabilir"),
        (W.Rotate, "rotate|поверн.*|разверн.*|повороч.*|dondur|dondurun|firlat"),
        (W.Merge, "merg(e|ing)|join|combine|glue|объедин.*|склей.*|склеить|соедин.*|слей|слить|birlesdir|birlesdirin|birlesdirmek|birlestir|birlestirin|birlestirmek"),
        (W.Split, "split(ting)?|раздел.*|разбей|разбить|разбейте|bol|bolun|ayir|ayirin"), (W.Page, "pages?|страниц.*|постранично|sehife.*|sayfa.*"),
        (W.Square, "square|квадрат.*|kvadrat.*|kare"), (W.Loud, "louder|loudness|volume|normali[sz]e|громк.*|громче|нормализ.*"), (W.Silence, "silence|тишин.*|пауз.*|sessizlik.*|sukut.*"),
        (W.Zip, "zip|archive|зип.*|архив(е|а|ом)?|заархив.*|запак.*|arxiv|arxive|arxivle|arsiv|arsive|arsivle"), (W.Unzip, "unzip|unpack|распак.*|разархив.*"),
        (W.Hand, "crop|обреж.*|обреза.*|кадрир.*|kirp|kirpin|sign|signature|подпиши.*|подпис.*|imzala|imza|lock|protect|encrypt|защит.*|зашифр.*|qoru|koru|sifrele.*|aloud|вслух|озвуч.*|ucadan|seslendir.*|password|парол.*|запарол.*|parol.*|sifre.*|rename|переимен.*|adjust|brighter|ярче|светлее|annotate"),
        (W.Pic, "pictures?|images?|photos?|фот.*|картин.*|изображен.*|снимк.*|снимок|sekil.*|foto.*|resim.*|resm.*|goruntu.*|sekl.*"),
        (W.To, "to|into|as|in|on|в|во|на|как"), (W.From, "=from|from|с|со|из|от"), (W.By, "by"), (W.With, "with"), (W.The, "the|this|these|those|my|эт[а-я]+|мо(й|е|и|ю|его|их)|bu|menim"),
        (W.Bit, "bit|little|slightly|немного|чуть|biraz|bir.?az"),
        (W.Thing, "files?|videos?|clips?|movies?|documents?|docs?|файл.*|видео|видос.*|ролик.*|документ.*|fayl.*|dosya.*|video.*|sened.*|belge.*"),
        (W.Skip, "a|an|it|its|them|that|please|pls|all|me|us|you|can|could|i|want|need|would|like|just|also|be|is|are|of|out|for|every|each|everything|everywhere|dan?|format|formats?|than|up|at|now|here|there|will|should|so|"
            + "пожалуйста|плиз|мне|нам|надо|нужно|нужен|нужны|хочу|можешь|можно|чтобы|чтоб|их|его|ее|все|всех|всё|весь|для|был.?|по|у|еще|же|ка|кажд[а-я]+|формат.*|пусть|них|нее|него|нем|тоже|чем|дан(ные|ных)|"
            + "xahis|lutfen|bunu|bunlari|bunlarin|bunun|onu|onlari|onlarin|hamisi.*|hepsi.*|butun|tum|men|mene|bana|isteyirem|istiyorum|lazimdir|lazim|ucun|icin|da|de|ile|bir|her|kimi|olarak|format.*|ici|icindeki|icinden|icerisinden|olan|daha|data|info|information|melumat(i|ini|larini|lari)?|bilgi(si|sini|leri|lerini)?|информаци.*|qoyub|edib|eleyib"),
    }.Select(x => (x.Item1, X($"^({x.Item2})$")))];

    // "silmə", "sıxma", "küçültmeden": the ending says not to
    static readonly Regex NotDone = X("^(?<do>sil|cixar|cixart|gotur|temizle|kaldir|cikar|gizle|gizlet|saxla|kaydet|cevir|donustur|et|ele|eyle|yap|kicilt|balacalasdir|sixisdir|sixlasdir|six|azalt|yungullesdir|kucult|sikistir|hafiflet|dusur|indir|boyut|buyut|keskinlesdir|netlestir|dondur|birlesdir|birlestir|bol|ayir|arxivle|arsivle|qoy|ekle|koy|kirp|imzala)m[ae](y[ie]n(iz)?|d[ae]n|sin(l[ae]r)?|z)?$");
    // the subject of these comes first; in the other languages it may be on either side
    static readonly Regex English = X("^(remov|delet|strip|erase|clear|wipe|hide|extract|pull|get|read|resiz|save|convert|conversion|turn|mak|export|chang|transform|put|do|translat|add|insert|small|compress|shrink|reduc|light|squeeze|less|big|enlarg|upscal|sharp|mute|silent|transcri|recogn|searchable|ocr|rotate|merg|join|combine|glue|split|zip|archive|unzip|unpack)");
    // "enlarging", "compression", "увеличения": what a "without" may be followed by, and not an order of its own
    static readonly Regex Doing = X("(ing|ion|ement|al|ни[ея]|нием|ти[ея]|ци[ия])$");
    static readonly Regex Plain = X("^(small|big|compressed|kicik|balaca|yungul|kucuk|hafif|boyuk|buyuk|сжат(ый|ое|ой))$");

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
    static readonly Regex TongueWord = X("^(language|язык.*|dil(e|i|ine|ini|inden|inde)?)$");

    static readonly Regex Amount = X(@"(?<![\d.,])(\d{1,5}(?:[.,]\d{1,3})?)\s*(m(ega)?b(ayte?|yte)?s?|mega|meqabayt|мб|мегабайт\w*|мег\w?|мегов|k(ilo)?b(ayte?|yte)?s?|кб|килобайт\w*|gb|гб)(?=$|[^\p{L}\d]|[ea]\b|y[ea]\b|[dt][ea]n?\b|l[iu]k\b)['-]?(?<end>[ea]\b|y[ea]\b|[dt][ea]n?\b|l[iu]k\b)?");
    // what stands between two parts of a request, the weakest last
    static readonly Regex Between = X(@"(?<or>/|\b(?:or|nor|или|либо|yaxud|veya|yoxsa|ve\s+ya)\b)|(?<hard>[.;!?\n]+|\b(?:then|потом|затем|sonra)\b)|(?<and>\b(?:а\s+также|но\s+и|а\s+еще|but\s+also|as\s+well\s+as|ama\s+ayrica)\b)|(?<but>\b(?:but|а|но|amma|ama|ancaq|fakat)\b)|(?<and>[+&]|\b(?:and|plus|и|ve|hem|hemcinin|ayrica|also|также)\b)|(?<comma>[,()]|\s[-–—]\s)");

    sealed record Token(string Text, string Raw, W? Word, string? Value)
    {
        /// <summary>It carries "from" or "into" in its ending.</summary>
        public bool From { get; set; }
        public bool Into { get; set; }
        /// <summary>A verb that says not to.</summary>
        public bool Undone { get; init; }
        /// <summary>Which part of the request it is in.</summary>
        public int Item { get; set; }
    }

    enum Join { Comma, And, But, Hard, Or }
    enum Mode { Do, Gone, Not }

    /// <summary>Words under one verb or one "without".</summary>
    sealed class Group
    {
        public Mode Mode;
        /// <summary>Head: it has a verb or a "without". Before: that comes before what it is about, so more of a list may follow.</summary>
        public bool Head, Before, Verb;
        /// <summary>By "without", which may be followed by things and by doings.</summary>
        public bool Bare;
        /// <summary>It stands for itself: "as a PDF", "under 5 MB".</summary>
        public bool Marked;
        /// <summary>It can be read in two ways, or says not to remove something.</summary>
        public bool Broken;
        public List<Token> Items = [];
    }

    static bool Small(W? w) => w is W.Skip or W.The or W.To or W.From or W.By or W.With or W.Bit or W.Limit or W.Not or W.No or W.Sans;
    static bool Holds(IEnumerable<Token> t) => t.Any(x => !Small(x.Word) && x.Word is not W.Convert);
    static bool Light(Token t) => t.Word == W.Convert && t.Text is "make" or "do" or "et" or "edin" or "ele" or "eyle" or "eleyin" or "yap" or "yapin" or "olsun" || t.Word == W.Convert && t.Text.StartsWith("сдела", StringComparison.Ordinal);
    /// <summary>Azerbaijani and Turkish say the verb last.</summary>
    static bool Last(Token t) => char.IsAsciiLetter(t.Text[0]) && !English.IsMatch(t.Text) || t.Word == W.Sans;
    static bool Stands(W? w) => w is W.Format or W.Tongue or W.Gray or W.Megabytes or W.Hd or W.P720 or W.Half or W.Square or W.Zip;

    static bool Verb(List<Token> all, int i)
    {
        var t = all[i];
        if (t.Word is not (W.Remove or W.Extract or W.Save or W.Convert or W.Put or W.Translate or W.Small or W.Big or W.Rotate or W.Merge or W.Split or W.Find or W.Speech or W.Mute or W.Zip or W.Unzip)) return false;
        // "the archive", "архив", "расшифровку" are things, and in a list of things to remove they are one more of those
        if (t.Word is W.Zip or W.Speech or W.Translate && Regex.IsMatch(t.Text, "^(архив.*|зип|arxiv|arsiv|transcript|transcription|расшифровк.*|транскри(пт|пц).*|transkrip.*|translation|перевод(а|ом)?)$")) return false;
        return i == 0 || all[i - 1].Word != W.The && all[i - 1].Text is not ("a" or "an");
    }

    static string Number(double mb) => mb.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The request as lists of tokens, with what joins each to the one before.</summary>
    static List<(Join Join, List<Token> Tokens)> Items(string request)
    {
        // "böyüt" (enlarge) and "boyut" (size), "sıx" (compress) and "six" are told apart by the letters folding takes away
        var s = Regex.Replace(request.Replace('=', ' '), @"[bB][öÖ]y[üÜ]tm[əeƏE](?![kKyY]?[kK])\w*", " buyutme ");
        s = Fold(Regex.Replace(Regex.Replace(s, @"[bB][öÖ]y[üÜ](t|d)\w*", " enlarge "), @"(?<!\w)[sS]ıx(?!\w)", " sixisdir "));
        // each word as it was typed, and what the expressions stood for: what isn't understood is named in the person's own words
        Dictionary<string, string> typed = [], said = [];
        foreach (Match m in Regex.Matches(request, @"[\p{L}\p{M}\d_]+")) typed.TryAdd(Fold(m.Value), m.Value);
        string Typed(string t) => said.GetValueOrDefault(t) ?? Regex.Replace(t, @"[\p{L}\p{M}\d_]+", m => typed.GetValueOrDefault(m.Value) ?? m.Value);
        s = Amount.Replace(s, m =>
        {
            // "1,500 MB" is fifteen hundred to one and one and a half to another
            if (Regex.IsMatch(m.Groups[1].Value, @"^[1-9]\d*[.,]\d{3}$") || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return $" {m.Value.Replace(',', '_').Replace('.', '_').Replace(" ", "")} ";
            var unit = m.Groups[2].Value;
            v *= unit[0] is 'k' or 'к' ? .001 : unit[0] is 'g' or 'г' ? 1000 : 1;
            var end = m.Groups["end"].Value;
            return $" =mb{Number(v)} {(end.EndsWith('n') ? "=from" : end.Length is 1 or 2 && end[^1] is 'e' or 'a' && end[0] is not ('d' or 't') ? "=into" : "")} ";
        });
        s = Without.Replace(s, m => Read(m.Groups["what"].Value).Word is not (null or W.Skip) || m.Groups["what"].Value is "nomre" or "numara" or "plan" or "nisan" or "veri" or "bilgi" or "melumat" ? Sans(m) : m.Value);
        string Sans(Match m) { said.TryAdd("=sans", Typed(m.Value)); said.TryAdd(m.Groups["what"].Value, Typed(m.Value)); return m.Groups["what"].Value + " =sans "; }
        s = HungFrom.Replace(s, " =from ");
        s = Hung.Replace(s, m => Regex.IsMatch(m.Groups[1].Value, "^y?[ea]$") ? " =into " : ""); // "PDF-ə"
        foreach (var (from, to) in Phrases) s = from.Replace(s, m => { if (to.Trim() is ['=', ..] or "remove =bg") said.TryAdd(to.Trim().Split(' ')[^1], Typed(m.Value.Trim())); return m.Result(to); });
        // "2.5" is no end of a sentence; the numbers left by now belong to a size anyway
        s = Regex.Replace(s, @"(=mb\d+)\.(\d+)", "$1_$2");

        var items = new List<(Join, List<Token>)>();
        var join = Join.Hard;
        int at = 0;
        void Take(string part)
        {
            var tokens = new List<Token>();
            // a sign that isn't mere punctuation means something too: "%", "~"
            foreach (Match m in Regex.Matches(part, @"=?[\p{L}\p{M}\d_]+|[^\s\p{L}\p{M}\d_\p{So}\p{Cs}\p{Cf}\p{Pd}'""«»“”„:*•…]"))
            {
                if (m.Value is "=from" or "=into") { if (tokens.Count > 0) { if (m.Value == "=from") tokens[^1].From = true; else tokens[^1].Into = true; } continue; }
                // "rus dilindən": the ending is on the second word
                if (TongueWord.IsMatch(m.Value) && tokens is [.., { Word: W.Tongue } tongue]) { if (m.Value == "dilinden") tongue.From = true; else if (m.Value == "diline") tongue.Into = true; }
                var t = Read(m.Value);
                tokens.Add(t.Word == W.Megabytes ? t : t with { Raw = Typed(m.Value) });
            }
            if (tokens.Count == 0) return;
            foreach (var t in tokens) t.Item = items.Count;
            items.Add((join, tokens));
            join = Join.Comma;
        }
        foreach (Match m in Between.Matches(s))
        {
            Take(s[at..m.Index]);
            at = m.Index + m.Length;
            var next = m.Groups["or"].Success ? Join.Or : m.Groups["hard"].Success ? Join.Hard : m.Groups["but"].Success ? Join.But : m.Groups["and"].Success ? Join.And : Join.Comma;
            if (next > join) join = next;
        }
        Take(s[at..]);
        return items;
    }

    /// <summary>One item, cut where another verb, or something that stands for itself, takes over.</summary>
    static List<Group> Cut(List<Token> all)
    {
        List<Group> parts = [new()];
        void Start(Mode mode, bool head, bool before) { if (parts[^1].Items.Count == 0) parts.RemoveAt(parts.Count - 1); parts.Add(new() { Mode = mode, Head = head, Before = before }); }
        // what is about the words before it: they go over to a group of their own
        void Back(Mode mode, Token t)
        {
            var c = parts[^1];
            int from = c.Items.FindLastIndex(x => x.Word is { } w && w != W.Pic && Verb([x], 0) || x.Word is W.No or W.Not) + 1;
            var left = c.Items[from..];
            bool broken = c.Mode != Mode.Do || mode == Mode.Gone && !Holds(left);
            if (!broken) c.Items.RemoveRange(from, left.Count);
            Start(mode, true, false);
            parts[^1].Items = broken ? [t] : [.. left, t];
            parts[^1].Broken = broken;
            parts[^1].Verb = true;
            parts.Add(new());
        }
        for (int i = 0; i < all.Count; i++)
        {
            var t = all[i];
            var c = parts[^1];
            bool verb = Verb(all, i);
            var next = all.Skip(i + 1).FirstOrDefault(x => x.Word is not (W.Skip or W.The or W.Size or W.Bit));
            if (t.Word == W.Not) { bool twice = c.Mode != Mode.Do && !Holds(c.Items); Start(Mode.Not, true, true); parts[^1].Broken = twice; parts[^1].Items.Add(t); }
            else if (t.Word == W.No) { bool twice = c.Mode != Mode.Do && !Holds(c.Items); Start(Mode.Gone, true, true); parts[^1].Bare = true; parts[^1].Broken = twice; parts[^1].Items.Add(t); }
            else if (t.Word == W.Sans) Back(Mode.Gone, t);
            else if (t.Undone) { Back(Mode.Not, t); if (t.Word == W.Remove || next != null && Light(next)) parts[^2].Broken = true; }
            else if (verb && t.Word == W.Remove)
            {
                if (c.Mode != Mode.Do && !c.Verb && !Holds(c.Items)) { c.Mode = Mode.Not; c.Broken = c.Verb = true; c.Items.Add(t); continue; }
                bool right = false;
                for (int k = i + 1; k < all.Count && !Verb(all, k) && all[k].Word is not (W.Not or W.No or W.With) && !Takes(all, k); k++) right |= Holds([all[k]]);
                bool left = c.Mode == Mode.Do && Holds(c.Items.Skip(c.Items.FindLastIndex(x => Verb([x], 0)) + 1));
                if (left && (Last(t) || !right)) Back(Mode.Gone, t);
                else { Start(Mode.Gone, true, true); parts[^1].Verb = true; parts[^1].Items.Add(t); }
            }
            else if (verb && c.Mode == Mode.Not && (!c.Verb || Light(c.Items.Last(x => Verb([x], 0))) && !Holds(c.Items))) { c.Verb = true; c.Items.Add(t); }
            else if (verb && c.Mode == Mode.Gone && c.Bare && !Holds(c.Items)) { c.Mode = Mode.Not; c.Verb = true; c.Items.Add(t); }
            else if (c.Mode != Mode.Do && (verb || t.Word == W.With || Takes(all, i) && !(c.Mode == Mode.Not && !(c.Bare && c.Items.Any(x => x.Word is W.Small or W.Big)))))
            {
                Start(Mode.Do, verb, verb);
                parts[^1].Verb = verb;
                parts[^1].Marked = !verb;
                parts[^1].Items.Add(t);
            }
            else
            {
                if (verb && !c.Head) { c.Head = c.Verb = true; c.Before = !Holds(c.Items) || !Last(t) && next != null; }
                if (Takes(all, i) || t.Word == W.With) c.Marked = true;
                c.Items.Add(t);
            }
        }
        // "make it without the sound": the "make" says nothing by itself
        if (parts.Count > 1) parts.RemoveAll(p => p.Items.Count == 0 || p.Mode == Mode.Do && p.Items.All(x => Light(x) || x.Word is W.Skip or W.The or W.Thing) && p.Items.Any(Light));
        return parts.Count == 0 ? [new() { Items = all }] : parts;

        static bool Takes(List<Token> all, int i) => (all[i].Word is W.To or W.Limit || all[i].Text is "с" or "со") && all.Skip(i + 1).FirstOrDefault(x => x.Word is not (W.Skip or W.The or W.Size or W.Limit)) is { } n
            && (all[i].Word == W.From ? n.Word == W.Numbers : Stands(n.Word));
    }

    /// <summary>Who governs what: an item without a verb of its own belongs to the list it is in.</summary>
    static List<Group> Groups(List<(Join Join, List<Token> Tokens)> items, List<string> unknown)
    {
        var cut = items.Select(x => Cut(x.Tokens)).ToList();
        var tail = new Group?[cut.Count];
        for (int k = 0; k < cut.Count; k++)
        {
            var first = cut[k][0];
            var join = items[k].Join;
            var prev = k > 0 && join is not (Join.Hard or Join.But) ? tail[k - 1] : null;
            bool free = !first.Head && !first.Marked && first.Items.Any(t => t.Word is not W.Skip);
            tail[k] = cut[k][^1];
            void Into(Group g, bool front) { if (front) g.Items.InsertRange(0, first.Items); else g.Items.AddRange(first.Items); if (cut[k].Count == 1) tail[k] = g; cut[k].RemoveAt(0); }
            if (join == Join.Or)
            {
                // "without enlarging, cropping or compressing": the "or" tells that all of it was meant
                int back = k - 1;
                while (back > 0 && tail[back] is { Mode: Mode.Do, Verb: true } && items[back].Join == Join.Comma) back--;
                if (back < 0 || tail[back] is not { } not || not.Mode != Mode.Not && !not.Bare) { unknown.Add("or"); continue; }
                for (int j = back + 1; j < k; j++) foreach (var g in cut[j]) g.Mode = Mode.Not;
                if (free || first.Marked && first.Mode == Mode.Do) Into(not, false);
                else if (first.Mode == Mode.Do) { first.Mode = Mode.Not; first.Before = true; }
                continue;
            }
            if (prev is { Mode: Mode.Not } or { Bare: true } && first is { Mode: Mode.Do, Head: true })
            {
                bool doing = first.Items.FirstOrDefault(t => Verb([t], 0)) is { } v && Doing.IsMatch(v.Text);
                if (doing && prev.Bare) { first.Mode = Mode.Not; first.Bare = true; }
                else if (join == Join.And && prev is { Mode: Mode.Not, Before: true }) first.Broken = true; // "don't enlarge and compress"
            }
            // "remove the GPS, but the page numbers": what about them?
            if (join == Join.But && free && k > 0 && tail[k - 1] is { Mode: Mode.Gone }) first.Broken = true;
            if (!free) continue;
            Group? next = null;
            for (int j = k + 1; j < cut.Count && items[j].Join is Join.Comma or Join.And; j++)
            {
                var g = cut[j][0];
                if (!g.Head && !g.Marked) continue;
                if (g is { Head: true, Before: false }) next = g;
                break;
            }
            var over = prev is { Head: true, Before: true } ? prev : null;
            if (over != null && next != null && over.Mode != next.Mode) first.Broken = true;
            else if (over != null) Into(over, false);
            else if (next != null) Into(next, true);
        }
        return [.. cut.SelectMany(x => x)];
    }

    /// <summary>What this request asks of files of one kind.</summary>
    public static Heard Hear(string request, Kind kind, IReadOnlyCollection<string> exts)
    {
        var wants = new List<Want>();
        var hand = new List<string>();
        var unknown = new List<string>();
        var against = new HashSet<string>();
        double? limit = null;
        var items = Items(request);
        foreach (var g in Groups(items, unknown))
        {
            var rest = new List<string>();
            if (g.Mode == Mode.Not || g.Broken)
            {
                // what it would have come to is what mustn't happen
                List<Want> not = [];
                List<string> byHand = [];
                double? size = null;
                Clause(g.Items, g.Items.Any(t => t.Word == W.Remove), true, not, byHand, rest, ref size);
                if (g.Items.All(t => t.Word is W.Convert || Small(t.Word)) && g.Items.Any(t => t.Word == W.Convert && !Light(t))) { against.Add("to-"); rest.Clear(); }
                else if (not.Count == 0) rest = [.. g.Items.Where(t => t.Word != W.Skip).Select(t => t.Raw)];
                foreach (var id in not.SelectMany(w => w.Ids)) against.Add(id);
                // leaving something in place is no step, and some steps don't keep to it: that is for the person to know
                if (g.Broken || size != null || byHand.Count > 0 || g.Items.Any(t => t.Word == W.Remove)) rest = [.. g.Items.Where(t => t.Word != W.Skip).Select(t => t.Raw)];
            }
            else Clause(g.Items, g.Mode == Mode.Gone, false, wants, hand, rest, ref limit);
            unknown.AddRange(rest);
        }
        if (items.All(x => x.Tokens.All(t => t.Word == W.Skip)) && hand.Count == 0) unknown.Add(request.Trim());
        // a size to fit into is smaller already, and comes after everything that changes the size
        if (limit is { } mb)
        {
            wants.RemoveAll(w => w.Ids[0] == "compress");
            wants.Add(new(60, ["fit-" + Number(mb)]));
            // each file fitting isn't the archive fitting
            if (wants.Any(w => w.Ids[0] == "zip") && request.Length > 0) unknown.Add(Number(mb) + " MB");
        }
        if (wants.Any(w => Against(against, w.Ids[0]))) unknown.Add(request.Trim());
        // "convert the PDF to JPG": the type they are of already is no second result
        if (exts.Count == 1 && Outputs(wants).Count() > 1) wants.RemoveAll(w => w.Ids[0] == "to-" + exts.First());
        return new([.. wants.GroupBy(w => w.Ids[0]).Select(g => g.First()).OrderBy(w => w.Order)], [.. hand.Distinct()], [.. unknown.Where(x => x.Length > 0).Distinct()], against);

        // Takes: the words a step comes from, and those that only go with them. A part of the request without any of the first says something else
        void Clause(List<Token> all, bool remove, bool not, List<Want> wants, List<string> hand, List<string> unknown, ref double? limit)
        {
            bool Has(W w) => all.Any(t => t.Word == w);
            var used = new HashSet<Token>(all.Where(t => t.Word is W.Skip or W.The or W.To or W.From or W.By or W.With));
            var done = new HashSet<Token>();
            void Use(params W[] words) { foreach (var t in all) if (t.Word is { } w && words.Contains(w)) used.Add(t); }
            void Take(Token t) { used.Add(t); done.Add(t); }
            void Add(int order, string[] ids, W[] from, params W[] with) { wants.Add(new(order, ids)); foreach (var t in all.Where(t => t.Word is { } w && from.Contains(w))) Take(t); Use(with); }
            Token? Next(Token t, bool strict = false) => all.Skip(all.IndexOf(t) + 1).FirstOrDefault(x => strict || x.Word is not (W.Skip or W.The or W.Size));
            // over "a", "the", "small", "5 MB": "into a small PDF"
            Token? Before(Token t) { int i = all.IndexOf(t) - 1; while (i >= 0 && all[i].Item == t.Item && all[i].Word is W.Skip or W.The or W.Size or W.Megabytes or W.Gray or W.One or W.Small or W.Square && !Verbal(all[i])) i--; return i >= 0 && all[i].Item == t.Item ? all[i] : null; }
            static bool Verbal(Token t) => t.Word == W.Small && !Regex.IsMatch(t.Text, "^(smaller|lighter|small|compressed|меньше|поменьше|kicik|kucuk|сжатый)$");
            Token? Close(Token t) { int i = all.IndexOf(t) - 1; while (i >= 0 && all[i].Item == t.Item && all[i].Word is W.Skip or W.The or W.Size) i--; return i >= 0 && all[i].Item == t.Item ? all[i] : null; }
            bool The(Token t) => all.IndexOf(t) is > 0 and var i && all[i - 1].Word == W.The;
            bool Noun(Token? t) => t?.Word is W.Pic or W.Thing or W.Format;
            static bool Nth(Token? t) => t != null && Regex.IsMatch(t.Text, @"^(\d{1,4}|first|second|third|last|перв\w*|втор\w*|трет\w*|последн\w*|ilk|son|sonuncu|c[iu]|nci|ncu)$");
            Use(W.Not, W.No, W.Sans);

            if (remove)
            {
                List<W> gone = [];
                if (Has(W.Bg)) { Add(10, ["cutout"], [W.Bg]); gone.Add(W.Bg); }
                if (Has(W.Meta)) { Add(15, ["meta", "clean"], [W.Meta]); gone.Add(W.Meta); }
                if (Has(W.Noise)) { Add(26, ["denoise", "cleanvoice"], [W.Noise]); if (all.Where(t => t.Word == W.Noise).Select(t => t.Item).ToHashSet() is var at) foreach (var t in all.Where(t => t.Word == W.Sound && at.Contains(t.Item))) used.Add(t); }
                if (all.Any(t => t.Word == W.Sound && !used.Contains(t))) { Add(25, ["mute"], [W.Sound]); }
                if (Has(W.Silence)) Add(27, ["trim"], [W.Silence]);
                // "page 2", not "from all pages"
                if (kind == Kind.Pdf && all.Where(t => t.Word == W.Page && (done.Count == 0 || Nth(Next(t)))).ToList() is { Count: > 0 } pages) { hand.Add("pages"); pages.ForEach(Take); foreach (var t in all.Where(Nth)) used.Add(t); }
                else if (done.Count > 0) Use(W.Page);
                if (done.Count > 0) { Use(W.Remove, W.Thing); if (kind == Kind.Image) Use(W.Pic); }
                foreach (var t in all.Where(t => t.Word == W.Format && exts.Contains(t.Value!) && (Close(t)?.Word is W.From or W.To))) used.Add(t);
                foreach (var t in all.Where(t => !used.Contains(t)))
                    against.UnionWith(t.Word switch { W.Numbers => ["pagenum"], W.Subs => ["to-srt", "to-vtt", "subtitles"], W.Text => ["to-txt", "searchable"], W.Gray => ["gray"], W.Pic => ["pdfimages"], W.Zip => ["zip"], W.Speech => ["to-txt"], W.Format => ["to-" + t.Value], _ => Array.Empty<string>() });
                Leave();
                return;
            }

            foreach (var t in all.Where(t => t.Word == W.Thing && kind != Kind.Video && Regex.IsMatch(t.Text, "^(video|clip|movie|видео|видос|ролик)")).ToList()) all[all.IndexOf(t)] = t with { Word = null };
            foreach (var t in all.Where(t => t.Word == W.Thing).ToList())
                if (Close(t) is { Text: "to" or "into" or "as" }) all[all.IndexOf(t)] = t with { Word = null };
                else used.Add(t);
            // the text of a picture goes to the clipboard, by a petal of its own
            if (kind == Kind.Image && !Has(W.Find) && !Has(W.Put) && all.Any(t => t.Word == W.Text && (Has(W.Extract) || Close(t)?.Word == W.To || t.Text is "metne" or "yaziya"))) { hand.Add("ocr"); foreach (var t in all.Where(t => t.Word == W.Text)) Take(t); Use(W.Extract, W.Convert, W.Pic); }
            // "to text" names a format
            if (!Has(W.Find) && !Has(W.Speech)) foreach (var t in all.Where(t => t.Word == W.Text && !used.Contains(t) && (Close(t)?.Word == W.To || t.Text is "metne" or "yaziya")).ToList()) all[all.IndexOf(t)] = t with { Word = W.Format, Value = "txt", Into = true };

            foreach (var t in all.Where(t => t.Word == W.Megabytes))
            {
                var v = double.Parse(t.Value!, CultureInfo.InvariantCulture);
                Token? before = Close(t), after = Next(t);
                // "the 5 MB video": what it is, not what it should be
                if (The(t) && Noun(Next(t, true))) { used.Add(t); continue; }
                bool less = after is { Word: W.Limit } or { Word: W.Small } && t.From;
                bool fits = less || !t.From && (t.Into || after?.Word == W.Limit || after?.Word != W.Small && (before?.Word == W.Limit || before is { Word: W.To, Text: not ("на" or "on" or "как") } || before is { Text: "less" or "smaller" or "lighter" or "меньше" or "менее" or "легче" }
                    || before != null && Light(before) || after is { Word: W.Convert } a && Last(a) || before?.Word is not (W.From or W.By or W.To) && all.All(x => Small(x.Word) || x.Word is W.Size || x == t)));
                if (!fits || limit != null || v is < FitSize.MinMb or > FitSize.MaxMb || Has(W.Big) || Has(W.More) || Has(W.Split) || Has(W.Not)) continue;
                limit = v;
                Take(t);
                Use(W.Limit, W.Small, W.Size, W.Convert);
            }
            // "the small picture" is the one meant, "a small picture" is what it should become
            foreach (var t in all.Where(t => t.Word is W.Small or W.Big && !used.Contains(t) && Plain.IsMatch(t.Text) && Noun(Next(t, true)) && Before(t)?.Word != W.To && all.IndexOf(t) is var i && !(i > 1 && all[i - 1].Text is "a" or "an" && Light(all[i - 2])) && !(i > 0 && all[i - 1].Text == "daha")).ToList()) all[all.IndexOf(t)] = t with { Word = null };

            if (Has(W.Mute)) Add(25, ["mute"], [W.Mute], W.Convert, W.Sound);
            if (Has(W.Faces)) Add(12, ["blurfaces"], [W.Faces]);
            if (Has(W.Gray)) Add(20, ["gray"], [W.Gray], W.Convert);
            if (Has(W.Up2) || Has(W.Up4)) Add(21, [Has(W.Up4) ? "upscale4" : "upscale2"], [W.Up2, W.Up4], W.Big, W.Convert, W.Size);
            else if (Has(W.Big) && !Has(W.Megabytes) && !Has(W.Bit) && (kind == Kind.Image || not)) Add(21, ["upscale2"], [W.Big], W.Convert, W.Size);
            if (Has(W.Half)) Add(22, ["half"], [W.Half], W.Small, W.Convert, W.Size, W.Limit);
            if (Has(W.Hd)) Add(23, ["fithd"], [W.Hd], W.Convert, W.Small, W.Size, W.Limit);
            if (Has(W.P720)) Add(23, ["720p"], [W.P720], W.Convert, W.Small, W.Size, W.Limit);
            if (Has(W.Square)) Add(24, ["square"], [W.Square], W.Convert);
            if (Has(W.Loud)) Add(27, ["normalize"], [W.Loud], W.Sound, W.Convert);
            if (Has(W.Numbers)) Add(45, ["pagenum"], [W.Numbers], W.Put, W.Convert);
            if (Has(W.Rotate))
            {
                if (kind == Kind.Pdf) wants.Add(new(28, ["rotate"])); else hand.Add("adjust");
                foreach (var t in all.Where(t => t.Word is W.Rotate or W.Right or W.Ninety)) Take(t);
                Use(W.Page);
            }
            if (Has(W.Speech)) Add(40, ["to-txt"], [W.Speech], W.Sound, W.Text, W.Convert);
            if (Has(W.Unzip)) Add(5, ["extract"], [W.Unzip], W.Zip);
            if (kind == Kind.Pdf && Has(W.Extract) && all.Any(t => t.Word == W.Page && Nth(Next(t)))) { hand.Add("pages"); foreach (var t in all.Where(t => t.Word is W.Extract or W.Page || Nth(t))) Take(t); }
            if (Has(W.Split)) Add(65, ["split"], [W.Split], W.Page);

            // which language it is to be in, and which it is in
            List<Token> into = [];
            foreach (var t in all.Where(t => t.Word == W.Tongue))
            {
                var before = Close(t);
                if (t.From || before?.Word == W.From) { against.Add("translate-" + t.Value); if (all.Any(x => x.Word == W.Tongue && x.Value != t.Value)) used.Add(t); }
                else if (t.Text.EndsWith("ском", StringComparison.Ordinal) || all.SkipWhile(x => x != t).Skip(1).FirstOrDefault()?.Text == "dilinde") { if (before is { Word: W.To, Text: "на" } or null) used.Add(t); }
                else if (Next(t, true)?.Word is W.Thing or W.Pic or W.Page or W.Text && before is not { Word: W.To } && (The(t) || t.Text != "polish")) used.Add(t);
                else if (before is { Word: W.To, Text: "to" or "into" or "на" or "в" } || t.Into || before is { Word: W.To, Text: "in" } && Close(before)?.Word == W.Translate || Regex.IsMatch(t.Text, "c[ae](y[ae])?$") && (Has(W.Translate) || Has(W.Convert))) into.Add(t);
            }
            if (into.Select(t => t.Value).Distinct().Count() == 1) // in Azerbaijani and Turkish "turn into" is "translate" too: the language says which
            {
                wants.Add(new(35, ["translate-" + into[0].Value]));
                into.ForEach(Take);
                Use(W.Translate, W.Convert, W.Text);
            }

            // "from JPG to PDF": the one the files are in already isn't what is asked for
            List<Token> formats = [];
            bool makes = Has(W.Convert) || Has(W.Save) || Has(W.Extract) || Has(W.Merge) || Has(W.One) || all.Any(t => t.Word is W.Translate) && kind is not (Kind.Image or Kind.Video or Kind.Audio), verbs = all.Any(t => Verb([t], 0));
            // "word to pdf": the first is what the file is, and if it isn't, the request is about another file
            bool Source(Token t) => !t.Into && Before(t)?.Word != W.To && all.Skip(all.IndexOf(t) + 1).Any(x => x.Word == W.Format && x.Item == t.Item && x.Value != t.Value && (x.Into || Before(x)?.Word == W.To));
            foreach (var t in all.Where(t => t.Word == W.Format))
            {
                bool to = t.Into || Before(t)?.Word is W.To, own = exts.Contains(t.Value!);
                if (t.From || Close(t)?.Word == W.From || Source(t)) { against.Add("to-" + t.Value); if (own) used.Add(t); }
                else if (to || !The(t) && (makes || !verbs || all.All(x => x.Item != t.Item || !Verb([x], 0)))) formats.Add(t);
                else if (own) used.Add(t);
            }
            // of several files of two types one may be meant as the type they are in
            if (formats.Select(f => f.Value).Distinct().Count() > 1 && formats.Any(f => exts.Contains(f.Value!) && !(f.Into || Before(f)?.Word == W.To))) formats.RemoveAll(f => exts.Contains(f.Value!) && !(f.Into || Before(f)?.Word == W.To) && used.Add(f));
            bool one = Has(W.Merge) || Has(W.One);
            foreach (var f in formats.Select(t => t.Value!).Distinct())
            {
                bool bound = f == "pdf" && one && kind != Kind.Image; // several pictures make one PDF as it is
                if (one && f != "pdf") continue; // one JPG out of several: no petal
                wants.Add(bound ? new(30, kind == Kind.Pdf ? ["merge"] : ["mergepdf", "merge"]) : new(40, ["to-" + f]));
                foreach (var t in formats.Where(t => t.Value == f)) Take(t);
                foreach (var t in all.Where(t => one && t.Word is W.Merge or W.One)) Take(t);
                Use(W.Convert, W.Save, W.Merge, W.One, W.Extract, W.Pic, W.Page);
                if (into.Count == 0 && all.All(t => t.Word != W.Tongue)) Use(W.Translate);
            }
            if (one && formats.Count == 0) { wants.Add(new(30, kind == Kind.Image ? ["to-pdf", "mergepdf"] : ["merge", "mergepdf"])); if (kind is Kind.Image or Kind.Pdf) { foreach (var t in all.Where(t => t.Word is W.Merge or W.One)) Take(t); Use(W.Pic, W.Page, W.Convert); } }

            if (Has(W.Zip) && !Has(W.Unzip)) Add(70, ["zip"], [W.Zip], W.Convert, W.Save, W.Put, W.Extract, W.Small);
            if (Has(W.Subs) && formats.Count == 0 && !Has(W.With) && (Has(W.Extract) || Has(W.Convert) || !verbs && all.All(t => t.Word is W.Subs || Small(t.Word)))) Add(40, [Has(W.Extract) ? "subtitles" : "to-srt"], [W.Subs], W.Extract, W.Convert);
            if (Has(W.Find) && kind is Kind.Pdf or Kind.Image) Add(46, ["searchable"], [W.Find], W.Text, W.Convert);
            else if (Has(W.Text) && formats.Count == 0 && into.Count == 0 && Has(W.Extract) && kind != Kind.Image) Add(40, ["to-txt"], [W.Text], W.Extract);
            // the sound of a video, the pages of a document
            if (Has(W.Sound) && formats.Count == 0 && kind == Kind.Video && Has(W.Extract)) Add(40, ["to-mp3"], [W.Sound], W.Extract);
            if (Has(W.Pic) && formats.Count == 0 && kind is not (Kind.Image or Kind.Video or Kind.Audio))
            {
                if (Has(W.Extract)) Add(65, ["pdfimages"], [W.Pic], W.Extract);
                else if (Has(W.Convert) && all.Any(t => t.Word == W.Pic && Close(t)?.Word is W.To or W.Page)) Add(40, ["to-jpg", "to-png"], [W.Pic], W.Convert, W.Page);
            }
            else if (kind == Kind.Image) Use(W.Pic);
            // plain "smaller", unless a size, "half" or a resolution took it
            if (all.Any(t => t.Word == W.Small && !used.Contains(t))) Add(50, ["compress", "vcompress"], [W.Small], W.Convert, W.Size, W.Bit);

            foreach (var t in all.Where(t => t.Word == W.Hand))
            {
                hand.Add(ByHand(t.Text, kind));
                Take(t);
                Use(W.Put, W.Convert);
                if (hand[^1] == "speak") Use(W.Extract, W.Text); // "read the text aloud"
            }
            // a bare "make" beside something understood says nothing more; alone it is a question
            if (done.Count > 0) Use(W.Convert);
            if (into.Count == 0 && Has(W.Translate)) used.RemoveWhere(t => t.Word == W.Translate && formats.Count == 0);
            Leave();

            void Leave()
            {
                foreach (var item in all.GroupBy(t => t.Item)) if (!item.Any(done.Contains)) used.ExceptWith(item.Where(t => t.Word != W.Skip));
                unknown.AddRange(all.Where(t => !used.Contains(t)).Select(t => t.Raw));
            }
        }
    }

    /// <summary>Steps that make a new kind of file: a chain has room for one.</summary>
    internal static IEnumerable<string> Outputs(IEnumerable<Want> wants) => wants.Select(w => w.Ids[0]).Where(id => id.StartsWith("to-", StringComparison.Ordinal) || id is "pdfimages" or "subtitles").Distinct();

    /// <summary>Does this step go against what the request says not to do? One way of making smaller stands for all.</summary>
    internal static bool Against(HashSet<string> against, string id)
    {
        string Family(string x) => x is "compress" or "vcompress" or "half" or "fithd" or "720p" or "messenger" || x.StartsWith("fit-", StringComparison.Ordinal) ? "smaller" : x.StartsWith("upscale", StringComparison.Ordinal) ? "bigger" : x is "meta" or "clean" ? "meta" : x is "to-srt" or "to-vtt" or "subtitles" ? "subs" : x;
        return against.Any(x => Family(x) == Family(id)) || against.Contains("to-") && id.StartsWith("to-", StringComparison.Ordinal);
    }

    // ---------- a plan somebody else made ----------

    /// <summary>The request names this size, and not as "by 5 MB" or "over 5 MB".</summary>
    internal static bool Says(string request, double mb) => Items(request).SelectMany(x => x.Tokens).Any(t => t.Word == W.Megabytes && t.Value == Number(mb));

    /// <summary>
    /// The words of the request that no step answers for. Each step comes with the words it was chosen for; a word counts when it is
    /// among them and the step can be what it means: "delete" is not done by a translation, whatever the model says.
    /// </summary>
    internal static List<string> Left(string request, IReadOnlyList<(string Id, string Words)> steps, IReadOnlyCollection<string> exts)
    {
        var items = Items(request);
        var covered = new HashSet<Token>();
        foreach (var (id, words) in steps)
        {
            var quote = Items(words).Select(x => x.Tokens.Select(t => t.Text).ToHashSet()).ToList();
            if (quote.Count == 0) continue;
            var all = quote.SelectMany(x => x).ToHashSet();
            // words nobody here knows are taken for one part of the request only, the one the quote is from
            var from = items.MaxBy(x => x.Tokens.Count(t => quote[0].Contains(t.Text))).Tokens;
            foreach (var t in items.SelectMany(x => x.Tokens)) if (all.Contains(t.Text) && (Does(t, id) ?? from?.Contains(t) == true)) covered.Add(t);
        }
        return [.. items.SelectMany(x => x.Tokens).Where(t => !(t.Word is W.Skip or W.The or W.To or W.From or W.By or W.With or W.Bit or W.Limit or W.Thing or W.Pic or W.Size || Light(t) || t.Word == W.Format && exts.Contains(t.Value!)) && !covered.Contains(t)).Select(t => t.Raw).Distinct()];

        static bool? Does(Token t, string id) => t.Word switch
        {
            W.Remove or W.No or W.Sans => t.Undone ? false : id is "cutout" or "meta" or "clean" or "mute" or "denoise" or "cleanvoice" or "vocals" or "trim" or "minify" or "blurfaces",
            W.Not or W.Hand or W.Or or W.More => false,
            W.Meta => id is "meta" or "clean", W.Bg => id == "cutout", W.Numbers => id == "pagenum", W.Rotate => id == "rotate", W.Split => id == "split", W.Zip => id is "zip" or "cbz" or "extract", W.Unzip => id is "extract" or "attachments",
            W.Merge or W.One => id is "merge" or "mergepdf" or "to-pdf" or "sheet" or "slideshow" or "cbz", W.Translate => id.StartsWith(Lang, StringComparison.Ordinal), W.Tongue => t.From || id == Lang + t.Value,
            W.Format => t.From || id == "to-" + t.Value, W.Megabytes => id.StartsWith("fit-", StringComparison.Ordinal),
            _ => t.Undone ? false : null,
        };
    }
    const string Lang = "translate-";

    static string ByHand(string word, Kind kind) => Regex.IsMatch(word, "^(crop|обр|кадр|kirp)") ? kind is Kind.Video or Kind.Audio ? "cutvideo" : "crop" : Regex.IsMatch(word, "^(sign|подпис|подпиш|imza)") ? "sign"
        : Regex.IsMatch(word, "^(password|парол|запарол|parol|sifre|lock|protect|encrypt|защит|зашифр|qoru|koru)") ? "lock" : Regex.IsMatch(word, "^(rename|переимен)") ? "rename" : Regex.IsMatch(word, "^(aloud|вслух|озвуч|ucadan|seslendir)") ? "speak" : word == "=watermark" ? "watermark" : word == "=idphoto" ? "idphoto" : word == "annotate" ? "annotate" : "adjust";

    static Token Read(string raw)
    {
        var shown = raw.TrimStart('=').Replace("_", "");
        if (raw.StartsWith("=mb", StringComparison.Ordinal)) { var v = raw[3..].Replace('_', '.'); return new(raw, v + " MB", W.Megabytes, v); }
        if (raw is not ("move" or "moves" or "wave" or "waves" or "words")) foreach (var (ext, rx) in Formats) if (rx.IsMatch(raw)) return new(raw, shown, W.Format, ext) { From = Regex.IsMatch(raw, "[dt][ea]n$") };
        foreach (var (code, rx) in Tongues) if (rx.IsMatch(raw)) return new(raw, shown, W.Tongue, code) { From = Regex.IsMatch(raw, "c[ae][dt][ea]n$") };
        if (TongueWord.IsMatch(raw)) return new(raw, shown, W.Skip, null);
        if (NotDone.Match(raw) is { Success: true } not) return Read(not.Groups["do"].Value == "boyut" ? "boyut_" : not.Groups["do"].Value) is { Word: { } done } ? new(raw, shown, done, null) { Undone = true } : new(raw, shown, null, null);
        foreach (var (w, rx) in Words) if (rx.IsMatch(raw)) return new(raw, shown, w, null);
        return new(raw, shown, null, null);
    }
}
