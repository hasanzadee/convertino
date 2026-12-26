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
        if (name.Length is 0 or > 64) throw new ArgumentException(L.En("The name needs 1 to 64 characters"));
        if (name.Any(char.IsControl)) throw new ArgumentException(L.En("The name needs 1 to 64 characters"));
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
