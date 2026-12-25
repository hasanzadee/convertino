using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// English spelling to sounds, in the alphabet of misaki (Apache-2.0): its two dictionaries first, then the endings -s, -ed,
/// -ing, words made of two, and rules for the rest. The usual way, eSpeak, is GPL and stays out.
/// </summary>
public sealed partial class EnglishSounds
{
    readonly Dictionary<string, JsonElement> _gold, _silver;
    readonly bool _british;

    public EnglishSounds(string gold, string silver, bool british) => (_gold, _silver, _british) = (Load(gold), Load(silver), british);

    static Dictionary<string, JsonElement> Load(string path)
    {
        using var f = File.OpenRead(path);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(f)!;
    }

    const string Vowels = "AIOQWYaiuæɑɒɔəɛɜɪʊʌᵻ", Taus = "AIOWYiuæɑəɛɪɹʊʌ";
    static readonly HashSet<string> BeforeVerb = ["to", "i", "you", "we", "they", "will", "would", "can", "could", "should", "must", "may", "might", "shall", "don't", "didn't", "doesn't", "won't", "can't", "couldn't", "wouldn't", "let's", "who", "not"];
    static readonly HashSet<string> BeforeNoun = ["the", "a", "an", "this", "that", "my", "your", "his", "her", "its", "our", "their", "of", "in", "no", "some", "any", "each", "every"];
    static readonly HashSet<string> BeforeDone = ["have", "has", "had", "was", "were", "been", "be", "is", "are", "i've", "we've", "they've", "you've", "he'd", "she'd", "having"];

    [GeneratedRegex(@"[A-Za-z]+(?:'[A-Za-z]+)*'?|[,.!?;:—…""()]|–|-+|\s+")] private static partial Regex Part();

    public string Of(string text)
    {
        // é as e: the dictionaries know "cafe"
        text = string.Concat(text.Replace("...", "…").Normalize(NormalizationForm.FormD).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Replace("ß", "ss").Replace("æ", "ae").Replace("ø", "o").Replace("ł", "l").Replace("ı", "i").Replace("đ", "d");
        var parts = Part().Matches(text).Select(m => m.Value).ToList();
        var said = new string[parts.Count];
        bool? vowel = null;   // does the next word begin with one: "the" and "to" depend on it
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            var p = parts[i];
            if (char.IsLetter(p[0]))
            {
                string? before = Near(i, -1), after = Near(i, 1);
                said[i] = Word(p, before, after, vowel);
                vowel = said[i].FirstOrDefault(c => char.IsLetter(c) && c is not ('ˈ' or 'ˌ')) is var f and not '\0' ? Vowels.Contains(f) || f == 'ɐ' : null;
            }
            else if (char.IsWhiteSpace(p[0]) || p == "-") said[i] = " ";
            else { said[i] = p is "–" || p[0] == '-' ? "—" : p; if (p is not ("(" or ")" or "\"")) vowel = null; }
        }
        return Regex.Replace(string.Concat(said), " {2,}", " ").Trim();

        string? Near(int i, int step)
        {
            for (i += step; i >= 0 && i < parts.Count; i += step)
                if (char.IsLetter(parts[i][0])) return parts[i].ToLowerInvariant();
                else if (!char.IsWhiteSpace(parts[i][0]) && parts[i] != "-") return null;
            return null;
        }
    }

    string Word(string w, string? before, string? after, bool? vowel)
    {
        switch (w.ToLowerInvariant())
        {
            case "a" when w == "a" || before == null: return "ɐ";
            case "an": return "ɐn";
            case "i" when w == "I": return "ˌI";
            case "to": return vowel switch { null => "tu", true => "tʊ", _ => "tə" };
            case "the": return vowel == true ? "ði" : "ðə";
            case "in": return vowel == null ? "ˈɪn" : "ɪn";
            case "am" when w == "am" && vowel != null: return "ɐm";
            case "used" when after == "to": return "jˈust";
        }
        w = w.EndsWith('\'') && !w.EndsWith("s'", StringComparison.Ordinal) ? w[..^1] : w;
        var use = before == null ? null : BeforeVerb.Contains(before) ? "VERB" : BeforeDone.Contains(before) ? "VBN" : BeforeNoun.Contains(before) ? "NOUN" : null;
        bool shout = w.Length > 1 && w == w.ToUpperInvariant();
        double? stress = w == w.ToLowerInvariant() ? null : shout ? 2 : .5;
        if (Known(w, use, vowel) is { } exact) return Stress(exact, stress);
        var l = w.ToLowerInvariant();
        if (shout && l.Length <= 5 && (Known(l, use, vowel) == null || l.Length <= 3)) return Letters(l);
        return Stress(Known(l, use, vowel) ?? Known(char.ToUpperInvariant(l[0]) + l[1..], use, vowel) ?? Endings(l, use, vowel) ?? Joined(l) ?? Rules(l), stress);
    }

    string? Known(string w, string? use, bool? vowel = false)
    {
        if (_gold.TryGetValue(w, out var g))
        {
            if (g.ValueKind == JsonValueKind.String) return g.GetString();
            string? One(string key) => g.TryGetProperty(key, out var v) ? v.GetString() : null;
            return (vowel == null ? One("None") : null) ?? (use == null ? null : One(use) ?? (use == "VBN" ? One("VBD") : null)) ?? One("DEFAULT");
        }
        return _silver.TryGetValue(w, out var s) ? s.GetString() : null;
    }

    string? Endings(string w, string? use, bool? vowel)
    {
        string? K(string stem) => stem.Length < 2 ? null : Known(stem, use, vowel) ?? Known(char.ToUpperInvariant(stem[0]) + stem[1..], use, vowel);
        if (w.EndsWith("s'", StringComparison.Ordinal)) return K(w[..^1]) ?? Endings(w[..^1], use, vowel);
        if (w.Length > 2 && w[^1] == 's' && !w.EndsWith("ss", StringComparison.Ordinal))
        {
            var stem = K(w[..^1]) ?? (w.EndsWith("'s", StringComparison.Ordinal) ? K(w[..^2]) ?? Endings(w[..^2], use, vowel) ?? Joined(w[..^2]) ?? Rules(w[..^2]) : null)
                ?? (w.Length > 4 && w.EndsWith("ies", StringComparison.Ordinal) ? K(w[..^3] + "y") : null) ?? (w.Length > 4 && w.EndsWith("es", StringComparison.Ordinal) ? K(w[..^2]) : null)
                ?? (w.Length > 5 ? Endings(w[..^1], use, vowel) : null);
            if (stem is { Length: > 0 }) return stem + ("ptkfθ".Contains(stem[^1]) ? "s" : "szʃʒʧʤ".Contains(stem[^1]) ? (_british ? "ɪz" : "ᵻz") : "z");
        }
        if (w.Length > 3 && w.EndsWith("ed", StringComparison.Ordinal))
        {
            var stem = K(w[..^1]) ?? K(w[..^2]) ?? (w.EndsWith("ied", StringComparison.Ordinal) ? K(w[..^3] + "y") : null) ?? (w.Length > 5 && w[^3] == w[^4] ? K(w[..^3]) : null);
            if (stem is { Length: > 1 })
                return "pkfθʃsʧ".Contains(stem[^1]) ? stem + "t" : stem[^1] == 'd' ? stem + (_british ? "ɪd" : "ᵻd") : stem[^1] != 't' ? stem + "d" : _british ? stem + "ɪd" : Taus.Contains(stem[^2]) ? stem[..^1] + "ɾᵻd" : stem + "ᵻd";
        }
        if (w.Length > 4 && w.EndsWith("ing", StringComparison.Ordinal))
        {
            var stem = K(w[..^3]) ?? K(w[..^3] + "e") ?? (w.Length > 6 && w[^4] == w[^5] ? K(w[..^4]) : null);
            if (stem is { Length: > 1 }) return !_british && stem[^1] == 't' && Taus.Contains(stem[^2]) ? stem[..^1] + "ɾɪŋ" : stem + "ɪŋ";
        }
        foreach (var (end, sound) in Suffixes)
            if (w.Length > end.Length + 2 && w.EndsWith(end, StringComparison.Ordinal) && (K(w[..^end.Length]) ?? K(w[..^end.Length] + "e") ?? (w[^(end.Length + 1)] == 'i' ? K(w[..^(end.Length + 1)] + "y") : null)) is { } s) return s + (_british && sound.EndsWith("əɹ", StringComparison.Ordinal) ? sound[..^1] : sound);
        foreach (var (start, sound) in Prefixes)
            if (w.Length > start.Length + 2 && w.StartsWith(start, StringComparison.Ordinal) && (K(w[start.Length..].TrimStart('-')) ?? Endings(w[start.Length..], use, vowel)) is { } s) return sound + s;
        return null;
    }

    static readonly (string, string)[] Suffixes = [("lessness", "ləsnəs"), ("fulness", "fᵊlnəs"), ("ness", "nəs"), ("less", "ləs"), ("ful", "fᵊl"), ("ment", "mənt"), ("ship", "ʃˌɪp"), ("like", "lˌIk"), ("ly", "li"), ("able", "əbᵊl"), ("er", "əɹ"), ("est", "əst"), ("ish", "ɪʃ"), ("y", "i")];
    static readonly (string, string)[] Prefixes = [("under", "ˌʌndəɹ"), ("over", "ˌOvəɹ"), ("inter", "ˌɪntəɹ"), ("super", "sˌupəɹ"), ("multi", "mˌʌlti"), ("micro", "mˌIkɹO"), ("anti", "ˌænti"), ("non", "nˌɑn"), ("un", "ˌʌn"), ("re", "ɹˌi"), ("pre", "pɹˌi"), ("mis", "mˌɪs"), ("dis", "dˌɪs"), ("de", "dˌi"), ("co", "kˌO")];

    /// <summary>"screenshot" is screen and shot: the second one keeps a lighter stress.</summary>
    string? Joined(string w)
    {
        for (int cut = w.Length - 3; cut >= 3; cut--)
            if (Known(w[..cut], null) is { } a && Known(w[cut..], null) is { } b) return a + b.Replace("ˌ", "").Replace('ˈ', 'ˌ');
        return null;
    }

    string Letters(string w)
    {
        var s = string.Concat(w.Where(char.IsAsciiLetter).Select(c => Known(char.ToUpperInvariant(c).ToString(), null))).Replace('ˈ', 'ˌ');
        int last = s.LastIndexOf('ˌ');
        return last < 0 ? s : s[..last] + "ˈ" + s[(last + 1)..];
    }

    static string Stress(string ps, double? stress)
    {
        bool one = ps.Contains('ˈ'), two = ps.Contains('ˌ');
        if (stress is null || one) return ps;
        if (two) return stress >= 1 ? ps.Replace('ˌ', 'ˈ') : ps;
        int v = ps.IndexOfAny(Vowels.ToCharArray());
        return v < 0 ? ps : ps[..v] + (stress > 1 ? "ˈ" : "ˌ") + ps[v..];
    }

    // letters to sounds, the longest first; an upper-case letter in a sound is one of misaki's diphthongs
    static readonly (string, string)[] Spelled =
    [
        ("tion", "ʃən"), ("sion", "ʒən"), ("cious", "ʃəs"), ("tious", "ʃəs"), ("ture", "ʧəɹ"), ("ough", "O"), ("augh", "ɔ"), ("eigh", "A"), ("igh", "I"), ("tch", "ʧ"), ("dge", "ʤ"), ("sch", "sk"), ("eau", "O"), ("ous", "əs"), ("air", "ɛɹ"), ("ear", "ɪɹ"), ("eer", "ɪɹ"), ("our", "ɔɹ"), ("oor", "ɔɹ"),
        ("sh", "ʃ"), ("ch", "ʧ"), ("th", "θ"), ("ph", "f"), ("wh", "w"), ("ck", "k"), ("ng", "ŋ"), ("nk", "ŋk"), ("qu", "kw"), ("kn", "n"), ("wr", "ɹ"), ("gh", "ɡ"), ("rh", "ɹ"), ("ps", "ps"), ("oo", "u"), ("ee", "i"), ("ea", "i"), ("ai", "A"), ("ay", "A"), ("ei", "A"), ("ey", "i"), ("oa", "O"), ("oe", "O"), ("ow", "O"), ("ou", "W"), ("oi", "Y"), ("oy", "Y"), ("au", "ɔ"), ("aw", "ɔ"), ("ew", "u"), ("ue", "u"), ("ui", "u"), ("ie", "i"),
        ("ar", "ɑɹ"), ("er", "əɹ"), ("ir", "ɜɹ"), ("or", "ɔɹ"), ("ur", "ɜɹ"), ("ce", "sɛ"), ("ci", "sɪ"), ("cy", "si"), ("ge", "ʤɛ"), ("gi", "ʤɪ"), ("gy", "ʤi"), ("bb", "b"), ("cc", "k"), ("dd", "d"), ("ff", "f"), ("gg", "ɡ"), ("ll", "l"), ("mm", "m"), ("nn", "n"), ("pp", "p"), ("rr", "ɹ"), ("ss", "s"), ("tt", "t"), ("zz", "z"),
        ("a", "æ"), ("b", "b"), ("c", "k"), ("d", "d"), ("e", "ɛ"), ("f", "f"), ("g", "ɡ"), ("h", "h"), ("i", "ɪ"), ("j", "ʤ"), ("k", "k"), ("l", "l"), ("m", "m"), ("n", "n"), ("o", "ɑ"), ("p", "p"), ("q", "k"), ("r", "ɹ"), ("s", "s"), ("t", "t"), ("u", "ʌ"), ("v", "v"), ("w", "w"), ("x", "ks"), ("y", "ɪ"), ("z", "z"),
    ];

    /// <summary>A name or a made-up word: read by the letters, the first syllable stressed.</summary>
    string Rules(string w)
    {
        w = w.Replace("'", "");
        if (!w.Any(c => "aeiouy".Contains(c))) return Letters(w);
        var sb = new StringBuilder();
        bool silent = w.Length > 3 && w[^1] == 'e' && !"aeiou".Contains(w[^2]);
        int end = silent ? w.Length - 1 : w.Length;
        for (int i = 0; i < end;)
        {
            // make, hope, fine: the vowel before the silent e is long
            if (silent && i == w.Length - 3 && "aeiou".IndexOf(w[i]) is var k and >= 0 && w[^2] is not ('x' or 'w')) { sb.Append((string[])["A", "i", "I", "O", "u"] is var longer ? longer[k] : ""); i++; continue; }
            if (i == w.Length - 1 && w[i] is 'a' or 'i' or 'o' or 'u' or 'y' && i == w.Length - 1 && i > 0) { sb.Append(w[i] switch { 'a' => "ə", 'o' => "O", 'u' => "u", _ => "i" }); i++; continue; }
            if (silent && i == w.Length - 2 && w[i] is 'c' or 'g' && i == w.Length - 2 && silent) { sb.Append(w[i] == 'c' ? "s" : "ʤ"); i++; continue; }
            var (from, to) = Spelled.First(p => string.CompareOrdinal(w, i, p.Item1, 0, p.Item1.Length) == 0 && i + p.Item1.Length <= end);
            sb.Append(to); i += from.Length;
        }
        var s = sb.ToString();
        if (_british) s = Regex.Replace(s, $"ɹ(?![{Vowels}])", "").Replace("O", "Q");
        int v = s.IndexOfAny(Vowels.ToCharArray());
        return v < 0 ? s : s[..v] + "ˈ" + s[v..];
    }
}

/// <summary>Turkish is written as it is spoken: letters to the sounds the voice knows, with the stress each word carries.</summary>
public static class TurkishSounds
{
    static readonly string[] Symbols = ["<pad>", "<bos>", "<eos>", "<sp>", "<unk>", ",", ".", "?", "!", ";", ":", "…", "p", "b", "t", "d", "k", "ɡ", "c", "ɟ", "f", "v", "s", "z", "ʃ", "ʒ", "h", "m", "n", "l", "ɫ", "r", "j", "tʃ", "dʒ", "a", "e", "i", "o", "u", "y", "ø", "ɯ", "aː", "eː", "iː", "oː", "uː", "yː", "øː", "ɯː"];
    static readonly Dictionary<string, long> Id = Symbols.Select((s, i) => (s, i)).ToDictionary(x => x.s, x => (long)x.i);
    static readonly HashSet<string> Light = ["ve", "de", "da", "ki", "mi", "mı", "mu", "mü", "ile", "ise", "bir", "bu", "şu", "o"];
    static bool Vowel(char c) => "aeıioöuüâîû".Contains(c);
    static bool Front(char c) => "eiöüâîû".Contains(c);

    public static (long[] Ids, long[] Stress) Of(string text)
    {
        var ids = new List<long> { Id["<bos>"] };
        var stress = new List<long> { 0 };
        void Put(string s, bool on = false) { ids.Add(Id[s]); stress.Add(on ? 1 : 0); }
        text = text.Replace("...", "…").Replace('I', 'ı').Replace('İ', 'i').ToLowerInvariant();
        bool space = false, any = false;
        foreach (Match m in Regex.Matches(text, @"\p{L}+|[,.?!;:…]|[-–—()]"))
        {
            if (!char.IsLetter(m.Value[0]))
            {
                if (any && ids[^1] is < 5 or > 11) Put(m.Value[0] is '-' or '–' or '—' or '(' or ')' ? "," : m.Value);
                space = true;
                continue;
            }
            if (space || any) { if (any && ids[^1] is < 5 or > 11) Put("<sp>"); }
            Word(m.Value, Put);
            any = true;
        }
        Put("<eos>");
        return ([.. ids], [.. stress]);
    }

    /// <summary>For tests: readable, a stressed vowel with its mark.</summary>
    internal static string Show(string text) => Of(text) is var (ids, on) ? string.Concat(ids.Select((id, i) => id is 1 or 2 ? "" : id == 3 ? " " : (on[i] == 1 ? "ˈ" : "") + Symbols[id])) : "";

    static void Word(string raw, Action<string, bool> put)
    {
        var w = string.Concat(raw.Select(c => c is 'ç' or 'ğ' or 'ı' or 'ö' or 'ş' or 'ü' or 'â' or 'î' or 'û' ? c.ToString() : c == 'ə' ? "e" : string.Concat(c.ToString().Normalize(NormalizationForm.FormD).Where(x => x is >= 'a' and <= 'z')))).Replace("x", "ks").Replace('q', 'k').Replace('w', 'v');
        var vowels = Enumerable.Range(0, w.Length).Where(i => Vowel(w[i])).ToList();
        int on = vowels.Count == 0 || Light.Contains(raw) ? -1 : vowels[^1];
        if (w.StartsWith("istanbul", StringComparison.Ordinal)) on = 3; else if (w.StartsWith("ankara", StringComparison.Ordinal) || w.StartsWith("türkiye", StringComparison.Ordinal)) on = w[0] == 'a' ? 0 : 1;
        // geliyor, geliyorum, geliyorlar: the syllable before -yor; gelmiyor too
        if (Regex.Match(w, "[ıiuü]yor(?:um|sun|uz|sunuz|lar|du|dum|dun|duk|dunuz|lardı|muş)?$") is { Success: true } y && vowels.Count > 2) on = y.Index;
        // -ken, -ca, -le, -dir and the question don't take the stress; -ma- before a tense throws it back
        else if (vowels.Count > 2 && Regex.Match(w, "(?:ken|[cç][ae]|yl[ae]|[dt][ıiuü]r)$") is { Success: true } e && vowels.LastOrDefault(v => v < e.Index, -1) is var b and >= 0) on = b;
        else if (vowels.Count > 2 && Regex.Match(w, "m[ae](?:d[ıi](?:m|n|k|lar|ler|nız|niz)?|m[ıi]ş(?:t[ıi])?|s[ıi]n(?:lar|ler)?|y[ıi]n)$") is { Success: true } n && vowels.LastOrDefault(v => v < n.Index, -1) is var a and >= 0) on = a;
        for (int i = 0; i < w.Length; i++)
        {
            char c = w[i], next = i + 1 < w.Length ? w[i + 1] : '\0';
            if (Vowel(c))
            {
                var s = c switch { 'ı' => "ɯ", 'ö' => "ø", 'ü' => "y", 'â' => "a", 'î' => "i", 'û' => "u", _ => c.ToString() };
                bool longer = c is 'â' or 'î' or 'û', lit = i == on;
                // değil, eğer: after an e it is a y
                if (c == 'e' && next == 'ğ' && i + 2 < w.Length && Vowel(w[i + 2])) { put("e", lit); put("j", false); i++; continue; }
                // soft g is no sound of its own: the vowel before it grows, and swallows the same one after it
                while (next == 'ğ')
                {
                    longer = true; i++; next = i + 1 < w.Length ? w[i + 1] : '\0';
                    if (next == c) { i++; lit |= i == on; next = i + 1 < w.Length ? w[i + 1] : '\0'; } else break;
                }
                put(s + (longer ? "ː" : ""), lit);
                continue;
            }
            char near = Vowel(next) ? next : i > 0 && Vowel(w[i - 1]) ? w[i - 1] : next == '\0' ? 'a' : w.Skip(i).FirstOrDefault(Vowel, 'a');
            put(c switch
            {
                'g' => Front(near) ? "ɟ" : "ɡ", 'l' => Front(near) ? "l" : "ɫ", 'c' => "dʒ", 'ç' => "tʃ", 'ş' => "ʃ", 'j' => "ʒ", 'y' => "j", 'ğ' => "ɡ", _ => c.ToString(),
            }, false);
        }
    }
}
