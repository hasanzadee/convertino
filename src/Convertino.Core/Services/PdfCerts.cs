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

    public static Id FromFile(string path, string password)
    {
        if (new FileInfo(path).Length > 10 << 20) throw new IOException(L.En("This isn't a certificate file (.p12 or .pfx)"));
        // the key stays in memory; macOS can only do that in a keychain of its own, which goes when the app closes
        var flags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        X509Certificate2Collection all;
        try { all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, flags); }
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

    public static string Name(X509Certificate2 c)
    {
        var n = c.GetNameInfo(X509NameType.SimpleName, false);
        return n.Length > 0 ? n : c.Subject;
    }

    public static bool SelfSigned(X509Certificate2 c) => c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData);

    static string Day(DateTime t) => t.ToString("d", L.Culture);

    /// <summary>"from Example CA · until 5/1/2030"</summary>
    public static string Details(X509Certificate2 c) => (SelfSigned(c) ? L.T("self-made") : L.T("from {0}", c.GetNameInfo(X509NameType.SimpleName, true))) + " · " + L.T("until {0}", Day(c.NotAfter));

    public static string About(X509Certificate2 c) => $"{Name(c)} · {Details(c)}";

    /// <summary>May the certificate sign documents, by what its issuer wrote into it?</summary>
    public static bool ForSigning(X509Certificate2 c)
    {
        if (c.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } ku && (ku.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0) return false;
        if (c.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is not { } eku) return true;
        // a web server's certificate says nothing about a person: any use, documents (IETF, Microsoft, Adobe), mail, code, logging in
        string[] fine = ["2.5.29.37.0", "1.3.6.1.5.5.7.3.36", "1.3.6.1.4.1.311.10.3.12", "1.2.840.113583.1.1.5", "1.3.6.1.5.5.7.3.4", "1.3.6.1.5.5.7.3.3", "1.3.6.1.5.5.7.3.2", "1.3.6.1.4.1.311.20.2.2"];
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
        var data = cert.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password);
        var o = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var f = new FileStream(dst, o);
        f.Write(data);
    }
}
