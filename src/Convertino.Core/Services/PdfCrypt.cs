using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Convertino.Services.RawPdf;

/// <summary>The PDF is encrypted, and no password or a wrong one was given.</summary>
sealed class PasswordNeeded(bool wrong) : IOException(wrong ? L.En("Wrong password") : L.En("This PDF is protected with a password"))
{
    public bool Wrong => wrong;
}

/// <summary>
/// The format's own encryption (RC4 and AES-128 of older files, AES-256 of newer ones): for whoever has the password. Reads
/// existing files, encrypts what is appended to them the same way, and sets up AES-256 for new ones.
/// </summary>
sealed class Crypt
{
    enum Way { None, Rc4, Aes128, Aes256 }

    byte[] _key = [];
    Way _strings, _streams;
    bool _metadata = true;
    readonly Dictionary<string, Way> _filters = [];

    /// <summary>The number of the encryption dictionary itself, which is never encrypted.</summary>
    public int Own { get; private init; } = -1;
    /// <summary>The password is the one for changing things, not only for opening.</summary>
    public bool Owner { get; private set; }
    /// <summary>It opens without any password (and only restricts what may be done).</summary>
    public bool OpensFreely { get; private set; }
    /// <summary>What the author allows whoever only has the opening password, as the format's bit field.</summary>
    public int Permissions { get; private set; } = -1;
    /// <summary>The bit counted from 1, as the format does: 4 change, 6 annotate and sign, 9 fill in, 11 rearrange pages.</summary>
    public bool Allows(params int[] bits) => Owner || bits.Any(b => (Permissions >> b - 1 & 1) == 1);

    // ---------- opening ----------

    static readonly byte[] Pad = [0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08, 0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A];

    public static Crypt Of(Doc doc, Dict d, int own, string? password)
    {
        int N(string k, int or) => doc.Get(d.At(k)) is long l ? unchecked((int)l) : or;
        byte[] S(string k) => (doc.Get(d.At(k)) as Str)?.Bytes ?? [];
        if (doc.Get(d.At("Filter")) is Name { V: not "Standard" }) throw new IOException(L.En("This PDF is locked with a certificate or a special program, not with a password"));
        int v = N("V", 0), r = N("R", 2), bytes = Math.Clamp(N("Length", 40) / 8, 5, 16);
        var c = new Crypt { Own = own, Permissions = N("P", -1), _metadata = doc.Get(d.At("EncryptMetadata")) is not false };
        if (v is 1 or 2 or 3) { c._strings = c._streams = Way.Rc4; if (v == 1) bytes = 5; }
        else if (v is 4 or 5)
        {
            foreach (var (name, f) in doc.DictAt(d.At("CF")) ?? [])
                if (doc.DictAt(f) is { } cf)
                    c._filters[name] = doc.Get(cf.At("CFM")) is Name m ? m.V switch { "V2" => Way.Rc4, "AESV2" => Way.Aes128, "AESV3" => Way.Aes256, _ => Way.None } : Way.None;
            Way Named(string k) => doc.Get(d.At(k)) is Name n && c._filters.TryGetValue(n.V, out var w) ? w : Way.None;
            (c._strings, c._streams) = (Named("StrF"), Named("StmF"));
            if (v == 4) bytes = 16;
        }
        else throw new IOException(L.En("This PDF is locked in a way that isn't supported"));

        byte[] o = S("O"), u = S("U"), id = doc.Get(doc.Trailer.At("ID")) is Arr { Count: > 0 } ids && doc.Get(ids[0]) is Str s0 ? s0.Bytes : [];
        bool Try(string pw)
        {
            if (r >= 5)
            {
                if (o.Length < 48 || u.Length < 48) return false;
                var p = Utf(pw);
                var u48 = u[..48];
                bool owner = Hash(p, o[32..40], u48, r).AsSpan().SequenceEqual(o.AsSpan(0, 32));
                if (!owner && !Hash(p, u[32..40], [], r).AsSpan().SequenceEqual(u.AsSpan(0, 32))) return false;
                var wrap = owner ? Hash(p, o[40..48], u48, r) : Hash(p, u[40..48], [], r);
                var e = S(owner ? "OE" : "UE");
                if (e.Length < 32) return false;
                using var aes = Aes.Create();
                aes.Key = wrap;
                c._key = aes.DecryptCbc(e.AsSpan(0, 32), new byte[16], PaddingMode.None);
                c.Owner = owner;
                return true;
            }
            var typed = Padded(pw);
            byte[]? Key(byte[] padded)
            {
                var k = MD5.HashData([.. padded, .. o.Take(32), .. Le(c.Permissions), .. id, .. r >= 4 && !c._metadata ? [255, 255, 255, 255] : Array.Empty<byte>()]);
                if (r >= 3) for (int i = 0; i < 50; i++) k = MD5.HashData(k.AsSpan(0, bytes));
                k = k[..bytes];
                byte[] check;
                if (r == 2) { check = Rc4(k, Pad); return u.Length >= 32 && check.AsSpan().SequenceEqual(u.AsSpan(0, 32)) ? k : null; }
                check = MD5.HashData([.. Pad, .. id]);
                for (int i = 0; i < 20; i++) check = Rc4([.. k.Select(x => (byte)(x ^ i))], check);
                return u.Length >= 16 && check.AsSpan().SequenceEqual(u.AsSpan(0, 16)) ? k : null;
            }
            // the owner's password unlocks the user's
            var ok = MD5.HashData(typed);
            if (r >= 3) for (int i = 0; i < 50; i++) ok = MD5.HashData(ok);
            ok = ok[..bytes];
            var user = o.Take(32).ToArray();
            for (int i = r >= 3 ? 19 : 0; i >= 0; i--) user = Rc4([.. ok.Select(x => (byte)(x ^ i))], user);
            if (Key(user) is { } viaOwner) { c._key = viaOwner; c.Owner = true; return true; }
            if (Key(typed) is { } viaUser) { c._key = viaUser; c.Owner = false; return true; }
            return false;
        }
        c.OpensFreely = Try("");
        if (!string.IsNullOrEmpty(password) ? !Try(password) : !c.OpensFreely) throw new PasswordNeeded(!string.IsNullOrEmpty(password));
        return c;
    }

    static byte[] Le(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); return b; }
    static byte[] Padded(string pw) => [.. Encoding.Latin1.GetBytes(pw).Concat(Pad).Take(32)];
    static byte[] Utf(string pw) { var b = Encoding.UTF8.GetBytes(pw.Normalize(NormalizationForm.FormKC)); return b.Length > 127 ? b[..127] : b; }

    static byte[] Hash(byte[] pw, byte[] salt, byte[] user, int r)
    {
        var k = SHA256.HashData([.. pw, .. salt, .. user]);
        if (r == 5) return k;
        int last = 0;
        using var aes = Aes.Create();
        for (int i = 0; i < 64 || last > i - 32; i++)
        {
            byte[] one = [.. pw, .. k, .. user];
            var all = new byte[one.Length * 64];
            for (int j = 0; j < 64; j++) one.CopyTo(all, j * one.Length);
            aes.Key = k[..16];
            var e = aes.EncryptCbc(all, k.AsSpan(16, 16), PaddingMode.None);
            k = (e.Take(16).Sum(x => x) % 3) switch { 0 => SHA256.HashData(e), 1 => SHA384.HashData(e), _ => SHA512.HashData(e) };
            last = e[^1];
        }
        return k[..32];
    }

    static byte[] Rc4(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        var s = new byte[256];
        for (int i = 0; i < 256; i++) s[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++) { j = j + s[i] + key[i % key.Length] & 255; (s[i], s[j]) = (s[j], s[i]); }
        var o = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < o.Length; n++) { i = i + 1 & 255; j = j + s[i] & 255; (s[i], s[j]) = (s[j], s[i]); o[n] = (byte)(data[n] ^ s[s[i] + s[j] & 255]); }
        return o;
    }

    // ---------- objects ----------

    byte[] KeyFor(Way w, Ref id)
    {
        if (w == Way.Aes256) return _key;
        byte[] salt = [(byte)id.Num, (byte)(id.Num >> 8), (byte)(id.Num >> 16), (byte)id.Gen, (byte)(id.Gen >> 8)];
        return MD5.HashData([.. _key, .. salt, .. w == Way.Aes128 ? "sAlT"u8.ToArray() : []])[..Math.Min(16, _key.Length + 5)];
    }

    public byte[] Decrypt(ReadOnlySpan<byte> data, Ref id, bool stream)
    {
        var w = stream ? _streams : _strings;
        if (w == Way.None) return data.ToArray();
        if (w == Way.Rc4) return Rc4(KeyFor(w, id), data);
        if (data.Length < 32) return [];
        using var aes = Aes.Create();
        aes.Key = KeyFor(w, id);
        // the padding is taken off by hand: some programs get it wrong, and the data is good all the same
        var p = aes.DecryptCbc(data[16..(16 + (data.Length - 16) / 16 * 16)], data[..16], PaddingMode.None);
        return p[^1] is >= 1 and <= 16 and var n ? p[..^n] : p;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> data, Ref id, bool stream)
    {
        var w = stream ? _streams : _strings;
        if (w == Way.None) return data.ToArray();
        if (w == Way.Rc4) return Rc4(KeyFor(w, id), data);
        using var aes = Aes.Create();
        aes.Key = KeyFor(w, id);
        var iv = RandomNumberGenerator.GetBytes(16);
        return [.. iv, .. aes.EncryptCbc(data, iv)];
    }

    /// <summary>Cross-reference streams never are encrypted, metadata sometimes isn't, and a stream may opt out by a filter of its own.</summary>
    public bool Covers(Strm s)
    {
        if (s.D.At("Type") is Name { V: "XRef" } || !_metadata && s.D.At("Type") is Name { V: "Metadata" }) return false;
        return s.D.At("Filter") is not (Name { V: "Crypt" }) && !(s.D.At("Filter") is Arr { Count: > 0 } a && a[0] is Name { V: "Crypt" });
    }

    /// <summary>The strings of an object just read, decrypted. A signature's /Contents isn't encrypted: it couldn't be, its place is fixed.</summary>
    public object? Open(object? v, Ref id)
    {
        void Walk(object? x)
        {
            switch (x)
            {
                case Str s: s.Bytes = Decrypt(s.Bytes, id, false); break;
                case Arr a: foreach (var i in a) Walk(i); break;
                case Dict d: foreach (var (k, i) in d) if (!(k == "Contents" && d.ContainsKey("ByteRange"))) Walk(i); break;
                case Strm t: if (t.D.At("Type") is not Name { V: "XRef" }) Walk(t.D); break;
            }
        }
        Walk(v);
        return v;
    }

    // ---------- new files ----------

    /// <summary>AES-256 for a new file, and the dictionary that says so.</summary>
    public static (Crypt, Dict) New(string user, string owner, int permissions)
    {
        var c = new Crypt { _key = RandomNumberGenerator.GetBytes(32), _strings = Way.Aes256, _streams = Way.Aes256, Permissions = permissions, Owner = true };
        (byte[], byte[]) Make(string pw, byte[] u48)
        {
            byte[] p = Utf(pw), salt = RandomNumberGenerator.GetBytes(8), key = RandomNumberGenerator.GetBytes(8);
            using var aes = Aes.Create();
            aes.Key = Hash(p, key, u48, 6);
            return ([.. Hash(p, salt, u48, 6), .. salt, .. key], aes.EncryptCbc(c._key, new byte[16], PaddingMode.None));
        }
        var (u, ue) = Make(user, []);
        var (o, oe) = Make(owner, u);
        byte[] perms = [.. Le(permissions), 255, 255, 255, 255, (byte)'T', (byte)'a', (byte)'d', (byte)'b', .. RandomNumberGenerator.GetBytes(4)];
        using (var aes = Aes.Create()) { aes.Key = c._key; perms = aes.EncryptEcb(perms, PaddingMode.None); }
        return (c, new Dict
        {
            ["Filter"] = new Name("Standard"), ["V"] = 5L, ["R"] = 6L, ["Length"] = 256L, ["P"] = (long)permissions,
            ["O"] = new Str(o, true), ["U"] = new Str(u, true), ["OE"] = new Str(oe, true), ["UE"] = new Str(ue, true), ["Perms"] = new Str(perms, true),
            ["StmF"] = new Name("StdCF"), ["StrF"] = new Name("StdCF"),
            ["CF"] = new Dict { ["StdCF"] = new Dict { ["CFM"] = new Name("AESV3"), ["AuthEvent"] = new Name("DocOpen"), ["Length"] = 32L } },
        });
    }
}
