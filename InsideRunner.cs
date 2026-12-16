using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Amazon.EC2;
using Amazon.EC2.Model;

namespace SwitchboardRM;

/// <summary>
/// Runs the Inside the server page's scripts through Systems Manager (3.30.0). Each script's output is gzipped and
/// base64'd on the server (GetCommandInvocation returns at most 24,000 characters); when even that is too long, the
/// server keeps it in a temp file (SYSTEM / root only) and the rest is read back in further commands, then deleted.
/// Passwords never go into a command's parameters (anyone allowed to read Run Command history could read them): the
/// server first makes a one-off RSA key (Windows: machine key container; Linux: openssl, root-only file), Switchboard
/// encrypts the password with its public half, and the next command decrypts it on the server and deletes the key.
/// Lines starting "!" are errors, "#" a summary for the page; everything else is the view's data (tab-separated).
/// </summary>
internal sealed class InsideRunner
{
    private const int Chunk = 23000;
    private readonly string _profile, _region, _instanceId;
    public bool Windows { get; set; }

    public InsideRunner(string profile, string region, string instanceId, bool windows)
    {
        _profile = profile;
        _region = region;
        _instanceId = instanceId;
        Windows = windows;
    }

    /// <summary>Runs a script body (see InsideScripts) and returns its decoded output.</summary>
    public async Task<string> RunAsync(string body, CancellationToken ct, int timeoutSeconds = 600, string secret = null)
    {
        string prelude = "", key = null;
        if (secret != null) (prelude, key) = await SecretPreludeAsync(secret, ct);
        string token = Guid.NewGuid().ToString("N");
        string script = Windows ? WindowsWrap(prelude + body, token) : LinuxWrap(prelude + body, token);
        string output;
        try { output = await ServerAdmin.RunScriptAsync(_profile, _region, _instanceId, Windows, script, ct, timeoutSeconds); }
        catch
        {
            // cancelled or failed: the command may never have reached the part that deletes the one-off key
            if (key != null) CleanUpLater(KeyCleanup(Windows, key), "one-off key");
            throw;
        }
        return await DecodeAsync(output, token, ct);
    }

    /// <summary>Runs an SSM document (e.g. AWS-UpdateSSMAgent) and returns its raw output.</summary>
    public Task<string> RunDocumentAsync(string document, Dictionary<string, List<string>> parameters, CancellationToken ct, int timeoutSeconds = 600) =>
        ServerAdmin.RunDocumentAsync(_profile, _region, _instanceId, document, parameters, ct, timeoutSeconds);

    // ------------------------------------------------------------------ output

    private async Task<string> DecodeAsync(string output, string token, CancellationToken ct)
    {
        var m = Regex.Match(output, @"SB(Z1|ZN|R1):");
        if (!m.Success) return output;   // not ours (the script failed before the wrapper): show what came back
        string rest = output[(m.Index + m.Length)..];
        if (m.Groups[1].Value == "R1") return rest;
        if (m.Groups[1].Value == "Z1") return Unzip(FirstToken(rest));

        // SBZN:<chunks>:<first chunk>
        int colon = rest.IndexOf(':');
        int chunks = int.Parse(rest[..colon]);
        var all = new StringBuilder(FirstToken(rest[(colon + 1)..]));
        try
        {
        for (int i = 1; i < chunks; i++)
        {
            bool last = i == chunks - 1;
            string fetch = Windows
                ? $"$f = Join-Path $env:windir 'Temp\\sbrm-{token}.txt'; $s = [IO.File]::ReadAllText($f); $i = {i} * {Chunk}; " +
                  $"$n = [math]::Min({Chunk}, $s.Length - $i); $s.Substring($i, $n)" + (last ? "; Remove-Item -LiteralPath $f -Force" : "")
                : $"tail -c +{(long)i * Chunk + 1} /tmp/sbrm-{token} | head -c {Chunk}" + (last ? $"; rm -f /tmp/sbrm-{token}" : "");
            string part = await ServerAdmin.RunScriptAsync(_profile, _region, _instanceId, Windows, fetch, ct, 120);
            all.Append(FirstToken(part));
        }
        }
        catch
        {
            // only the last fetch deletes the output file: don't leave it on the server when a fetch fails or is cancelled
            CleanUpLater(Windows
                ? $"Remove-Item -LiteralPath (Join-Path $env:windir 'Temp\\sbrm-{token}.txt') -Force -ErrorAction SilentlyContinue"
                : $"rm -f /tmp/sbrm-{token}", "output file");
            throw;
        }
        return Unzip(all.ToString());
    }

    private static string FirstToken(string s)
    {
        s = s.TrimStart();
        int end = 0;
        while (end < s.Length && !char.IsWhiteSpace(s[end])) end++;
        return s[..end];
    }

    private static string Unzip(string base64)
    {
        using var input = new MemoryStream(Convert.FromBase64String(base64));
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ passwords

    /// <summary>The public half of a one-off key made on the server (Windows: RSA XML; Linux: PEM).</summary>
    private static string NewKeyScript(bool windows, string key) => windows ? WindowsNewKey(key) : LinuxNewKey(key);

    private async Task<(string Prelude, string Key)> SecretPreludeAsync(string secret, CancellationToken ct)
    {
        string key = Guid.NewGuid().ToString("N");
        try
        {
        string publicKey = (await RunAsync(NewKeyScript(Windows, key), ct, 120)).Trim();
        byte[] cipher;
        using (var rsa = RSA.Create())
        {
            try
            {
                if (Windows) rsa.FromXmlString(publicKey[publicKey.IndexOf("<RSAKeyValue>", StringComparison.Ordinal)..]);
                else rsa.ImportFromPem(publicKey);
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                Log.Write("Inside the server: no usable key from the server: " + publicKey);
                throw new InvalidOperationException(Windows
                    ? "The server couldn't make a key to receive the password safely."
                    : "The server couldn't make a key to receive the password safely (is openssl installed?).");
            }
            cipher = rsa.Encrypt(Encoding.UTF8.GetBytes(secret), RSAEncryptionPadding.Pkcs1);
        }
        return (SecretPrelude(Windows, key, Convert.ToBase64String(cipher)), key);
        }
        catch
        {
            CleanUpLater(KeyCleanup(Windows, key), "one-off key");   // made (or maybe made) but never going to be used
            throw;
        }
    }

    /// <summary>Deletes a one-off key if it's still there (harmless if the command already did).</summary>
    private static string KeyCleanup(bool windows, string key) => windows
        ? "$c = New-Object Security.Cryptography.CspParameters; $c.KeyContainerName = 'SwitchboardRM-" + key + "'; " +
          "$c.Flags = [Security.Cryptography.CspProviderFlags]'UseMachineKeyStore, UseExistingKey'; " +
          "try { $r = New-Object Security.Cryptography.RSACryptoServiceProvider($c); $r.PersistKeyInCsp = $false; $r.Clear() } catch { }"
        : $"rm -f /tmp/.sbrm-{key}.pem";

    /// <summary>Best-effort clean-up on the server after a failure, in the background (never cancelled, never throws).</summary>
    private void CleanUpLater(string script, string what) => _ = Task.Run(async () =>
    {
        try { await ServerAdmin.RunScriptAsync(_profile, _region, _instanceId, Windows, script, CancellationToken.None, 120); }
        catch (Exception ex) { Log.Write($"Inside the server: couldn't remove a leftover {what} on {_instanceId}: {ex.Message}"); }
    });

    /// <summary>Script lines that decrypt the password into $sbSecret / $sb_secret and delete the one-off key.</summary>
    private static string SecretPrelude(bool windows, string key, string b64)
    {
        return windows
            ? $$"""
              $sbCsp = New-Object Security.Cryptography.CspParameters
              $sbCsp.KeyContainerName = 'SwitchboardRM-{{key}}'
              $sbCsp.Flags = [Security.Cryptography.CspProviderFlags]'UseMachineKeyStore, UseExistingKey'
              $sbRsa = New-Object Security.Cryptography.RSACryptoServiceProvider($sbCsp)
              try { $sbSecret = [Text.Encoding]::UTF8.GetString($sbRsa.Decrypt([Convert]::FromBase64String('{{b64}}'), $false)) }
              finally { $sbRsa.PersistKeyInCsp = $false; $sbRsa.Clear() }   # the key goes even if decrypting fails

              """
            : $$"""
              sb_secret=$(printf '%s' '{{b64}}' | base64 -d | openssl pkeyutl -decrypt -inkey /tmp/.sbrm-{{key}}.pem 2>/dev/null || true)
              rm -f /tmp/.sbrm-{{key}}.pem
              if [ -z "$sb_secret" ]; then echo "The password couldn't be decrypted on the server." >&2; return 1; fi

              """;
    }

    private static string WindowsNewKey(string key) => $$"""
        $sbCsp = New-Object Security.Cryptography.CspParameters
        $sbCsp.KeyContainerName = 'SwitchboardRM-{{key}}'
        $sbCsp.Flags = [Security.Cryptography.CspProviderFlags]::UseMachineKeyStore
        $sbRsa = New-Object Security.Cryptography.RSACryptoServiceProvider(2048, $sbCsp)
        $sbRsa.PersistKeyInCsp = $true
        $sbRsa.ToXmlString($false)
        """;

    private static string LinuxNewKey(string key) => $$"""
        if ! command -v openssl >/dev/null 2>&1; then echo "openssl isn't installed on the server, so a password can't be sent to it safely." >&2; return 1; fi
        umask 077
        openssl genrsa -out /tmp/.sbrm-{{key}}.pem 2048 2>/dev/null && openssl rsa -in /tmp/.sbrm-{{key}}.pem -pubout 2>/dev/null
        """;

    // ------------------------------------------------------------------ wrappers

    private static string WindowsWrap(string body, string token) => $$"""
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        function F { ($args | ForEach-Object { (([string]$_) -replace "`r?`n", [string][char]31) -replace "[`t`r`n]", ' ' }) -join "`t" }
        function Native([scriptblock]$s) { $ErrorActionPreference = 'Continue'; & $s 2>&1 | ForEach-Object { [string]$_ } }
        function D($v) { if ($v) { try { ([datetime]$v).ToString('yyyy-MM-dd HH:mm') } catch { [string]$v } } else { '' } }
        function Arg([string]$b) { [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($b)) }
        $sbLines = New-Object 'System.Collections.Generic.List[string]'
        try {
          & {
        {{body}}
          } | ForEach-Object { $sbLines.Add([string]$_) }
        } catch { $sbLines.Add('!' + $_.Exception.Message) }
        $sbBytes = [Text.Encoding]::UTF8.GetBytes(($sbLines -join "`n"))
        $sbMem = New-Object IO.MemoryStream
        $sbZip = New-Object IO.Compression.GZipStream($sbMem, [IO.Compression.CompressionMode]::Compress)
        $sbZip.Write($sbBytes, 0, $sbBytes.Length); $sbZip.Close()
        $sb64 = [Convert]::ToBase64String($sbMem.ToArray())
        if ($sb64.Length -le {{Chunk}}) { 'SBZ1:' + $sb64 } else {
          $sbFile = Join-Path $env:windir 'Temp\sbrm-{{token}}.txt'
          [IO.File]::WriteAllText($sbFile, $sb64)
          'SBZN:' + [math]::Ceiling($sb64.Length / {{Chunk}}) + ':' + $sb64.Substring(0, {{Chunk}})
        }
        exit 0
        """;

    private static string LinuxWrap(string body, string token) => $$"""
        sb_arg() { printf '%s' "$1" | base64 -d; }
        sb_body() {
        {{body}}
        }
        sb_o=$(mktemp); sb_e=$(mktemp)
        sb_body >"$sb_o" 2>"$sb_e"; sb_rc=$?
        if [ "$sb_rc" -ne 0 ]; then sed 's/^/!/' "$sb_e" >>"$sb_o"; fi
        if command -v gzip >/dev/null 2>&1 && command -v base64 >/dev/null 2>&1; then
          sb_b=$(gzip -c "$sb_o" | base64 | tr -d '\n')
          if [ ${#sb_b} -le {{Chunk}} ]; then printf 'SBZ1:%s\n' "$sb_b"
          else
            ( umask 077; printf '%s' "$sb_b" > /tmp/sbrm-{{token}} )
            printf 'SBZN:%s:%s\n' $(( (${#sb_b} + {{Chunk - 1}}) / {{Chunk}} )) "$(printf '%s' "$sb_b" | cut -c1-{{Chunk}})"
          fi
        else printf 'SBR1:'; cat "$sb_o"; fi
        rm -f "$sb_o" "$sb_e"
        exit 0
        """;
}

/// <summary>One security group rule, in plain words, for the Network section.</summary>
internal sealed class SgRule
{
    public bool Inbound;
    public string Protocol = "-1";   // tcp, udp, icmp, icmpv6, -1 = all, or a protocol number
    public int? From, To;
    public string Who = "";          // 10.0.0.0/8, "Anyone (IPv4)", "group web-sg", "prefix list x"
    public bool World;
    public string Group = "", Description = "";

    private static readonly Dictionary<int, string> Known = new()
    {
        [20] = "FTP data", [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS", [80] = "HTTP", [88] = "Kerberos",
        [123] = "NTP", [135] = "RPC", [139] = "NetBIOS", [389] = "LDAP", [443] = "HTTPS", [445] = "SMB", [636] = "LDAPS",
        [1433] = "SQL Server", [1521] = "Oracle", [2049] = "NFS", [3268] = "Global catalog", [3306] = "MySQL", [3389] = "RDP",
        [5432] = "PostgreSQL", [5900] = "VNC", [5985] = "WinRM", [5986] = "WinRM HTTPS", [6379] = "Redis", [8080] = "HTTP (alt)",
        [8443] = "HTTPS (alt)", [27017] = "MongoDB",
    };
    private static readonly int[] Risky = { 21, 22, 23, 135, 139, 445, 1433, 1521, 3306, 3389, 5432, 5900, 5985, 5986, 6379, 27017 };

    public bool AllTraffic => Protocol == "-1";

    public string Ports
    {
        get
        {
            if (AllTraffic) return "All traffic";
            string proto = Protocol switch { "tcp" or "6" => "TCP", "udp" or "17" => "UDP", "icmp" or "1" => "ICMP", "icmpv6" or "58" => "ICMPv6", _ => "Protocol " + Protocol };
            if (proto.StartsWith("ICMP", StringComparison.Ordinal)) return From is null or -1 ? proto + " (all)" : $"{proto} type {From}";
            if (From is null or -1 || (From == 0 && To == 65535)) return proto + " (all ports)";
            if (From == To) return Known.TryGetValue(From.Value, out var n) ? $"{proto} {From} ({n})" : $"{proto} {From}";
            return $"{proto} {From}-{To}";
        }
    }

    /// <summary>Opens a risky port (or everything) to the whole internet.</summary>
    public bool Dangerous => Inbound && World && (AllTraffic || Risky.Any(p => Covers(Protocol is "udp" or "17" ? "udp" : "tcp", p)));

    public bool Covers(string protocol, int port)
    {
        if (!AllTraffic)
        {
            string p = Protocol switch { "6" => "tcp", "17" => "udp", _ => Protocol };
            if (!string.Equals(p, protocol, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return From is null or -1 || (port >= From && port <= (To ?? From));
    }
}

internal static class SecurityRules
{
    /// <summary>Every inbound and outbound rule of the server's security groups (all its network interfaces).</summary>
    public static async Task<List<SgRule>> LoadAsync(string profile, string region, string instanceId, CancellationToken ct)
    {
        using var ec2 = new AmazonEC2Client(Aws.Credentials(profile), Aws.Region(region));
        var described = await ec2.DescribeInstancesAsync(new DescribeInstancesRequest { InstanceIds = new List<string> { instanceId } }, ct);
        var inst = (described.Reservations ?? new()).SelectMany(r => r.Instances ?? new()).FirstOrDefault()
                   ?? throw new InvalidOperationException($"{instanceId} wasn't found in {region}.");
        var groupIds = (inst.NetworkInterfaces ?? new()).SelectMany(n => n.Groups ?? new()).Select(g => g.GroupId)
            .Concat((inst.SecurityGroups ?? new()).Select(g => g.GroupId)).Where(g => !string.IsNullOrEmpty(g)).Distinct().ToList();
        if (groupIds.Count == 0) return new List<SgRule>();
        var groups = (await ec2.DescribeSecurityGroupsAsync(new DescribeSecurityGroupsRequest { GroupIds = groupIds }, ct)).SecurityGroups ?? new();

        // names for groups and prefix lists the rules point at (best effort: another account's can't be read)
        var names = groups.ToDictionary(g => g.GroupId, g => g.GroupName);
        var perms = groups.SelectMany(g => (g.IpPermissions ?? new()).Concat(g.IpPermissionsEgress ?? new())).ToList();
        var otherGroups = perms.SelectMany(p => p.UserIdGroupPairs ?? new()).Select(p => p.GroupId)
            .Where(id => !string.IsNullOrEmpty(id) && !names.ContainsKey(id)).Distinct().ToList();
        if (otherGroups.Count > 0)
        {
            try
            {
                foreach (var g in (await ec2.DescribeSecurityGroupsAsync(new DescribeSecurityGroupsRequest { GroupIds = otherGroups }, ct)).SecurityGroups ?? new())
                    names[g.GroupId] = g.GroupName;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("Security rules: other groups' names: " + ex.Message); }
        }
        var prefixNames = new Dictionary<string, string>();
        var prefixIds = perms.SelectMany(p => p.PrefixListIds ?? new()).Select(p => p.Id).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (prefixIds.Count > 0)
        {
            try
            {
                foreach (var pl in (await ec2.DescribeManagedPrefixListsAsync(new DescribeManagedPrefixListsRequest { PrefixListIds = prefixIds }, ct)).PrefixLists ?? new())
                    prefixNames[pl.PrefixListId] = pl.PrefixListName;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("Security rules: prefix list names: " + ex.Message); }
        }

        var rules = new List<SgRule>();
        foreach (var g in groups.OrderBy(g => g.GroupName))
        {
            foreach (var (list, inbound) in new[] { (g.IpPermissions, true), (g.IpPermissionsEgress, false) })
            {
                foreach (var p in list ?? new())
                {
                    SgRule Rule(string who, bool world, string description) => new()
                    {
                        Inbound = inbound, Protocol = p.IpProtocol ?? "-1", From = p.FromPort, To = p.ToPort, Who = who, World = world,
                        Group = g.GroupName ?? g.GroupId, Description = description ?? "",
                    };
                    foreach (var r in p.Ipv4Ranges ?? new())
                        rules.Add(Rule(r.CidrIp == "0.0.0.0/0" ? "Anyone (IPv4)" : r.CidrIp, r.CidrIp == "0.0.0.0/0", r.Description));
                    foreach (var r in p.Ipv6Ranges ?? new())
                        rules.Add(Rule(r.CidrIpv6 == "::/0" ? "Anyone (IPv6)" : r.CidrIpv6, r.CidrIpv6 == "::/0", r.Description));
                    foreach (var r in p.UserIdGroupPairs ?? new())
                    {
                        string name = names.TryGetValue(r.GroupId ?? "", out var n) && !string.IsNullOrEmpty(n) ? n : r.GroupName ?? r.GroupId;
                        string who = r.GroupId == g.GroupId ? $"servers in {name} (this group)" : $"servers in {name}";
                        rules.Add(Rule(who, false, r.Description));
                    }
                    foreach (var r in p.PrefixListIds ?? new())
                        rules.Add(Rule("prefix list " + (prefixNames.TryGetValue(r.Id, out var pn) ? $"{pn} ({r.Id})" : r.Id), false, r.Description));
                }
            }
        }
        return rules;
    }
}
