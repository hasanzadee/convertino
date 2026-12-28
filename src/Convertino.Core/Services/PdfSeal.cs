using System.Formats.Asn1;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Convertino.Services.RawPdf;
using ImageMagick;
using PdfSharp.Drawing;

namespace Convertino.Services;

/// <summary>How a PDF is to be signed with a certificate.</summary>
public sealed class SealLook
{
    public string Reason { get; set; } = "";
    public string Place { get; set; } = "";
    /// <summary>Something to see on a page; else only the viewer's signature list shows it.</summary>
    public bool Visible { get; set; }
    /// <summary>A picture (PNG) of a signature or stamp; its text (who, when) stands beside it, or alone without one.</summary>
    public byte[]? Picture { get; set; }
    public bool Text { get; set; } = true;
    /// <summary>Counted from 1; <see cref="At"/> is in fractions of the page as shown, from its top left.</summary>
    public int Page { get; set; } = 1;
    public RectD At { get; set; }
    /// <summary>An empty signature field of the document to sign in, instead of a new one.</summary>
    public string? Field { get; set; }
    /// <summary>Address of a server for a trusted time (RFC 3161). Only the fingerprint of the signature goes there.</summary>
    public string? Clock { get; set; }
}

/// <summary>
/// Real digital signatures (PAdES): the file stays as it is and everything new is appended behind it, so signatures that are
/// already there keep holding. What <see cref="Signatures"/> does is a picture. Whether a signature holds is for other programs to say: nothing here judges one.
/// </summary>
public static class Seals
{
    internal sealed class Field
    {
        public required string Name;
        public Ref? Id;
        public required Dict D;
        /// <summary>The signature itself; null while the field is empty.</summary>
        public Dict? V;
        public Ref? VId;
        /// <summary>Counted from 0; -1 when it isn't on a page.</summary>
        public int Page = -1;
    }

    /// <summary>The signature fields of a document, signed or not.</summary>
    internal static List<Field> Fields(Doc d, List<Doc.Page>? pages = null)
    {
        var list = new List<Field>();
        var seen = new HashSet<int>();
        void Walk(object? at, Dict above, string name, int depth)
        {
            if (depth > 60 || at is Ref r && !seen.Add(r.Num) || d.Get(at) is not Dict f) return;
            var all = new Dict(f);
            foreach (var k in new[] { "FT", "V" }) if (!all.ContainsKey(k) && above.TryGetValue(k, out var v)) all[k] = v;
            if (d.Get(f.At("T")) is Str t) name = name.Length > 0 ? name + "." + t.Text : t.Text;
            bool any = false;
            if (d.Get(f.At("Kids")) is Arr kids)
                foreach (var k in kids) if (d.Get(k) is Dict kid && kid.ContainsKey("T")) { any = true; Walk(k, all, name, depth + 1); }
            if (any || d.Get(all.At("FT")) is not Name { V: "Sig" }) return;
            var place = d.Get(f.At("Kids")) is Arr { Count: > 0 } w && w[0] is Ref k0 ? k0 : at as Ref?;
            list.Add(new() { Name = name, Id = at as Ref?, D = f, V = d.Get(all.At("V")) as Dict, VId = all.At("V") as Ref?, Page = pages == null || place == null ? -1 : pages.FindIndex(p => d.Get(p.All.At("Annots")) is Arr a && a.Contains(place.Value)) });
        }
        if (d.Get(d.DictAt(d.Root.At("AcroForm"))?.At("Fields")) is Arr fields) foreach (var f in fields) Walk(f, [], "", 0);
        return list;
    }

    internal static bool Any(Doc d) { try { return Fields(d).Any(f => f.V != null); } catch (IOException) { return false; } }

    /// <summary>What the author of a certified document allows later: 1 nothing, 2 filling in and signing, 3 comments too. 0: it isn't certified.</summary>
    internal static int Allowed(Doc d)
    {
        int least = 0;
        void See(int p) { if (p is >= 1 and <= 3) least = least == 0 ? p : Math.Min(least, p); }
        foreach (var f in Fields(d))
        {
            if (f.V == null) continue;
            if (d.Get(f.V.At("Reference")) is Arr refs)
                foreach (var r in refs)
                    if (d.DictAt(r) is { } x)
                    {
                        var p = d.Get(d.DictAt(x.At("TransformParams"))?.At("P"));
                        if (d.Get(x.At("TransformMethod")) is Name { V: "DocMDP" }) See(p is long l ? (int)l : 2);
                        else if (d.Get(x.At("TransformMethod")) is Name { V: "FieldMDP" } && p is long q) See((int)q);
                    }
            // "lock the document after signing", as newer programs write it
            if (d.Get(d.DictAt(f.D.At("Lock"))?.At("P")) is long k) See((int)k);
        }
        return least;
    }

    /// <summary>Is this field locked by a signature that is already there?</summary>
    static bool Locked(Doc d, string name) => Fields(d).Any(f => f.V != null && d.Get(f.V.At("Reference")) is Arr refs && refs.Any(r =>
    {
        if (d.DictAt(r) is not { } x || d.Get(x.At("TransformMethod")) is not Name { V: "FieldMDP" } || d.DictAt(x.At("TransformParams")) is not { } p) return false;
        bool listed = d.Get(p.At("Fields")) is Arr a && a.Any(n => d.Get(n) is Str s && (name == s.Text || name.StartsWith(s.Text + ".")));
        return d.Get(p.At("Action")) switch { Name { V: "All" } => true, Name { V: "Include" } => listed, Name { V: "Exclude" } => !listed, _ => false };
    }));

    /// <summary>What the signing window has to know about a file.</summary>
    /// <param name="Empty">Signature fields waiting to be signed.</param>
    /// <param name="Signed">How many signatures it has already.</param>
    public sealed record Facts(IReadOnlyList<(double W, double H)> Pages, IReadOnlyList<string> Empty, int Signed);

    internal static Doc Open(string path, string? password)
    {
        try { return Doc.Open(path, password); }
        catch (PasswordNeeded ex) { throw new PdfPasswordException(path, ex.Message, ex.Wrong); }
    }

    /// <summary>Can it be signed at all? Says why not.</summary>
    public static Facts Look(string path, string? password = null)
    {
        var d = Open(path, password);
        Signable(d);
        var pages = d.Pages();
        var fields = Fields(d);
        return new([.. pages.Select(p => d.Frame(p.All)).Select(f => (f.ViewW, f.ViewH))], [.. fields.Where(f => f.V == null && f.Id != null).Select(f => f.Name)], fields.Count(f => f.V != null));
    }

    static string Unsound => L.En("The inside of this PDF is damaged, so a signature on it wouldn't hold. Save it once from the Pages window, then sign that copy");

    static void Signable(Doc d)
    {
        if (d.Repaired) throw new IOException(Unsound);
        if (Allowed(d) == 1) throw new IOException(L.En("The author signed this PDF so that nothing may be added to it: another signature would break theirs"));
        if (d.Crypt is { } c && !c.Allows(6, 9)) throw new IOException(L.En("The author of this PDF doesn't allow signing it without the password for changes"));
        if (d.Pages().Count == 0) throw new IOException(L.En("This PDF has no pages"));
    }

    public static async Task Run(Job job, Certs.Id who, SealLook look, string? password = null)
    {
        var src = job.Inputs[0];
        job.Outputs.Add(await Sign(src, who, look, password, job.Token));
        job.Summary = L.T("Signed by {0}", Certs.Name(who.Cert)) + (look.Clock == null ? "" : " · " + L.T("with a time from {0}", ClockAt(look.Clock).Host)) + (Certs.SelfSigned(who.Cert) ? " · " + L.T("self-made certificate: shows changes, not who you are") : "");
        job.Saved = 0;
    }

    public static async Task<string> Sign(string src, Certs.Id who, SealLook look, string? password, CancellationToken ct)
    {
        if (Certs.Problem(who.Cert) is { } bad) throw new IOException(bad);
        Room(new FileInfo(src).Length);
        Uri? clock = look.Clock == null ? null : ClockAt(look.Clock);
        var chain = await Task.Run(() => Chain(who), ct);
        var (file, from, to) = await Task.Run(() => Prepare(src, who.Cert, look, password, chain.Sum(c => c.RawData.Length) + 6000 + (clock == null ? 0 : 24_000)), ct);
        ct.ThrowIfCancellationRequested();
        Free(file.Length);

        // everything but the place of the signature itself; not kept in a variable, as a copy of a large file is a lot of memory
        byte[] Content()
        {
            var o = GC.AllocateUninitializedArray<byte>(file.Length - (to - from));
            file.AsSpan(0, from).CopyTo(o);
            file.AsSpan(to).CopyTo(o.AsSpan(from));
            return o;
        }
        var made = await Compute();
        async Task<string> Compute()
        {
            var cms = new SignedCms(new ContentInfo(Content()), true);
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, who.Cert) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.None };
            signer.Certificates.AddRange(chain);
            signer.SignedAttributes.Add(new AsnEncodedData(new Oid(SigningCertificate), Fingerprint(who.Cert)));
            try { await Task.Run(() => cms.ComputeSignature(signer, false), ct); } // not silent: Windows asks for a smart card's PIN itself
            catch (CryptographicException ex) when (ex.HResult is unchecked((int)0x8010006E) or unchecked((int)0x80090036) or unchecked((int)0x800704C7)) { throw new OperationCanceledException(ex.Message, ex); }
            catch (CryptographicException ex) { throw new IOException(L.En("The key couldn't sign: {0}", ex.Message), ex); }
            if (clock != null)
            {
                var token = await Stamp(clock, cms.SignerInfos[0], ct);
                cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(new Oid(TimeStampToken), token.AsSignedCms().Encode()));
            }
            return Convert.ToHexString(cms.Encode());
        }
        if (made.Length > to - from - 2) throw new IOException(L.En("The signature is larger than expected ({0} bytes)", made.Length / 2));
        Encoding.ASCII.GetBytes(made).CopyTo(file, from + 1);

        Free(file.Length);
        await Task.Run(() => Fits(file, from, to, password, Content), ct);
        ct.ThrowIfCancellationRequested();
        // whatever happens meanwhile, half a file never has the name of a whole one
        return await Task.Run(() => NewFile.Beside(src, "(signed)", f => f.Write(file)), ct);
    }

    /// <summary>What was just made is read back: a file that opens, with this signature in it, over these very bytes. No word on anybody else's.</summary>
    static void Fits(byte[] file, int from, int to, string? password, Func<byte[]> content)
    {
        try
        {
            var d = new Doc(file, password);
            var sig = d.Repaired ? null : Fields(d).Where(f => f.V?.At("Contents") is Str c && c.From == from && c.To == to && d.Get(f.V.At("ByteRange")) is Arr r && r.SequenceEqual([0L, (long)from, (long)to, (long)(file.Length - to)])).Select(f => (Str)f.V!["Contents"]!).FirstOrDefault();
            if (sig == null) throw new CryptographicException(L.En("the signature isn't where it should be"));
            AsnDecoder.ReadEncodedValue(sig.Bytes, AsnEncodingRules.BER, out _, out _, out int n);
            var cms = new SignedCms(new ContentInfo(content()), true);
            cms.Decode(sig.Bytes.AsSpan(0, n));
            cms.CheckSignature(true);
        }
        catch (Exception ex) when (ex is CryptographicException or AsnContentException or IOException) { throw new IOException(L.En("Something went wrong while signing, so nothing was saved: {0}", ex.Message), ex); }
    }

    /// <summary>Signing holds the file in memory about three times. Better a clear no than a computer that grinds to a halt.</summary>
    static void Room(long size)
    {
        if (size > 0x7fff_0000 - (64 << 20)) throw new IOException(L.En("PDFs over 2 GB aren't supported here"));
        if (size > 50 << 20) GC.Collect(); // what is known about the memory is as old as the last collection
        var m = GC.GetGCMemoryInfo(GCKind.Any);
        long free = m.TotalAvailableMemoryBytes - Math.Max(m.MemoryLoadBytes, 0), need = size * 7 / 2;
        if (size > 50 << 20 && free < need) throw new IOException(L.En("There isn't enough free memory to sign this PDF: it takes {0}, and {1} are free. Close other programs and try again", Paths.HumanSize(need), Paths.HumanSize(Math.Max(0, free))));
    }

    /// <summary>Text from a file or a certificate, for one line on the screen: nothing in it can start a line, move the cursor or turn the writing round.</summary>
    public static string Clean(string s)
    {
        var o = new StringBuilder();
        foreach (var r in s.EnumerateRunes())
            o.Append(Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned || r.Value == 0xFFFD ? r.Value < 0x20 || r.Value is >= 0x7f and < 0xa0 or 0x2028 or 0x2029 ? " " : "" : r.ToString());
        var t = Regex.Replace(o.ToString(), @"\s+", " ").Trim();
        return t.Length > 200 ? t[..200] + "…" : t;
    }

    /// <summary>The copies of a large file from the step before go before the next one makes its own.</summary>
    static void Free(long size) { if (size > 50 << 20) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true); }

    internal const string SigningCertificate = "1.2.840.113549.1.9.16.2.47", TimeStampToken = "1.2.840.113549.1.9.16.2.14";

    /// <summary>The signer's certificate, then those that vouch for it as far as they are known here. Nothing is looked up in the network.</summary>
    static X509Certificate2Collection Chain(Certs.Id who)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllFlags;
        chain.ChainPolicy.ExtraStore.AddRange(who.Others);
        chain.Build(who.Cert);
        var list = new X509Certificate2Collection();
        foreach (var e in chain.ChainElements) list.Add(X509CertificateLoader.LoadCertificate(e.Certificate.RawData));
        if (list.Count == 0) list.Add(X509CertificateLoader.LoadCertificate(who.Cert.RawData));
        return list;
    }

    /// <summary>signing-certificate-v2: ties the signature to this very certificate (SHA-256 is the default and left out).</summary>
    static byte[] Fingerprint(X509Certificate2 c)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence()) using (w.PushSequence()) using (w.PushSequence()) w.WriteOctetString(SHA256.HashData(c.RawData));
        return w.Encode();
    }

    // ---------- trusted time ----------

    /// <summary>http is usual for these servers and does no harm: what comes back is signed, and what goes out is a fingerprint.</summary>
    public static Uri ClockAt(string address)
    {
        address = address.Trim();
        if (!address.Contains("://")) address = "https://" + address;
        if (Uri.TryCreate(address, UriKind.Absolute, out var odd) && odd.UserInfo.Length > 0) throw new ArgumentException(L.En("For safety an address with a name or password before the @ isn't used: it can look like another server"));
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0) throw new ArgumentException(L.En("That doesn't look like a server address"));
        return u;
    }

    static readonly Lazy<HttpClient> Web = new(() =>
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 1 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Convertino/" + Cli.Version);
        return http;
    });

    static async Task<Rfc3161TimestampToken> Stamp(Uri server, SignerInfo signature, CancellationToken ct)
    {
        var ask = Rfc3161TimestampRequest.CreateFromSignerInfo(signature, HashAlgorithmName.SHA256, null, RandomNumberGenerator.GetBytes(8), true);
        try
        {
            using var body = new ByteArrayContent(ask.Encode()) { Headers = { ContentType = new MediaTypeHeaderValue("application/timestamp-query") } };
            using var r = await Web.Value.PostAsync(server, body, ct);
            if ((int)r.StatusCode is >= 300 and < 400) throw new IOException(L.En("The time server {0} sends on to another address. For safety that isn't followed: enter the right address yourself", server.Host));
            if (!r.IsSuccessStatusCode) throw new IOException(L.En("The time server {0} answered {1}", server.Host, (int)r.StatusCode));
            var token = ask.ProcessResponse(await r.Content.ReadAsByteArrayAsync(ct), out _);
            if (!token.VerifySignatureForSignerInfo(signature, out _)) throw new CryptographicException("the token doesn't fit");
            return token;
        }
        catch (HttpRequestException ex) { throw new IOException(L.En("The time server {0} can't be reached", server.Host), ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException(L.En("The time server {0} can't be reached", server.Host), ex); }
        catch (CryptographicException ex) { throw new IOException(L.En("The time server {0} gave no usable answer", server.Host), ex); }
    }

    // ---------- what is appended ----------

    static string Date(DateTimeOffset t) => $"D:{t:yyyyMMddHHmmss}{(t.Offset < TimeSpan.Zero ? '-' : '+')}{t.Offset:hh}'{t.Offset:mm}'";

    /// <summary>The whole new file with a hole for the signature, and where that is (its angle brackets included).</summary>
    static (byte[] File, int From, int To) Prepare(string src, X509Certificate2 cert, SealLook look, string? password, int room)
    {
        var d = Open(src, password);
        Signable(d);
        var pages = d.Pages();
        var fields = Fields(d, pages);
        int next = d.Sections.Select(s => s.Trailer.At("Size") is long l and < 20_000_000 ? (int)l : 0).Append(d.Xref.Keys.Max() + 1).Max();
        var edits = new SortedDictionary<int, (int Gen, object? V)>();
        Ref New(object? v) { edits[next] = (0, v); return new(next++, 0); }
        int Gen(int num) => d.Xref[num] is { Kind: 1 } e ? e.Index : 0;
        void Change(Ref r, object v)
        {
            // which of two equal entries counts is a matter of opinion: writing down one of them could change what others see
            if (d.Object(r.Num) is Dict { Twice: true }) throw new IOException(Unsound);
            edits[r.Num] = (Gen(r.Num), v);
        }

        int page = Math.Clamp(look.Page, 1, pages.Count) - 1;
        Dict field;
        Ref fieldId;
        Ref sig = New(null);
        double[]? box = null;
        if (look.Field is { } wanted)
        {
            var f = fields.FirstOrDefault(f => f.Name == wanted) ?? throw new IOException(L.En("There is no signature field called {0}", wanted));
            if (f.V != null) throw new IOException(L.En("The field {0} is signed already", wanted));
            if (f.Id is not { } id || Locked(d, wanted)) throw new IOException(L.En("The field {0} is locked", wanted));
            if (d.DictAt(f.D.At("SV")) is { } sv && d.Get(sv.At("Ff")) is long and not 0) throw new IOException(L.En("The field {0} asks for a special kind of signature that isn't supported here", wanted));
            // a lock would have to be repeated inside the signature
            if (d.Get(f.D.At("Kids")) is Arr { Count: > 0 } || f.D.ContainsKey("Lock")) throw new IOException(L.En("The field {0} is built in a way that isn't supported here", wanted));
            (field, fieldId) = (new Dict(f.D), id);
            if (f.Page >= 0) page = f.Page;
            if (d.Box(f.D.At("Rect")) is { } r && r.X2 - r.X1 > 1 && r.Y2 - r.Y1 > 1) box = [r.X1, r.Y1, r.X2, r.Y2];
        }
        else
        {
            string name;
            int i = 1;
            do name = $"Signature{i++}"; while (Taken(d, name));
            field = new Dict { ["Type"] = new Name("Annot"), ["Subtype"] = new Name("Widget"), ["FT"] = new Name("Sig"), ["T"] = Str.Of(name), ["F"] = 132L, ["Rect"] = new Arr([0L, 0L, 0L, 0L]) };
            fieldId = New(null);
            if (pages[page].Id is not { } p) throw new IOException(Doc.Damaged);
            field["P"] = p;
            if (look.Visible)
            {
                var f = d.Frame(pages[page].All);
                box = Place(f, look.At);
                field["Rect"] = new Arr(box.Select(v => (object?)Real.Of(v)));
            }
            // onto its page
            var own = (Dict)d.Object(p.Num)!;
            var annots = d.Get(own.At("Annots")) as Arr;
            var list = new Arr(annots ?? []) { fieldId };
            if (annots != null && own.At("Annots") is Ref shared) Change(shared, list); else Change(p, new Dict(own) { ["Annots"] = list });
            // and into the form
            var rootId = d.Trailer.At("Root") as Ref? ?? throw new IOException(Doc.Damaged);
            var form = d.DictAt(d.Root.At("AcroForm"));
            var more = new Dict(form ?? []) { ["SigFlags"] = 3L };
            var all = d.Get(form?.At("Fields")) as Arr;
            if (all != null && form!.At("Fields") is Ref known) Change(known, new Arr(all) { fieldId }); else more["Fields"] = new Arr(all ?? []) { fieldId };
            if (form != null && d.Root.At("AcroForm") is Ref formId) Change(formId, more); else Change(rootId, new Dict(d.Root) { ["AcroForm"] = more });
        }
        field["V"] = sig;
        var now = DateTimeOffset.Now;
        if (box != null && (look.Visible || look.Field != null))
            field["AP"] = new Dict { ["N"] = Look(look, cert, now, d.Turn(pages[page].All), box[2] - box[0], box[3] - box[1], New) };
        edits[fieldId.Num] = (Gen0(fieldId.Num), field);
        int Gen0(int n) => d.Xref.ContainsKey(n) ? Gen(n) : 0;

        // what is appended; places count from the start of the file
        using var o = new MemoryStream(room * 2 + 200_000);
        int Here() => checked(d.Bytes.Length + (int)o.Position);
        if (d.Bytes[^1] is not ((byte)'\n' or (byte)'\r')) o.WriteByte((byte)'\n');
        var at = new SortedDictionary<int, Doc.Entry>();
        int from = 0, to = 0, range = 0;
        foreach (var (num, (gen, v)) in edits)
        {
            at[num] = new(1, Here(), gen);
            if (num != sig.Num) { Text.Object(o, new(num, gen), v, d.Crypt); continue; }
            var id = new Ref(num, 0);
            void Put(string s) => o.Write(Encoding.ASCII.GetBytes(s));
            Put($"{num} 0 obj\n<</Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached /ByteRange ");
            range = Here();
            Put(new string(' ', 48));
            foreach (var (k, text) in new[] { ("M", Date(now)), ("Name", Certs.Name(cert)), ("Reason", look.Reason.Trim()), ("Location", look.Place.Trim()) })
            {
                if (text.Length == 0) continue;
                Put($" /{k} ");
                Text.Put(o, Str.Of(text), d.Crypt == null ? null : b => d.Crypt.Encrypt(b, id, false));
            }
            Put(" /Contents ");
            from = Here();
            Put("<" + new string('0', room * 2) + ">");
            to = Here();
            Put(">>\nendobj\n");
        }
        // the same kind of table as the file's newest one: readers may refuse a mixture
        var trailer = new Dict();
        foreach (var k in new[] { "Root", "Info", "ID", "Encrypt" }) if (d.Trailer.At(k) is { } v) trailer[k] = v;
        trailer["Prev"] = (long)d.StartXref;
        int table = Here();
        if (d.Sections[0].Stream)
        {
            at[next] = new(1, table, 0);
            trailer["Size"] = (long)next + 1;
            Text.Object(o, new(next, 0), Text.Xref(trailer, at), null);
        }
        else
        {
            trailer["Size"] = (long)next;
            Text.Table(o, at, trailer);
        }
        o.Write(Encoding.ASCII.GetBytes($"startxref\n{table}\n%%EOF\n"));
        var file = GC.AllocateUninitializedArray<byte>(Here());
        d.Bytes.CopyTo(file, 0);
        o.GetBuffer().AsSpan(0, (int)o.Position).CopyTo(file.AsSpan(d.Bytes.Length));
        Encoding.ASCII.GetBytes($"[0 {from} {to} {file.Length - to}]").CopyTo(file, range);
        return (file, from, to);
    }

    static bool Taken(Doc d, string name) => d.Get(d.DictAt(d.Root.At("AcroForm"))?.At("Fields")) is Arr a && a.Any(f => d.Get(d.DictAt(f)?.At("T")) is Str t && t.Text == name);

    /// <summary>A place given in fractions of the page as shown → a rectangle of the page itself.</summary>
    static double[] Place(PdfInk.Frame f, RectD at)
    {
        double w = Math.Clamp(at.Width, .01, 1) * f.ViewW, h = Math.Clamp(at.Height, .005, 1) * f.ViewH;
        double x = Math.Clamp(at.X * f.ViewW, 0, f.ViewW - w), y = f.ViewH - Math.Clamp(at.Y * f.ViewH, 0, f.ViewH - h) - h;
        var (a, b, c, d, e, g) = f.Matrix;
        double x1 = a * x + c * y + e, y1 = b * x + d * y + g, x2 = a * (x + w) + c * (y + h) + e, y2 = b * (x + w) + d * (y + h) + g;
        return [Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2)];
    }

    /// <summary>The lines that go beside the picture.</summary>
    public static string[] Lines(string name, SealLook look, DateTimeOffset now) =>
        [name, .. new[] { look.Reason.Trim(), look.Place.Trim() }.Where(s => s.Length > 0), $"{now:yyyy-MM-dd HH:mm} {(now.Offset < TimeSpan.Zero ? '-' : '+')}{now.Offset:hh\\:mm}"];

    /// <summary>Draws what the signature looks like, w × h points: the picture on the left (or alone), the text beside it.</summary>
    static void Draw(XGraphics g, SealLook look, string name, DateTimeOffset now, double w, double h)
    {
        double left = 0;
        if (look.Picture != null)
        {
            using var img = XImage.FromStream(new MemoryStream(look.Picture));
            double room = look.Text ? w * .45 : w, k = Math.Min(room / img.PixelWidth, h / img.PixelHeight);
            g.DrawImage(img, (room - img.PixelWidth * k) / 2, (h - img.PixelHeight * k) / 2, img.PixelWidth * k, img.PixelHeight * k);
            left = room + w * .02;
        }
        if (!look.Text) return;
        var lines = Lines(name, look, now);
        // as large as fits, the name a bit larger than the rest
        var fonts = lines.Select((s, i) => PdfInk.Font(s, i == 0 ? 12 : 9, out _)).ToArray();
        double wide = lines.Select((s, i) => g.MeasureString(s, fonts[i]).Width).Max(), high = 15 + 11.5 * (lines.Length - 1);
        double scale = Math.Min((w - left) / Math.Max(1, wide), h / high), y = (h - high * scale) / 2;
        for (int i = 0; i < lines.Length; i++)
        {
            double step = (i == 0 ? 15 : 11.5) * scale;
            g.DrawString(lines[i], PdfInk.Font(lines[i], (i == 0 ? 12 : 9) * scale, out _), i == 0 ? XBrushes.Black : new XSolidBrush(XColor.FromArgb(70, 70, 70)), new XPoint(left, y + step * .8));
            y += step;
        }
    }

    /// <summary>A form object for the widget, drawn by PDFsharp in a file of its own (it embeds the letters used) and taken over from there.</summary>
    static Ref Look(SealLook look, X509Certificate2 cert, DateTimeOffset now, int turn, double w, double h, Func<object?, Ref> add)
    {
        // on a turned page the drawing is turned back, so it stands upright as shown
        if (turn is 90 or 270) (w, h) = (h, w);
        var small = new Doc(Drawing(look, Certs.Name(cert), now, w, h));
        var page = small.Pages()[0].All;
        var map = new Dictionary<int, Ref>();
        object? Take(object? v)
        {
            switch (v)
            {
                case Ref r:
                    if (map.TryGetValue(r.Num, out var known)) return known;
                    var got = small.Get(r);
                    return map[r.Num] = add(Take(got));
                case Arr a: return new Arr(a.Select(Take));
                case Dict d: { var o = new Dict(); foreach (var (k, x) in d) if (k != "Parent") o[k] = Take(x); return o; }
                case Strm s: return new Strm { D = (Dict)Take(s.D)!, Own = s.Raw().ToArray() };
                default: return v;
            }
        }
        using var body = new MemoryStream();
        foreach (var c in small.Get(page.At("Contents")) is Arr list ? list : new Arr([page.At("Contents")]))
            if (small.Get(c) is Strm s) { body.Write(small.Decode(s)); body.WriteByte((byte)'\n'); }
        var form = new Dict { ["Type"] = new Name("XObject"), ["Subtype"] = new Name("Form"), ["BBox"] = new Arr([0L, 0L, Real.Of(w), Real.Of(h)]), ["Resources"] = Take(small.Get(page.At("Resources"))) };
        if (turn != 0) form["Matrix"] = new Arr((turn switch { 90 => new long[] { 0, 1, -1, 0, 0, 0 }, 180 => [-1, 0, 0, -1, 0, 0], _ => [0, -1, 1, 0, 0, 0] }).Select(v => (object?)v));
        return add(Strm.Pack(form, body.ToArray()));
    }

    static byte[] Drawing(SealLook look, string name, DateTimeOffset now, double w, double h)
    {
        using var doc = new PdfSharp.Pdf.PdfDocument();
        var page = doc.AddPage();
        page.Width = XUnit.FromPoint(w);
        page.Height = XUnit.FromPoint(h);
        using (var g = XGraphics.FromPdfPage(page)) Draw(g, look, name, now, w, h);
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    /// <summary>What the visible part will look like, for the window.</summary>
    public static async Task<byte[]> Preview(SealLook look, string name, double w, double h, int pixels)
    {
        var tmp = Path.Combine(Paths.Temp, $"seal-{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(tmp, await Task.Run(() => Drawing(look, name, DateTimeOffset.Now, w, h)));
            using var img = new MagickImage(await PdfPages.Render(tmp, 1, (w, h), pixels));
            // the paper is white; the page underneath must show through
            img.Alpha(AlphaAction.Set);
            img.ColorFuzz = new Percentage(1);
            img.Transparent(MagickColors.White);
            return img.ToByteArray(MagickFormat.Png32);
        }
        finally { try { File.Delete(tmp); } catch (Exception ex) { Log.Error("seal preview", ex); } }
    }
}

/// <summary>A PDF open in the window that signs it.</summary>
public sealed record CertFile(PageSource Source, Seals.Facts Facts, string? Password);
