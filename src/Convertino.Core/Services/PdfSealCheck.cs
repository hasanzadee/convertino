using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Convertino.Services.RawPdf;

namespace Convertino.Services;

/// <summary>
/// Judging signatures. The rule throughout: whatever isn't understood completely counts against "valid". A signature is good only
/// when its bytes are exactly the ones of this file, everything appended later is known to be harmless, and this computer trusts
/// who signed; each of these is said separately, as is what wasn't looked at.
/// </summary>
public static partial class Seals
{
    public enum Verdict { Good, Unconfirmed, Changed, Broken, Unknown }
    public enum Tone { Good, Note, Warning, Bad }

    public sealed class Seal
    {
        public string Name { get; internal set; } = "";
        /// <summary>By their certificate, not by what the file claims.</summary>
        public string Signer { get; internal set; } = "";
        public Verdict Verdict { get; internal set; } = Verdict.Unknown;
        public string Headline => Verdict switch
        {
            Verdict.Good => L.T("Valid: not changed since it was signed, and the signer is known to this computer"),
            Verdict.Unconfirmed => L.T("Not changed since it was signed, but who signed it isn't confirmed"),
            Verdict.Changed => L.T("The document was changed after it was signed"),
            Verdict.Broken => L.T("Broken: this isn't what was signed"),
            _ => L.T("This signature couldn't be checked"),
        };
        /// <summary>What was looked at and what came out, one sentence each.</summary>
        public List<(Tone Tone, string Text)> Lines { get; } = [];
        internal int From, To, End;
        internal bool Intact, Trusted, Clock;
        internal int Page = -1;
        /// <summary>See <see cref="Seals.Allowed"/>.</summary>
        internal int Allowed;
        internal Ref? Field;
        internal void Say(Tone t, string s) => Lines.Add((t, s));
    }

    /// <summary>What was found, as a text file beside the document.</summary>
    public static void Save(Job job, IReadOnlyList<Seal> seals)
    {
        var src = job.Inputs[0];
        var dst = Paths.Beside(src, "txt", "(signatures)");
        File.WriteAllText(dst, $"{Path.GetFileName(src)}\n{DateTime.Now.ToString("g", L.Culture)}\n\n" + string.Join("\n\n", seals.Select(Report)) + "\n");
        job.Outputs.Add(dst);
        job.Saved = 0;
    }

    /// <summary>One signature as plain text.</summary>
    public static string Report(Seal s) => $"{(s.Signer.Length > 0 ? s.Signer : "?")} [{s.Name}]\n  {s.Headline}\n" + string.Join("\n", s.Lines.Select(l => $"  {l.Tone switch { Tone.Good => "+", Tone.Bad => "!", Tone.Warning => "!", _ => "-" }} {l.Text}"));

    public static List<Seal> CheckFile(string path, string? password = null, bool online = false, CancellationToken ct = default)
    {
        if (new FileInfo(path).Length > 0x7fff_0000) throw new IOException(L.En("PDFs over 2 GB aren't supported here"));
        return Check(File.ReadAllBytes(path), password, online, ct);
    }

    /// <summary>
    /// Whom a check of revocation would ask: the addresses written into the certificates. Nobody else is asked, as missing
    /// certificates aren't downloaded.
    /// </summary>
    public static List<string> Hosts(string path, string? password = null)
    {
        var hosts = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var d = Open(path, password);
        foreach (var f in Fields(d))
            if (f.V != null && d.Get(f.V.At("Contents")) is Str s)
                try
                {
                    var cms = new SignedCms();
                    cms.Decode(Exact(s.Bytes, out _));
                    var all = cms.Certificates;
                    if (cms.SignerInfos.Count > 0 && cms.SignerInfos[0].Certificate is { } signer)
                    {
                        // some of the chain may come from this computer
                        using var chain = new X509Chain();
                        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                        chain.ChainPolicy.DisableCertificateDownloads = true;
                        chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
                        chain.Build(signer);
                        foreach (var e in chain.ChainElements) all.Add(e.Certificate);
                    }
                    foreach (var c in all)
                        foreach (var x in c.Extensions.Where(x => x.Oid?.Value is "2.5.29.31" or "1.3.6.1.5.5.7.1.1"))
                            foreach (Match m in Regex.Matches(System.Text.Encoding.Latin1.GetString(x.RawData), @"(?:https?|ldap)://([A-Za-z0-9.\-]+)")) hosts.Add(m.Groups[1].Value);
                }
                catch (Exception ex) when (ex is CryptographicException or AsnContentException) { }
        return [.. hosts];
    }

    /// <summary>The certificate message without the zeros it is padded with.</summary>
    static ReadOnlySpan<byte> Exact(byte[] b, out bool clean)
    {
        AsnDecoder.ReadEncodedValue(b, AsnEncodingRules.BER, out _, out _, out int n);
        clean = !b.AsSpan(n).ContainsAnyExcept((byte)0);
        return b.AsSpan(0, n);
    }

    internal static List<Seal> Check(byte[] file, string? password, bool online, CancellationToken ct)
    {
        Doc doc;
        try { doc = new Doc(file, password); }
        catch (PasswordNeeded ex) { throw new PdfPasswordException("", ex.Message, ex.Wrong); }
        var pages = doc.Pages();
        var all = new List<Seal>();
        foreach (var f in Fields(doc, pages).Where(f => f.V != null))
        {
            ct.ThrowIfCancellationRequested();
            var s = new Seal { Name = f.Name, Page = f.Page, Field = f.Id };
            try { One(doc, f, s, password, online); }
            catch (Exception ex) when (ex is IOException or FormatException or CryptographicException or AsnContentException or ArgumentException or OverflowException)
            {
                Log.Error("signature " + f.Name, ex);
                (s.Verdict, s.Intact) = (Verdict.Unknown, false);
                s.Say(Tone.Bad, L.T("Something in it is damaged or not understood: {0}", L.Saved(ex.Message)));
            }
            all.Add(s);
        }
        all.Sort((x, y) => x.End.CompareTo(y.End));
        var held = all.Where(s => s.Intact).ToList();
        if (held.Count == 0) return all;
        // what came later is judged once it is known which of the later signatures hold
        List<Later>? steps = null;
        try { steps = Later.Steps(doc, held[0].End, password, all, ct); }
        catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or OverflowException or InvalidDataException) { Log.Error("signature, later changes", ex); }
        foreach (var s in held)
        {
            // a step counts as soon as it has anything behind the signature but a line end
            if (steps != null) { Since(s, steps.Where(l => l.To > s.End && file.AsSpan(s.End, l.To - s.End).ContainsAnyExcept(" \r\n\t\0"u8)).ToList()); continue; }
            s.Verdict = Verdict.Unknown;
            s.Say(Tone.Bad, L.T("Something was added after signing that couldn't be judged"));
        }
        return all;
    }

    /// <summary>One signature by itself: does it belong to these bytes, is it genuine, who made it.</summary>
    static void One(Doc doc, Field f, Seal s, string? password, bool online)
    {
        var v = f.V!;
        var file = doc.Bytes;
        void Broken(string why) { s.Verdict = Verdict.Broken; s.Say(Tone.Bad, why); }

        // ---- which bytes: from the start to the signature, and from right behind it to the end of a complete file
        if (doc.Get(v.At("ByteRange")) is not Arr { Count: 4 } range || range.Any(x => doc.Get(x) is not long)) { Broken(L.T("It doesn't say properly which part of the file it covers")); return; }
        var n = range.Select(x => (long)doc.Get(x)!).ToArray();
        if (v.At("Contents") is not Str sig) { Broken(L.T("The signature itself is missing")); return; }
        (s.From, s.To) = (sig.From, sig.To);
        if (n[0] != 0 || n[1] <= 0 || n[2] <= n[1] || n[3] <= 0 || n[2] + n[3] > file.Length) { Broken(L.T("It doesn't cover the file from its start: a part could be anything")); return; }
        // the hole must be this signature and nothing else, or something could hide in it
        if (n[1] != sig.From || n[2] != sig.To || !sig.Hex || sig.Odd || v.Twice || f.D.Twice || file[n[1]] != '<' || file[n[2] - 1] != '>' || file.AsSpan((int)n[1] + 1, (int)(n[2] - n[1]) - 2).ContainsAnyExcept("0123456789abcdefABCDEF"u8)) { Broken(L.T("It leaves out more than the signature itself: a part could be anything")); return; }
        s.End = (int)(n[2] + n[3]);

        var kind = doc.Get(v.At("SubFilter")) is Name k ? k.V : "";
        if (kind is not ("adbe.pkcs7.detached" or "ETSI.CAdES.detached" or "ETSI.RFC3161")) { s.Say(Tone.Warning, L.T("This kind of signature ({0}) isn't supported here, so it wasn't checked", kind.Length > 0 ? kind : "?")); return; }

        // ---- the bytes against the signature
        var content = new byte[n[1] + n[3]];
        file.AsSpan(0, (int)n[1]).CopyTo(content);
        file.AsSpan((int)n[2], (int)n[3]).CopyTo(content.AsSpan((int)n[1]));
        var message = Exact(sig.Bytes, out bool clean).ToArray();
        if (!clean) { Broken(L.T("It leaves out more than the signature itself: a part could be anything")); return; }
        X509Certificate2? cert;
        X509Certificate2Collection others;
        DateTimeOffset? when = null;
        bool sure = false, weak;
        if (kind == "ETSI.RFC3161")
        {
            s.Clock = true;
            if (!Rfc3161TimestampToken.TryDecode(message, out var token, out _)) { Broken(L.T("The signature itself is damaged")); return; }
            if (!token.VerifySignatureForData(content, out cert)) { Broken(L.T("The bytes of the file don't match the signature")); return; }
            others = token.AsSignedCms().Certificates;
            (when, sure) = (token.TokenInfo.Timestamp, true);
            weak = Weak(token.TokenInfo.HashAlgorithmId.Value);
        }
        else
        {
            var cms = new SignedCms(new ContentInfo(content), true);
            cms.Decode(message);
            if (!cms.Detached || cms.SignerInfos.Count != 1) { Broken(L.T("The signature itself is damaged")); return; }
            var signer = cms.SignerInfos[0];
            others = cms.Certificates;
            cert = signer.Certificate;
            if (cert == null) { s.Say(Tone.Warning, L.T("The signer's certificate isn't in the file, so it can't be checked")); return; }
            try { signer.CheckSignature(others, true); }
            catch (CryptographicException ex) { Log.Info("signature: " + ex.Message); { Broken(L.T("The bytes of the file don't match the signature")); return; } }
            weak = Weak(signer.DigestAlgorithm.Value);
            // a newer signature names its certificate by fingerprint: another one with the same key must not take its place
            foreach (var a in signer.SignedAttributes)
                if (a.Oid?.Value == SigningCertificate && a.Values.Count > 0 && !Names(a.Values[0].RawData, cert)) { Broken(L.T("The certificate in the file isn't the one it was signed with")); return; }
            foreach (var a in signer.SignedAttributes) if (a.Values is [Pkcs9SigningTime t, ..]) when = new DateTimeOffset(t.SigningTime.ToUniversalTime(), TimeSpan.Zero);
            when = doc.Get(v.At("M")) is Str m && Time(m.Text) is { } claimed ? claimed : when;
            foreach (var a in signer.UnsignedAttributes)
                if (a.Oid?.Value == TimeStampToken && a.Values.Count > 0 && Rfc3161TimestampToken.TryDecode(a.Values[0].RawData, out var token, out _) && token.VerifySignatureForSignerInfo(signer, out var tsa) && tsa != null)
                {
                    var (ok, _) = Known(tsa, token.AsSignedCms().Certificates, token.TokenInfo.Timestamp, false, null);
                    if (ok && !Weak(token.TokenInfo.HashAlgorithmId.Value)) { (when, sure) = (token.TokenInfo.Timestamp, true); s.Say(Tone.Good, L.T("Time confirmed by {0}: {1}", Certs.Name(tsa), Local(when.Value))); }
                    else s.Say(Tone.Warning, L.T("It has a time from {0}, but this computer doesn't trust that server", Certs.Name(tsa)));
                }
        }
        if (cert == null) { s.Say(Tone.Warning, L.T("The signer's certificate isn't in the file, so it can't be checked")); return; }
        s.Signer = Certs.Name(cert);

        // ---- the document as it was then: complete, and with this very signature in this very place
        Doc then;
        try { then = s.End == file.Length ? doc : new Doc(file, password, s.End, false); }
        catch (IOException ex) when (ex is not PasswordNeeded) { { Broken(L.T("What it covers isn't a complete document")); return; } }
        if (then.Repaired || then.Odd || doc.Repaired) { s.Say(Tone.Bad, L.T("The inside of the file is damaged, so different programs may show different things")); return; }
        if (!Fields(then).Any(x => x.V?.At("Contents") is Str c && c.From == sig.From && c.To == sig.To)) { Broken(L.T("What it covers isn't a complete document")); return; }
        // readers disagree about which of two equal entries counts, wherever they are
        foreach (int one in then.Xref.Keys) then.Object(one);
        if (then.Twice || doc.Twice) { s.Say(Tone.Bad, L.T("The inside of the file is damaged, so different programs may show different things")); return; }
        s.Intact = true;
        s.Allowed = Allowed(then);
        s.Say(Tone.Good, L.T("The signed part is exactly as it was signed"));

        // ---- who
        if (!s.Clock) s.Say(Tone.Note, when == null ? L.T("It doesn't say when it was signed") : sure ? L.T("Signed on {0}", Local(when.Value)) : L.T("Signed on {0} by the clock of the signer's computer: nobody confirmed the time", Local(when.Value)));
        else s.Say(Tone.Note, L.T("A time stamp for the whole document: {0}", Local(when!.Value)));
        foreach (var (key, label) in new[] { ("Reason", "Reason: {0}"), ("Location", "Place: {0}") })
            if (doc.Get(v.At(key)) is Str { Bytes.Length: > 0 } t) s.Say(Tone.Note, key == "Reason" ? L.T("Reason: {0}", Short(t.Text)) : L.T("Place: {0}", Short(t.Text)));
        var gone = Listed(doc, cert);
        var (trusted, told) = Known(cert, others, sure ? when : null, online, s, s.Clock);
        if (gone) { trusted = false; s.Say(Tone.Bad, L.T("The certificate was withdrawn, says a list inside the file")); }
        if (weak) { trusted = false; s.Say(Tone.Bad, L.T("It uses an outdated method (SHA-1 or MD5) that can be forged")); }
        s.Trusted = trusted;
        s.Verdict = trusted ? Verdict.Good : Verdict.Unconfirmed;
    }

    /// <summary>Text from the file or a certificate, for one line on the screen: nothing in it can start a line, move the cursor or turn the writing round.</summary>
    internal static string Clean(string s)
    {
        var o = new System.Text.StringBuilder();
        foreach (var r in s.EnumerateRunes())
            o.Append(System.Text.Rune.GetUnicodeCategory(r) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned || r.Value == 0xFFFD ? r.Value < 0x20 || r.Value is >= 0x7f and < 0xa0 or 0x2028 or 0x2029 ? " " : "" : r.ToString());
        return Short(Regex.Replace(o.ToString(), @"\s+", " ").Trim());
    }

    static string Short(string s) => s.Length > 200 ? s[..200] + "…" : s;
    static string Local(DateTimeOffset t) => t.ToLocalTime().ToString("g", L.Culture);
    static bool Weak(string? hash) => hash is not ("2.16.840.1.101.3.4.2.1" or "2.16.840.1.101.3.4.2.2" or "2.16.840.1.101.3.4.2.3" or "2.16.840.1.101.3.4.2.8" or "2.16.840.1.101.3.4.2.9" or "2.16.840.1.101.3.4.2.10");

    static bool Names(byte[] attribute, X509Certificate2 cert)
    {
        var id = new AsnReader(attribute, AsnEncodingRules.BER).ReadSequence().ReadSequence().ReadSequence();
        string hash = "2.16.840.1.101.3.4.2.1";
        if (id.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)) hash = id.ReadSequence().ReadObjectIdentifier();
        var want = id.ReadOctetString();
        return want.AsSpan().SequenceEqual(hash switch { "2.16.840.1.101.3.4.2.1" => SHA256.HashData(cert.RawData), "2.16.840.1.101.3.4.2.2" => SHA384.HashData(cert.RawData), "2.16.840.1.101.3.4.2.3" => SHA512.HashData(cert.RawData), _ => [] });
    }

    static DateTimeOffset? Time(string s)
    {
        var m = Regex.Match(s, @"^(?:D:)?(\d{4})(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)?(?:Z|([+\-])(\d\d)'?(\d\d)?)?");
        if (!m.Success) return null;
        int I(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 0;
        try { return new DateTimeOffset(I(1), I(2), I(3), I(4), I(5), Math.Min(59, I(6)), (m.Groups[7].Value == "-" ? -1 : 1) * new TimeSpan(I(8), I(9), 0)); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Does this computer trust the certificate, at the confirmed time if there is one?</summary>
    /// <param name="s">Where to say what was found; null for a quiet look at a time server.</param>
    static (bool, bool) Known(X509Certificate2 cert, X509Certificate2Collection others, DateTimeOffset? at, bool online, Seal? s, bool clock = true)
    {
        using var chain = new X509Chain();
        var p = chain.ChainPolicy;
        p.ExtraStore.AddRange(others);
        p.RevocationMode = online ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
        p.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        p.UrlRetrievalTimeout = TimeSpan.FromSeconds(15);
        p.DisableCertificateDownloads = true;
        if (at is { } t) p.VerificationTime = t.LocalDateTime;
        if (clock) p.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.8"));
        chain.Build(cert);
        var all = chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (a, c) => a | c.Status);
        const X509ChainStatusFlags asked = X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;
        bool ok = (all & ~asked) == 0 && chain.ChainElements.Count > 0;
        // the certificates in the file aren't covered by the signature: a copy that differs from the real one was tampered with
        if (others.Any(o => chain.ChainElements.Any(e => e.Certificate.SerialNumber == o.SerialNumber && e.Certificate.IssuerName.RawData.AsSpan().SequenceEqual(o.IssuerName.RawData) && !e.Certificate.RawData.AsSpan().SequenceEqual(o.RawData))))
        {
            ok = false;
            s?.Say(Tone.Bad, L.T("A certificate in the file is damaged or was tampered with"));
        }
        if (s == null) return (ok, false);

        if (!clock && !Certs.ForSigning(cert)) { ok = false; s.Say(Tone.Bad, L.T("This certificate isn't meant for signing documents")); }
        if ((all & X509ChainStatusFlags.NotTimeValid) != 0)
            s.Say(Tone.Bad, at == null && DateTime.Now > cert.NotAfter ? L.T("The certificate ended on {0}. Whether it was signed before that can't be shown", cert.NotAfter.ToString("d", L.Culture)) : L.T("A certificate it depends on had ended or not begun at that time"));
        if ((all & X509ChainStatusFlags.Revoked) != 0) s.Say(Tone.Bad, L.T("The certificate was withdrawn by its issuer"));
        if ((all & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0)
            s.Say(Tone.Warning, Certs.SelfSigned(cert) ? L.T("The certificate is self-made: anyone can make one with any name") : L.T("This computer doesn't know who issued the certificate ({0})", cert.GetNameInfo(X509NameType.SimpleName, true)));
        else if (!ok && (all & (X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.Revoked)) == 0 && Certs.ForSigning(cert)) s.Say(Tone.Bad, L.T("The chain of certificates isn't in order"));
        else if (ok) s.Say(Tone.Good, L.T("The certificate was issued by {0}, which this computer trusts", cert.GetNameInfo(X509NameType.SimpleName, true)));
        if (!online) s.Say(Tone.Note, L.T("Not checked: whether the certificate was withdrawn. That needs the internet"));
        else if ((all & X509ChainStatusFlags.Revoked) != 0) { }
        else if ((all & asked) != 0) s.Say(Tone.Warning, L.T("Whether the certificate was withdrawn couldn't be found out"));
        else if (ok) s.Say(Tone.Good, L.T("The certificate hasn't been withdrawn"));
        return (ok, true);
    }

    /// <summary>Lists of withdrawn certificates that came along in the file, for checking without the internet.</summary>
    static bool Listed(Doc d, X509Certificate2 cert)
    {
        var lists = new List<byte[]>();
        if (d.Get(d.DictAt(d.Root.At("DSS"))?.At("CRLs")) is Arr a) foreach (var c in a.Take(200)) if (d.Get(c) is Strm s) try { lists.Add(d.Decode(s)); } catch (FormatException) { }
        foreach (var l in lists)
            try { if (CertificateRevocationListBuilder.Load(l, out _).RemoveEntry(cert.SerialNumberBytes.Span)) return true; }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException) { }
        return false;
    }

    // ---------- what happened after signing ----------

    static void Since(Seal s, List<Later> later)
    {
        if (later.Count == 0) { s.Say(Tone.Good, L.T("It covers the whole file: nothing was added later")); return; }
        var bad = later.SelectMany(l => l.Bad).ToList();
        foreach (var (page, by) in later.SelectMany(l => l.Drawn))
            if (s.Trusted && !by.Trusted) bad.Add(L.T("Someone this computer doesn't trust put a visible signature on page {0} afterwards: it can cover what was there", page + 1));
            else s.Say(Tone.Warning, L.T("A later signature shows something on page {0}: it can cover what was there", page + 1));
        bad = [.. bad.Distinct()];
        if (bad.Count > 0)
        {
            foreach (var b in bad.Take(6)) s.Say(Tone.Bad, b);
            if (bad.Count > 6) s.Say(Tone.Bad, L.T("… and more"));
            s.Verdict = Verdict.Changed;
        }
        var filled = later.SelectMany(l => l.Filled).Distinct().ToList();
        if (filled.Count > 0)
        {
            s.Verdict = Verdict.Changed;
            s.Say(Tone.Bad, L.T("Filled in after signing: {0}", string.Join(", ", filled.Take(12))) + (s.Allowed is 2 or 3 ? " · " + L.T("the signer allowed that") : s.Allowed == 1 ? " · " + L.T("the signer didn't allow that") : ""));
        }
        int comments = later.Sum(l => l.Comments), signed = later.Sum(l => l.Signed);
        if (comments > 0)
        {
            s.Verdict = Verdict.Changed;
            s.Say(Tone.Bad, L.N(comments, "{0} comment or other mark was added, changed or removed after signing", "{0} comments or other marks were added, changed or removed after signing") + (s.Allowed == 3 ? " · " + L.T("the signer allowed that") : s.Allowed is 1 or 2 ? " · " + L.T("the signer didn't allow that") : ""));
        }
        if (signed > 0)
        {
            // a time stamp for the document may follow even where the author allowed nothing more
            bool no = s.Allowed == 1 && later.Any(l => l.People > 0);
            s.Say(no ? Tone.Bad : Tone.Note, L.N(signed, "{0} more signature was added later", "{0} more signatures were added later"));
            if (no) s.Verdict = Verdict.Changed;
        }
        if (later.Any(l => l.Data)) s.Say(Tone.Note, L.T("Data for checking the signatures was added later"));
        if (later.Any(l => l.Meta)) s.Say(Tone.Note, L.T("The date or the program in the file's properties was updated later"));
        if (s.Verdict is Verdict.Good or Verdict.Unconfirmed && !later.Any(l => l.Drawn.Count > 0)) s.Say(Tone.Good, L.T("What was added later doesn't change what the pages show"));
    }
}
