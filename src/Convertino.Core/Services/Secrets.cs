using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// Keys of online services. Never in settings.json, the log or a command line: Windows encrypts them for this user (DPAPI),
/// macOS keeps them in the keychain, Linux in the secret service (GNOME Keyring, KWallet) when <c>secret-tool</c> is there, and
/// else in a file only this user can read. An environment variable (CONVERTINO_DEEPL_KEY …) goes first, for the command line.
/// The key of a server of one's own belongs to that server (scheme, host and port): another address never gets to see it.
/// </summary>
public static class Secrets
{
    static string Folder => Path.Combine(Paths.AppData, "keys");
    static string Slot(string id, string? server) => server == null ? id : $"{id}-{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(server)))[..24]}";
    static string FileOf(string id) => Path.Combine(Folder, id + (OperatingSystem.IsWindows() ? ".dpapi" : ".key"));
    public static string Variable(string id) => $"CONVERTINO_{id.ToUpperInvariant()}_KEY";

    /// <summary>The variable with the address of an engine that has one; its key from a variable goes there and nowhere else.</summary>
    public static string Place(string id) => $"CONVERTINO_{id.ToUpperInvariant()}_URL";

    // a settings folder of its own (tests, a portable copy) keeps its keys there too, not in this user's keychain
    static bool Own => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONVERTINO_APPDATA")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONVERTINO_HOME"));

    /// <param name="server">For an engine with an address: <see cref="Wire.Origin"/>.</param>
    public static string? Get(string id, string? server = null)
    {
        if (Environment.GetEnvironmentVariable(Variable(id))?.Trim() is { Length: > 0 } v
            && (server == null || Environment.GetEnvironmentVariable(Place(id)) is { Length: > 0 } place && Wire.OriginOf(place) == server)) return v;
        id = Slot(id, server);
        try
        {
            if (OperatingSystem.IsMacOS() && !Own) return Mac.Get(id);
            if (OperatingSystem.IsLinux() && !Own && Vault(null, "lookup", "app", "convertino", "key", id) is { Length: > 0 } found) return found;
            var file = FileOf(id);
            if (!File.Exists(file)) return null;
            var b = File.ReadAllBytes(file);
            return Encoding.UTF8.GetString(OperatingSystem.IsWindows() ? Win.Crypt(b, false) : b).Trim() is { Length: > 0 } s ? s : null;
        }
        catch (Exception ex) { Log.Error($"key {id}: {ex.GetType().Name}"); return null; }
    }

    public static bool Has(string id, string? server = null) => Get(id, server) != null;

    /// <summary>Keep it, or forget it when empty.</summary>
    public static void Set(string id, string? value, string? server = null)
    {
        var label = $"Convertino: {id} {server}".TrimEnd();
        id = Slot(id, server);
        value = value?.Trim();
        bool drop = string.IsNullOrEmpty(value);
        if (OperatingSystem.IsMacOS() && !Own) { Mac.Set(id, drop ? null : value); return; }
        if (OperatingSystem.IsLinux() && !Own)
        {
            if (drop) Vault(null, "clear", "app", "convertino", "key", id);
            else if (Vault(value, "store", "--label=" + label, "app", "convertino", "key", id) != null && Vault(null, "lookup", "app", "convertino", "key", id) == value) { if (File.Exists(FileOf(id))) File.Delete(FileOf(id)); return; }
        }
        var file = FileOf(id);
        if (drop) { if (File.Exists(file)) File.Delete(file); return; }
        var bytes = Encoding.UTF8.GetBytes(value!);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(file, Win.Crypt(bytes, true));
            return;
        }
        Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Delete(file); // an old one may have been made readable to others
        using var f = new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        f.Write(bytes);
    }

    /// <summary>secret-tool's answer, or null when it isn't there, says no or waits for a password nobody types. The secret goes in through its input.</summary>
    static string? Vault(string? input, params string[] args)
    {
        if (Paths.Which("secret-tool") is not { } exe) return null;
        try
        {
            var info = new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var p = Process.Start(info)!;
            _ = p.StandardError.ReadToEndAsync();
            var answer = p.StandardOutput.ReadToEndAsync();
            if (input != null) p.StandardInput.Write(input);
            p.StandardInput.Close();
            if (!p.WaitForExit(input == null ? 5_000 : 60_000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? answer.GetAwaiter().GetResult().TrimEnd('\n') : null;
        }
        catch (Exception ex) { Log.Error($"secret-tool: {ex.GetType().Name}"); return null; }
    }

    static class Win
    {
        [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptProtectData(ref Blob input, string? about, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [DllImport("crypt32.dll", SetLastError = true)]
        static extern bool CryptUnprotectData(ref Blob input, IntPtr about, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        public static byte[] Crypt(byte[] data, bool protect)
        {
            const int NoUi = 1;
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var input = new Blob { Size = data.Length, Data = pin.AddrOfPinnedObject() };
                if (!(protect ? CryptProtectData(ref input, null, 0, 0, 0, NoUi, out var output) : CryptUnprotectData(ref input, 0, 0, 0, 0, NoUi, out output)))
                    throw new IOException(L.En("Windows couldn't read the saved key"));
                var r = new byte[output.Size];
                Marshal.Copy(output.Data, r, 0, r.Length);
                LocalFree(output.Data);
                return r;
            }
            finally { pin.Free(); }
        }
    }

    /// <summary>A generic password in the login keychain.</summary>
    static class Mac
    {
        const string Security = "/System/Library/Frameworks/Security.framework/Security", Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        const int NotFound = -25300;

        [DllImport(Security)] static extern int SecKeychainFindGenericPassword(IntPtr chain, int serviceLength, byte[] service, int accountLength, byte[] account, out int length, out IntPtr data, out IntPtr item);
        [DllImport(Security)] static extern int SecKeychainAddGenericPassword(IntPtr chain, int serviceLength, byte[] service, int accountLength, byte[] account, int length, byte[] data, IntPtr item);
        [DllImport(Security)] static extern int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, int length, byte[] data);
        [DllImport(Security)] static extern int SecKeychainItemDelete(IntPtr item);
        [DllImport(Security)] static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);
        [DllImport(Core)] static extern void CFRelease(IntPtr p);

        static readonly byte[] Service = Encoding.UTF8.GetBytes("Convertino");

        static int Find(string id, out string? value, out IntPtr item)
        {
            var account = Encoding.UTF8.GetBytes(id);
            int e = SecKeychainFindGenericPassword(0, Service.Length, Service, account.Length, account, out int n, out var data, out item);
            value = null;
            if (e != 0) return e;
            var b = new byte[n];
            Marshal.Copy(data, b, 0, n);
            SecKeychainItemFreeContent(0, data);
            value = Encoding.UTF8.GetString(b);
            return 0;
        }

        public static string? Get(string id)
        {
            if (Find(id, out var v, out var item) != 0) return null;
            CFRelease(item);
            return v;
        }

        public static void Set(string id, string? value)
        {
            int e = Find(id, out _, out var item);
            if (e != 0 && e != NotFound) throw new IOException(L.En("The keychain said no ({0})", e));
            var b = Encoding.UTF8.GetBytes(value ?? "");
            var account = Encoding.UTF8.GetBytes(id);
            int r = e == 0 ? value == null ? SecKeychainItemDelete(item) : SecKeychainItemModifyAttributesAndData(item, 0, b.Length, b)
                : value == null ? 0 : SecKeychainAddGenericPassword(0, Service.Length, Service, account.Length, account, b.Length, b, 0);
            if (e == 0) CFRelease(item);
            if (r != 0) throw new IOException(L.En("The keychain said no ({0})", r));
        }
    }
}
