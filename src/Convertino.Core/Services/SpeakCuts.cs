using System.Globalization;

namespace Convertino.Services;

/// <summary>A paragraph in pieces an engine can take, cut where a voice would breathe. Every character lands in exactly one piece.</summary>
public static class SpeakCuts
{
    public static IEnumerable<string> Of(string text, int most)
    {
        int from = 0, to = 0;
        foreach (var s in Sentences.Of(text).SelectMany(s => Shorter(s, most)))
        {
            if (to > from && to + s.Length - from > most) { yield return text[from..to]; from = to; }
            to += s.Length;
        }
        if (to > from) yield return text[from..to];
    }

    /// <summary>A sentence longer than the engine takes: at a semicolon, a comma, a space, and only a "word" without end inside it.</summary>
    static IEnumerable<string> Shorter(string s, int most)
    {
        while (s.Length > most)
        {
            int cut = Last(s, most, c => c is ';' or ':' or '—' or '–' or '；' or '：');
            if (cut < most / 3) cut = Last(s, most, c => c is ',' or ')' or '，' or '、' or '،');
            if (cut < most / 3) cut = Last(s, most, char.IsWhiteSpace);
            if (cut <= 0) cut = Whole(s, most);
            yield return s[..cut];
            s = s[cut..];
        }
        if (s.Length > 0) yield return s;
    }

    /// <summary>Just after the last such character that a space follows (or that is one).</summary>
    static int Last(string s, int most, Func<char, bool> at)
    {
        for (int i = most - 1; i > 0; i--)
            if (at(s[i]) && (char.IsWhiteSpace(s[i]) || i + 1 >= s.Length || char.IsWhiteSpace(s[i + 1]) || Languages.Wide(s[i + 1]))) return i + 1;
        return 0;
    }

    /// <summary>Never through an emoji or a letter with its accents.</summary>
    static int Whole(string s, int most)
    {
        int at = 0;
        while (at < s.Length)
        {
            int n = StringInfo.GetNextTextElementLength(s, at);
            if (at + n > most) break;
            at += n;
        }
        return at > 0 ? at : Math.Min(most, s.Length);
    }
}
