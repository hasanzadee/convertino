using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Convertino.Services;

/// <summary>Certificates to sign with: from a .p12 / .pfx file, from the system's own store (smart cards and tokens show up there too), or a new self-made one.</summary>
public static class Certs
{
    /// <summary>One with its private key, and the certificates that came along and vouch for it.</summary>
    public sealed record Id(X509Certificate2 Cert, X509Certificate2Collection Others) : IDisposable
    {
        public void Dispose() { Cert.Dispose(); foreach (var c in Others) c.Dispose(); }
    }

    /// <summary>How often the password is hashed in a file made here (OWASP's advice for PBKDF2 with SHA-256).</summary>
    const int Rounds = 600_000;

    public static Id FromFile(string path, string password)
    {
        if (new FileInfo(path).Length > 10 << 20) throw new IOException(L.En("This isn't a certificate file (.p12 or .pfx)"));
        // the key stays in memory; macOS can only do that in a keychain of its own, which goes when the app closes
        var flags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        X509Certificate2Collection all;
        try { all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, flags, new Pkcs12LoaderLimits { MacIterationLimit = 2_000_000, IndividualKdfIterationLimit = 2_000_000, TotalKdfIterationLimit = 6_000_000 }); }
        catch (CryptographicException ex)
        {
            Log.Error("certificate file: " + ex.GetType().Name, new IOException(ex.Message));
            bool p12;
            try { var r = new AsnReader(File.ReadAllBytes(path), AsnEncodingRules.BER).ReadSequence(); p12 = r.TryReadInt32(out int v) && v == 3; } catch (AsnContentException) { p12 = false; }
            throw new IOException(p12 ? L.En("Wrong password for this certificate file") : L.En("This isn't a certificate file (.p12 or .pfx)"));
        }
        var mine = all.Where(c => c.HasPrivateKey).OrderBy(c => Problem(c) == null ? 0 : 1).FirstOrDefault();
        if (mine == null) { foreach (var c in all) c.Dispose(); throw new IOException(L.En("There is no private key in this file: a certificate alone can't sign")); }
        return new(mine, [.. all.Where(c => c != mine)]);
    }

    /// <summary>Does this system keep personal certificates (Windows, the macOS keychain)?</summary>
    public static bool HasStore => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>The user's own ones that can sign now. Dev runs show made-up ones instead of these.</summary>
    public static List<X509Certificate2> FromStore()
    {
        if (!HasStore) return [];
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            return [.. store.Certificates.Where(c => c.HasPrivateKey && Problem(c) == null).OrderBy(Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (CryptographicException ex) { Log.Error("certificate store", ex); return []; }
    }

    /// <summary>Whom it belongs to, ready to be shown: all common names there are, as one alone could be the wrong one.</summary>
    public static string Name(X509Certificate2 c) => Name(c.SubjectName);
    public static string Issuer(X509Certificate2 c) => Name(c.IssuerName);

    static string Name(X500DistinguishedName n)
    {
        var found = new List<string>();
        try
        {
            var all = new AsnReader(n.RawData, AsnEncodingRules.DER).ReadSequence();
            while (all.HasData)
                for (var part = all.ReadSetOf(true); part.HasData;)
                {
                    var one = part.ReadSequence();
                    if (one.ReadObjectIdentifier() != "2.5.4.3") continue;
                    var tag = one.PeekTag();
                    var text = Enum.IsDefined((UniversalTagNumber)tag.TagValue) && (UniversalTagNumber)tag.TagValue is var kind and (UniversalTagNumber.UTF8String or UniversalTagNumber.PrintableString or UniversalTagNumber.IA5String or UniversalTagNumber.BMPString or UniversalTagNumber.T61String or UniversalTagNumber.NumericString or UniversalTagNumber.VisibleString)
                        ? one.ReadCharacterString(kind) : System.Text.Encoding.Latin1.GetString(one.PeekContentBytes().Span);
                    if (Seals.Clean(text) is { Length: > 0 } clean) found.Add(clean);
                }
        }
        catch (Exception ex) when (ex is AsnContentException or ArgumentException or InvalidOperationException) { found.Clear(); }
        return found.Count > 0 ? string.Join(" + ", found.Distinct().Take(5)) : Seals.Clean(n.Name) is { Length: > 0 } whole ? whole : "?";
    }

    public static bool SelfSigned(X509Certificate2 c) => c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData);

    static string Day(DateTime t) => t.ToString("d", L.Culture);

    /// <summary>"from Example CA · until 5/1/2030"</summary>
    public static string Details(X509Certificate2 c) => (SelfSigned(c) ? L.T("self-made") : L.T("from {0}", Issuer(c))) + " · " + L.T("until {0}", Day(c.NotAfter));

    public static string About(X509Certificate2 c) => $"{Name(c)} · {Details(c)}";

    /// <summary>May the certificate sign documents, by what its issuer wrote into it?</summary>
    public static bool ForSigning(X509Certificate2 c)
    {
        if (c.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } ku && (ku.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0) return false;
        if (c.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is not { } eku) return true;
        // any use, documents (IETF, Microsoft, Adobe), mail, code. Not logging in: every website's certificate may do that, too
        string[] fine = ["2.5.29.37.0", "1.3.6.1.5.5.7.3.36", "1.3.6.1.4.1.311.10.3.12", "1.2.840.113583.1.1.5", "1.3.6.1.5.5.7.3.4", "1.3.6.1.5.5.7.3.3"];
        return eku.EnhancedKeyUsages.Cast<Oid>().Any(o => fine.Contains(o.Value));
    }

    // ---------- how strong ----------

    /// <summary>Hash of a signature method, or null when it is outdated or not known.</summary>
    /// <param name="method">AlgorithmIdentifier: which, and its settings.</param>
    static (HashAlgorithmName Hash, bool Pss)? Method(ReadOnlyMemory<byte> method)
    {
        var a = new AsnReader(method, AsnEncodingRules.BER).ReadSequence();
        HashAlgorithmName? Sha(string? oid) => oid switch
        {
            "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256, "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384, "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
            "2.16.840.1.101.3.4.2.8" => HashAlgorithmName.SHA3_256, "2.16.840.1.101.3.4.2.9" => HashAlgorithmName.SHA3_384, "2.16.840.1.101.3.4.2.10" => HashAlgorithmName.SHA3_512, _ => null,
        };
        switch (a.ReadObjectIdentifier())
        {
            case "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2": return (HashAlgorithmName.SHA256, false);
            case "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3": return (HashAlgorithmName.SHA384, false);
            case "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4": return (HashAlgorithmName.SHA512, false);
            case "2.16.840.1.101.3.4.3.14" or "2.16.840.1.101.3.4.3.10": return (HashAlgorithmName.SHA3_256, false);
            case "2.16.840.1.101.3.4.3.15" or "2.16.840.1.101.3.4.3.11": return (HashAlgorithmName.SHA3_384, false);
            case "2.16.840.1.101.3.4.3.16" or "2.16.840.1.101.3.4.3.12": return (HashAlgorithmName.SHA3_512, false);
            // RSA-PSS keeps its hash in the settings; without it there it is SHA-1
            case "1.2.840.113549.1.1.10":
                var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
                if (!a.HasData || a.ReadSequence() is not { HasData: true } p || !p.PeekTag().HasSameClassAndValue(tag)) return null;
                return Sha(p.ReadSequence(tag).ReadSequence().ReadObjectIdentifier()) is { } h ? (h, true) : null;
            default: return null;
        }
    }

    /// <summary>The method of a signature itself. Its hash is named apart from it; in RSA-PSS it has to be the same one, or it wouldn't have been accepted.</summary>
    public static bool Strong(string? method)
    {
        if (method is "1.2.840.113549.1.1.1" or "1.2.840.10045.2.1" or "1.2.840.113549.1.1.10") return true;
        if (method == null) return false;
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence()) w.WriteObjectIdentifier(method);
        return Method(w.Encode()) != null;
    }

    /// <summary>Is its key long enough, and what its issuer signed it with safe? A root is trusted by itself, so its own signature doesn't matter.</summary>
    public static bool Strong(X509Certificate2 c, bool root)
    {
        try
        {
            using var rsa = c.GetRSAPublicKey();
            using var ec = c.GetECDsaPublicKey();
            if (rsa != null ? rsa.KeySize < 2048 : ec == null || ec.KeySize < 224) return false;
            if (root && SelfSigned(c)) return true;
            var all = new AsnReader(c.RawDataMemory, AsnEncodingRules.BER).ReadSequence();
            all.ReadEncodedValue();
            return Method(all.PeekEncodedValue()) != null;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException) { return false; }
    }

    /// <summary>Did the owner of this certificate sign these bytes?</summary>
    public static bool Holds(X509Certificate2 by, ReadOnlyMemory<byte> method, ReadOnlySpan<byte> data, byte[] signature)
    {
        if (Method(method) is not var (hash, pss)) return false;
        using var rsa = by.GetRSAPublicKey();
        if (rsa != null) return rsa.VerifyData(data, signature, hash, pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
        using var ec = by.GetECDsaPublicKey();
        return !pss && ec != null && ec.VerifyData(data, signature, hash, DSASignatureFormat.Rfc3279DerSequence);
    }

    /// <summary>Why it can't be used, in English for an exception; null when it can.</summary>
    public static string? Problem(X509Certificate2 c)
    {
        var now = DateTime.Now;
        if (!c.HasPrivateKey) return L.En("There is no private key in this file: a certificate alone can't sign");
        if (now > c.NotAfter) return L.En("This certificate ended on {0}: a signature with it wouldn't count", Day(c.NotAfter));
        if (now < c.NotBefore) return L.En("This certificate only starts on {0}", Day(c.NotBefore));
        if (!ForSigning(c)) return L.En("This certificate isn't meant for signing documents");
        using var rsa = c.GetRSAPublicKey();
        if (rsa != null) return rsa.KeySize < 2048 ? L.En("The key of this certificate is too short to be safe ({0} bits)", rsa.KeySize) : null;
        using var ec = c.GetECDsaPublicKey();
        return ec == null ? L.En("This kind of key can't sign PDFs: RSA or ECDSA is needed") : null;
    }

    /// <summary>
    /// A certificate nobody vouches for: whoever has it can show that a file wasn't changed since they signed it, not who they are.
    /// </summary>
    public static void Create(string name, string password, string dst, int years = 5)
    {
        name = name.Trim();
        if (name.Length is 0 or > 64) throw new ArgumentException(L.En("The name needs 1 to 64 letters"));
        if (name.Any(char.IsControl)) throw new ArgumentException(L.En("The name needs 1 to 64 letters"));
        if (password.Length == 0) throw new ArgumentException(L.En("The password is empty"));
        using var key = RSA.Create(3072);
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(name);
        var r = new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        r.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        r.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.36")], false));
        r.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(r.PublicKey, false));
        using var cert = r.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-5), DateTimeOffset.Now.AddYears(Math.Clamp(years, 1, 20)));
        var data = cert.ExportPkcs12(new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, Rounds), password);
        var o = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var f = new FileStream(dst, o);
        f.Write(data);
    }
}
