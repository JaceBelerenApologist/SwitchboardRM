using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.EC2;
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;
using Amazon.SecurityToken;
using Amazon.SimpleSystemsManagement;
using Ec2 = Amazon.EC2.Model;
using Ssm = Amazon.SimpleSystemsManagement.Model;
using Sts = Amazon.SecurityToken.Model;

namespace SwitchboardRM;

/// <summary>
/// How a profile gets its AWS keys. Microsoft = Switchboard's own Entra sign-in (azure_* settings, aws-azure-login's
/// names); Sso = IAM Identity Center (aws sso login); Other = anything else the AWS SDK can use as it is: access keys,
/// a role (role_arn, with or without MFA), credential_process, or keys another tool wrote. Switchboard never signs in
/// or out for Other profiles: Sign in only checks who the keys belong to.
/// </summary>
internal enum ProfileKind { Microsoft, Sso, Other }

/// <summary>Profiles, credentials and error text, read the same way the AWS CLI reads them (~/.aws/config and credentials).</summary>
internal static class Aws
{
    /// <summary>~/.aws/config (or AWS_CONFIG_FILE).</summary>
    public static string ConfigPath =>
        Environment.GetEnvironmentVariable("AWS_CONFIG_FILE") is { Length: > 0 } p ? p
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aws", "config");

    /// <summary>~/.aws/credentials (or AWS_SHARED_CREDENTIALS_FILE).</summary>
    public static string CredentialsPath =>
        Environment.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE") is { Length: > 0 } p ? p
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aws", "credentials");

    /// <summary>
    /// Every profile named in ~/.aws/config or ~/.aws/credentials. Read from the files directly: the SDK only lists
    /// profiles it can get keys from right now, so a signed-out aws-azure-login profile (settings in config, no keys
    /// yet) would otherwise look as if it didn't exist.
    /// </summary>
    public static List<string> ListProfiles()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Read(string path, bool isConfig)
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (var raw in File.ReadLines(path))
                {
                    string line = raw.Trim();
                    if (!line.StartsWith('[') || !line.EndsWith(']')) continue;
                    string n = line[1..^1].Trim();
                    if (isConfig)
                    {
                        // config uses [profile name] and [default]; skip [sso-session ...], [services ...] etc.
                        if (n.StartsWith("profile ", StringComparison.OrdinalIgnoreCase)) n = n[8..].Trim();
                        else if (!n.Equals("default", StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    if (n.Length > 0) names.Add(n);
                }
            }
            catch (Exception ex) { Log.Write($"Could not read {path}: {ex.Message}"); }
        }

        Read(ConfigPath, true);
        Read(CredentialsPath, false);
        try { foreach (var p in new CredentialProfileStoreChain().ListProfiles()) names.Add(p.Name); }
        catch (Exception ex) { Log.Write("Could not list AWS profiles: " + ex.Message); }

        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True when the profile signs in through IAM Identity Center (aws sso login) rather than Microsoft sign-in.</summary>
    public static bool IsSsoProfile(string profile)
    {
        try
        {
            return new CredentialProfileStoreChain().TryGetProfile(Name(profile), out var p) &&
                   (!string.IsNullOrEmpty(p.Options.SsoSession) || !string.IsNullOrEmpty(p.Options.SsoStartUrl));
        }
        catch { return false; }
    }

    /// <summary>Which kind of sign-in the profile uses (see ProfileKind).</summary>
    public static ProfileKind KindOf(string profile) =>
        ConfigValue(profile, "azure_tenant_id").Length > 0 ? ProfileKind.Microsoft
        : IsSsoProfile(profile) ? ProfileKind.Sso
        : ProfileKind.Other;

    /// <summary>One value from a profile's [name] section of ~/.aws/credentials, or "".</summary>
    public static string CredentialsValue(string profile, string key)
    {
        try
        {
            if (!File.Exists(CredentialsPath)) return "";
            string name = Name(profile);
            bool inSection = false;
            foreach (var raw in File.ReadLines(CredentialsPath))
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']')) { inSection = SameHeader(line[1..^1].Trim(), name); continue; }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq > 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) { Log.Write($"Could not read {key}: " + ex.Message); }
        return "";
    }

    private static string AnyValue(string profile, string key) =>
        ConfigValue(profile, key) is { Length: > 0 } v ? v : CredentialsValue(profile, key);

    /// <summary>Where an Other profile's keys come from, as the user would recognise it.</summary>
    internal enum KeySource { None, AccessKeys, TemporaryKeys, Role, Process }

    public static KeySource SourceOf(string profile)
    {
        if (AnyValue(profile, "credential_process").Length > 0) return KeySource.Process;
        if (AnyValue(profile, "role_arn").Length > 0) return KeySource.Role;
        if (CredentialsValue(profile, "aws_access_key_id").Length > 0 || ConfigValue(profile, "aws_access_key_id").Length > 0)
            return AnyValue(profile, "aws_session_token").Length > 0 ? KeySource.TemporaryKeys : KeySource.AccessKeys;
        return KeySource.None;
    }

    /// <summary>A short description of an Other profile's keys, for messages and tooltips.</summary>
    public static string DescribeSource(string profile) => SourceOf(profile) switch
    {
        KeySource.Process => "keys from a program (credential_process)",
        KeySource.Role => "the role " + AnyValue(profile, "role_arn") + (AnyValue(profile, "mfa_serial").Length > 0 ? " with an MFA code" : ""),
        KeySource.TemporaryKeys => "temporary keys written by another sign-in tool",
        KeySource.AccessKeys => "access keys",
        _ => "no keys",
    };

    /// <summary>
    /// The profiles to sign out when Switchboard closes (or after a crash): only ones Switchboard signed in itself
    /// (recorded when its Microsoft sign-in or "aws sso login" succeeded), plus the current profile when it's a Microsoft
    /// one (its keys are always Switchboard's). Never Other profiles: their keys belong to whoever wrote them, and
    /// removing them would sign the user's other tools out too.
    /// </summary>
    public static List<string> ProfilesToSignOut(IEnumerable<string> signedInBySwitchboard, string current, Func<string, ProfileKind> kindOf)
    {
        var list = signedInBySwitchboard.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (!string.IsNullOrWhiteSpace(current) && kindOf(current) == ProfileKind.Microsoft) list.Add(current);
        return list.Distinct(StringComparer.Ordinal).Where(p => kindOf(p) != ProfileKind.Other).ToList();
    }

    // ---- MFA for assume-role profiles (role_arn + mfa_serial)

    /// <summary>
    /// Asks the user for an MFA code: (profile, MFA device serial) → the code, or null if they cancelled. Set by the
    /// main window. Called from whichever thread needs credentials.
    /// </summary>
    public static Func<string, string, string> MfaCodePrompt;

    private static readonly AsyncLocal<bool> _quiet = new();

    /// <summary>
    /// Background work (the periodic sign-in check, the start-up check, automatic refresh) runs inside this, so an
    /// MFA profile whose role session ran out fails quietly instead of popping up a code prompt nobody asked for.
    /// </summary>
    public static IDisposable Quietly()
    {
        bool before = _quiet.Value;
        _quiet.Value = true;
        return new Restore(() => _quiet.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }

    public const string MfaNeeded = "Sign-in needed: this profile's role needs an MFA code (click Sign in).";

    // MFA profiles' credentials are kept (per profile, until the AWS files change): each new set would ask for a code,
    // and the SDK object refreshes the role session itself (asking again only when it runs out)
    private static readonly Dictionary<string, (AWSCredentials Creds, DateTime Config, DateTime Keys)> _mfaCreds = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTime> _mfaCancelled = new(StringComparer.Ordinal);

    private static DateTime Stamp(string path) { try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; } catch { return DateTime.MinValue; } }

    /// <summary>Forget a profile's kept MFA credentials and a recent "cancelled" (Sign in / Sign out start afresh).</summary>
    public static void ForgetMfa(string profile)
    {
        lock (_mfaCreds) { _mfaCreds.Remove(Name(profile)); _mfaCancelled.Remove(Name(profile)); }
    }

    /// <summary>
    /// Credentials for the profile. Read every time so a new sign-in is picked up straight away, except for a role
    /// with MFA, whose credentials are kept so the code is asked for once per role session, not on every call.
    /// </summary>
    public static AWSCredentials Credentials(string profile)
    {
        string name = Name(profile);
        DateTime config = Stamp(ConfigPath), keys = Stamp(CredentialsPath);
        lock (_mfaCreds)
            if (_mfaCreds.TryGetValue(name, out var kept) && kept.Config == config && kept.Keys == keys) return kept.Creds;

        if (!new CredentialProfileStoreChain().TryGetAWSCredentials(name, out var creds))
            throw new AmazonClientException($"Profile '{name}' was not found or has no credentials. Sign in first.");
        if (creds is AssumeRoleAWSCredentials role && role.Options is { } options && !string.IsNullOrEmpty(options.MfaSerialNumber))
        {
            string serial = options.MfaSerialNumber;
            options.MfaTokenCodeCallback = () => AskMfaCode(name, serial);
            lock (_mfaCreds)
            {
                if (_mfaCreds.TryGetValue(name, out var raced) && raced.Config == config && raced.Keys == keys) return raced.Creds;
                _mfaCreds[name] = (creds, config, keys);
            }
        }
        return creds;
    }

    private static string AskMfaCode(string name, string serial)
    {
        if (_quiet.Value) throw new AmazonClientException(MfaNeeded);
        lock (_mfaCreds)
            // cancelled moments ago: don't ask again for each of the calls that were waiting (one per region ...)
            if (_mfaCancelled.TryGetValue(name, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(20))
                throw new AmazonClientException(MfaNeeded);
        string code = MfaCodePrompt?.Invoke(name, serial);
        if (!string.IsNullOrWhiteSpace(code)) return code.Trim();
        lock (_mfaCreds) _mfaCancelled[name] = DateTime.UtcNow;
        Log.Write($"MFA code for {name}: cancelled");
        throw new AmazonClientException(MfaNeeded);
    }

    /// <summary>
    /// When the profile's temporary keys run out, if the sign-in tool wrote that down
    /// (aws-azure-login writes "aws_expiration" into ~/.aws/credentials). Null if unknown.
    /// </summary>
    public static DateTimeOffset? CredentialExpiry(string profile)
    {
        try
        {
            string path = Environment.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE");
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aws", "credentials");
            if (!File.Exists(path)) return null;

            string section = Name(profile);
            bool inSection = false;
            foreach (var raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inSection = SameHeader(line[1..^1].Trim(), section);
                    continue;
                }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim().ToLowerInvariant();
                if (key is "aws_expiration" or "expiration" or "aws_session_expiration" &&
                    DateTimeOffset.TryParse(line[(eq + 1)..].Trim(), out var when))
                    return when;
            }
        }
        catch (Exception ex) { Log.Write("Could not read credential expiry: " + ex.Message); }
        return null;
    }

    /// <summary>One AWS region for the Settings list, e.g. ("ca-central-1", "Canada", "Central").</summary>
    public sealed record RegionInfo(string Code, string Group, string Place);

    // Display order of the geography groups; the names are the start of AWS's own region names.
    private static readonly (string Prefix, string Group)[] RegionGroups =
    {
        ("US ", "United States"), ("Canada", "Canada"), ("Mexico", "Mexico"), ("South America", "South America"),
        ("Europe", "Europe"), ("Israel", "Middle East"), ("Middle East", "Middle East"), ("Africa", "Africa"),
        ("Asia Pacific", "Asia Pacific"),
    };

    /// <summary>
    /// Every standard (commercial) AWS region the SDK knows about, grouped by geography. Works offline.
    /// China, GovCloud and the isolated regions are left out: they need separate accounts.
    /// </summary>
    public static List<RegionInfo> AllRegions()
    {
        var list = new List<RegionInfo>();
        foreach (var r in RegionEndpoint.EnumerableAllRegions)
        {
            string code = r.SystemName ?? "";
            if (code.Length == 0 || code == "aws-global" || code.StartsWith("cn-") || code.StartsWith("us-gov-") ||
                code.StartsWith("us-iso") || code.StartsWith("eu-iso") || code.StartsWith("eusc-"))
                continue;

            string name = string.IsNullOrWhiteSpace(r.DisplayName) ? code : r.DisplayName.Trim();
            if (name.Contains("GovCloud", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("ISO", StringComparison.Ordinal)) continue;

            string group = "Other", place = name;
            foreach (var (prefix, g) in RegionGroups)
            {
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                group = g;
                // "Canada West (Calgary)" -> "West (Calgary)"; "Israel (Tel Aviv)" stays as it is
                string rest = prefix == "Israel" ? name : name[prefix.Length..].Trim();
                place = rest.Length > 0 ? rest : name;
                break;
            }
            list.Add(new RegionInfo(code, group, place));
        }

        var order = RegionGroups.Select(g => g.Group).Distinct().Append("Other").ToList();
        return list
            .GroupBy(r => r.Code).Select(g => g.First())
            .OrderBy(r => order.IndexOf(r.Group))
            .ThenBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The profile's azure_default_username in ~/.aws/config (the account Microsoft sign-in uses), or "".</summary>
    public static string AzureDefaultUsername(string profile) => ConfigValue(profile, "azure_default_username");

    /// <summary>
    /// The Microsoft sign-in settings (tenant ID, app ID URI) of an existing aws-azure-login profile in this user's
    /// ~/.aws/config, other than <paramref name="except"/>. Used to show the answers when adding another profile,
    /// so nothing organisation-specific has to be built into the app. Empty strings if there's no such profile.
    /// </summary>
    public static (string TenantId, string AppIdUri, string FromProfile) ExistingAzureSettings(string except)
    {
        foreach (var p in ListProfiles())
        {
            if (string.Equals(p, except, StringComparison.OrdinalIgnoreCase)) continue;
            string tenant = ConfigValue(p, "azure_tenant_id");
            if (tenant.Length > 0) return (tenant, ConfigValue(p, "azure_app_id_uri"), p);
        }
        return ("", "", "");
    }

    /// <summary>One value from a profile's section of ~/.aws/config, or "".</summary>
    public static string ConfigValue(string profile, string key)
    {
        try
        {
            if (!File.Exists(ConfigPath)) return "";
            string name = Name(profile);
            string header = name.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default" : "profile " + name;
            bool inSection = false;
            foreach (var raw in File.ReadLines(ConfigPath))
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inSection = SameHeader(System.Text.RegularExpressions.Regex.Replace(line[1..^1].Trim(), @"\s+", " "), header);
                    continue;
                }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq > 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) { Log.Write($"Could not read {key}: " + ex.Message); }
        return "";
    }

    /// <summary>
    /// Delete a profile from this PC: its [profile X] section in ~/.aws/config and its [X] section in
    /// ~/.aws/credentials. Each file is backed up first (config.switchboard-backup, credentials.switchboard-backup).
    /// Nothing in AWS itself changes. Returns how many sections were removed.
    /// </summary>
    public static int RemoveProfile(string profile)
    {
        string name = Name(profile);
        string configHeader = name.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default" : "profile " + name;
        return RemoveSection(ConfigPath, configHeader) + RemoveSection(CredentialsPath, name);
    }

    private static int RemoveSection(string path, string header)
    {
        if (!File.Exists(path)) return 0;
        var kept = new List<string>();
        bool skipping = false;
        int removed = 0;
        foreach (var raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                string inner = System.Text.RegularExpressions.Regex.Replace(line[1..^1].Trim(), @"\s+", " ");
                skipping = SameHeader(inner, header);
                if (skipping) { removed++; continue; }
            }
            if (!skipping) kept.Add(raw);
        }
        if (removed == 0) return 0;
        File.Copy(path, path + ".switchboard-backup", overwrite: true);
        WriteFileSafely(path, kept);
        return removed;
    }

    /// <summary>SignOutAsync for several profiles (each once; SSO once for all). Never throws; returns a log line.</summary>
    public static async Task<string> SignOutAllAsync(IEnumerable<string> profiles)
    {
        var done = new List<string>();
        bool ssoDone = false;   // "aws sso logout" signs out of every SSO session at once
        foreach (var p in profiles.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (IsSsoProfile(Name(p)))
                {
                    if (ssoDone) continue;
                    ssoDone = true;
                }
                done.Add(await SignOutAsync(p));
            }
            catch (Exception ex) { done.Add($"couldn't sign {p} out: {ex.Message}"); }
        }
        return done.Count == 0 ? "no profiles to sign out" : string.Join("; ", done);
    }

    /// <summary>
    /// Sign the profile out of AWS: an SSO profile runs "aws sso logout"; any other profile has its temporary keys
    /// (and their expiry) removed from ~/.aws/credentials. The profile's settings in ~/.aws/config are kept.
    /// Returns a short description of what was done, for the log.
    /// </summary>
    public static async Task<string> SignOutAsync(string profile)
    {
        string name = Name(profile);
        ForgetMfa(name);
        if (KindOf(name) == ProfileKind.Other) return $"{name} uses {DescribeSource(name)}, which Switchboard doesn't sign out";
        if (IsSsoProfile(name))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var r = await Cli.RunAsync(Tools.AwsCli, new[] { "sso", "logout", "--profile", name }, cts.Token);
            return r.Code == 0 ? $"signed {name} out of SSO" : $"aws sso logout failed ({r.Code}): {r.Err.Trim()}";
        }

        string path = CredentialsPath;
        if (!File.Exists(path)) return "no credentials file";

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "aws_access_key_id", "aws_secret_access_key", "aws_session_token", "aws_security_token",
            "aws_expiration", "aws_session_expiration", "expiration",
        };
        var lines = File.ReadAllLines(path);

        // Only temporary keys are removed: a section with a session token or an expiry. Long-term keys (an IAM user's
        // access key, typed in by hand or by "aws configure") have neither, can't be got back, and are used by every
        // other AWS tool on this PC, so they're never touched.
        bool temporary = false, inSection = false;
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']')) inSection = SameHeader(line[1..^1].Trim(), name);
            else if (inSection && line.IndexOf('=') is > 0 and var eq &&
                     TemporaryMarkers.Contains(line[..eq].Trim()) && line[(eq + 1)..].Trim().Length > 0)
                temporary = true;
        }
        if (!temporary) return $"{name} has no temporary keys to remove (long-term keys, if any, are kept)";

        // Only the keys (and their expiry) are removed. The [profile] heading stays, so the profile is still
        // recognised and the next sign-in writes fresh keys into the same place.
        var kept = new List<string>();
        inSection = false;
        int removed = 0;
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
                inSection = SameHeader(line[1..^1].Trim(), name);
            else if (inSection && line.IndexOf('=') is > 0 and var eq && keys.Contains(line[..eq].Trim()))
            {
                removed++;
                continue;
            }
            kept.Add(raw);
        }

        if (removed == 0) return $"{name} had no keys to remove";
        WriteFileSafely(path, kept);
        return $"removed {name}'s AWS keys from {path}";
    }

    /// <summary>
    /// Put a profile's keys in ~/.aws/credentials, the way aws-azure-login does (its [name] section, these keys only):
    /// any previous keys and expiry there are replaced, everything else in the file is left as it is. Written via a
    /// temporary file, so a failure can't leave the file half-written.
    /// </summary>
    public static void SetCredentials(string profile, IDictionary<string, string> values)
    {
        string name = Name(profile);
        string path = CredentialsPath;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "aws_access_key_id", "aws_secret_access_key", "aws_session_token", "aws_security_token",
            "aws_expiration", "aws_session_expiration", "expiration",
        };
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        var output = new List<string>();
        bool inSection = false, written = false;
        var fresh = values.Select(kv => $"{kv.Key} = {kv.Value}").ToList();

        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = SameHeader(line[1..^1].Trim(), name);
                output.Add(raw);
                if (inSection && !written) { output.AddRange(fresh); written = true; }
                continue;
            }
            if (inSection && line.IndexOf('=') is > 0 and var eq && keys.Contains(line[..eq].Trim())) continue;   // old keys
            output.Add(raw);
        }
        if (!written)
        {
            if (output.Count > 0 && output[^1].Trim().Length > 0) output.Add("");
            output.Add($"[{name}]");
            output.AddRange(fresh);
        }

        WriteFileSafely(path, output);
    }

    /// <summary>
    /// Set a profile's settings in ~/.aws/config ([profile name], or [default]), the way aws-azure-login's setup does:
    /// existing keys are updated where they are, new ones added at the end of the section, and keys given an empty
    /// value removed. Other keys, sections and comments are left as they are. Written via a temporary file.
    /// </summary>
    public static void SetConfigValues(string profile, IDictionary<string, string> values)
    {
        string name = Name(profile);
        SetSectionValues(name.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default" : "profile " + name, values);
    }

    /// <summary>
    /// SetConfigValues for any section of ~/.aws/config by its header without brackets ("profile dev", "default",
    /// "sso-session corp"): used by Import settings, which brings SSO sessions as well as profiles.
    /// </summary>
    public static void SetSectionValues(string header, IDictionary<string, string> values)
    {
        header = System.Text.RegularExpressions.Regex.Replace(header.Trim(), @"\s+", " ");
        // A line break or bracket would add lines or whole sections of its own to the file
        if (!IsSafeIniText(header) || header.Contains('[') || header.Contains(']'))
            throw new ArgumentException("An AWS profile name can't contain line breaks or brackets.");
        foreach (var kv in values)
            if (!IsSafeIniText(kv.Key) || kv.Key.Contains('=') || kv.Key.Contains('[') || !IsSafeIniText(kv.Value ?? ""))
                throw new ArgumentException($"The AWS setting \"{kv.Key}\" contains a line break or a character a setting can't have.");
        string path = ConfigPath;
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        var pending = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        var output = new List<string>();
        bool inSection = false, found = false;

        void FlushPending()
        {
            // the section's new keys go after its last non-blank line
            int at = output.Count;
            while (at > 0 && output[at - 1].Trim().Length == 0) at--;
            output.InsertRange(at, pending.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => $"{kv.Key} = {kv.Value}"));
            pending.Clear();
        }

        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (inSection) FlushPending();
                inSection = SameHeader(System.Text.RegularExpressions.Regex.Replace(line[1..^1].Trim(), @"\s+", " "), header);
                found |= inSection;
                output.Add(raw);
                continue;
            }
            if (inSection && line.IndexOf('=') is > 0 and var eq && pending.TryGetValue(line[..eq].Trim(), out var value))
            {
                pending.Remove(line[..eq].Trim());
                if (!string.IsNullOrEmpty(value)) output.Add($"{line[..eq].Trim()} = {value}");
                continue;   // an empty value removes the key
            }
            output.Add(raw);
        }
        if (inSection) FlushPending();
        if (!found)
        {
            if (output.Count > 0 && output[^1].Trim().Length > 0) output.Add("");
            output.Add($"[{header}]");
            output.AddRange(pending.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => $"{kv.Key} = {kv.Value}"));
        }

        WriteFileSafely(path, output);
    }

    /// <summary>Keys that only temporary (session) keys have: their presence is what makes keys safe to remove.</summary>
    private static readonly HashSet<string> TemporaryMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "aws_session_token", "aws_security_token", "aws_expiration", "aws_session_expiration", "expiration",
    };

    /// <summary>
    /// Whether two section names are the same profile. The AWS CLI and SDKs treat profile names as case-sensitive
    /// ([Dev] and [dev] are two profiles), so only the "profile" / "sso-session" keyword ignores case.
    /// </summary>
    private static bool SameHeader(string a, string b)
    {
        static string Normal(string h)
        {
            foreach (var word in new[] { "profile ", "sso-session " })
                if (h.StartsWith(word, StringComparison.OrdinalIgnoreCase)) return word + h[word.Length..].TrimStart();
            return h.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default" : h;
        }
        return string.Equals(Normal(a), Normal(b), StringComparison.Ordinal);
    }

    private static bool IsSafeIniText(string text) => text.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0;

    /// <summary>Thrown when an AWS file couldn't be written (in use, no permission ...), so callers can say so.</summary>
    public sealed class FileWriteException(string message, Exception inner) : IOException(message, inner);

    /// <summary>
    /// Write an AWS file via a temporary file + move, so a failure can't leave it half-written (lesson 18). Another
    /// program (the AWS CLI, an SDK) may have the file open for a moment, so the move is retried briefly. The
    /// temporary file is always deleted: it may hold live keys.
    /// </summary>
    internal static void WriteFileSafely(string path, IEnumerable<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".switchboard-tmp";
        try
        {
            File.WriteAllLines(temp, lines);
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(temp, path, overwrite: true); return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
                {
                    Thread.Sleep(200);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Couldn't write {path}: {ex.Message}");
            throw new FileWriteException($"Couldn't save {Path.GetFileName(path)} ({path}): {ex.Message} " +
                "Another program may have it open; try again in a moment.", ex);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
        }
    }

    public static RegionEndpoint Region(string region) => RegionEndpoint.GetBySystemName(region);

    public static async Task<(string Arn, string Error)> IdentityAsync(string profile, string region)
    {
        try
        {
            using var sts = new AmazonSecurityTokenServiceClient(Credentials(profile), Region(region));
            var r = await sts.GetCallerIdentityAsync(new Sts.GetCallerIdentityRequest());
            return (r.Arn, "");
        }
        catch (Exception ex) { return (null, Describe(ex)); }
    }

    /// <summary>
    /// The error that says what went wrong: inside an AggregateException, and inside the SDK's "Error calling AssumeRole
    /// for role ..." wrapper (a role profile), which hides the real reason: a wrong MFA code, a role that can't be
    /// assumed, or Switchboard's own "needs an MFA code".
    /// </summary>
    private static Exception Unwrap(Exception ex)
    {
        for (int i = 0; i < 5 && ex != null; i++)
        {
            if (ex is AggregateException { InnerException: not null } ag) { ex = ag.InnerException; continue; }
            if (ex is AmazonClientException && ex.InnerException != null &&
                ex.Message.StartsWith("Error calling AssumeRole", StringComparison.Ordinal)) { ex = ex.InnerException; continue; }
            break;
        }
        return ex;
    }

    /// <summary>Error text that keeps AWS's error code (e.g. "ExpiredToken: ...") so expired sign-ins are recognised.</summary>
    public static string Describe(Exception ex)
    {
        ex = Unwrap(ex);
        return ex is AmazonServiceException s && !string.IsNullOrEmpty(s.ErrorCode) ? $"{s.ErrorCode}: {s.Message}" : ex.Message;
    }

    /// <summary>
    /// An error as a short summary for the user: what went wrong, in plain words, without AWS's codes, request IDs or
    /// encoded blobs. The full original goes to the log every time, so nothing is lost for troubleshooting. Use this
    /// wherever an AWS error is shown; Describe stays for log lines.
    /// </summary>
    public static string Friendly(Exception ex)
    {
        ex = Unwrap(ex);
        Log.Write("Error shown to the user: " + (ex is AmazonServiceException ? Describe(ex) : ex.GetType().Name + ": " + ex.Message));
        string code = ex is AmazonServiceException s ? s.ErrorCode ?? "" : "";
        return Summary(code, ex.Message, ex);
    }

    /// <summary>The same for an error that arrives as text (e.g. the Session Manager plugin's output).</summary>
    public static string FriendlyText(string text)
    {
        text ??= "";
        Log.Write("Error shown to the user: " + text.Trim());
        // the AWS CLI / plugin form: "An error occurred (TargetNotConnected) when calling the StartSession operation: ..."
        var m = System.Text.RegularExpressions.Regex.Match(text, @"\(([A-Za-z.]+)\) when calling the \w+ operation:\s*(.*)",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return m.Success ? Summary(m.Groups[1].Value, m.Groups[2].Value, null) : Summary("", text, null);
    }

    internal static string Summary(string code, string message, Exception ex)
    {
        message ??= "";
        string lower = (code + " " + message).ToLowerInvariant();
        string known = code switch
        {
            "IncorrectInstanceState" => "The server isn't running (or is still starting or stopping).",
            "IncorrectState" => "It's in the middle of a change. Try again in a moment.",
            "TargetNotConnected" or "InvalidInstanceId" => "The server's SSM agent isn't connected, so Systems Manager can't reach it.",
            "InvalidInstanceID.NotFound" or "InvalidInstanceID.Malformed" => "AWS can't find that server (it may have been terminated).",
            "InvalidVolume.NotFound" => "AWS can't find that disk (it may have been deleted).",
            "InvalidSnapshot.NotFound" => "AWS can't find that snapshot (it may have been deleted).",
            "InvalidAMIID.NotFound" or "InvalidAMIID.Unavailable" => "AWS can't find that image (it may have been deregistered).",
            "VolumeInUse" => "That disk is in use.",
            "DependencyViolation" => "Something else still depends on it.",
            "OperationNotPermitted" => "AWS doesn't allow this right now (is termination or stop protection on?).",
            "InsufficientInstanceCapacity" => "AWS has no spare capacity for that instance type in this zone right now. Try another type, or later.",
            "UnauthorizedOperation" or "AccessDenied" or "AccessDeniedException" =>
                System.Text.RegularExpressions.Regex.Match(message, @"perform:\s*([\w-]+:[\w*]+)") is { Success: true } perm
                    ? $"Your AWS role isn't allowed to do this ({perm.Groups[1].Value})."
                    : "Your AWS role isn't allowed to do this.",
            "ExpiredToken" or "ExpiredTokenException" or "RequestExpired" or "InvalidClientTokenId" or "UnrecognizedClientException"
                or "AuthFailure" or "InvalidToken" => "Your AWS sign-in has expired. Sign in again.",
            "RequestLimitExceeded" or "Throttling" or "ThrottlingException" or "TooManyRequestsException" =>
                "AWS is busy. Try again in a moment.",
            _ => null,
        };
        if (known != null) return known;
        if (ex is HttpRequestException || ex?.InnerException is HttpRequestException || ex is System.Net.Sockets.SocketException ||
            ex is TaskCanceledException || lower.Contains("no such host") || lower.Contains("unable to connect"))
            return "Couldn't reach AWS. Check the network connection.";
        if (lower.Contains("expired") && lower.Contains("token") || lower.Contains("unable to locate credentials") ||
            lower.Contains("has no credentials"))
            return "Your AWS sign-in has expired. Sign in again.";
        return Tidy(message);
    }

    /// <summary>AWS's own message, cut down: first sentence, no encoded blobs or request IDs, not too long.</summary>
    private static string Tidy(string message)
    {
        string t = message.Replace("\r", " ").Replace("\n", " ").Trim();
        int blob = t.IndexOf("Encoded authorization failure message", StringComparison.OrdinalIgnoreCase);
        if (blob >= 0) t = t[..blob].Trim();
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s*\(?(Service|Status Code|Error Code|Request ID|RequestId)\s*:.*$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        int stop = t.IndexOf(". ", StringComparison.Ordinal);
        if (stop > 20) t = t[..(stop + 1)];
        if (t.Length > 180) t = t[..177].TrimEnd() + "...";
        if (t.Length == 0) return "Something went wrong (details in the log).";
        if (!t.EndsWith('.') && !t.EndsWith('?') && !t.EndsWith('!') && !t.EndsWith("...")) t += ".";
        return char.ToUpperInvariant(t[0]) + t[1..];
    }

    private static string Name(string profile) => string.IsNullOrWhiteSpace(profile) ? "default" : profile.Trim();
}

/// <summary>Finds EC2 instances that Systems Manager (Fleet Manager) manages.</summary>
internal static class InventoryService
{
    public static async Task<(List<Instance> Items, List<string> Errors)> LoadAsync(string profile, IEnumerable<string> regions)
    {
        var results = await Task.WhenAll(regions.Select(r => LoadRegionAsync(profile, r)));
        var items = new List<Instance>();
        var errors = new List<string>();
        foreach (var r in results)
        {
            items.AddRange(r.Items);
            if (r.Error != null) errors.Add(r.Error);
        }
        return (items, errors);
    }

    private static async Task<(List<Instance> Items, string Error)> LoadRegionAsync(string profile, string region)
    {
        try
        {
            var creds = Aws.Credentials(profile);
            using var ssm = new AmazonSimpleSystemsManagementClient(creds, Aws.Region(region));
            using var ec2 = new AmazonEC2Client(creds, Aws.Region(region));

            var managedTask = ListManagedAsync(ssm);
            var ec2Task = ListEc2Async(ec2);
            await Task.WhenAll(managedTask, ec2Task);
            var ec2Map = ec2Task.Result;

            var list = new List<Instance>();
            var managed = managedTask.Result.Where(m => !string.IsNullOrEmpty(m.InstanceId))
                .GroupBy(m => m.InstanceId).ToDictionary(g => g.Key, g => g.First());

            // EC2 instances, managed or not, so stopped ones show up and can be started
            foreach (var e in ec2Map.Values)
            {
                if (e.State?.Name?.Value is "terminated") continue;
                managed.TryGetValue(e.InstanceId, out var m);
                list.Add(ToInstance(region, m, e));
            }
            // machines Systems Manager manages that aren't EC2 instances here (e.g. on-premises "mi-" servers)
            foreach (var m in managed.Values.Where(m => !ec2Map.ContainsKey(m.InstanceId)))
                list.Add(ToInstance(region, m, null));
            return (list, null);
        }
        catch (Exception ex)
        {
            Log.Write($"Load failed in {region}: {ex}");
            return (new List<Instance>(), $"{region}: {Aws.Summary(ex is AmazonServiceException s ? s.ErrorCode ?? "" : "", ex.Message, ex)}");
        }
    }

    /// <summary>One list row from what Systems Manager (m) and/or EC2 (e) know about a machine.</summary>
    internal static Instance ToInstance(string region, Ssm.InstanceInformation m, Ec2.Instance e)
    {
        string id = m?.InstanceId ?? e?.InstanceId ?? "";
        var tags = (e?.Tags ?? new List<Ec2.Tag>())
            .Select(t => new KeyValuePair<string, string>(t.Key ?? "", t.Value ?? "")).ToList();

        string name = tags.FirstOrDefault(t => t.Key == "Name").Value;
        if (string.IsNullOrEmpty(name)) name = m?.ComputerName;
        if (string.IsNullOrEmpty(name)) name = id;

        // OS: Systems Manager knows the exact version; EC2 only knows "Windows" / "Linux/UNIX" / "Red Hat ..."
        string platform = m?.PlatformType?.Value ??
                          (string.Equals(e?.Platform?.Value, "windows", StringComparison.OrdinalIgnoreCase) ? "Windows" : "Linux");
        string osName = m?.PlatformName ?? e?.PlatformDetails ?? "";
        string osVersion = m?.PlatformVersion ?? "";

        return new Instance
        {
            Name = name,
            Id = id,
            Type = e?.InstanceType?.Value ?? "",
            Region = region,
            Ip = m?.IPAddress ?? e?.PrivateIpAddress ?? "",
            PublicIp = e?.PublicIpAddress ?? "",
            Platform = platform,
            Os = OsNames.Friendly(osName, osVersion, platform),
            OsFull = string.Join(" ", new[] { osName, osVersion }.Where(x => !string.IsNullOrEmpty(x))),
            Ping = m?.PingStatus?.Value ?? "",
            Managed = m != null,
            State = e?.State?.Name?.Value ?? "",
            Tags = string.Join("; ", tags.Select(t => $"{t.Key}={t.Value}")),
            Started = e?.LaunchTime is DateTime launched ? launched.ToUniversalTime() : null,
            Stopped = e?.State?.Name?.Value == "stopped" ? StoppedAt(e.StateTransitionReason) : null,
        };
    }

    /// <summary>EC2 puts the time in the reason: "User initiated (2026-11-28 08:12:04 GMT)". Null when it doesn't.</summary>
    internal static DateTime? StoppedAt(string reason)
    {
        var match = System.Text.RegularExpressions.Regex.Match(reason ?? "", @"\((\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}) GMT\)");
        return match.Success && DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }

    private static async Task<List<Ssm.InstanceInformation>> ListManagedAsync(AmazonSimpleSystemsManagementClient ssm)
    {
        var all = new List<Ssm.InstanceInformation>();
        string token = null;
        do
        {
            var r = await ssm.DescribeInstanceInformationAsync(new Ssm.DescribeInstanceInformationRequest { NextToken = token });
            all.AddRange(r.InstanceInformationList ?? new List<Ssm.InstanceInformation>());
            token = r.NextToken;
        } while (!string.IsNullOrEmpty(token));
        return all;
    }

    private static async Task<Dictionary<string, Ec2.Instance>> ListEc2Async(AmazonEC2Client ec2)
    {
        var map = new Dictionary<string, Ec2.Instance>();
        string token = null;
        do
        {
            var r = await ec2.DescribeInstancesAsync(new Ec2.DescribeInstancesRequest { NextToken = token });
            foreach (var res in r.Reservations ?? new List<Ec2.Reservation>())
                foreach (var i in res.Instances ?? new List<Ec2.Instance>())
                    map[i.InstanceId] = i;
            token = r.NextToken;
        } while (!string.IsNullOrEmpty(token));
        return map;
    }
}

/// <summary>Start, stop, reboot and re-check one EC2 instance.</summary>
internal static class InstanceActions
{
    public enum Action { Start, Stop, Reboot }

    public static Task RunAsync(string profile, Instance inst, Action action) => Task.Run(async () =>
    {
        using var ec2 = new AmazonEC2Client(Aws.Credentials(profile), Aws.Region(inst.Region));
        var ids = new List<string> { inst.Id };
        switch (action)
        {
            case Action.Start: await ec2.StartInstancesAsync(new Ec2.StartInstancesRequest { InstanceIds = ids }); break;
            case Action.Stop: await ec2.StopInstancesAsync(new Ec2.StopInstancesRequest { InstanceIds = ids }); break;
            case Action.Reboot: await ec2.RebootInstancesAsync(new Ec2.RebootInstancesRequest { InstanceIds = ids }); break;
        }
    });

    /// <summary>Fresh EC2 state and Systems Manager status for one instance (null if it no longer exists).</summary>
    public static Task<Instance> RefreshAsync(string profile, Instance inst) => Task.Run(async () =>
    {
        var creds = Aws.Credentials(profile);
        using var ec2 = new AmazonEC2Client(creds, Aws.Region(inst.Region));
        using var ssm = new AmazonSimpleSystemsManagementClient(creds, Aws.Region(inst.Region));

        var ec2Task = ec2.DescribeInstancesAsync(new Ec2.DescribeInstancesRequest { InstanceIds = new List<string> { inst.Id } });
        var ssmTask = ssm.DescribeInstanceInformationAsync(new Ssm.DescribeInstanceInformationRequest
        {
            Filters = new List<Ssm.InstanceInformationStringFilter>
            {
                new() { Key = "InstanceIds", Values = new List<string> { inst.Id } },
            },
        });
        await Task.WhenAll(ec2Task, ssmTask);

        var e = (ec2Task.Result.Reservations ?? new List<Ec2.Reservation>())
            .SelectMany(r => r.Instances ?? new List<Ec2.Instance>()).FirstOrDefault();
        var m = (ssmTask.Result.InstanceInformationList ?? new List<Ssm.InstanceInformation>()).FirstOrDefault();
        return e == null && m == null ? null : InventoryService.ToInstance(inst.Region, m, e);
    });
}

internal sealed class TunnelException : Exception
{
    public TunnelException(string message) : base(message) { }
}

/// <summary>
/// A hidden Session Manager port-forward to port 3389 of one instance.
/// The SDK starts the session; Amazon's session-manager-plugin carries the traffic (the SDK has no data channel).
/// </summary>
internal sealed class Tunnel : IDisposable
{
    private const string DocumentName = "AWS-StartPortForwardingSession";
    private const string RemoteHostDocumentName = "AWS-StartPortForwardingSessionToRemoteHost";

    /// <summary>Nothing is listening on this local port.</summary>
    private static bool PortIsFree(int port)
    {
        try
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }

    public int Port { get; private set; }
    public Process Proc { get; private set; }

    private string _sessionId;
    private string _profile;
    private string _region;
    private readonly StringBuilder _output = new();
    private readonly object _gate = new();
    private StreamWriter _log;

    private Tunnel() { }

    /// <param name="remotePort">Port on the instance: 3389 for Remote Desktop, 22 for SSH.</param>
    /// <param name="remoteHost">Port forwarding: a host reached through the server (an RDS database, an internal site),
    /// instead of the server itself.</param>
    /// <param name="localPort">Port forwarding: a fixed local port (0 = any free one).</param>
    public static async Task<Tunnel> StartAsync(Instance inst, string profile, int remotePort = 3389, string remoteHost = null, int localPort = 0)
    {
        string document = string.IsNullOrWhiteSpace(remoteHost) ? DocumentName : RemoteHostDocumentName;
        if (localPort > 0 && !PortIsFree(localPort))
            throw new TunnelException($"Local port {localPort} is already in use on this PC: choose another, or leave it automatic.");
        string plugin = Tools.BundledPlugin ?? FindPlugin() ?? throw new TunnelException(
            "The AWS Session Manager plugin wasn't found: it's not in Switchboard's tools folder and isn't installed.");

        var t = new Tunnel { Port = localPort > 0 ? localPort : FreePort(), _profile = profile, _region = inst.Region };
        Directory.CreateDirectory(Log.Dir);
        string logPath = Path.Combine(Log.Dir, $"tunnel-{inst.Id}-{t.Port}.log");
        t._log = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        { AutoFlush = true };

        var parameters = new Dictionary<string, List<string>>
        {
            ["portNumber"] = new() { remotePort.ToString() },
            ["localPortNumber"] = new() { t.Port.ToString() },
        };
        if (!string.IsNullOrWhiteSpace(remoteHost)) parameters["host"] = new() { remoteHost.Trim() };

        Ssm.StartSessionResponse session;
        try
        {
            using var ssm = new AmazonSimpleSystemsManagementClient(Aws.Credentials(profile), Aws.Region(inst.Region));
            session = await ssm.StartSessionAsync(new Ssm.StartSessionRequest
            {
                Target = inst.Id,
                DocumentName = document,
                Parameters = parameters,
            });
        }
        catch (Exception ex)
        {
            t.Dispose();
            throw new TunnelException(Aws.Friendly(ex));
        }
        t._sessionId = session.SessionId;
        t.Append($"Session {session.SessionId} started");

        // Same arguments the AWS CLI hands to the plugin.
        string responseJson = JsonSerializer.Serialize(new
        {
            session.SessionId,
            session.TokenValue,
            session.StreamUrl,
        });
        string requestJson = JsonSerializer.Serialize(new
        {
            Target = inst.Id,
            DocumentName = document,
            Parameters = parameters,
        });

        var psi = new ProcessStartInfo(plugin)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[]
        {
            responseJson, inst.Region, "StartSession", profile ?? "", requestJson,
            $"https://ssm.{inst.Region}.amazonaws.com",
        }) psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => t.Append(e.Data);
        p.ErrorDataReceived += (_, e) => t.Append(e.Data);

        try { p.Start(); ProcessJob.Add(p); }   // ends with Switchboard, even if it crashes
        catch (Exception ex)
        {
            t.Dispose();
            throw new TunnelException("Could not start the Session Manager plugin: " + ex.Message);
        }
        t.Proc = p;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (p.HasExited) break;
            // Ready only once the plugin says it opened *this* port ("Port 51234 opened for sessionId ..."). Something
            // merely listening there isn't enough: the port is released before the plugin starts, so another program
            // could take it in between, and Remote Desktop would then send the sign-in to that program.
            if (t.ReportedOpen() && IsListening(t.Port)) return t;
            await Task.Delay(250);
        }

        string text = t.Captured();
        t.Dispose();
        throw new TunnelException(string.IsNullOrWhiteSpace(text) ? "The tunnel didn't start in time." : Aws.FriendlyText(text));
    }

    /// <summary>session-manager-plugin.exe on PATH, or in its default install folder.</summary>
    private static string FindPlugin()
    {
        const string exe = "session-manager-plugin.exe";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Amazon", "SessionManagerPlugin", "bin"));
        foreach (var d in dirs)
        {
            try
            {
                string f = Path.Combine(d.Trim('"'), exe);
                if (File.Exists(f)) return f;
            }
            catch { /* bad PATH entry */ }
        }
        return null;
    }

    private void Append(string line)
    {
        if (line == null) return;
        lock (_gate)
        {
            _output.AppendLine(line);
            try { _log?.WriteLine(line); } catch { }
        }
    }

    /// <summary>Whether the plugin has reported opening the tunnel's local port.</summary>
    private bool ReportedOpen()
    {
        lock (_gate)
            return _output.ToString().Contains($"Port {Port} opened", StringComparison.OrdinalIgnoreCase);
    }

    private string Captured()
    {
        lock (_gate)
        {
            string s = _output.ToString().Trim();
            return s.Length > 1500 ? s[^1500..] : s;
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static bool IsListening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    private static readonly List<Task> _cleanup = new();

    private static void Track(Task t)
    {
        lock (_cleanup) { _cleanup.RemoveAll(x => x.IsCompleted); _cleanup.Add(t); }
    }

    /// <summary>Wait (up to the timeout) for "end session" calls still on their way to AWS. Used before signing out.</summary>
    public static async Task WaitForCleanupAsync(TimeSpan timeout)
    {
        Task[] pending;
        lock (_cleanup) pending = _cleanup.Where(x => !x.IsCompleted).ToArray();
        if (pending.Length > 0) await Task.WhenAny(Task.WhenAll(pending), Task.Delay(timeout));
    }

    public void Dispose()
    {
        // The plugin is started directly (not through aws.exe), so it has no child processes: a plain Kill is enough.
        // Kill(true) would walk every process on the PC looking for children, which is slow and throws
        // "Access is denied" for each system process it can't inspect.
        var proc = Proc;
        Proc = null;
        if (proc != null)
        {
            try { proc.Kill(); } catch { /* already exited */ }
            proc.Dispose();
        }

        // Close the session on AWS's side too, rather than leaving it to time out.
        string id = _sessionId;
        _sessionId = null;
        if (id != null)
        {
            string profile = _profile, region = _region;
            Track(Task.Run(async () =>
            {
                try
                {
                    using var ssm = new AmazonSimpleSystemsManagementClient(Aws.Credentials(profile), Aws.Region(region));
                    await ssm.TerminateSessionAsync(new Ssm.TerminateSessionRequest { SessionId = id });
                }
                catch (Exception ex) { Log.Write($"Could not end session {id}: {Aws.Describe(ex)}"); }
            }));
        }

        lock (_gate)
        {
            try { _log?.Dispose(); } catch { }
            _log = null;
        }
    }
}
