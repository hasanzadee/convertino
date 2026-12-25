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
        var work = new List<(Seal S, Field F, Doc? Then)>();
        foreach (var f in Fields(doc, pages).Where(f => f.V != null))
        {
            ct.ThrowIfCancellationRequested();
            var s = new Seal { Name = f.Name, Page = f.Page, Field = f.Id };
            Doc? then = null;
            try { then = One(doc, f, s, password, online); }
            catch (Exception ex) when (ex is IOException or FormatException or CryptographicException or AsnContentException or ArgumentException or OverflowException)
            {
                Log.Error("signature " + f.Name, ex);
                s.Verdict = Verdict.Unknown;
                s.Say(Tone.Bad, L.T("Something in it is damaged or not understood: {0}", L.Saved(ex.Message)));
            }
            work.Add((s, f, then));
        }
        // what came later is judged once it is known which of the later signatures hold
        foreach (var (s, f, then) in work.OrderByDescending(w => w.S.End))
        {
            if (!s.Intact || then == null) continue;
            ct.ThrowIfCancellationRequested();
            try { Since(doc, then, s, [.. work.Select(w => w.S)]); }
            catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or OverflowException)
            {
                Log.Error("signature, later changes", ex);
                s.Verdict = Verdict.Unknown;
                s.Say(Tone.Bad, L.T("Something was added after signing that couldn't be judged"));
            }
        }
        return [.. work.OrderBy(w => w.S.End).Select(w => w.S)];
    }

    /// <summary>One signature by itself: does it belong to these bytes, is it genuine, who made it. Returns the document as it was signed.</summary>
    static Doc? One(Doc doc, Field f, Seal s, string? password, bool online)
    {
        var v = f.V!;
        var file = doc.Bytes;
        Doc? Broken(string why) { s.Verdict = Verdict.Broken; s.Say(Tone.Bad, why); return null; }

        // ---- which bytes: from the start to the signature, and from right behind it to the end of a complete file
        if (doc.Get(v.At("ByteRange")) is not Arr { Count: 4 } range || range.Any(x => doc.Get(x) is not long)) return Broken(L.T("It doesn't say properly which part of the file it covers"));
        var n = range.Select(x => (long)doc.Get(x)!).ToArray();
        if (v.At("Contents") is not Str sig) return Broken(L.T("The signature itself is missing"));
        (s.From, s.To) = (sig.From, sig.To);
        if (n[0] != 0 || n[1] <= 0 || n[2] <= n[1] || n[3] <= 0 || n[2] + n[3] > file.Length) return Broken(L.T("It doesn't cover the file from its start: a part could be anything"));
        // the hole must be this signature and nothing else, or something could hide in it
        if (n[1] != sig.From || n[2] != sig.To || !sig.Hex || sig.Odd || v.Twice || f.D.Twice || file[n[1]] != '<' || file[n[2] - 1] != '>' || file.AsSpan((int)n[1] + 1, (int)(n[2] - n[1]) - 2).ContainsAnyExcept("0123456789abcdefABCDEF"u8)) return Broken(L.T("It leaves out more than the signature itself: a part could be anything"));
        s.End = (int)(n[2] + n[3]);

        var kind = doc.Get(v.At("SubFilter")) is Name k ? k.V : "";
        if (kind is not ("adbe.pkcs7.detached" or "ETSI.CAdES.detached" or "ETSI.RFC3161")) { s.Say(Tone.Warning, L.T("This kind of signature ({0}) isn't supported here, so it wasn't checked", kind.Length > 0 ? kind : "?")); return null; }

        // ---- the bytes against the signature
        var content = new byte[n[1] + n[3]];
        file.AsSpan(0, (int)n[1]).CopyTo(content);
        file.AsSpan((int)n[2], (int)n[3]).CopyTo(content.AsSpan((int)n[1]));
        var message = Exact(sig.Bytes, out bool clean).ToArray();
        if (!clean) return Broken(L.T("It leaves out more than the signature itself: a part could be anything"));
        X509Certificate2? cert;
        X509Certificate2Collection others;
        DateTimeOffset? when = null;
        bool sure = false, weak;
        if (kind == "ETSI.RFC3161")
        {
            s.Clock = true;
            if (!Rfc3161TimestampToken.TryDecode(message, out var token, out _)) return Broken(L.T("The signature itself is damaged"));
            if (!token.VerifySignatureForData(content, out cert)) return Broken(L.T("The bytes of the file don't match the signature"));
            others = token.AsSignedCms().Certificates;
            (when, sure) = (token.TokenInfo.Timestamp, true);
            weak = Weak(token.TokenInfo.HashAlgorithmId.Value);
        }
        else
        {
            var cms = new SignedCms(new ContentInfo(content), true);
            cms.Decode(message);
            if (!cms.Detached || cms.SignerInfos.Count != 1) return Broken(L.T("The signature itself is damaged"));
            var signer = cms.SignerInfos[0];
            others = cms.Certificates;
            cert = signer.Certificate;
            if (cert == null) { s.Say(Tone.Warning, L.T("The signer's certificate isn't in the file, so it can't be checked")); return null; }
            try { signer.CheckSignature(others, true); }
            catch (CryptographicException ex) { Log.Info("signature: " + ex.Message); return Broken(L.T("The bytes of the file don't match the signature")); }
            weak = Weak(signer.DigestAlgorithm.Value);
            // a newer signature names its certificate by fingerprint: another one with the same key must not take its place
            foreach (var a in signer.SignedAttributes)
                if (a.Oid?.Value == SigningCertificate && a.Values.Count > 0 && !Names(a.Values[0].RawData, cert)) return Broken(L.T("The certificate in the file isn't the one it was signed with"));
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
        if (cert == null) { s.Say(Tone.Warning, L.T("The signer's certificate isn't in the file, so it can't be checked")); return null; }
        s.Signer = Certs.Name(cert);

        // ---- the document as it was then: complete, and with this very signature in this very place
        Doc then;
        try { then = s.End == file.Length ? doc : new Doc(file, password, s.End, false); }
        catch (IOException ex) when (ex is not PasswordNeeded) { return Broken(L.T("What it covers isn't a complete document")); }
        if (then.Repaired || then.Odd || doc.Repaired) { s.Say(Tone.Bad, L.T("The inside of the file is damaged, so different programs may show different things")); return null; }
        if (!Fields(then).Any(x => x.V?.At("Contents") is Str c && c.From == sig.From && c.To == sig.To)) return Broken(L.T("What it covers isn't a complete document"));
        s.Intact = true;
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
        return then;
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

    static void Since(Doc now, Doc then, Seal s, List<Seal> all)
    {
        if (ReferenceEquals(now, then)) { s.Say(Tone.Good, L.T("It covers the whole file: nothing was added later")); return; }
        if (!now.Bytes.AsSpan(s.End).ContainsAnyExcept(" \r\n\t\0"u8)) { s.Say(Tone.Good, L.T("It covers the whole file: nothing was added later")); return; }
        var later = new Later(now, then, s, all);
        later.Run();
        int allowed = Allowed(then);
        if (later.Bad.Count > 0)
        {
            foreach (var b in later.Bad.Distinct().Take(6)) s.Say(Tone.Bad, b);
            if (later.Bad.Distinct().Count() > 6) s.Say(Tone.Bad, L.T("… and more"));
            s.Verdict = Verdict.Changed;
        }
        if (later.Filled.Count > 0)
        {
            s.Verdict = Verdict.Changed;
            s.Say(Tone.Bad, L.T("Filled in after signing: {0}", string.Join(", ", later.Filled.Distinct().Take(12))) + (allowed is 2 or 3 ? " · " + L.T("the signer allowed that") : allowed == 1 ? " · " + L.T("the signer didn't allow that") : ""));
        }
        if (later.Comments > 0)
        {
            s.Verdict = Verdict.Changed;
            s.Say(Tone.Bad, L.N(later.Comments, "{0} comment or other mark was added, changed or removed after signing", "{0} comments or other marks were added, changed or removed after signing") + (allowed == 3 ? " · " + L.T("the signer allowed that") : allowed is 1 or 2 ? " · " + L.T("the signer didn't allow that") : ""));
        }
        if (later.Signed > 0)
        {
            s.Say(allowed == 1 ? Tone.Bad : Tone.Note, L.N(later.Signed, "{0} more signature was added later", "{0} more signatures were added later"));
            if (allowed == 1) s.Verdict = Verdict.Changed;
        }
        if (later.Meta) s.Say(Tone.Note, L.T("The title, author or dates in the file's properties were changed later"));
        if (s.Verdict is Verdict.Good or Verdict.Unconfirmed && !later.Seen) s.Say(Tone.Good, L.T("What was added later doesn't change what the pages show"));
    }

    /// <summary>
    /// Compares the document as signed with the document as it is, object by object from the page tree down. Only a few things
    /// are known to be harmless; everything else that differs is a change.
    /// </summary>
    sealed class Later(Doc now, Doc then, Seal seal, List<Seal> all)
    {
        public readonly List<string> Bad = [], Filled = [];
        public int Comments, Signed;
        public bool Meta;
        /// <summary>A later signature draws something on a page.</summary>
        public bool Seen;
        /// <summary>
        /// Compared on their own, so other things pointing at them don't count twice. Only what had that part when it was signed:
        /// else an object could be passed off as a field now to escape the look at the page that uses it.
        /// </summary>
        readonly HashSet<int> _apart = [];
        readonly HashSet<(int, int)> _same = [];

        public void Run()
        {
            Regular();
            List<Doc.Page> a = then.Pages(), b = now.Pages();
            foreach (var p in a) if (p.Id is { } r) _apart.Add(r.Num);
            foreach (var p in a) if (then.Get(p.All.At("Annots")) is Arr list) foreach (var x in list) if (x is Ref r) _apart.Add(r.Num);
            foreach (var n in Tree(then).Keys) _apart.Add(n);

            Dict ra = then.Root, rb = now.Root;
            if (!Same(then.Trailer.At("Encrypt"), now.Trailer.At("Encrypt")) || now.Trailer.ContainsKey("Encrypt") && !Same(then.Trailer.At("ID") is Arr { Count: > 0 } i0 ? i0[0] : null, now.Trailer.At("ID") is Arr { Count: > 0 } i1 ? i1[0] : null)) Bad.Add(L.T("The settings of the document were changed ({0})", "Encrypt"));
            if (!Same(then.Trailer.At("Info"), now.Trailer.At("Info"))) Meta = true;
            foreach (var k in ra.Keys.Union(rb.Keys))
            {
                if (k is "Pages" or "AcroForm" or "DSS" or "Extensions" or "Version" || Same(ra.At(k), rb.At(k))) continue;
                if (k == "Metadata") Meta = true; else Bad.Add(L.T("The settings of the document were changed ({0})", k));
            }
            if (a.Count != b.Count || !a.Select(p => p.Id).SequenceEqual(b.Select(p => p.Id))) Bad.Add(L.T("Pages were added, removed or moved"));
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                if (a[i].Id != b[i].Id) continue;
                Dict x = a[i].All, y = b[i].All;
                if (x.Keys.Union(y.Keys).Any(k => k is not ("Parent" or "Annots" or "LastModified") && !Same(x.At(k), y.At(k)))) Bad.Add(L.T("Page {0} was changed", i + 1));
                Marks(then.Get(x.At("Annots")) as Arr ?? [], now.Get(y.At("Annots")) as Arr ?? [], i);
            }
            Form(then.DictAt(ra.At("AcroForm")), now.DictAt(rb.At("AcroForm")));
            if (now.Odd || then.Odd) Bad.Add(L.T("The inside of the file is damaged, so different programs may show different things"));
        }

        /// <summary>Is all of what was appended reachable the regular way? Loose objects could show up in another program.</summary>
        void Regular()
        {
            var late = now.Sections.Where(s => s.At >= seal.End).ToList();
            if (late.Count == 0 || !now.Sections.Any(s => s.At == then.StartXref) || now.Odd) { Bad.Add(L.T("Something was added at the end that isn't a proper part of the document")); return; }
            var known = late.SelectMany(s => s.Entries).Where(e => e.Value.Kind == 1).Select(e => (e.Key, e.Value.Where)).ToHashSet();
            foreach (var s in late.Where(s => s.Stream)) known.Add((new Lexer(now.Bytes, s.At, now.End).Int() ?? -1, s.At));
            // an old object can't be given another place inside the signed part either
            foreach (var (n, at) in known) if (at < seal.End && !(then.Xref.TryGetValue(n, out var e) && e.Kind == 1 && e.Where == at)) { Bad.Add(L.T("Something was added at the end that isn't a proper part of the document")); return; }
            var places = known.Select(k => k.Where).ToHashSet();
            for (int i = seal.End; i < now.End;)
            {
                int o = now.Bytes.AsSpan(i, now.End - i).IndexOf(" obj"u8);
                if (o < 0) break;
                int at = i + o - 1;
                while (at >= seal.End && now.Bytes[at] is >= (byte)'0' and <= (byte)'9') at--;
                while (at >= seal.End && Lexer.Blank(now.Bytes[at])) at--;
                while (at >= seal.End && now.Bytes[at] is >= (byte)'0' and <= (byte)'9') at--;
                at++;
                i += o + 4;
                if (at >= i || now.Bytes[at] is < (byte)'0' or > (byte)'9') continue;
                if (!places.Contains(at)) { Bad.Add(L.T("Something was added at the end that isn't a proper part of the document")); return; }
                // not into its data: " obj" may stand there by chance
                if (new Lexer(now.Bytes, at, now.End).Int() is { } num && now.Object(num) is Strm t && t.Off > at && t.Off < i + (1 << 20)) i = Math.Max(i, t.Off + t.Len);
            }
        }

        static Dictionary<int, Dict> Tree(Doc d)
        {
            var o = new Dictionary<int, Dict>();
            void Walk(object? at, int depth)
            {
                if (depth > 60 || at is not Ref r || o.ContainsKey(r.Num) || d.Get(r) is not Dict f) return;
                o[r.Num] = f;
                if (d.Get(f.At("Kids")) is Arr k) foreach (var x in k) Walk(x, depth + 1);
            }
            if (d.Get(d.DictAt(d.Root.At("AcroForm"))?.At("Fields")) is Arr a) foreach (var f in a) Walk(f, 0);
            return o;
        }

        /// <summary>What was compared on the way is remembered as equal; that is only true if the whole comparison was.</summary>
        bool Same(object? x, object? y) { bool r = Same(x, y, 0); if (!r) _same.Clear(); return r; }
        bool Same(Dict x, Dict y, params string[] but) { bool r = Same(x, y, 0, but); if (!r) _same.Clear(); return r; }

        bool Same(object? x, object? y, int depth)
        {
            if (depth > 400) return false;
            if (x is Ref a && y is Ref b)
            {
                if (a.Num == b.Num && _apart.Contains(a.Num) || !_same.Add((a.Num, b.Num))) return true;
            }
            (x, y) = (then.Get(x), now.Get(y));
            switch (x, y)
            {
                case (null, null): return true;
                case (Str s, Str t): return s.Bytes.AsSpan().SequenceEqual(t.Bytes);
                case (Arr s, Arr t): { if (s.Count != t.Count) return false; for (int i = 0; i < s.Count; i++) if (!Same(s[i], t[i], depth + 1)) return false; return true; }
                case (Dict s, Dict t): return Same(s, t, depth);
                case (Strm s, Strm t): return (s.Off == t.Off && s.Len == t.Len || s.Raw().Span.SequenceEqual(t.Raw().Span)) && Same(s.D, t.D, depth, "Length");
                default: return Equals(x, y);
            }
        }

        bool Same(Dict s, Dict t, int depth, params string[] but) => s.Keys.Union(t.Keys).All(k => but.Contains(k) || k == "Parent" && _apart.Count > 0 && s.At(k) is Ref a && t.At(k) is Ref b && a == b || Same(s.At(k), t.At(k), depth + 1));

        static string Text(Doc d, Dict f)
        {
            for (int i = 0; i < 60 && !f.ContainsKey("T") && d.DictAt(f.At("Parent")) is { } up; i++) f = up;
            return (d.Get(f.At("T")) as Str)?.Text is { Length: > 0 } t ? t : "?";
        }

        static string? Kind(Doc d, Dict f) { for (int i = 0; i < 60; i++) { if (d.Get(f.At("FT")) is Name n) return n.V; if (d.DictAt(f.At("Parent")) is not { } up) return null; f = up; } return null; }

        /// <summary>A signature added since: fine when it holds itself. One with something to see could cover the page, so its maker has to be known, too.</summary>
        void Newcomer(Dict w, int page)
        {
            var v = now.Get(w.At("V")) as Dict ?? now.Get(now.DictAt(w.At("Parent"))?.At("V")) as Dict;
            bool seen = now.DictAt(w.At("AP")) != null && now.Box(w.At("Rect")) is { } r && r.X2 - r.X1 > .5 && r.Y2 - r.Y1 > .5;
            if (v == null) { if (seen) Bad.Add(L.T("Page {0} was changed", page + 1)); return; }
            var own = v.At("Contents") is Str c ? all.FirstOrDefault(x => x.From == c.From) : null;
            if (own is not { Intact: true }) Bad.Add(L.T("A signature was added later that doesn't hold itself"));
            else if (seen && seal.Trusted && !own.Trusted) Bad.Add(L.T("Someone this computer doesn't trust put a visible signature on page {0} afterwards: it can cover what was there", page + 1));
            else { Signed++; if (seen) { Seen = true; seal.Say(Tone.Warning, L.T("A later signature shows something on page {0}: it can cover what was there", page + 1)); } }
        }

        void Marks(Arr a, Arr b, int page)
        {
            foreach (var x in a) if (!b.Contains(x) && x is Ref) Comments++;
            if (a.Where(x => x is not Ref).Any() || b.Where(x => x is not Ref).Any())
                if (!Same(new Arr(a.Where(x => x is not Ref)), new Arr(b.Where(x => x is not Ref)))) Comments++;
            foreach (var x in b)
            {
                if (x is not Ref r || now.Get(r) is not Dict w) continue;
                bool widget = now.Get(w.At("Subtype")) is Name { V: "Widget" };
                if (!a.Contains(x))
                {
                    if (!widget) Comments++;
                    else if (Kind(now, w) == "Sig") Newcomer(w, page);
                    else Bad.Add(L.T("Form fields were added after signing"));
                    continue;
                }
                if (then.Get(r) is not Dict old) { Comments++; continue; }
                if (!widget) { if (!Same(old, w)) Comments++; continue; }
                Field(old, w, page);
            }
        }

        readonly HashSet<Dict> _done = [];

        void Field(Dict old, Dict f, int page)
        {
            if (!_done.Add(f) || Same(old, f, "Kids", "P")) return;
            string[] value = ["V", "AP", "AS", "M", "MK", "I", "RV"];
            if (!Same(old, f, [.. value, "Kids", "P"])) { Bad.Add(L.T("Form fields were rebuilt after signing: {0}", Text(now, f))); return; }
            if (Kind(now, f) != "Sig") { Filled.Add(Text(now, f)); return; }
            if (then.Get(old.At("V")) == null && now.Get(f.At("V")) != null) Newcomer(f, Math.Max(0, page));
            else Bad.Add(L.T("A signature that was there has been changed"));
        }

        void Form(Dict? a, Dict? b)
        {
            if (b == null) { if (a != null) Bad.Add(L.T("The form was removed after signing")); return; }
            a ??= [];
            Dictionary<int, Dict> fa = Tree(then), fb = Tree(now);
            foreach (var n in fa.Keys) if (!fb.ContainsKey(n)) Bad.Add(L.T("Form fields were rebuilt after signing: {0}", Text(then, fa[n])));
            foreach (var (n, f) in fb)
            {
                if (fa.TryGetValue(n, out var old)) { Field(old, f, all.FirstOrDefault(x => x.Field?.Num == n)?.Page ?? 0); continue; }
                // widgets on pages were looked at there
                bool onPage = now.Get(f.At("Subtype")) is Name { V: "Widget" } && _seen.Contains(n);
                if (Kind(now, f) == "Sig" && now.Get(f.At("V")) is Dict && !onPage) Newcomer(f, 0);
                else if (Kind(now, f) != "Sig" && Kind(now, f) != null) Bad.Add(L.T("Form fields were added after signing"));
            }
            foreach (var k in a.Keys.Union(b.Keys))
                if (k is not ("Fields" or "SigFlags") && !(k is "DR" or "DA" or "Q" && fa.Count == 0) && !(k == "DR" && More(then.DictAt(a.At(k)), now.DictAt(b.At(k)))) && !Same(a.At(k), b.At(k))) Bad.Add(L.T("The settings of the document were changed ({0})", "AcroForm " + k));
        }

        /// <summary>Everything that was in the fonts and such of the form is still there as it was; more may have come.</summary>
        bool More(Dict? a, Dict? b) => (a ?? []).All(k => b != null && (then.Get(k.Value) is Dict x && now.Get(b.At(k.Key)) is Dict y ? x.All(e => Same(e.Value, y.At(e.Key))) : Same(k.Value, b.At(k.Key))));

        HashSet<int> _seen => field ??= [.. now.Pages().SelectMany(p => now.Get(p.All.At("Annots")) as Arr ?? []).OfType<Ref>().Select(r => r.Num)];
    }
}
