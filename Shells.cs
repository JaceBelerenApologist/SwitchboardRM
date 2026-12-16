using System.Diagnostics;
using System.Text;

namespace SwitchboardRM;

/// <summary>A local shell that can be opened in a tab.</summary>
internal sealed record ShellInfo(string Id, string Name, string CommandLine, bool ViaCmd = false)
{
    /// <summary>
    /// The command line with more arguments. One run through "cmd /c" is wrapped in an outer pair of quotes, which cmd
    /// strips (so a path with &amp; or ^ in it stays one quoted path), and the arguments must go inside that pair.
    /// </summary>
    public string With(string args) => ViaCmd ? CommandLine[..^1] + args + "\"" : CommandLine + args;
}

/// <summary>
/// The local shells on this PC: Command Prompt and Windows PowerShell always, plus PowerShell 7, Git Bash and WSL
/// distributions when installed. WSL is looked up in the background (it can be slow), so it appears a moment later.
/// </summary>
internal static class Shells
{
    private static List<ShellInfo> _wsl = new();
    private static Task<bool> _wslLookup;
    private static DateTime _wslListedAt = DateTime.MinValue;
    private static readonly object _gate = new();

    public static List<ShellInfo> Available()
    {
        var list = new List<ShellInfo>();
        string sys = Environment.SystemDirectory;

        string cmd = Environment.GetEnvironmentVariable("ComSpec");
        if (string.IsNullOrWhiteSpace(cmd) || !File.Exists(cmd)) cmd = Path.Combine(sys, "cmd.exe");
        list.Add(new ShellInfo("cmd", "Command Prompt", Quote(cmd)));

        string winPs = Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(winPs)) list.Add(new ShellInfo("powershell", "Windows PowerShell", Quote(winPs) + " -NoLogo"));

        string pwsh = FindPwsh();
        if (pwsh != null) list.Add(new ShellInfo("pwsh", "PowerShell 7", Quote(pwsh) + " -NoLogo"));

        string gitBash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe");
        if (File.Exists(gitBash)) list.Add(new ShellInfo("git-bash", "Git Bash", Quote(gitBash) + " --login -i"));

        StartWslLookup();
        lock (_gate) list.AddRange(_wsl);
        return list;
    }

    /// <summary>The shell to open by default: the one chosen in Settings, else PowerShell 7, else Windows PowerShell.</summary>
    public static ShellInfo Default(string chosenId)
    {
        var all = Available();
        return all.FirstOrDefault(s => s.Id == chosenId)
               ?? all.FirstOrDefault(s => s.Id == "pwsh")
               ?? all.FirstOrDefault(s => s.Id == "powershell")
               ?? all[0];
    }

    public static ShellInfo Find(string id) => Available().FirstOrDefault(s => s.Id == id);

    private static string FindPwsh()
    {
        string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
        return FindOnPath("pwsh.exe") ?? (File.Exists(pf) ? pf : null);
    }

    /// <summary>A program on PATH (the app's own PATH, as it was when Switchboard started), or null.</summary>
    private static string FindOnPath(string file)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string f = Path.Combine(dir.Trim('"'), file);
                if (File.Exists(f)) return f;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Claude Code (Anthropic's command-line agent), if it's installed: the native installer's claude.exe (on PATH, or
    /// in %USERPROFILE%\.local\bin, where it installs, in case PATH hasn't caught up since), or an npm install's
    /// claude.cmd. Null if it isn't installed. Not one of Available()'s shells: menus list it in its own group.
    /// </summary>
    public static ShellInfo ClaudeCode()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string native = Path.Combine(home, ".local", "bin", "claude.exe");
        string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd");
        string path = FindOnPath("claude.exe") ?? (File.Exists(native) ? native : null)
                      ?? FindOnPath("claude.cmd") ?? (File.Exists(npm) ? npm : null);
        if (path == null) return null;

        // a .cmd needs cmd.exe to run it; an .exe runs directly. cmd /c "<"path" args>": cmd removes the outer quotes
        // and runs the rest as typed, so a folder name with & ( ) ^ in it can't break the line (see ShellInfo.With)
        bool viaCmd = path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        string command = viaCmd
            ? Quote(Environment.GetEnvironmentVariable("ComSpec") is { Length: > 0 } c ? c : Path.Combine(Environment.SystemDirectory, "cmd.exe")) +
              " /c \"" + Quote(path) + "\""
            : Quote(path);
        return new ShellInfo("claude-code", "Claude Code", command, viaCmd);
    }

    /// <summary>Where Claude Code keeps its conversations: one folder per working folder, one .jsonl per conversation.</summary>
    private static string ClaudeProjects =>
        Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
            ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "projects");

    /// <summary>
    /// Arguments that tie a Claude Code tab to its own conversation: resume it if Claude Code has saved it, otherwise
    /// start a new one under that ID. Claude Code only writes a conversation once the first message is sent, so a tab
    /// that was never used has nothing to resume (and --resume / --continue would fail with "No conversation found").
    /// </summary>
    public static string ClaudeSessionArgs(string id)
    {
        // the ID comes from tabs.json (which an imported backup can supply): only ever a real GUID on the command line
        if (!Guid.TryParse(id, out var guid))
        {
            Log.Write("Claude Code: ignored a saved conversation ID that isn't a GUID");
            return "";
        }
        id = guid.ToString();
        bool saved = false;
        try { saved = Directory.Exists(ClaudeProjects) && Directory.EnumerateFiles(ClaudeProjects, id + ".jsonl", SearchOption.AllDirectories).Any(); }
        catch (Exception ex) { Log.Write("Couldn't look for the Claude Code conversation: " + ex.Message); }
        return saved ? " --resume " + id : " --session-id " + id;
    }

    /// <summary>
    /// The newest Claude Code conversation in a folder (its ID), or null. For Claude Code tabs saved by 3.25.0, which
    /// didn't record their conversation. Claude Code names a folder's store after its path with every character
    /// other than a letter or digit replaced by '-' (C:\Apps\Proj = C--Apps-Proj).
    /// </summary>
    public static string LatestClaudeConversation(string folder)
    {
        try
        {
            string store = Path.Combine(ClaudeProjects, System.Text.RegularExpressions.Regex.Replace(folder.TrimEnd('\\', '/'), "[^A-Za-z0-9]", "-"));
            if (!Directory.Exists(store)) return null;
            return new DirectoryInfo(store).EnumerateFiles("*.jsonl")
                .Where(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f.Name), out _))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => Path.GetFileNameWithoutExtension(f.Name))
                .FirstOrDefault();
        }
        catch (Exception ex) { Log.Write("Couldn't list Claude Code conversations: " + ex.Message); return null; }
    }

    /// <summary>Anthropic's Claude Code installer, run in PowerShell (shown in a tab so it can be watched).</summary>
    public static ShellInfo ClaudeCodeInstaller()
    {
        var ps = Find("pwsh") ?? Find("powershell");
        string exe = ps?.CommandLine.Split(" -NoLogo")[0] ?? Quote(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
        return new ShellInfo("claude-code-install", "Installing Claude Code",
            exe + " -NoLogo -NoProfile -ExecutionPolicy Bypass -Command \"irm https://claude.ai/install.ps1 | iex\"");
    }

    /// <summary>List WSL distributions once, in the background ("wsl --list --quiet" prints UTF-16).</summary>
    /// <summary>Start listing WSL distributions in the background (see RefreshWslAsync).</summary>
    public static void StartWslLookup() => _ = RefreshWslAsync();

    /// <summary>
    /// List the WSL distributions again ("wsl --list --quiet", which doesn't start WSL), so ones installed or removed
    /// while Switchboard runs show up. Runs at most every few seconds, and only one at a time. True if the list changed.
    /// </summary>
    public static Task<bool> RefreshWslAsync()
    {
        lock (_gate)
        {
            if (_wslLookup != null && !_wslLookup.IsCompleted) return _wslLookup;
            if ((DateTime.UtcNow - _wslListedAt).TotalSeconds < 3) return Task.FromResult(false);
            _wslListedAt = DateTime.UtcNow;
            return _wslLookup = Task.Run(ListWslAsync);
        }
    }

    private static async Task<bool> ListWslAsync()
    {
        string wsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
        if (!File.Exists(wsl)) return false;
        try
        {
            var psi = new ProcessStartInfo(wsl, "--list --quiet")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Unicode,
            };
            using var p = Process.Start(psi);
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return false; }
            // a failed listing (WSL not set up, or none installed) means no distributions
            var distros = p.ExitCode != 0 ? new List<ShellInfo>() : (await read).Split('\n')
                .Select(l => l.Replace("\0", "").Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                .Distinct()
                .Select(d => new ShellInfo("wsl:" + d, "WSL: " + d, Quote(wsl) + " -d " + Quote(d) + " --cd ~"))
                .ToList();
            lock (_gate)
            {
                bool changed = !_wsl.Select(x => x.Id).SequenceEqual(distros.Select(x => x.Id));
                _wsl = distros;
                if (changed) Log.Write("WSL distributions: " + (distros.Count == 0 ? "none" : string.Join(", ", distros.Select(x => x.Name[5..]))));
                return changed;
            }
        }
        catch (Exception ex)
        {
            Log.Write("WSL lookup failed: " + ex.Message);
            return false;
        }
    }

    // always quoted: a path without spaces can still hold characters that mean something on a command line (&, ^ ...)
    private static string Quote(string s) => "\"" + s + "\"";
}
