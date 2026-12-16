using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Win32;

namespace SwitchboardRM;

/// <summary>A newer release on GitHub.</summary>
internal sealed record UpdateInfo(Version Version, string Tag, string Notes, string PageUrl, string SetupUrl, long SetupSize, string SetupSha256);

/// <summary>
/// Update checks against the project's GitHub releases. Checking is one anonymous request to GitHub's API (nothing
/// about the user or PC is sent). Installing downloads the release's setup .exe, checks it (size, SHA-256 when GitHub
/// gives one, an intact Authenticode signature by the same publisher as this copy) and runs it silently in the same
/// scope this copy was installed in; the setup closes Switchboard, updates it and starts it again. Copies that weren't
/// installed with the setup (zip) only get the release page.
/// </summary>
internal static class Updater
{
    private static readonly HttpClient Http = CreateClient();
    private const string AppId = "{3E4F5DA2-D33A-402B-8839-516C3670C9B2}";   // installer\SwitchboardRM.iss AppId

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SwitchboardRM/" + AppInfo.Version);   // GitHub requires one
        return http;
    }

    public static Version Current => ParseVersion(AppInfo.Version) ?? new Version(0, 0, 0);

    private static Version ParseVersion(string text)
    {
        text = (text ?? "").Trim().TrimStart('v', 'V');
        int dash = text.IndexOfAny(new[] { '-', '+' });
        if (dash > 0) text = text[..dash];
        return Version.TryParse(text, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    /// <summary>
    /// An administrator turned update checks off: DisableUpdateCheck = 1 (DWORD) under
    /// HKLM or HKCU\SOFTWARE\Policies\SwitchboardRM (e.g. from Intune, when IT deploys the updates).
    /// </summary>
    public static bool DisabledByPolicy
    {
        get
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using var key = hive.OpenSubKey(@"SOFTWARE\Policies\" + AppInfo.DataName);
                    if (key?.GetValue("DisableUpdateCheck") is int v && v != 0) return true;
                }
                catch { }
            }
            return false;
        }
    }

    /// <summary>The latest release if it's newer than this copy, otherwise null.</summary>
    public static async Task<UpdateInfo> CheckAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{AppInfo.Repo}/releases/latest", ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>GitHub's "latest release" reply: the release if it's newer than this copy, otherwise null.</summary>
    internal static UpdateInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        var version = ParseVersion(tag);
        if (version == null || version <= Current) return null;

        string setupUrl = "", sha = "";
        long size = 0;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var a in assets.EnumerateArray())
            {
                string name = a.GetProperty("name").GetString() ?? "";
                if (!name.StartsWith("SwitchboardRM-Setup-", StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                setupUrl = a.GetProperty("browser_download_url").GetString() ?? "";
                size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                // newer GitHub releases give each file's checksum as "sha256:<hex>"
                if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String &&
                    d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = digest[7..];
                break;
            }
        }
        return new UpdateInfo(version, tag,
            root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
            root.TryGetProperty("html_url", out var url) ? url.GetString() ?? "" : $"https://github.com/{AppInfo.Repo}/releases",
            setupUrl, size, sha);
    }

    /// <summary>
    /// Whether this copy was installed by the setup, and for all users (Program Files) or just this user: from the
    /// setup's uninstall entry, if its install folder is the one this copy runs from.
    /// </summary>
    public static (bool Installed, bool AllUsers) InstallState()
    {
        string here = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        foreach (var (hive, allUsers) in new[] { (RegistryHive.LocalMachine, true), (RegistryHive.CurrentUser, false) })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{AppId}_is1");
                if (key?.GetValue("InstallLocation") is string location &&
                    string.Equals(Path.GetFullPath(location).TrimEnd('\\'), here, StringComparison.OrdinalIgnoreCase))
                    return (true, allUsers);
            }
            catch { }
        }
        return (false, false);
    }

    /// <summary>
    /// Download the setup and check it. Returns it held open (no other program may change or delete it) until RunSetup
    /// starts it, so the file that was checked is the file that runs; throws with the reason if a check fails. It goes
    /// in a new folder with a random name, and anything downloaded is deleted if the download or a check fails.
    /// </summary>
    public static async Task<FileStream> DownloadAsync(UpdateInfo update, IProgress<int> percent, CancellationToken ct)
    {
        // earlier updates' downloads (their setups have long finished), and the fixed-name file versions before 3.32.2 used
        foreach (var old in Directory.EnumerateDirectories(Path.GetTempPath(), "SwitchboardRM-update-*"))
            try { Directory.Delete(old, recursive: true); } catch { /* still in use */ }
        foreach (var old in Directory.EnumerateFiles(Path.GetTempPath(), "SwitchboardRM-Setup-*.exe"))
            try { File.Delete(old); } catch { }
        string folder = Path.Combine(Path.GetTempPath(), "SwitchboardRM-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"SwitchboardRM-Setup-{update.Version}.exe");
        FileStream held = null;
        try
        {
        using (var response = await Http.GetAsync(update.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? update.SetupSize;
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(path);
            var buffer = new byte[1 << 16];
            long done = 0;
            int read, last = -1;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                int p = total > 0 ? (int)(done * 100 / total) : 0;
                if (p != last) { percent?.Report(p); last = p; }
            }
        }

            // held from here on: readable (the checks, and Windows starting it), but not writable or deletable
            held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = new FileInfo(path).Length;
            if (update.SetupSize > 0 && length != update.SetupSize)
                throw new InvalidOperationException($"the download is {length:N0} bytes instead of {update.SetupSize:N0}");
            if (update.SetupSha256.Length > 0)
            {
                held.Position = 0;
                string actual = Convert.ToHexString(await SHA256.HashDataAsync(held, ct));
                if (!actual.Equals(update.SetupSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("the download's checksum doesn't match the release");
            }
            string problem = SignatureProblem(path);
            if (problem != null) throw new InvalidOperationException(problem);
            return held;
        }
        catch
        {
            held?.Dispose();
            try { Directory.Delete(folder, recursive: true); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Null if the setup's signature is intact and from the same publisher as this running copy; otherwise why not.
    /// Names alone prove nothing (anyone can make a certificate authority with any name), so "same publisher" means:
    /// - If this PC trusts this copy's signature (the organisation's own PCs, or a publicly trusted certificate), the
    ///   setup must be fully trusted too, with the same subject, and issued by the same certificate authority: the same
    ///   CA key (a renewed certificate from the same CA still matches).
    /// - Otherwise (the CA isn't known on this PC, and the signature doesn't include it), the setup must be signed with
    ///   the same key as this copy. A new signing key then needs one manual install from the release page.
    /// </summary>
    public static string SignatureProblem(string setup, string mineFile = null)
    {
        mineFile ??= Environment.ProcessPath!;
        // CreateFromSignedFile is marked obsolete (SYSLIB0057), but it's still the only built-in way to read the signer
        // certificate of a signed .exe; its suggested replacement, X509CertificateLoader, only reads certificate files.
#pragma warning disable SYSLIB0057
        X509Certificate2 mine;
        try { mine = new X509Certificate2(X509Certificate.CreateFromSignedFile(mineFile)); }
        catch { return "this copy of Switchboard isn't signed, so there's nothing to check the update's signature against"; }

        X509Certificate2 theirs;
        try { theirs = new X509Certificate2(X509Certificate.CreateFromSignedFile(setup)); }
        catch { return "the downloaded setup isn't signed"; }
#pragma warning restore SYSLIB0057

        uint result = VerifyFile(setup);
        bool intact = result is 0 or CERT_E_UNTRUSTEDROOT or CERT_E_CHAINING;
        if (!intact) return $"the downloaded setup's signature isn't valid (0x{result:X8})";

        string notSame = $"the downloaded setup is signed by \"{theirs.GetNameInfo(X509NameType.SimpleName, false)}\", not by this copy's publisher";
        if (!string.Equals(mine.Subject, theirs.Subject, StringComparison.OrdinalIgnoreCase)) return notSame;

        if (VerifyFile(mineFile) == 0)
        {
            if (result != 0) return "the downloaded setup's signature isn't trusted on this PC, though this copy's is";
            var myCa = IssuerKeys(mine);
            var theirCa = IssuerKeys(theirs);
            if (myCa.Count == 0 || theirCa.Count == 0) return "couldn't confirm who issued the downloaded setup's certificate";
            if (!SameKey(myCa[0], theirCa[0]) && !SameKey(myCa[^1], theirCa[^1])) return notSame + " (a different certificate authority)";
            return null;
        }

        if (!SameKey(mine.GetPublicKey(), theirs.GetPublicKey()))
            return "the downloaded setup is signed with a different key from this copy's, and this PC can't confirm the " +
                   "certificate authority: install it yourself from the release page";
        return null;
    }

    /// <summary>
    /// The public keys of the authorities above a certificate, from the issuing CA (first) to the root (last), as this
    /// PC's certificate stores give them. Empty if the chain can't be built or a signature in it doesn't check out.
    /// </summary>
    private static List<byte[]> IssuerKeys(X509Certificate2 cert)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;   // internal CAs often can't be reached from outside
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;   // timestamped: may have expired since
        chain.Build(cert);
        var keys = new List<byte[]>();
        foreach (var element in chain.ChainElements)
        {
            if (element.ChainElementStatus.Any(st => st.Status is X509ChainStatusFlags.NotSignatureValid
                    or X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain)) return new List<byte[]>();
            if (element.Certificate.RawData.AsSpan().SequenceEqual(cert.RawData)) continue;   // the signer itself
            keys.Add(element.Certificate.GetPublicKey());
        }
        return keys;
    }

    private static bool SameKey(byte[] a, byte[] b) => a != null && b != null && a.AsSpan().SequenceEqual(b);

    /// <summary>
    /// Run the checked setup silently in this copy's scope. It closes Switchboard, updates it and starts it again. For
    /// an all-users install Windows asks for permission here, before Switchboard closes: declining throws
    /// (Win32Exception 1223), so Switchboard stays open. The file stays held until the setup has started.
    /// </summary>
    public static void RunSetup(FileStream setup, bool allUsers)
    {
        using (setup)
        {
            string path = setup.Name;
            Log.Write($"Updating: running {Path.GetFileName(path)} ({(allUsers ? "all users" : "this user")})");
            var psi = new ProcessStartInfo(path,
                $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS {(allUsers ? "/ALLUSERS" : "/CURRENTUSER")} /SBUPDATE=1")
            { UseShellExecute = true };
            if (allUsers) psi.Verb = "runas";
            Process.Start(psi);
        }
    }

    // ------------------------------------------------------------------ WinVerifyTrust

    private const uint CERT_E_UNTRUSTEDROOT = 0x800B0109, CERT_E_CHAINING = 0x800B010A;
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile, pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData, pSIPClientData;
        public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData, pwszURLReference;
        public uint dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

    /// <summary>WinVerifyTrust's verdict on the file's Authenticode signature (0 = signed, intact and trusted).</summary>
    private static uint VerifyFile(string path)
    {
        var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,            // WTD_UI_NONE
                fdwRevocationChecks = 0,   // WTD_REVOKE_NONE (internal CAs often can't be reached for revocation from outside)
                dwUnionChoice = 1,         // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,         // WTD_STATEACTION_IGNORE
            };
            return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data);
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }
}
