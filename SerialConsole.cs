using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Amazon.EC2;
using Amazon.EC2InstanceConnect;
using Amazon.EC2InstanceConnect.Model;
using Amazon.Runtime;

namespace SwitchboardRM;

/// <summary>
/// EC2 Serial Console: the server's serial port, as if a keyboard and screen were plugged in. It's plain SSH to AWS's
/// serial console endpoint, not through Session Manager, so it works when the server's network, SSM agent, RDP or SSH
/// don't (a failed boot, a bad firewall rule). Windows servers answer with SAC (the SAC&gt; prompt).
/// Each connection: a new RSA key, its public half sent to AWS (valid 60 seconds, SendSerialConsoleSSHPublicKey), the
/// private half written to a file only this Windows user can read, for ssh.exe, and deleted shortly afterwards.
/// </summary>
internal static class SerialConsole
{
    /// <summary>Why a serial console couldn't be opened, so the caller can offer the right next step.</summary>
    public enum Problem { AccessDisabled, Other }

    /// <summary>AWS's serial console endpoint for a region.</summary>
    public static string Host(string region) => $"serial-console.ec2-instance-connect.{region}.aws";

    /// <summary>The SSH user: the instance and the serial port (EC2 has one, port 0).</summary>
    public static string User(string instanceId) => instanceId + ".port0";

    /// <summary>A new key pair: the private key as PEM (OpenSSH reads PKCS#1), the public key in OpenSSH's one-line form.</summary>
    public static (string PrivatePem, string PublicKey) NewKey()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportRSAPrivateKeyPem(), OpenSshPublicKey(rsa.ExportParameters(false)));
    }

    /// <summary>"ssh-rsa AAAA...": the key type, exponent and modulus as SSH wire-format strings, base64.</summary>
    public static string OpenSshPublicKey(RSAParameters p)
    {
        using var ms = new MemoryStream();
        void Write(byte[] data)
        {
            var len = BitConverter.GetBytes(data.Length);
            if (BitConverter.IsLittleEndian) Array.Reverse(len);
            ms.Write(len, 0, 4);
            ms.Write(data, 0, data.Length);
        }
        // an SSH "mpint" is big-endian two's complement: a leading 0 byte when the top bit is set (else it'd be negative)
        byte[] Mpint(byte[] v)
        {
            int skip = 0;
            while (skip < v.Length - 1 && v[skip] == 0) skip++;
            v = v[skip..];
            return (v[0] & 0x80) != 0 ? new byte[] { 0 }.Concat(v).ToArray() : v;
        }
        Write(Encoding.ASCII.GetBytes("ssh-rsa"));
        Write(Mpint(p.Exponent));
        Write(Mpint(p.Modulus));
        return "ssh-rsa " + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Folder for the short-lived key files (%LOCALAPPDATA%\SwitchboardRM\serial-keys).</summary>
    public static string KeyFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwitchboardRM", "serial-keys");

    /// <summary>
    /// Write the private key to a new file that only the current Windows user can open (inheritance off, no other
    /// entries): OpenSSH refuses a key file others can read, and nobody else should see it anyway.
    /// </summary>
    public static string WriteKeyFile(string pem)
    {
        Directory.CreateDirectory(KeyFolder);
        string path = Path.Combine(KeyFolder, "serial-" + Guid.NewGuid().ToString("N") + ".pem");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        var me = WindowsIdentity.GetCurrent().User;
        security.SetOwner(me);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
        using (var fs = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096,
                   FileOptions.None, security))
        {
            var bytes = Encoding.ASCII.GetBytes(pem.Replace("\r\n", "\n"));
            fs.Write(bytes, 0, bytes.Length);
        }
        return path;
    }

    /// <summary>Delete a key file now (ssh has read it), quietly.</summary>
    public static void DeleteKeyFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.Delete(path); } catch (Exception ex) { Log.Write($"Serial console: couldn't delete {path}: {ex.Message}"); }
    }

    /// <summary>Start-up: remove key files left behind (Switchboard ended before deleting them). The keys expired long ago.</summary>
    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(KeyFolder)) return;
            foreach (var f in Directory.GetFiles(KeyFolder, "serial-*.pem")) DeleteKeyFile(f);
        }
        catch { }
    }

    /// <summary>
    /// The ssh.exe command line. -e none: ~ is typed as ~ (no ssh escapes; SAC and shells get every key). Only this
    /// key is offered (IdentitiesOnly, no agent: other keys would use up the server's allowed attempts). A new endpoint
    /// host key is accepted the first time and checked after that (~/.ssh/known_hosts), like any SSH server.
    /// </summary>
    public static string Command(string ssh, string keyFile, string instanceId, string region)
    {
        var args = new[]
        {
            "-i", keyFile,
            "-o", "IdentitiesOnly=yes",
            "-o", "IdentityAgent=none",
            "-o", "StrictHostKeyChecking=accept-new",
            "-o", "ServerAliveInterval=30",
            "-e", "none",
            $"{User(instanceId)}@{Host(region)}",
        };
        return Quote(ssh) + " " + string.Join(" ", args.Select(Quote));
    }

    private static string Quote(string a) =>
        a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

    /// <summary>Send the public key to AWS for this server's serial port. AWS accepts it for 60 seconds.</summary>
    public static async Task SendKeyAsync(string profile, Instance inst, string publicKey, CancellationToken ct = default)
    {
        using var client = new AmazonEC2InstanceConnectClient(Aws.Credentials(profile), Aws.Region(inst.Region));
        var response = await client.SendSerialConsoleSSHPublicKeyAsync(new SendSerialConsoleSSHPublicKeyRequest
        {
            InstanceId = inst.Id,
            SerialPort = 0,
            SSHPublicKey = publicKey,
        }, ct);
        if (response.Success == false) throw new InvalidOperationException("AWS didn't accept the key for the serial console.");
    }

    /// <summary>Turn on serial console access for the account in this region (an account-wide setting).</summary>
    public static async Task EnableAccessAsync(string profile, string region)
    {
        using var ec2 = new AmazonEC2Client(Aws.Credentials(profile), Aws.Region(region));
        await ec2.EnableSerialConsoleAccessAsync(new Amazon.EC2.Model.EnableSerialConsoleAccessRequest());
    }

    /// <summary>What went wrong, in plain words, and what kind of problem it is.</summary>
    public static (Problem Kind, string Message) Explain(Exception ex, Instance inst)
    {
        if (ex is AggregateException { InnerException: not null } ag) ex = ag.InnerException;
        string region = inst.Region;
        return ex switch
        {
            SerialConsoleAccessDisabledException => (Problem.AccessDisabled,
                $"Serial console access is turned off for this AWS account in {region}. It's off by default, and it's " +
                "an account-wide setting (EC2 > Settings > EC2 Serial Console)."),
            EC2InstanceTypeInvalidException or SerialConsoleSessionUnsupportedException => (Problem.Other,
                $"{inst.Name} ({inst.Type}) can't use the serial console: it needs a Nitro-based instance type " +
                "(nearly all current types; older ones such as t2 or m4 don't have it)."),
            SerialConsoleSessionLimitExceededException => (Problem.Other,
                $"Someone is already connected to {inst.Name}'s serial console (perhaps another tab, or the AWS web " +
                "console). AWS allows one session at a time: close the other one, or wait a minute, and try again."),
            SerialConsoleSessionUnavailableException or EC2InstanceUnavailableException => (Problem.Other,
                "AWS couldn't open a serial console session just now. Wait a moment and try again."),
            EC2InstanceStateInvalidException => (Problem.Other,
                $"{inst.Name} isn't running, so its serial console isn't available. Start it first."),
            EC2InstanceNotFoundException => (Problem.Other, $"AWS can't find {inst.Name} ({inst.Id}) in {region}."),
            AuthException => (Problem.Other,
                "Your AWS role isn't allowed to use the serial console. It needs " +
                "ec2-instance-connect:SendSerialConsoleSSHPublicKey for this server."),
            AmazonServiceException s when s.ErrorCode is "AccessDeniedException" or "AccessDenied" or "UnauthorizedOperation" =>
                (Problem.Other, "Your AWS role isn't allowed to do this: " + s.Message),
            _ => (Problem.Other, Aws.Friendly(ex)),
        };
    }
}
