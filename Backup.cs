using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SwitchboardRM;

/// <summary>A section of ~/.aws/config: its header without brackets ("profile dev", "default", "sso-session corp") and keys.</summary>
internal sealed class AwsSection
{
    public string Header { get; set; } = "";
    public Dictionary<string, string> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The profile's name, or the SSO session's ("sso-session corp" = "corp").</summary>
    public string Name => Header.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default"
        : Header.Contains(' ') ? Header[(Header.IndexOf(' ') + 1)..] : Header;
    public bool IsSsoSession => Header.StartsWith("sso-session ", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One saved password from Windows Credential Manager: an RDP user, or "vnc:host:port" / "vnc:instance-id".</summary>
internal sealed class SavedSecret
{
    public string Name { get; set; } = "";
    public string Secret { get; set; } = "";
    public bool IsVnc => Name.StartsWith("vnc:", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What an export file says about itself.</summary>
internal sealed class BackupManifest
{
    public string Format { get; set; } = Backup.FormatName;
    public int FormatVersion { get; set; } = 1;
    public string AppVersion { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>The parts of an export file. A null part isn't in the file.</summary>
internal sealed class BackupContents
{
    public BackupManifest Manifest { get; set; } = new();
    public AppSettings Settings { get; set; }
    public List<SavedConnection> Connections { get; set; }
    public List<AwsSection> AwsProfiles { get; set; }
    public SavedTabs Tabs { get; set; }
    /// <summary>The saved passwords, still encrypted (the JSON of an encrypted blob); DecryptPasswords opens it.</summary>
    public string PasswordsBlob { get; set; }
}

/// <summary>
/// File > Export / Import settings: one .sbexport file, a zip of plain JSON files (manifest, settings, connections,
/// AWS profiles, tabs) plus, only if asked for, the saved passwords encrypted with a password the user chooses
/// (AES-256-GCM, key from PBKDF2-SHA256). Windows Credential Manager's own encryption works only for this Windows
/// account on this PC, so passwords can't leave it any other way. AWS keys are never exported.
/// </summary>
internal static class Backup
{
    public const string FormatName = "switchboard-export";
    public const string Extension = ".sbexport";
    public const string FileFilter = "Switchboard export (*.sbexport)|*.sbexport|All files (*.*)|*.*";

    /// <summary>
    /// Settings that belong to this PC, never exported or imported: where the window was, update-check bookkeeping,
    /// one-time hints, and the AWS profile in use (chosen from the profiles on the PC itself).
    /// </summary>
    private static readonly HashSet<string> ThisPcOnly = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.WindowBounds), nameof(AppSettings.WindowMaximized), nameof(AppSettings.LastUpdateCheck),
        nameof(AppSettings.SkippedVersion), nameof(AppSettings.TrayHintShown), nameof(AppSettings.Profile),
        nameof(AppSettings.SignedInProfiles),
    };

    /// <summary>Keys that hold AWS credentials: never exported, even if someone keeps them in ~/.aws/config.</summary>
    private static readonly HashSet<string> SecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "aws_access_key_id", "aws_secret_access_key", "aws_session_token", "aws_security_token", "aws_expiration",
    };

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private const int Iterations = 600_000;   // PBKDF2-SHA256, OWASP's current recommendation

    // ---------------------------------------------------------------- settings

    private static IEnumerable<PropertyInfo> PortableSettings() =>
        typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && !ThisPcOnly.Contains(p.Name)
                        && p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() == null);

    /// <summary>A copy of the settings without the ones that belong to this PC.</summary>
    public static AppSettings PortableCopy(AppSettings from)
    {
        var copy = new AppSettings();
        var clone = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(from)) ?? new AppSettings();
        foreach (var p in PortableSettings()) p.SetValue(copy, p.GetValue(clone));
        return copy;
    }

    /// <summary>Copy the imported settings onto the running ones (the PC-specific ones stay as they are).</summary>
    public static void ApplySettings(AppSettings from, AppSettings to)
    {
        var clone = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(from)) ?? new AppSettings();
        foreach (var p in PortableSettings()) p.SetValue(to, p.GetValue(clone));
    }

    // ---------------------------------------------------------------- AWS profiles

    /// <summary>
    /// The profiles ([default], [profile X]) and SSO sessions ([sso-session X]) in ~/.aws/config, without any key
    /// that holds credentials. ~/.aws/credentials (where the keys live) is never read for this.
    /// </summary>
    public static List<AwsSection> ReadAwsSections()
    {
        var list = new List<AwsSection>();
        try
        {
            if (!File.Exists(Aws.ConfigPath)) return list;
            AwsSection current = null;
            bool inNested = false;   // the indented lines under "s3 =" and the like: settings for one service, skipped
            foreach (var raw in File.ReadLines(Aws.ConfigPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] is '#' or ';') continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    string header = System.Text.RegularExpressions.Regex.Replace(line[1..^1].Trim(), @"\s+", " ");
                    bool wanted = header.Equals("default", StringComparison.OrdinalIgnoreCase)
                                  || header.StartsWith("profile ", StringComparison.OrdinalIgnoreCase)
                                  || header.StartsWith("sso-session ", StringComparison.OrdinalIgnoreCase);
                    current = wanted ? new AwsSection { Header = header } : null;
                    if (current != null) list.Add(current);
                    inNested = false;
                    continue;
                }
                if (current == null) continue;
                if (char.IsWhiteSpace(raw[0]) && inNested) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
                inNested = value.Length == 0;
                if (inNested || SecretKeys.Contains(key)) continue;
                current.Values[key] = value;
            }
        }
        catch (Exception ex) { Log.Write("Export: couldn't read the AWS profiles: " + ex.Message); }
        return list.Where(s => s.Values.Count > 0).ToList();
    }

    /// <summary>
    /// Settings that make AWS tools run a program. An export from Switchboard never needs to bring one, and a file
    /// someone else gives you could use it to run anything the next time the profile is used.
    /// </summary>
    private static readonly HashSet<string> RunsAProgram = new(StringComparer.OrdinalIgnoreCase) { "credential_process" };

    /// <summary>
    /// Add or update these profiles and SSO sessions in ~/.aws/config (a backup of the file is made first). Returns
    /// what was left out: settings that would run a program, and sections or values with line breaks or brackets
    /// (they would add lines of their own to the file).
    /// </summary>
    public static List<string> ApplyAwsSections(IEnumerable<AwsSection> sections)
    {
        var skipped = new List<string>();
        var list = sections.ToList();
        if (list.Count == 0) return skipped;
        if (File.Exists(Aws.ConfigPath)) File.Copy(Aws.ConfigPath, Aws.ConfigPath + ".switchboard-backup", overwrite: true);
        foreach (var s in list)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in s.Values)
            {
                if (SecretKeys.Contains(kv.Key)) continue;
                if (RunsAProgram.Contains(kv.Key)) { skipped.Add($"[{s.Header}] {kv.Key} (it runs a program)"); continue; }
                values[kv.Key] = kv.Value;
            }
            try { Aws.SetSectionValues(s.Header, values); }
            catch (ArgumentException ex)
            {
                skipped.Add($"[{s.Header}]: {ex.Message}");
                Log.Write($"Import: skipped AWS section [{s.Header}]: {ex.Message}");
            }
        }
        foreach (var what in skipped) Log.Write("Import: left out " + what);
        return skipped;
    }

    // ---------------------------------------------------------------- passwords

    /// <summary>Every password Switchboard has saved in Credential Manager (RDP users and VNC).</summary>
    public static List<SavedSecret> ReadSecrets() =>
        CredentialStore.ListUsers()
            .Select(u => new SavedSecret { Name = u, Secret = CredentialStore.Read(u) })
            .Where(s => s.Secret != null).ToList();

    public static int ApplySecrets(IEnumerable<SavedSecret> secrets)
    {
        int n = 0;
        foreach (var s in secrets.Where(s => !string.IsNullOrWhiteSpace(s.Name)))
        {
            CredentialStore.Save(s.Name, s.Secret ?? "");
            n++;
        }
        return n;
    }

    private sealed class EncryptedBlob
    {
        public string Cipher { get; set; } = "AES-256-GCM";
        public string Kdf { get; set; } = "PBKDF2-SHA256";
        public int Iterations { get; set; }
        public string Salt { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Tag { get; set; } = "";
        public string Data { get; set; } = "";
    }

    public static string EncryptSecrets(List<SavedSecret> secrets, string password)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(secrets);
        byte[] salt = RandomNumberGenerator.GetBytes(16), nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16];
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        byte[] cipher = new byte[plain.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plain, cipher, tag);
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
        return JsonSerializer.Serialize(new EncryptedBlob
        {
            Iterations = Iterations, Salt = Convert.ToBase64String(salt), Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag), Data = Convert.ToBase64String(cipher),
        }, Indented);
    }

    /// <summary>The saved passwords, or null if the password is wrong (or the file was changed).</summary>
    public static List<SavedSecret> DecryptSecrets(string blobJson, string password)
    {
        var blob = JsonSerializer.Deserialize<EncryptedBlob>(blobJson) ?? throw new InvalidDataException("The saved passwords are unreadable.");
        // The count comes from the file: an absurd one (damaged or crafted file) would freeze the import for hours
        if (blob.Cipher != "AES-256-GCM" || blob.Kdf != "PBKDF2-SHA256" || blob.Iterations < 1 || blob.Iterations > 10_000_000)
            throw new InvalidDataException("The saved passwords use an encryption this version doesn't know.");
        byte[] cipher = Convert.FromBase64String(blob.Data), plain = new byte[cipher.Length];
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(blob.Salt), blob.Iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(Convert.FromBase64String(blob.Nonce), cipher, Convert.FromBase64String(blob.Tag), plain);
            return JsonSerializer.Deserialize<List<SavedSecret>>(plain) ?? new List<SavedSecret>();
        }
        catch (AuthenticationTagMismatchException) { return null; }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    // ---------------------------------------------------------------- the file

    public static void Write(string path, BackupContents c)
    {
        c.Manifest = new BackupManifest { AppVersion = AppInfo.Version, Created = DateTime.Now };
        string temp = path + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                w.Write(text);
            }
            Add("manifest.json", JsonSerializer.Serialize(c.Manifest, Indented));
            if (c.Settings != null) Add("settings.json", JsonSerializer.Serialize(c.Settings, Indented));
            if (c.Connections != null) Add("connections.json", JsonSerializer.Serialize(c.Connections, Indented));
            if (c.AwsProfiles != null) Add("aws-profiles.json", JsonSerializer.Serialize(c.AwsProfiles, Indented));
            if (c.Tabs != null) Add("tabs.json", JsonSerializer.Serialize(c.Tabs, Indented));
            if (c.PasswordsBlob != null) Add("passwords.encrypted.json", c.PasswordsBlob);
        }
        File.Move(temp, path, overwrite: true);
    }

    public static BackupContents Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        string Text(string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null) return null;
            using var r = new StreamReader(entry.Open(), Encoding.UTF8);
            return r.ReadToEnd();
        }
        T Json<T>(string name) where T : class => Text(name) is { } t ? JsonSerializer.Deserialize<T>(t) : null;

        var manifest = Json<BackupManifest>("manifest.json");
        if (manifest == null || manifest.Format != FormatName)
            throw new InvalidDataException("This isn't a Switchboard export file.");
        if (manifest.FormatVersion > 1)
            throw new InvalidDataException($"This file was exported by a newer Switchboard ({manifest.AppVersion}). Update Switchboard to import it.");
        return new BackupContents
        {
            Manifest = manifest,
            Settings = Json<AppSettings>("settings.json"),
            Connections = Json<List<SavedConnection>>("connections.json")?.Where(c => !string.IsNullOrWhiteSpace(c.Host)).ToList(),
            AwsProfiles = Json<List<AwsSection>>("aws-profiles.json"),
            Tabs = Json<SavedTabs>("tabs.json"),
            PasswordsBlob = Text("passwords.encrypted.json"),
        };
    }

    /// <summary>
    /// Saved connections from the file into the list: replace = the file's list only; otherwise a connection matching
    /// one already saved (same ID, or same protocol, host and port) is updated and the rest are added.
    /// </summary>
    public static (int Added, int Updated) MergeConnections(List<SavedConnection> saved, List<SavedConnection> incoming, bool replace)
    {
        if (replace)
        {
            if (File.Exists(ConnectionStore.FilePath))
                File.Copy(ConnectionStore.FilePath, ConnectionStore.FilePath + ".switchboard-backup", overwrite: true);
            saved.Clear();
            saved.AddRange(incoming);
            return (incoming.Count, 0);
        }
        static string Key(SavedConnection c) => $"{c.Protocol}|{c.Host.Trim().ToLowerInvariant()}|{c.Port}";
        int added = 0, updated = 0;
        foreach (var c in incoming)
        {
            int at = saved.FindIndex(x => x.Id == c.Id);
            if (at < 0) at = saved.FindIndex(x => Key(x) == Key(c));
            if (at >= 0) { c.Id = saved[at].Id; saved[at] = c; updated++; }
            else { saved.Add(c); added++; }
        }
        return (added, updated);
    }
}
