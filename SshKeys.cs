using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace SwitchboardRM;

/// <summary>An SSH private key file, as the SSH keys window lists it.</summary>
internal sealed class SshKey
{
    public string Path = "", Name = "";
    /// <summary>"ed25519", "RSA 4096", "ECDSA 256", "ed25519 (security key)" ... or "" if unknown.</summary>
    public string Type = "";
    /// <summary>The public key line ("ssh-ed25519 AAAA... comment"), or "" if it can't be read without the passphrase.</summary>
    public string PublicKey = "";
    public string Fingerprint = "", Comment = "";
    /// <summary>Protected by a passphrase.</summary>
    public bool Encrypted;
    /// <summary>Someone other than this user (and SYSTEM / Administrators) can read the file: OpenSSH refuses it.</summary>
    public bool OthersCanRead;
    public bool InAgent;
    /// <summary>A PEM key in the old RSA format (ssh-keygen -p rewrites it in OpenSSH's own format).</summary>
    public bool OldFormat;
}

/// <summary>
/// SSH keys on this PC (3.35.0): reading key files (OpenSSH and PEM formats) without their passphrase, file permissions,
/// the Windows SSH agent, and running ssh-keygen / ssh-add with their passphrase prompts answered through a hidden
/// pseudo console, so a passphrase is never on a command line (which other programs can read).
/// </summary>
internal static class SshKeys
{
    /// <summary>The key choice meaning "a one-off key from AWS for each connection" (EC2 Instance Connect).</summary>
    public const string InstanceConnect = "ec2-instance-connect";
    /// <summary>The key choice meaning "ssh's own defaults: ~/.ssh keys and the agent" (even if Settings names a key).</summary>
    public const string UsualKeys = "ssh-defaults";

    /// <summary>Send a one-off public key for this server and user through EC2 Instance Connect; AWS accepts it for 60 seconds.</summary>
    public static async Task SendInstanceConnectKeyAsync(string profile, Instance inst, string user, string publicKey, CancellationToken ct = default)
    {
        using var client = new Amazon.EC2InstanceConnect.AmazonEC2InstanceConnectClient(Aws.Credentials(profile), Aws.Region(inst.Region));
        var response = await client.SendSSHPublicKeyAsync(new Amazon.EC2InstanceConnect.Model.SendSSHPublicKeyRequest
        {
            InstanceId = inst.Id,
            InstanceOSUser = user,
            SSHPublicKey = publicKey,
        }, ct);
        if (response.Success == false) throw new InvalidOperationException("AWS didn't accept the one-off key.");
    }

    public static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");

    public static string Tool(string name) =>
        Tools.Ssh is { } ssh && File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ssh)!, name))
            ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ssh)!, name) : null;

    // ------------------------------------------------------------------ reading keys

    /// <summary>Every private key in ~/.ssh, plus the extra files given (keys chosen elsewhere), each once.</summary>
    public static List<SshKey> Scan(IEnumerable<string> extra = null)
    {
        var paths = new List<string>();
        try
        {
            if (Directory.Exists(Folder))
                paths.AddRange(Directory.GetFiles(Folder).Where(p =>
                {
                    string n = System.IO.Path.GetFileName(p).ToLowerInvariant();
                    return !n.EndsWith(".pub") && !n.StartsWith("known_hosts") && n != "config" && !n.StartsWith("authorized_keys");
                }));
        }
        catch (Exception ex) { Log.Write("SSH keys: couldn't list ~/.ssh: " + ex.Message); }
        if (extra != null) paths.AddRange(extra.Where(p => !string.IsNullOrWhiteSpace(p) && p != InstanceConnect && File.Exists(p)));
        return paths.Select(p => System.IO.Path.GetFullPath(p)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(Read).Where(k => k != null).OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A private key file's details, or null if it isn't one.</summary>
    public static SshKey Read(string path)
    {
        string text;
        try
        {
            if (new FileInfo(path).Length > 64 * 1024) return null;
            text = File.ReadAllText(path);
        }
        catch { return null; }
        if (!text.Contains("-----BEGIN ") || !text.Contains("PRIVATE KEY-----")) return null;
        var key = new SshKey { Path = path, Name = System.IO.Path.GetFileName(path) };
        try { Parse(text, key); }
        catch (Exception ex) { Log.Write($"SSH keys: couldn't read {path}: {ex.Message}"); }

        // the .pub file next to it: the comment, and the public key when the private file needs its passphrase for it
        string pubPath = path + ".pub";
        if (File.Exists(pubPath))
        {
            try
            {
                var parts = File.ReadAllText(pubPath).Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    if (key.PublicKey.Length == 0)
                    {
                        var blob = Convert.FromBase64String(parts[1]);
                        Describe(blob, key);
                        key.PublicKey = parts[0] + " " + parts[1];
                    }
                    if (parts.Length == 3) key.Comment = parts[2].Trim();
                }
            }
            catch { }
        }
        if (key.PublicKey.Length > 0 && key.Comment.Length > 0 && key.PublicKey.Split(' ').Length == 2) key.PublicKey += " " + key.Comment;
        key.OthersCanRead = OthersCanRead(path);
        return key;
    }

    private static void Parse(string text, SshKey key)
    {
        if (text.Contains("BEGIN OPENSSH PRIVATE KEY"))
        {
            var data = Body(text);
            var r = new SshReader(data);
            if (Encoding.ASCII.GetString(r.Bytes(15)) != "openssh-key-v1\0") return;
            string cipher = r.Text();
            r.Text(); r.Blob();          // kdf name and options
            if (r.UInt() < 1) return;
            var blob = r.Blob();
            key.Encrypted = cipher != "none";
            Describe(blob, key);
            key.PublicKey = SshReader.TypeOf(blob) + " " + Convert.ToBase64String(blob);
            return;
        }
        key.Encrypted = text.Contains("ENCRYPTED");   // "Proc-Type: 4,ENCRYPTED" or "BEGIN ENCRYPTED PRIVATE KEY"
        key.OldFormat = text.Contains("BEGIN RSA PRIVATE KEY");
        if (key.Encrypted) { key.Type = text.Contains("RSA") ? "RSA" : text.Contains("EC ") ? "ECDSA" : ""; return; }
        byte[] pub = null;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(text);
            var p = rsa.ExportParameters(false);
            pub = SshWriter.Build(w => { w.Text("ssh-rsa"); w.MpInt(p.Exponent); w.MpInt(p.Modulus); });
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            try
            {
                using var ec = ECDsa.Create();
                ec.ImportFromPem(text);
                var p = ec.ExportParameters(false);
                string curve = ec.KeySize switch { 256 => "nistp256", 384 => "nistp384", _ => "nistp521" };
                var q = new byte[1 + p.Q.X.Length + p.Q.Y.Length];
                q[0] = 4; p.Q.X.CopyTo(q, 1); p.Q.Y.CopyTo(q, 1 + p.Q.X.Length);
                pub = SshWriter.Build(w => { w.Text("ecdsa-sha2-" + curve); w.Text(curve); w.Blob(q); });
            }
            catch (Exception ex2) when (ex2 is ArgumentException or CryptographicException) { }
        }
        if (pub == null) return;
        Describe(pub, key);
        key.PublicKey = SshReader.TypeOf(pub) + " " + Convert.ToBase64String(pub);
    }

    private static byte[] Body(string pem)
    {
        var lines = pem.Replace("\r", "").Split('\n')
            .SkipWhile(l => !l.StartsWith("-----BEGIN")).Skip(1).TakeWhile(l => !l.StartsWith("-----END"))
            .Where(l => !l.Contains(':'));
        return Convert.FromBase64String(string.Concat(lines).Trim());
    }

    /// <summary>Type, size and fingerprint from a public key blob.</summary>
    private static void Describe(byte[] blob, SshKey key)
    {
        key.Fingerprint = Fingerprint(blob);
        var r = new SshReader(blob);
        string type = r.Text();
        key.Type = type switch
        {
            "ssh-ed25519" => "ed25519",
            "ssh-rsa" => "RSA " + RsaBits(r),
            "sk-ssh-ed25519@openssh.com" => "ed25519 (security key)",
            "sk-ecdsa-sha2-nistp256@openssh.com" => "ECDSA (security key)",
            _ when type.StartsWith("ecdsa-sha2-nistp") => "ECDSA " + type["ecdsa-sha2-nistp".Length..],
            _ => type,
        };
    }

    private static int RsaBits(SshReader r)
    {
        r.Blob();   // e
        var n = r.Blob();
        int i = 0;
        while (i < n.Length && n[i] == 0) i++;
        if (i == n.Length) return 0;
        return (n.Length - i - 1) * 8 + (32 - System.Numerics.BitOperations.LeadingZeroCount((uint)n[i]));
    }

    /// <summary>OpenSSH's SHA256 fingerprint ("SHA256:" + base64 without padding).</summary>
    public static string Fingerprint(byte[] blob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');

    /// <summary>The key blob (second field) of a public key line, or null.</summary>
    public static byte[] BlobOf(string publicKeyLine)
    {
        var parts = (publicKeyLine ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        try { return parts.Length >= 2 ? Convert.FromBase64String(parts[1]) : null; } catch { return null; }
    }

    // ------------------------------------------------------------------ file permissions

    private static readonly string[] Allowed = { "S-1-5-18", "S-1-5-32-544" };   // SYSTEM, Administrators

    /// <summary>Whether anyone but this user, SYSTEM and Administrators may read the file (OpenSSH's own rule).</summary>
    public static bool OthersCanRead(string path)
    {
        try
        {
            string me = WindowsIdentity.GetCurrent().User!.Value;
            var rules = new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));
            foreach (FileSystemAccessRule rule in rules)
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                string sid = rule.IdentityReference.Value;
                if (sid == me || Allowed.Contains(sid)) continue;
                if ((rule.FileSystemRights & (FileSystemRights.ReadData | FileSystemRights.FullControl | FileSystemRights.Modify)) != 0) return true;
            }
            return false;
        }
        catch (Exception ex) { Log.Write($"SSH keys: couldn't read the permissions of {path}: {ex.Message}"); return false; }
    }

    /// <summary>Only this user (and SYSTEM) may open the file: inheritance off, every other entry removed.</summary>
    public static void RestrictToMe(string path)
    {
        var info = new FileInfo(path);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        var me = WindowsIdentity.GetCurrent().User!;
        security.SetOwner(me);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    // ------------------------------------------------------------------ the SSH agent

    internal enum AgentStatus { Running, NotRunning, NoTools }

    /// <summary>Whether the Windows SSH agent is running, and the fingerprints of the keys it holds.</summary>
    public static async Task<(AgentStatus Status, HashSet<string> Fingerprints)> AgentAsync()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (Tool("ssh-add.exe") is not { } add) return (AgentStatus.NoTools, found);
        var r = await Cli.RunAsync(add, new[] { "-l", "-E", "sha256" });
        if (r.Code == 0)
            foreach (Match m in Regex.Matches(r.Out, @"SHA256:[A-Za-z0-9+/]+")) found.Add(m.Value);
        // 1 = running without keys; 2 = can't reach the agent (the service is stopped or disabled)
        return (r.Code is 0 or 1 ? AgentStatus.Running : AgentStatus.NotRunning, found);
    }

    /// <summary>Turn the Windows SSH agent service on (automatic start), after Windows' administrator prompt. True if it runs.</summary>
    public static async Task<bool> EnableAgentAsync()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"Set-Service ssh-agent -StartupType Automatic; Start-Service ssh-agent\"")
            { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p != null) await p.WaitForExitAsync();
        }
        catch (System.ComponentModel.Win32Exception) { return false; }   // the administrator prompt was declined
        return (await AgentAsync()).Status == AgentStatus.Running;
    }

    // ------------------------------------------------------------------ ssh-keygen / ssh-add with prompts answered

    /// <summary>
    /// Run a command in a hidden pseudo console and answer its prompts in order: each answer is typed (with Enter)
    /// when its prompt appears on the screen. <paramref name="fail"/> on the screen ends it at once (e.g. a wrong
    /// passphrase asked again). Returns the exit code (-1 = failed / timed out) and the screen text.
    /// </summary>
    public static async Task<(int Code, string Screen)> RunPromptedAsync(string commandLine, IList<(Regex Prompt, string Answer)> answers,
        Regex fail = null, int timeoutSeconds = 60)
    {
        var screen = new StringBuilder();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pc = PseudoConsole.Start(commandLine, 120, 40, s => { lock (screen) screen.Append(s); }, code => exited.TrySetResult(code));
        int next = 0, seen = 0;
        var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        string Text() { lock (screen) return Plain(screen.ToString()); }
        while (!exited.Task.IsCompleted)
        {
            if (DateTime.UtcNow > until) return (-1, Text() + "\n(timed out)");
            string text = Text();
            string fresh = text[Math.Min(seen, text.Length)..];
            if (fail != null && fail.IsMatch(fresh)) return (-1, text);
            if (next < answers.Count && answers[next].Prompt.IsMatch(fresh))
            {
                pc.Write(answers[next].Answer + "\r");
                next++;
                seen = text.Length;
            }
            await Task.WhenAny(exited.Task, Task.Delay(50));
        }
        await Task.Delay(100);   // the last screen output
        return (exited.Task.Result, Text());
    }

    /// <summary>Screen text without terminal escape sequences.</summary>
    internal static string Plain(string s) =>
        Regex.Replace(s, @"\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(\x07|\x1b\\)|\x1b[@-_]", "");

    private static string Q(string a) => "\"" + a.Replace("\"", "\\\"") + "\"";

    /// <summary>A new key pair (ed25519, or RSA 4096) at path, with this passphrase ("" = none). Returns an error, or null.</summary>
    public static async Task<string> GenerateAsync(string path, bool rsa, string comment, string passphrase)
    {
        if (Tool("ssh-keygen.exe") is not { } keygen) return "ssh-keygen wasn't found (Windows' OpenSSH Client isn't installed).";
        if (File.Exists(path) || File.Exists(path + ".pub")) return "A key with that file name already exists.";
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string cmd = $"{Q(keygen)} -t {(rsa ? "rsa -b 4096" : "ed25519")} -f {Q(path)} -C {Q(comment ?? "")}";
        var (code, screen) = await RunPromptedAsync(cmd, new[]
        {
            (new Regex("Enter passphrase", RegexOptions.IgnoreCase), passphrase ?? ""),
            (new Regex("same passphrase", RegexOptions.IgnoreCase), passphrase ?? ""),
        });
        if (code != 0 || !File.Exists(path)) return "ssh-keygen didn't make the key: " + LastLine(screen);
        try { RestrictToMe(path); } catch (Exception ex) { Log.Write("SSH keys: permissions of a new key: " + ex.Message); }
        Log.Write($"SSH keys: generated {path} ({(rsa ? "RSA 4096" : "ed25519")}, {(string.IsNullOrEmpty(passphrase) ? "no passphrase" : "with a passphrase")})");
        return null;
    }

    /// <summary>Set or change a key's passphrase (ssh-keygen -p). oldPassphrase null = the key has none. Returns an error, or null.</summary>
    public static async Task<string> SetPassphraseAsync(string path, string oldPassphrase, string newPassphrase)
    {
        if (Tool("ssh-keygen.exe") is not { } keygen) return "ssh-keygen wasn't found (Windows' OpenSSH Client isn't installed).";
        var answers = new List<(Regex, string)>();
        if (oldPassphrase != null) answers.Add((new Regex("Enter old passphrase", RegexOptions.IgnoreCase), oldPassphrase));
        answers.Add((new Regex("Enter new passphrase", RegexOptions.IgnoreCase), newPassphrase));
        answers.Add((new Regex("same passphrase", RegexOptions.IgnoreCase), newPassphrase));
        var (code, screen) = await RunPromptedAsync($"{Q(keygen)} -p -f {Q(path)}", answers,
            new Regex("incorrect passphrase|Bad passphrase|Failed to load key", RegexOptions.IgnoreCase));
        if (code != 0) return Regex.IsMatch(screen, "incorrect|Bad passphrase", RegexOptions.IgnoreCase)
            ? "The current passphrase isn't right." : "ssh-keygen didn't change it: " + LastLine(screen);
        Log.Write($"SSH keys: passphrase {(oldPassphrase == null ? "added to" : "changed for")} {path}");
        return null;
    }

    /// <summary>Load a key into the Windows SSH agent (ssh-add). passphrase null = the key has none. Returns an error, or null.</summary>
    public static async Task<string> AddToAgentAsync(string path, string passphrase)
    {
        if (Tool("ssh-add.exe") is not { } add) return "ssh-add wasn't found (Windows' OpenSSH Client isn't installed).";
        var answers = new List<(Regex, string)>();
        if (passphrase != null) answers.Add((new Regex("Enter passphrase for", RegexOptions.IgnoreCase), passphrase));
        var (code, screen) = await RunPromptedAsync($"{Q(add)} {Q(path)}", answers, new Regex("Bad passphrase", RegexOptions.IgnoreCase));
        if (code != 0) return Regex.IsMatch(screen, "Bad passphrase", RegexOptions.IgnoreCase)
            ? "The passphrase isn't right." : "ssh-add didn't load it: " + LastLine(screen);
        Log.Write($"SSH keys: {path} added to the SSH agent");
        return null;
    }

    /// <summary>Remove a key from the agent (ssh-add -d, which needs its .pub file). Quietly.</summary>
    public static async Task RemoveFromAgentAsync(string path)
    {
        if (Tool("ssh-add.exe") is not { } add || !File.Exists(path + ".pub")) return;
        var r = await Cli.RunAsync(add, new[] { "-d", path });
        Log.Write($"SSH keys: ssh-add -d {path}: {r.Code} {r.Err.Trim()}");
    }

    // ------------------------------------------------------------------ authorized_keys on Linux servers

    /// <summary>A Linux login name this app will put in a script (it's sent in base64 anyway).</summary>
    public static bool ValidUser(string user) => Regex.IsMatch(user ?? "", "^[A-Za-z_][A-Za-z0-9_.-]{0,31}$");

    /// <summary>
    /// Shell script (run as root by Run Command) adding or removing a public key in the user's ~/.ssh/authorized_keys.
    /// Values travel in base64; the key is matched by its base64 blob (the comment may differ). Lines starting with !
    /// are errors; the last line says what happened.
    /// </summary>
    public static string AuthorizedKeysScript(string user, string publicKeyLine, bool add)
    {
        static string B(string v) => Convert.ToBase64String(Encoding.UTF8.GetBytes(v));
        var parts = publicKeyLine.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string line = string.Join(' ', parts), blob = parts.Length > 1 ? parts[1] : "";
        var s = new StringBuilder();
        s.Append("u=$(printf %s '").Append(B(user)).Append("' | base64 -d)\n");
        s.Append("k=$(printf %s '").Append(B(line)).Append("' | base64 -d)\n");
        s.Append("b=$(printf %s '").Append(B(blob)).Append("' | base64 -d)\n");
        s.Append("""
            if [ -z "$b" ]; then echo "!The public key is missing."; exit 1; fi
            if ! id "$u" >/dev/null 2>&1; then echo "!There's no user $u on this server."; exit 1; fi
            h=$(getent passwd "$u" | cut -d: -f6)
            g=$(id -gn "$u")
            if [ -z "$h" ] || [ ! -d "$h" ]; then echo "!$u has no home folder."; exit 1; fi
            d="$h/.ssh"; f="$d/authorized_keys"

            """);
        if (add)
            s.Append("""
                mkdir -p "$d" && chown "$u:$g" "$d" && chmod 700 "$d" || { echo "!Couldn't make $d."; exit 1; }
                if [ -f "$f" ] && grep -qF -- "$b" "$f"; then echo "Already there for $u"; exit 0; fi
                if [ -s "$f" ] && [ -n "$(tail -c1 "$f")" ]; then echo >> "$f"; fi
                printf '%s\n' "$k" >> "$f" && chown "$u:$g" "$f" && chmod 600 "$f" || { echo "!Couldn't write $f."; exit 1; }
                if command -v restorecon >/dev/null 2>&1; then restorecon -R "$d" >/dev/null 2>&1; fi
                echo "Added for $u"

                """);
        else
            s.Append("""
                if [ ! -f "$f" ] || ! grep -qF -- "$b" "$f"; then echo "Not there for $u"; exit 0; fi
                grep -vF -- "$b" "$f" > "$f.sbrm"
                cat "$f.sbrm" > "$f" && rm -f "$f.sbrm" || { echo "!Couldn't write $f."; exit 1; }
                echo "Removed for $u"

                """);
        return s.ToString().Replace("\r\n", "\n");
    }

    private static string LastLine(string screen) =>
        screen.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.Contains("passphrase", StringComparison.OrdinalIgnoreCase)) ?? "no output";
}

/// <summary>Reads SSH wire-format data (uint32 lengths, big-endian).</summary>
internal sealed class SshReader
{
    private readonly byte[] _d;
    private int _at;
    public SshReader(byte[] data) { _d = data; }
    public byte[] Bytes(int n) { var b = _d.AsSpan(_at, n).ToArray(); _at += n; return b; }
    public uint UInt() { uint v = (uint)(_d[_at] << 24 | _d[_at + 1] << 16 | _d[_at + 2] << 8 | _d[_at + 3]); _at += 4; return v; }
    public byte[] Blob() => Bytes((int)UInt());
    public string Text() => Encoding.ASCII.GetString(Blob());
    public static string TypeOf(byte[] blob) => new SshReader(blob).Text();
}

/// <summary>Writes SSH wire-format data.</summary>
internal sealed class SshWriter
{
    private readonly MemoryStream _m = new();
    public static byte[] Build(Action<SshWriter> write) { var w = new SshWriter(); write(w); return w._m.ToArray(); }
    public void Blob(byte[] b) { _m.Write(new[] { (byte)(b.Length >> 24), (byte)(b.Length >> 16), (byte)(b.Length >> 8), (byte)b.Length }); _m.Write(b); }
    public void Text(string s) => Blob(Encoding.ASCII.GetBytes(s));
    /// <summary>An unsigned big-endian number as an SSH mpint (leading zeros dropped, a zero added if the top bit is set).</summary>
    public void MpInt(byte[] v)
    {
        int i = 0;
        while (i < v.Length - 1 && v[i] == 0) i++;
        var trimmed = v[i..];
        Blob((trimmed[0] & 0x80) != 0 ? new byte[] { 0 }.Concat(trimmed).ToArray() : trimmed);
    }
}
