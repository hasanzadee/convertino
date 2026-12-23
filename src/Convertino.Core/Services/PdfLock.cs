using PdfSharp.Pdf.IO;

namespace Convertino.Services;

/// <summary>A password on a PDF (AES-256), and off again for whoever knows it. Nothing here guesses or goes around one.</summary>
public static class PdfLock
{
    public static bool Locked(IReadOnlyList<string> files) => files.All(f => PdfFacts.Of(f).Encrypted);

    public static string Lock(string src, string password)
    {
        if (password.Length == 0) throw new ArgumentException(L.En("The password is empty"));
        using var doc = PdfInk.Open(src);
        // one password for both: whoever opens it may also take it off again
        doc.SecuritySettings.UserPassword = password;
        doc.SecuritySettings.OwnerPassword = password;
        doc.SecurityHandler.SetEncryptionToV5(true);
        var dst = Paths.Beside(src, "pdf", "(locked)");
        doc.Save(dst);
        return dst;
    }

    public static string Unlock(string src, string password)
    {
        PdfSharp.Pdf.PdfDocument doc;
        try { doc = PdfReader.Open(src, password, PdfDocumentOpenMode.Modify); }
        catch (PdfReaderException ex)
        {
            Log.Error("unlock", ex);
            bool opens = false;
            try { using var d = PdfReader.Open(src, password, PdfDocumentOpenMode.Import); opens = true; } catch { }
            throw new IOException(opens ? L.En("This password only opens the PDF. Its author set another one for changes, and that one is needed here") : L.En("Wrong password"));
        }
        using (doc)
        {
            if (!doc.SecuritySettings.IsEncrypted && !PdfFacts.Of(src).Encrypted) throw new IOException(L.En("This PDF has no password"));
            doc.SecurityHandler.SetEncryptionToNoneAndResetPasswords();
            var dst = Paths.Beside(src, "pdf", "(unlocked)");
            doc.Save(dst);
            return dst;
        }
    }

    public static async Task Run(Job job, string password, bool on)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, job.Inputs.Count);
            var src = job.Inputs[i];
            job.Outputs.Add(await Task.Run(() => on ? Lock(src, password) : Unlock(src, password)));
        }
        job.Summary = on ? L.T("Opens only with the password now: there is no way back in without it") : L.T("Opens without a password now");
        job.Saved = 0;
    }
}
