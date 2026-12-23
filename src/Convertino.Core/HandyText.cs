using Convertino.Services;

namespace Convertino;

/// <summary>What the Rename, To phone and Shelf windows say: the same words in the WPF and the Avalonia ones.</summary>
public static class HandyText
{
    // ---------- rename ----------

    /// <summary>Buttons under the pattern: what they're called and what they put in.</summary>
    public static (string Label, string Token)[] Tokens =>
    [
        (L.T("Name"), "{name}"), (L.T("Counter"), "{n:2}"), (L.T("Date taken"), "{taken}"), (L.T("Date changed"), "{modified}"), (L.T("Folder"), "{folder}"), (L.T("Extension"), "{ext}"),
    ];

    public static (string Label, NameCase Case)[] Cases =>
        [(L.T("As is"), NameCase.Keep), ("abc", NameCase.Lower), ("ABC", NameCase.Upper), ("Abc Def", NameCase.Title), ("Abc def", NameCase.Sentence)];

    public static (string Label, NameCase Case)[] ExtCases => [(L.T("As is"), NameCase.Keep), (".jpg", NameCase.Lower), (".JPG", NameCase.Upper)];

    public static (string Label, RenameOrder Order)[] Orders =>
        [(L.T("As dropped"), RenameOrder.Given), (L.T("By name"), RenameOrder.Name), (L.T("By date"), RenameOrder.Date)];

    public static (string Text, bool Ok, bool Bad) Status(IReadOnlyList<RenameRow> plan)
    {
        int bad = plan.Count(r => r.Problem != null), n = plan.Count(r => r.Changes);
        if (bad > 0) return (L.N(bad, "{0} name can't be used: nothing is renamed until it's fixed", "{0} names can't be used: nothing is renamed until they're fixed"), false, true);
        if (n == 0) return (L.T("The names stay as they are"), false, false);
        return (L.N(n, "{0} file gets a new name", "{0} files get a new name"), true, false);
    }

    /// <summary>"Undo the last rename (12 files, 14:05)", or null when there's nothing to take back.</summary>
    public static string? Undo()
    {
        try
        {
            if (Renames.Last() is not { } u) return null;
            var when = u.When.Date == DateTime.Today ? u.When.ToString("t", L.Culture) : L.Date(u.When);
            return L.T("Undo the last rename ({0}, {1})", L.N(u.Count, "{0} file", "{0} files"), when);
        }
        catch (Exception ex) { Log.Error("rename journal", ex); return null; }
    }

    /// <summary>Take the last rename back; what to tell the user, and whether it went wrong.</summary>
    public static (string Text, bool Bad) DoUndo()
    {
        try
        {
            var (back, gone) = Renames.Undo();
            return (L.N(back, "{0} old name is back", "{0} old names are back") + (gone > 0 ? " · " + L.N(gone, "{0} file is gone", "{0} files are gone") : ""), false);
        }
        catch (Exception ex) { Log.Error("rename undo", ex); return (L.Saved(ex.Message), true); }
    }

    // ---------- phone ----------

    public static string PhoneTitle(bool files) => files ? L.T("To phone") : L.T("From a phone");
    public static string PhoneHow => L.T("Scan it with the phone's camera. The phone has to be on the same Wi-Fi network.");
    public static string PhoneOpen(bool files) => files
        ? L.T("Not encrypted: only use it on a network you trust. Only these files can be fetched, and only while this window is open.")
        : L.T("Not encrypted: only use it on a network you trust. It works only while this window is open.");
    public static string NoNetwork => L.T("This computer isn't on a network. Connect it to the phone's Wi-Fi and try again.");

    public static string PhoneStatus(PhoneShare s)
    {
        if (s.Closed) return L.T("Stopped: nobody has used it for {0} minutes", (int)PhoneShare.Quiet.TotalMinutes);
        var parts = new List<string>();
        if (s.Files.Count > 0) parts.Add(L.T("{0} of {1} fetched", s.Sent, s.Files.Count));
        if (s.Received.Count > 0) parts.Add(L.N(s.Received.Count, "{0} file received", "{0} files received"));
        if (parts.Count == 0) parts.Add(L.T("Waiting for the phone"));
        var left = s.Left;
        if (left < PhoneShare.Quiet - TimeSpan.FromSeconds(30)) parts.Add(L.T("stops in {0}", $"{(int)left.TotalMinutes}:{left.Seconds:00}"));
        return string.Join(" · ", parts);
    }

    /// <summary>What the job's card says once the window is closed; quiet when nothing was moved.</summary>
    public static void PhoneDone(Job job, PhoneShare? s)
    {
        int sent = s?.Sent ?? 0, received = s?.Received.Count ?? 0;
        if (sent == 0 && received == 0) { job.Silent = true; return; }
        job.Title = sent > 0 ? L.N(sent, "{0} file sent to the phone", "{0} files sent to the phone") : L.N(received, "{0} file received", "{0} files received");
        job.Summary = received > 0 ? L.T("Received files are in {0}", s!.ReceiveDir) : job.Inputs.Count == 1 ? Path.GetFileName(job.Inputs[0]) : L.T("the share is closed");
    }

    // ---------- shelf ----------

    public static string ShelfHint => L.T("Drop files here from any folder. They stay where they are: the shelf only remembers them.");
    public static string ShelfCount(int n) => n == 0 ? L.T("Empty") : L.N(n, "{0} file", "{0} files");
}
