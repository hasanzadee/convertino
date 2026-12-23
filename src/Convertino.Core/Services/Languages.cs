using System.Globalization;
using System.Text;

namespace Convertino.Services;

/// <summary>Language codes for translation: one spelling of each, its name in the language itself, and a guess at what a text is written in.</summary>
public static class Languages
{
    // code|own name|English name. Written out, not asked of the system: Linux without ICU data knows none, and the engines spell them all differently.
    const string Table = """
        af|Afrikaans|Afrikaans;am|አማርኛ|Amharic;ar|العربية|Arabic;as|অসমীয়া|Assamese;az|Azərbaycanca|Azerbaijani;ba|Башҡортса|Bashkir;be|Беларуская|Belarusian;bg|Български|Bulgarian
        bn|বাংলা|Bengali;bo|བོད་སྐད་|Tibetan;bs|Bosanski|Bosnian;ca|Català|Catalan;ceb|Cebuano|Cebuano;ckb|کوردیی ناوەندی|Kurdish (Sorani);co|Corsu|Corsican;cs|Čeština|Czech;cy|Cymraeg|Welsh
        da|Dansk|Danish;de|Deutsch|German;el|Ελληνικά|Greek;en|English|English;en-GB|English (UK)|British English;en-US|English (US)|American English;eo|Esperanto|Esperanto;es|Español|Spanish;es-419|Español (Latinoamérica)|Latin American Spanish
        et|Eesti|Estonian;eu|Euskara|Basque;fa|فارسی|Persian;fi|Suomi|Finnish;fr|Français|French;fr-CA|Français (Canada)|Canadian French;fy|Frysk|Frisian;ga|Gaeilge|Irish;gd|Gàidhlig|Scottish Gaelic;gl|Galego|Galician;gu|ગુજરાતી|Gujarati
        ha|Hausa|Hausa;haw|ʻŌlelo Hawaiʻi|Hawaiian;he|עברית|Hebrew;hi|हिन्दी|Hindi;hmn|Hmoob|Hmong;hr|Hrvatski|Croatian;ht|Kreyòl ayisyen|Haitian Creole;hu|Magyar|Hungarian;hy|Հայերեն|Armenian;id|Bahasa Indonesia|Indonesian;ig|Igbo|Igbo;is|Íslenska|Icelandic
        it|Italiano|Italian;ja|日本語|Japanese;jv|Basa Jawa|Javanese;ka|ქართული|Georgian;kk|Қазақ тілі|Kazakh;km|ខ្មែរ|Khmer;kn|ಕನ್ನಡ|Kannada;ko|한국어|Korean;ku|Kurdî|Kurdish (Kurmanji);ky|Кыргызча|Kyrgyz;la|Latina|Latin;lb|Lëtzebuergesch|Luxembourgish
        lo|ລາວ|Lao;lt|Lietuvių|Lithuanian;lv|Latviešu|Latvian;mg|Malagasy|Malagasy;mi|Māori|Maori;mk|Македонски|Macedonian;ml|മലയാളം|Malayalam;mn|Монгол|Mongolian;mr|मराठी|Marathi;ms|Bahasa Melayu|Malay;mt|Malti|Maltese;my|မြန်မာ|Burmese
        nb|Norsk bokmål|Norwegian Bokmål;ne|नेपाली|Nepali;nl|Nederlands|Dutch;ny|Chichewa|Chichewa;or|ଓଡ଼ିଆ|Odia;pa|ਪੰਜਾਬੀ|Punjabi;pl|Polski|Polish;ps|پښتو|Pashto;pt|Português|Portuguese;pt-BR|Português (Brasil)|Brazilian Portuguese;pt-PT|Português (Portugal)|European Portuguese
        ro|Română|Romanian;ru|Русский|Russian;rw|Kinyarwanda|Kinyarwanda;sd|سنڌي|Sindhi;si|සිංහල|Sinhala;sk|Slovenčina|Slovak;sl|Slovenščina|Slovenian;sm|Gagana Samoa|Samoan;sn|Shona|Shona;so|Soomaali|Somali;sq|Shqip|Albanian;sr|Српски|Serbian;st|Sesotho|Sesotho
        su|Basa Sunda|Sundanese;sv|Svenska|Swedish;sw|Kiswahili|Swahili;ta|தமிழ்|Tamil;te|తెలుగు|Telugu;tg|Тоҷикӣ|Tajik;th|ไทย|Thai;tk|Türkmençe|Turkmen;tl|Filipino|Filipino;tr|Türkçe|Turkish;tt|Татарча|Tatar;ug|ئۇيغۇرچە|Uyghur;uk|Українська|Ukrainian;ur|اردو|Urdu;uz|Oʻzbekcha|Uzbek
        vi|Tiếng Việt|Vietnamese;xh|isiXhosa|Xhosa;yi|ייִדיש|Yiddish;yo|Yorùbá|Yoruba;yue|粵語|Cantonese;zh|中文|Chinese;zh-Hans|简体中文|Simplified Chinese;zh-Hant|繁體中文|Traditional Chinese;zu|isiZulu|Zulu
        """;

    static readonly Dictionary<string, (string Own, string English)> Names = Table.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(r => r.Split('|')).ToDictionary(r => r[0], r => (r[1], r[2]), StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<string> All => Names.Keys;

    /// <summary>In the language itself; <paramref name="given"/> (what the engine calls it) for the ones not in the table.</summary>
    public static string Name(string code, string? given = null)
    {
        if (Names.TryGetValue(code, out var n)) return n.Own;
        if (!string.IsNullOrWhiteSpace(given)) return given;
        try { var c = CultureInfo.GetCultureInfo(code, predefinedOnly: true); if (c.NativeName.Length > 0 && !c.NativeName.Equals(code, StringComparison.OrdinalIgnoreCase)) return char.ToUpper(c.NativeName[0], c) + c.NativeName[1..]; }
        catch (CultureNotFoundException) { }
        return code;
    }

    public static string English(string code) => Names.TryGetValue(code, out var n) ? n.English : code;

    /// <summary>One spelling for each: "ZH-CN", "zh_Hans" and "zh-hans" are zh-Hans, "iw" is he, "no" is nb. Null: not a language code at all.</summary>
    public static string? Norm(string? code)
    {
        code = code?.Trim().Replace('_', '-');
        if (string.IsNullOrEmpty(code) || code.Length > 16 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || !char.IsAsciiLetter(code[0]) || code.Split('-')[0].Length is < 2 or > 3) return null;
        var l = code.ToLowerInvariant();
        switch (l)
        {
            case "zh-cn" or "zh-sg" or "zh-hans" or "zh-hans-cn": return "zh-Hans";
            case "zh-tw" or "zh-hk" or "zh-hant" or "zh-hant-tw" or "zt": return "zh-Hant";
            case "iw": return "he";
            case "jw": return "jv";
            case "no" or "nn" or "nb-no": return "nb";
            case "fil": return "tl";
            case "in": return "id";
            case "pb": return "pt-BR";
        }
        if (Names.Keys.FirstOrDefault(k => k.Equals(l, StringComparison.OrdinalIgnoreCase)) is { } known) return known;
        var parts = l.Split('-');
        return parts.Length == 1 ? l : string.Join('-', parts.Select((p, i) => i == 0 ? p : p.Length == 4 ? char.ToUpperInvariant(p[0]) + p[1..] : p.Length <= 3 ? p.ToUpperInvariant() : p));
    }

    /// <summary>What was typed, by code or by name in either language: "ru", "Russian", "русский".</summary>
    public static string? Find(string text)
    {
        text = text.Trim();
        foreach (var (code, n) in Names)
            if (code.Equals(text, StringComparison.OrdinalIgnoreCase) || n.Own.Equals(text, StringComparison.CurrentCultureIgnoreCase) || n.English.Equals(text, StringComparison.OrdinalIgnoreCase)) return code;
        return Norm(text);
    }

    /// <summary>"pt" for pt-BR; Chinese keeps its script, which is a different way of writing.</summary>
    public static string Base(string code) => code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? code : code.Split('-')[0];
    public static bool Same(string a, string b) => Base(a).Equals(Base(b), StringComparison.OrdinalIgnoreCase);

    public static bool Rtl(string code) => Base(code) is "ar" or "he" or "fa" or "ur" or "ug" or "ps" or "sd" or "yi" or "ckb" or "dv";

    /// <summary>Written without spaces between words.</summary>
    public static bool Unspaced(string code) => Base(code) is "ja" or "th" or "lo" or "km" or "my" or "yue" or "bo" || code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    /// <summary>A letter or sign of a script that puts no spaces between words (and Korean, which hangs its endings on foreign ones).</summary>
    public static bool Wide(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF' or >= '\u0E00' and <= '\u0EFF' or >= '\u1000' and <= '\u109F' or >= '\u1780' and <= '\u17FF';
    public static bool Wide(string s) => s.Count(Wide) * 3 > s.Length;

    /// <summary>Letters that join or stack: they come out wrong when a PDF is written letter by letter.</summary>
    public static bool Shaped(string code) => Rtl(code) || Base(code) is "hi" or "mr" or "ne" or "bn" or "as" or "gu" or "pa" or "or" or "ta" or "te" or "kn" or "ml" or "si" or "th" or "lo" or "km" or "my" or "bo" or "am";

    // ---------- what is this written in ----------

    // letters worth a lot of words, then the small words every page has
    static readonly (string Code, string Letters, string Words)[] Latin =
    [
        ("en", "", "the and of to in is that for it was with as are on be by this from have not or which you at but were they an has their"),
        ("az", "əƏ", "və bir bu ilə üçün olan daha ki də da onun kimi sonra edir olur çox ən hər ya idi amma isə görə deyil olaraq"),
        ("tr", "ğışĞİŞ", "ve bir bu için ile olan olarak daha çok gibi en ne kadar sonra değil ama ancak her olduğu tarafından veya ise üzere da de"),
        ("de", "ßüÜ", "der die und das den von zu mit ist im für auf ein eine nicht dem des sich als auch wird werden sind bei oder einer"),
        ("fr", "çœèêàù", "le la les et des en un une du est que pour dans qui par sur pas au plus ce avec sont il aux cette être"),
        ("es", "ñ¿¡", "de la que el en y los del se las por un para con una su al lo como más pero sus es este entre está fue"),
        ("pt", "ãõ", "de a o que e do da em um para com uma os no se na por mais as dos como mas ao das foi são não pela"),
        ("it", "", "di che e la il un per in una sono del non con si della come da le dei nel alla più anche gli ha questo delle è"),
        ("nl", "", "de het een van en in is dat op te zijn met voor niet aan er om ook als dan maar bij door worden deze naar"),
        ("pl", "łąęśżźćń", "i w na z do nie się że to jest o jak przez od po dla który oraz są tym ale za było może"),
        ("cs", "řěůť", "a v se na je že s z do o k ve pro za by ale jako po jsou které nebo byl jeho být"),
        ("sk", "ľĺŕôä", "a v sa na je že s z do o k vo pre za by ale ako po sú ktoré alebo bol jeho byť"),
        ("sl", "", "in je v na za se da so ki z s pa po ne od do kot tudi bi bil iz pri ali biti"),
        ("hr", "đ", "i u je na za se da su koji od s iz što kao ne ili bi bio nije te može tijekom biti također"),
        ("bs", "đ", "i u je na za se da su koji od s iz što kao ne ili bi bio nije te može tokom biti također historija uslov"),
        ("sq", "ë", "dhe në të një për me nga që është e i si nuk ka janë por më u do kjo ose"),
        ("ro", "șțăȘȚ", "și în de la a cu pe că din o un pentru este nu care mai se sunt au ca fi sau prin"),
        ("hu", "őűŐŰ", "a az és hogy nem egy is ez volt meg már csak de el mint vagy van ki azt még által"),
        ("fi", "äÄ", "ja on ei että se oli hän joka kun mutta ovat myös kuin tai sen ole jos voi niin mukaan"),
        ("et", "õäü", "ja on ei et see oli ta kui mis ka aga või selle kes olid nii ning oma mida pärast"),
        ("lv", "ģķļņēī", "un ir ar no par uz kas tas ka bet kā arī vai tika lai pēc viņš nav var pie"),
        ("lt", "ėųįūęą", "ir yra į kad su iš tai kaip bet ne buvo jis dėl taip arba po apie gali nuo šis"),
        ("sv", "åäö", "och att det i som en på är av för med den till inte har de om ett var men sig så från eller"),
        ("da", "æøå", "og at det i en af til er på med for den der ikke de som har et var om blev fra af hvad"),
        ("nb", "æøå", "og å det i en av til er på med for den ikke som har de et var om ble fra hva etter"),
        ("is", "ðþÐÞ", "og að í á er sem það var með til um en ekki við hann fyrir af eru hafa þetta"),
        ("ca", "", "de la i que el en a les per un una amb és del els no es al més són com va aquest però"),
        ("gl", "", "de a o que e do da en un para con unha os no se na por máis as dos como pero ao das foi non pola"),
        ("eu", "", "eta da ez bat du dira ere zen izan dute egin baina dago zuen beste hau edo den bere"),
        ("af", "", "die en van in is het dat nie op te met vir hy ’n was sy ook aan word deur of maar"),
        ("vi", "ơưđạảấầẩậắằẳẵặẹẻẽếềểễệỉịọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹ", "và của là có không được cho các một những trong với người này đã để khi từ như"),
        ("id", "", "yang dan di dengan untuk dari ini itu dalam pada tidak akan adalah ke oleh karena juga bisa bahwa atau mereka dapat"),
        ("ms", "", "yang dan di dengan untuk dari ini itu dalam pada tidak akan adalah ke oleh kerana juga boleh bahawa atau mereka ialah telah beliau"),
        ("tl", "", "ang ng sa na at mga ay ito para hindi ni siya kung may isang nila ko pero mula"),
    ];

    static readonly (string Code, string Letters, string Words)[] Cyrillic =
    [
        ("ru", "ыэЫЭё", "и в не на что с по как это из для к от а за он но его все или был также при быть"),
        ("uk", "іїєґІЇЄҐ", "і в не на що з та до як це для від за він але його або був також при у є"),
        ("be", "ўіЎ", "і у не на што з да як гэта для ад за ён але яго або быў таксама пры ў"),
        ("bg", "ъ", "и в не на че с се за от да е по са като но или беше също при това има които"),
        ("sr", "ђћљњџјЂЋЉЊЏЈ", "и у је на за се да су који од са из што као не или би био није"),
        ("mk", "ѓќѕјљњџЃЌЅ", "и во на за се да од со што како не или бил е ова"),
        ("kk", "әғқңөұүһіӘҒҚҢӨҰҮҺ", "және бұл бір мен үшін деп болып оның"),
        ("ky", "ңөүҢӨҮ", "жана бул бир үчүн менен деп болуп анын"),
        ("tt", "әҗңөүһӘҖҢӨҮҺ", "һәм бу бер белән өчен дип булып аның"),
        ("tg", "ғӣқӯҳҷҒӢҚӮҲҶ", "ва дар ин ба аз ки барои бо аст"),
        ("mn", "өүӨҮ", "нь байна юм гэж болон энэ бол"),
    ];

    static readonly (string Code, string Letters, string Words)[] Arabic =
    [
        ("ar", "ةىإأؤئ", "في من على إلى أن التي الذي هذا هذه عن مع كان ما لا أو كما"),
        ("fa", "پچژگی", "و در به از که این را با است برای آن یک خود تا بر شده"),
        ("ur", "ٹڈڑےںھہ", "کے کی میں ہے اور سے کا کو اس پر نے یہ ہیں ایک"),
        ("ug", "ۇۆۈۋېەھ", "ۋە بۇ بىر بىلەن ئۈچۈن"),
    ];

    /// <summary>Letters a language doesn't have at all: each one counts against it.</summary>
    static readonly Dictionary<string, string> Never = new()
    {
        ["tr"] = "əƏ", ["de"] = "õåəışğ", ["fi"] = "õüßß", ["sv"] = "õüßøæ", ["be"] = "иИщЩїєґқңү", ["uk"] = "ыэёўъқңү", ["ru"] = "іїєўђјљњћџәғқңөү", ["bg"] = "ыэёіїјѓќ", ["mk"] = "ъщыйь", ["sr"] = "ъщыйь", ["ar"] = "پچژگۇۆۈۋېەھ",
    };

    /// <summary>
    /// The most likely language of a text, from its script, its special letters and its small words; null when there's too little to go by.
    /// </summary>
    public static string? Guess(string text)
    {
        if (text.Length > 20_000) text = text[..20_000];
        int latin = 0, cyr = 0, arab = 0, kana = 0, han = 0, hangul = 0, all = 0, trad = 0, simp = 0;
        var other = new Dictionary<string, int>();
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            all++;
            if (c < 0x250 || c is >= '\u1E00' and < '\u1F00' || c == 'ə' || c == 'Ə') latin++;
            else if (c is >= '\u0400' and < '\u0530') cyr++;
            else if (c is >= '\u0600' and < '\u0780' or >= '\uFB50' and < '\uFF00') arab++;
            else if (c is >= '\u3040' and < '\u3100') kana++;
            else if (c is >= '\u4E00' and < '\uA000')
            {
                han++;
                if ("這個們來時會說對學國過開關後發應讓給與為點頭實現體經當無從還進動問題間東車長門見電話語請謝認識買賣書寫聽聲歡樂愛錢銀錯鐘鐵陽陰隊難雲風飛馬鳥魚黃齊龍龜".Contains(c)) trad++;
                else if ("这个们来时会说对学国过开关后发应让给与为点头实现体经当无从还进动问题间东车长门见电话语请谢认识买卖书写听声欢乐爱钱银错钟铁阳阴队难云风飞马鸟鱼黄齐龙龟".Contains(c)) simp++;
            }
            else if (c is >= '\uAC00' and < '\uD7B0') hangul++;
            else
            {
                var s = c switch
                {
                    >= '\u0370' and < '\u0400' or >= '\u1F00' and < '\u2000' => "el", >= '\u0590' and < '\u0600' => "he", >= '\u0530' and < '\u0590' => "hy", >= '\u10A0' and < '\u1100' => "ka",
                    >= '\u0900' and < '\u0980' => "hi", >= '\u0980' and < '\u0A00' => "bn", >= '\u0A00' and < '\u0A80' => "pa", >= '\u0A80' and < '\u0B00' => "gu", >= '\u0B00' and < '\u0B80' => "or",
                    >= '\u0B80' and < '\u0C00' => "ta", >= '\u0C00' and < '\u0C80' => "te", >= '\u0C80' and < '\u0D00' => "kn", >= '\u0D00' and < '\u0D80' => "ml", >= '\u0D80' and < '\u0E00' => "si",
                    >= '\u0E00' and < '\u0E80' => "th", >= '\u0E80' and < '\u0F00' => "lo", >= '\u1000' and < '\u10A0' => "my", >= '\u1200' and < '\u1380' => "am", >= '\u1780' and < '\u1800' => "km", _ => "",
                };
                if (s.Length > 0) other[s] = other.GetValueOrDefault(s) + 1;
            }
        }
        if (all < 2) return null;
        int best = new[] { latin, cyr, arab, kana + han, hangul, other.Count > 0 ? other.Values.Max() : 0 }.Max();
        if (best == kana + han) return kana * 20 > han ? "ja" : han == 0 ? null : trad > simp ? "zh-Hant" : "zh-Hans";
        if (best == hangul) return "ko";
        if (best == latin) return Vote(text, Latin, 1);
        if (best == cyr) return Vote(text, Cyrillic, 1) ?? "ru";
        if (best == arab) return Vote(text, Arabic, 1) ?? "ar";
        var script = other.MaxBy(k => k.Value).Key;
        return script == "hi" && (text.Contains('ळ') || $" {text} ".Contains(" आहे")) ? "mr" : script;
    }

    static string? Vote(string text, (string Code, string Letters, string Words)[] table, double least)
    {
        var words = new Dictionary<string, int>(StringComparer.Ordinal);
        var letters = new Dictionary<char, int>();
        var w = new StringBuilder();
        int count = 0;
        foreach (var c in text.Append(' '))
        {
            if (char.IsLetter(c) || c is '’' or '\u0301') { w.Append(c == 'İ' ? 'i' : char.ToLowerInvariant(c)); if (c > 127) letters[c] = letters.GetValueOrDefault(c) + 1; continue; }
            if (w.Length > 0) { var k = w.ToString(); words[k] = words.GetValueOrDefault(k) + 1; count++; w.Clear(); }
        }
        if (count == 0) return null;
        string? best = null;
        double top = 0;
        foreach (var (code, own, small) in table)
        {
            var list = small.Split(' ');
            double score = 0;
            foreach (var x in list) if (words.TryGetValue(x, out int n)) score += n * (x.Length == 1 ? .5 : 1);
            score *= 24.0 / Math.Max(16, list.Length);
            foreach (var c in own) if (letters.TryGetValue(c, out int n)) score += n * (own.Length <= 3 ? 1.5 : .6);
            if (Never.TryGetValue(code, out var not)) foreach (var c in not) if (letters.TryGetValue(c, out int n)) score -= n;
            if (score > top) { top = score; best = code; }
        }
        return top >= least && top / count > .04 ? best : null;
    }
}
