using System.Collections.Concurrent;
using System.Formats.Asn1;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Convertino.Services;

/// <summary>
/// Lists of withdrawn certificates (CRLs): read, checked against the issuer, and fetched. The system isn't left to do that, as it
/// would ask whoever a certificate names, and a certificate in a PDF can name anybody. Here only servers that were shown to the
/// person are asked, by plain http or https, at public addresses, and an answer counts only with the issuer's own signature.
/// </summary>
static class Withdrawn
{
    public enum Answer { Unknown, Fine, Gone }

    // ---------- the addresses in a certificate ----------

    /// <summary>Where its issuer keeps the list, as far as that can be asked.</summary>
    public static List<Uri> Addresses(X509Certificate2 c)
    {
        var list = new List<Uri>();
        try
        {
            foreach (var x in c.Extensions.Where(x => x.Oid?.Value == "2.5.29.31"))
            {
                var points = new AsnReader(x.RawData, AsnEncodingRules.DER).ReadSequence();
                while (points.HasData && list.Count < 10) foreach (var s in Names(points.ReadSequence())) if (Address(s) is { } u && !list.Contains(u)) list.Add(u);
            }
        }
        catch (AsnContentException) { }
        return list;
    }

    /// <summary>The addresses in a distribution point: [0] { [0] { [6] uri … } }.</summary>
    static List<string> Names(AsnReader point)
    {
        var o = new List<string>();
        Asn1Tag t0 = new(TagClass.ContextSpecific, 0, true), uri = new(TagClass.ContextSpecific, 6);
        if (!point.HasData || !point.PeekTag().HasSameClassAndValue(t0)) return o;
        var name = point.ReadSequence(t0);
        if (!name.HasData || !name.PeekTag().HasSameClassAndValue(t0)) return o;
        var all = name.ReadSequence(t0);
        while (all.HasData) if (all.PeekTag().HasSameClassAndValue(uri)) o.Add(all.ReadCharacterString(UniversalTagNumber.IA5String, uri)); else all.ReadEncodedValue();
        return o;
    }

    /// <summary>Only what reads the same to a person and to the network: http or https, nobody's name before an @, no odd letters.</summary>
    public static Uri? Address(string s)
    {
        if (s.Length > 2000 || s.Any(c => c is <= ' ' or '\\' or >= (char)127) || !Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        if (u.UserInfo.Length > 0 || s.Split('/', 4) is not [_, "", var server, ..] || server.Contains('@') || u.IdnHost.Length == 0 || u.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)) return null;
        return IPAddress.TryParse(u.IdnHost, out var ip) && !Allowed(ip) || !Local && (u.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) || u.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) ? null : u;
    }

    /// <summary>"crl.example.com:80": what is shown is what is connected to.</summary>
    public static string Server(Uri u) => (u.HostNameType == UriHostNameType.IPv6 ? $"[{u.IdnHost}]" : u.IdnHost) + ":" + u.Port;

    /// <summary>For the tests, whose servers run on this very computer.</summary>
    static readonly bool Local = Environment.GetEnvironmentVariable("CONVERTINO_TEST_LOCAL_SERVERS") == "1";
    static bool Allowed(IPAddress a) => Local || Public(a);

    /// <summary>An address of the internet, not of this computer, its network or a special use.</summary>
    public static bool Public(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        var b = a.GetAddressBytes();
        if (b.Length == 4)
            return !(b[0] is 0 or 10 or 127 or >= 224 || b[0] == 100 && b[1] is >= 64 and < 128 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168
                || b[0] == 192 && b[1] == 0 && b[2] is (0 or 2) || b[0] == 192 && b[1] == 88 && b[2] == 99 || b[0] == 198 && b[1] is (18 or 19) || b[0] == 198 && b[1] == 51 && b[2] == 100 || b[0] == 203 && b[1] == 0 && b[2] == 113);
        // networks without IPv4 write one of its addresses into the last four bytes
        if (b.AsSpan(0, 12).SequenceEqual((ReadOnlySpan<byte>)[0, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0])) return Public(new IPAddress(b.AsSpan(12)));
        // 2000::/3 without Teredo, documentation and 6to4, which can hide an address inside
        return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 1 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8)) && !(b[0] == 0x20 && b[1] == 2) && !(b[0] == 0x3f && b[1] == 0xff);
    }

    // ---------- asking ----------

    static readonly Lazy<HttpClient> Web = new(() =>
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            // no proxy: it would look the name up itself, and who is asked couldn't be checked
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), MaxConnectionsPerServer = 2,
            ConnectCallback = async (c, ct) =>
            {
                var all = IPAddress.TryParse(c.DnsEndPoint.Host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(c.DnsEndPoint.Host, ct);
                Exception? last = null;
                foreach (var a in all.Where(Allowed))
                {
                    var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try { await s.ConnectAsync(new IPEndPoint(a, c.DnsEndPoint.Port), ct); return new NetworkStream(s, true); }
                    catch (SocketException ex) { s.Dispose(); last = ex; }
                    catch { s.Dispose(); throw; }
                }
                throw new HttpRequestException(last == null ? "not an address of the internet" : last.Message, last);
            },
        }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Convertino/" + Cli.Version);
        return http;
    });

    /// <summary>One round of asking: whom that is allowed for, and what came back, each address once.</summary>
    public sealed class Round(IEnumerable<string> servers)
    {
        readonly HashSet<string> _servers = [.. servers];
        readonly ConcurrentDictionary<string, byte[]?> _got = [];

        /// <summary>The first list that says something about this certificate.</summary>
        public Answer Ask(X509Certificate2 c, X509Certificate2 issuer, CancellationToken ct)
        {
            foreach (var u in Addresses(c).Where(u => _servers.Contains(Server(u))))
            {
                if (!_got.TryGetValue(u.AbsoluteUri, out var list)) { if (_got.Count >= 20) break; _got[u.AbsoluteUri] = list = Fetch(u, ct); }
                if (list != null && Look(list, c, issuer) is var a and not Answer.Unknown) return a;
            }
            return Answer.Unknown;
        }

        byte[]? Fetch(Uri u, CancellationToken ct)
        {
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    using var r = Web.Value.GetAsync(u, ct).GetAwaiter().GetResult();
                    if ((int)r.StatusCode is >= 300 and < 400 && r.Headers.Location is { } to)
                    {
                        // only to another place on the servers that were shown
                        if (Address(new Uri(u, to).AbsoluteUri) is not { } next || !_servers.Contains(Server(next))) { Log.Info("certificate list: sent on to a server that wasn't agreed to"); return null; }
                        u = next;
                        continue;
                    }
                    return r.IsSuccessStatusCode ? r.Content.ReadAsByteArrayAsync(ct).GetAwaiter().GetResult() : null;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UriFormatException || ex is OperationCanceledException && !ct.IsCancellationRequested) { Log.Info("certificate list: " + ex.Message); }
            return null;
        }
    }

    // ---------- reading a list ----------

    /// <summary>Is the certificate on this list? Only the certificate's own issuer can say so: name and signature have to be theirs.</summary>
    /// <returns>To clear a certificate the list has to be of today and about all of them; to accuse it, an old one will do.</returns>
    public static Answer Look(byte[] list, X509Certificate2 c, X509Certificate2 issuer)
    {
        try
        {
            if (list is [(byte)'-', ..]) list = PemEncoding.TryFind(System.Text.Encoding.ASCII.GetString(list), out var pem) ? Convert.FromBase64String(System.Text.Encoding.ASCII.GetString(list)[pem.Base64Data]) : list;
            var outer = new AsnReader(list, AsnEncodingRules.DER).ReadSequence();
            var signed = outer.PeekEncodedValue();
            var t = outer.ReadSequence();
            var method = outer.PeekEncodedValue();
            outer.ReadSequence();
            if (t.PeekTag().HasSameClassAndValue(Asn1Tag.Integer)) t.ReadInteger();
            if (!t.ReadEncodedValue().Span.SequenceEqual(method.Span)) return Answer.Unknown;
            var by = t.ReadEncodedValue();
            if (!by.Span.SequenceEqual(c.IssuerName.RawData) || !by.Span.SequenceEqual(issuer.SubjectName.RawData)) return Answer.Unknown;
            if (issuer.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } ku && (ku.KeyUsages & X509KeyUsageFlags.CrlSign) == 0) return Answer.Unknown;
            if (!Certs.Holds(issuer, method, signed.Span, outer.ReadBitString(out _))) return Answer.Unknown;

            DateTimeOffset When(AsnReader r) => r.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? r.ReadUtcTime() : r.ReadGeneralizedTime();
            bool Date(AsnReader r) => r.HasData && (r.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) || r.PeekTag().HasSameClassAndValue(Asn1Tag.GeneralizedTime));
            var now = DateTimeOffset.UtcNow;
            bool current = When(t) <= now.AddMinutes(10);
            current &= Date(t) && When(t) >= now;
            AsnReader? entries = t.HasData && t.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence) ? t.ReadSequence() : null;
            // a list for some certificates or reasons only can't clear the others
            var tag0 = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            if (t.HasData && t.PeekTag().HasSameClassAndValue(tag0))
                for (var all = t.ReadSequence(tag0).ReadSequence(); all.HasData;)
                {
                    var x = all.ReadSequence();
                    var id = x.ReadObjectIdentifier();
                    bool critical = x.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && x.ReadBoolean();
                    if (id == "2.5.29.27") current = false;
                    else if (id == "2.5.29.28")
                    {
                        var scope = new AsnReader(x.ReadOctetString(), AsnEncodingRules.DER).ReadSequence();
                        if (scope.HasData && scope.PeekTag().HasSameClassAndValue(tag0))
                        {
                            var own = Addresses(c);
                            if (!Names(scope).Any(n => Address(n) is { } u && own.Contains(u))) current = false;
                        }
                        while (scope.HasData)
                        {
                            int kind = scope.PeekTag().TagValue;
                            if (kind == 4) return Answer.Unknown; // entries of other issuers
                            bool ca = c.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority);
                            if (!(kind == 1 && !ca || kind == 2 && ca)) current = false;
                            scope.ReadEncodedValue();
                        }
                    }
                    else if (critical) current = false;
                }
            var number = c.SerialNumberBytes.Span.TrimStart((byte)0);
            while (entries is { HasData: true }) if (entries.ReadSequence().ReadIntegerBytes().Span.TrimStart((byte)0).SequenceEqual(number)) return Answer.Gone;
            return current ? Answer.Fine : Answer.Unknown;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or FormatException or InvalidOperationException) { return Answer.Unknown; }
    }
}
