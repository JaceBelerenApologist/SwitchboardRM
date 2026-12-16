using System.Text;

namespace SwitchboardRM;

/// <summary>
/// The scripts behind the Inside the server page (3.30.0): Windows PowerShell 5.1 and POSIX sh (AWS-RunShellScript
/// runs sh, which is dash on Ubuntu). InsideRunner wraps them: on Windows they run inside a script block with helpers
/// F (tab-joined row), Native (a program with stderr as text, safe under ErrorActionPreference Stop), D (date) and Arg
/// (decode a base64 value); on Linux inside a function (so "return 1" fails it) with sb_arg. Values from the page are
/// always passed base64-encoded through A(), never pasted into the script as text.
/// Output: one row per line, fields tab-separated; "!" = error, "#" = summary line; char 31 = a newline in a field.
/// </summary>
internal static class InsideScripts
{
    /// <summary>A value for a script: decoded on the server, so quotes or $ in it can't change the script.</summary>
    public static string A(bool windows, string value)
    {
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? ""));
        return windows ? $"(Arg '{b64}')" : $"\"$(sb_arg '{b64}')\"";
    }

    /// <summary>Several values: a PowerShell array, or words for a sh "for" loop.</summary>
    public static string AList(bool windows, IEnumerable<string> values) => windows
        ? "@(" + string.Join(", ", values.Select(v => A(true, v))) + ")"
        : string.Join(" ", values.Select(v => A(false, v)));

    /// <summary>Fills {{name}} placeholders (values are already script expressions or checked numbers).</summary>
    public static string Fill(string template, params (string Key, string Value)[] values)
    {
        foreach (var (k, v) in values) template = template.Replace("{{" + k + "}}", v);
        return template;
    }

    // ================================================================== at a glance

    public const string GlanceWindows = """
        $os = Get-CimInstance Win32_OperatingSystem
        $cs = Get-CimInstance Win32_ComputerSystem
        F 'Computer name' $env:COMPUTERNAME
        F 'Windows' "$($os.Caption) (build $($os.BuildNumber))"
        if ($cs.PartOfDomain) { F 'Domain' $cs.Domain } else { F 'Workgroup' $cs.Workgroup }
        F 'Time zone' ([TimeZoneInfo]::Local.DisplayName)
        F 'CLOCK' ([datetime]::UtcNow.ToString('o'))
        $up = (Get-Date) - $os.LastBootUpTime
        F 'Running for' ('{0} days {1} h {2} min' -f $up.Days, $up.Hours, $up.Minutes)
        F 'Last started' (D $os.LastBootUpTime)
        $ev = Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1074, 6008 } -MaxEvents 1 -ErrorAction SilentlyContinue
        if ($ev) {
          if ($ev.Id -eq 6008) { F 'Last shutdown' ('Unexpected (crash or power loss), noticed at ' + (D $ev.TimeCreated)) 'warn' }
          else { $p = $ev.Properties; F 'Last shutdown' ("$($p[4].Value) at $(D $ev.TimeCreated) by $($p[6].Value): $($p[2].Value)") }
        }
        $why = @()
        if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') { $why += 'Windows component changes' }
        if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') { $why += 'Windows Update' }
        $pfr = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue).PendingFileRenameOperations
        if ($pfr) { $why += 'files to replace at restart' }
        $active = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName' -ErrorAction SilentlyContinue).ComputerName
        $pending = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' -ErrorAction SilentlyContinue).ComputerName
        if ($active -and $pending -and $active -ne $pending) { $why += "rename to $pending" }
        if ($why) { F 'Restart needed' ('Yes: ' + ($why -join ', ')) 'warn' } else { F 'Restart needed' 'No' }
        $cpu = [math]::Round([double](Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average)
        F 'CPU' ('{0}% busy, {1} logical processors' -f $cpu, $cs.NumberOfLogicalProcessors) $(if ($cpu -ge 90) { 'warn' })
        $used = 100 * (1 - $os.FreePhysicalMemory / $os.TotalVisibleMemorySize)
        F 'Memory' ('{0:N1} GB of {1:N1} GB in use ({2:N0}%)' -f (($os.TotalVisibleMemorySize - $os.FreePhysicalMemory) / 1MB), ($os.TotalVisibleMemorySize / 1MB), $used) $(if ($used -ge 90) { 'warn' })
        Get-CimInstance Win32_PageFileUsage -ErrorAction SilentlyContinue | ForEach-Object {
          F 'Page file' ('{0}: {1} MB of {2} MB in use (peak {3} MB)' -f $_.Name, $_.CurrentUsage, $_.AllocatedBaseSize, $_.PeakUsage)
        }
        Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Where-Object { $_.Size } | ForEach-Object {
          $free = 100 * $_.FreeSpace / $_.Size
          $label = ''; if ($_.VolumeName) { $label = ', ' + $_.VolumeName }
          F ('Drive ' + $_.DeviceID) ('{0:N1} GB free of {1:N1} GB ({2:N0}% free){3}' -f ($_.FreeSpace / 1GB), ($_.Size / 1GB), $free, $label) $(if ($free -lt 10) { 'warn' })
        }
        $agent = Get-Item "$env:ProgramFiles\Amazon\SSM\amazon-ssm-agent.exe" -ErrorAction SilentlyContinue
        if ($agent) { F 'SSM agent' ('version ' + $agent.VersionInfo.ProductVersion) } else { F 'SSM agent' 'version unknown' }
        $cw = Get-Service AmazonCloudWatchAgent -ErrorAction SilentlyContinue
        if ($cw) { F 'CloudWatch agent' ([string]$cw.Status) } else { F 'CloudWatch agent' 'Not installed (memory and disk space are not sent to CloudWatch)' }
        """;

    public const string GlanceLinux = """
        . /etc/os-release 2>/dev/null
        printf 'Computer name\t%s\n' "$(hostname)"
        printf 'Linux\t%s (kernel %s)\n' "${PRETTY_NAME:-$(uname -s)}" "$(uname -r)"
        dom=$(realm list --name-only 2>/dev/null | head -n 1)
        [ -n "$dom" ] && printf 'Domain\t%s\n' "$dom"
        tz=$(timedatectl 2>/dev/null | awk -F': ' '/Time zone/ {print $2}')
        [ -z "$tz" ] && tz=$(cat /etc/timezone 2>/dev/null)
        printf 'Time zone\t%s\n' "${tz:-unknown}"
        printf 'CLOCK\t%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
        up=$(cut -d. -f1 /proc/uptime)
        printf 'Running for\t%s days %s h %s min\n' $((up / 86400)) $((up % 86400 / 3600)) $((up % 3600 / 60))
        printf 'Last started\t%s\n' "$(uptime -s 2>/dev/null)"
        if [ -f /var/run/reboot-required ]; then
          pk=$(tr '\n' ' ' < /var/run/reboot-required.pkgs 2>/dev/null)
          printf 'Restart needed\tYes%s\twarn\n' "${pk:+ (updated: $pk)}"
        elif command -v needs-restarting >/dev/null 2>&1; then
          needs-restarting -r >/dev/null 2>&1; rc=$?
          if [ "$rc" -eq 1 ]; then printf 'Restart needed\tYes (core packages were updated)\twarn\n'; else printf 'Restart needed\tNo\n'; fi
        else printf 'Restart needed\tNo\n'; fi
        n=$(nproc 2>/dev/null || echo 1)
        awk -v n="$n" '{ printf "CPU load\t%s %s %s (1, 5, 15 min) on %s processors\t%s\n", $1, $2, $3, n, ($1 > n ? "warn" : "") }' /proc/loadavg
        awk '/^MemTotal:/ {t = $2} /^MemAvailable:/ {a = $2} /^SwapTotal:/ {st = $2} /^SwapFree:/ {sf = $2} END { u = 100 * (t - a) / t; printf "Memory\t%.1f GB of %.1f GB in use (%d%%)\t%s\n", (t - a) / 1048576, t / 1048576, u, (u >= 90 ? "warn" : ""); if (st > 0) printf "Swap\t%.1f GB of %.1f GB in use\n", (st - sf) / 1048576, st / 1048576; else printf "Swap\tNone\n" }' /proc/meminfo
        df -P -k -x tmpfs -x devtmpfs -x squashfs -x overlay 2>/dev/null | awk 'NR > 1 && $2 > 0 { f = 100 * $4 / $2; printf "Disk %s\t%.1f GB free of %.1f GB (%d%% free)\t%s\n", $6, $4 / 1048576, $2 / 1048576, f, (f < 10 ? "warn" : "") }'
        v=$(amazon-ssm-agent --version 2>/dev/null | awk '{print $NF}')
        [ -z "$v" ] && v=$(snap list amazon-ssm-agent 2>/dev/null | awk 'NR == 2 {print $2}')
        printf 'SSM agent\t%s\n' "${v:+version $v}"
        if [ -x /opt/aws/amazon-cloudwatch-agent/bin/amazon-cloudwatch-agent ]; then printf 'CloudWatch agent\t%s\n' "$(systemctl is-active amazon-cloudwatch-agent 2>/dev/null)"
        else printf 'CloudWatch agent\tNot installed (memory and disk space are not sent to CloudWatch)\n'; fi
        true
        """;

    public static string Restart(bool w, int minutes, string message)
    {
        if (w)
            return Fill("""
                $m = {{msg}}
                if ($m) { $o = Native { shutdown.exe /r /t {{secs}} /c $m /d p:0:0 } } else { $o = Native { shutdown.exe /r /t {{secs}} /d p:0:0 } }
                if ($LASTEXITCODE) { '!' + ($o -join ' ') } else { 'Windows restarts in {{min}} minute(s). Cancel a pending restart stops it.' }
                """, ("msg", A(true, message)), ("secs", (minutes * 60).ToString()), ("min", minutes.ToString()));
        return Fill("""
            m={{msg}}
            if [ -n "$m" ]; then shutdown -r +{{min}} "$m" || return 1; else shutdown -r +{{min}} || return 1; fi
            echo "The server restarts in {{min}} minute(s). Cancel a pending restart stops it."
            """, ("msg", A(false, message)), ("min", minutes.ToString()));
    }

    public static string CancelRestart(bool w) => w
        ? """
          $o = Native { shutdown.exe /a }
          if ($LASTEXITCODE -eq 1116) { 'No restart was pending.' } elseif ($LASTEXITCODE) { '!' + ($o -join ' ') } else { 'The pending restart was cancelled.' }
          """
        : """
          shutdown -c || return 1
          echo "The pending restart was cancelled."
          """;

    // ================================================================== sessions

    public const string SessionsWindows = """
        $names = @{ 'Active' = 'Active'; 'Disc' = 'Disconnected'; 'Listen' = 'Listening' }
        foreach ($l in (Native { quser.exe })) {
          if ($l -match '^[ >](\S+)\s+(?:(\S+)\s+)?(\d+)\s+(\S+)\s+(\S+)\s+(.+)$') {
            $state = $names[$matches[4]]; if (-not $state) { $state = $matches[4] }
            $idle = $matches[5]; if ($idle -eq '.' -or $idle -eq 'none') { $idle = '' }
            F $matches[1] $matches[2] $matches[3] $state $idle $matches[6].Trim() ''
          }
        }
        """;

    public const string SessionsLinux = """
        who -u 2>/dev/null | awk '{ from = ""; if ($NF ~ /^\(.*\)$/) from = $NF; gsub(/[()]/, "", from); idle = ($5 == ".") ? "" : $5; printf "%s\t%s\t%s\tActive\t%s\t%s %s\t%s\n", $1, $2, $6, idle, $3, $4, from }'
        true
        """;

    public static string LogOff(bool w, List<string[]> rows) => w
        ? string.Concat(rows.Select(r => $"$o = Native {{ logoff.exe {Num(r[2])} }}; if ($LASTEXITCODE) {{ '!' + ($o -join ' ') }}\n")) + "'Signed out.'"
        : string.Concat(rows.Select(r => $"pkill -KILL -t {A(false, r[1])} || return 1\n")) + "echo 'Signed out.'";

    public static string Disconnect(List<string[]> rows) =>
        string.Concat(rows.Select(r => $"$o = Native {{ tsdiscon.exe {Num(r[2])} }}; if ($LASTEXITCODE) {{ '!' + ($o -join ' ') }}\n")) + "'Disconnected. The users can reconnect to their sessions.'";

    public static string Message(bool w, List<string[]> rows, string text)
    {
        if (w)
        {
            string targets = rows.Count == 0 ? "'*'" : "@(" + string.Join(", ", rows.Select(r => "'" + Num(r[2]) + "'")) + ")";
            return Fill("""
                $m = {{msg}}
                foreach ($t in {{targets}}) { $o = Native { msg.exe $t /TIME:600 $m }; if ($LASTEXITCODE) { '!' + ($o -join ' ') } }
                'Sent.'
                """, ("msg", A(true, text)), ("targets", targets));
        }
        if (rows.Count == 0) return $"printf '%s\\n' {A(false, text)} | wall || return 1\necho Sent.";
        return string.Concat(rows.Select(r => $"printf '%s\\n' {A(false, text)} | write {A(false, r[0])} {A(false, r[1])}\n")) + "echo Sent.";
    }

    // ================================================================== services

    public const string ServicesWindows = """
        $deps = @{}
        Get-Service -ErrorAction SilentlyContinue | ForEach-Object { $deps[$_.Name] = ($_.ServicesDependedOn | ForEach-Object { $_.Name }) -join ', ' }
        Get-CimInstance Win32_Service | Sort-Object DisplayName | ForEach-Object {
          $s = $_
          $start = [string]$s.StartMode
          if ($start -eq 'Auto') { if ($s.DelayedAutoStart) { $start = 'Automatic (delayed)' } else { $start = 'Automatic' } }
          F $s.DisplayName ([string]$s.State) $start $s.StartName $s.Name $s.PathName $deps[$s.Name] $s.Description
        }
        """;

    public const string ServicesLinux = """
        { systemctl list-unit-files --type=service --no-legend --no-pager 2>/dev/null | awk '{print "F\t" $1 "\t" $2}'
          systemctl list-units --type=service --all --no-legend --no-pager 2>/dev/null | sed 's/^[^a-zA-Z0-9@_.-]* *//' | awk '{d = ""; for (i = 5; i <= NF; i++) d = d (i > 5 ? " " : "") $i; print "U\t" $1 "\t" $3 "\t" $4 "\t" d}'
        } | awk -F'\t' '$1 == "F" {en[$2] = $3; next} $1 == "U" {print $2 "\t" $3 " (" $4 ")\t" (($2 in en) ? en[$2] : "") "\t" $5; seen[$2] = 1} END {for (u in en) if (!(u in seen) && u !~ /@\.service$/) print u "\tinactive (dead)\t" en[u] "\t"}' | sort -f
        true
        """;

    /// <param name="verb">Windows: Start, Stop, Restart; Linux: start, stop, restart, enable, disable.</param>
    public static string ServiceAction(bool w, List<string[]> rows, string verb, string done)
    {
        if (w)
        {
            string names = AList(true, rows.Select(r => r[4]));
            string cmd = verb switch { "Start" => "Start-Service -Name $n", "Stop" => "Stop-Service -Name $n -Force", _ => "Restart-Service -Name $n -Force" };
            return $"foreach ($n in {names}) {{ {cmd} -ErrorAction Stop }}\n'{done}'";
        }
        string units = AList(false, rows.Select(r => r[0]));
        string extra = verb is "enable" or "disable" ? " --now" : "";
        return $"for u in {units}; do systemctl {verb}{extra} \"$u\" || return 1; done\necho '{done}'";
    }

    public static string ServiceStartup(List<string[]> rows, string mode) => Fill("""
        foreach ($n in {{names}}) { $o = Native { sc.exe config $n start= {{mode}} }; if ($LASTEXITCODE) { '!' + ($o -join ' ') } }
        'Startup type changed.'
        """, ("names", AList(true, rows.Select(r => r[4]))), ("mode", mode));

    public static string ServiceStatus(List<string[]> rows) =>
        $"for u in {AList(false, rows.Select(r => r[0]))}; do systemctl status --no-pager -l -n 30 \"$u\"; echo; done\ntrue";

    // ================================================================== processes

    public const string ProcessesWindows = """
        $n = (Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
        $t0 = @{}; foreach ($p in (Get-Process)) { try { $t0[$p.Id] = $p.TotalProcessorTime.TotalMilliseconds } catch {} }
        $clock = [Diagnostics.Stopwatch]::StartNew(); Start-Sleep -Milliseconds 1000; $ms = $clock.Elapsed.TotalMilliseconds
        $cpu = @{}; foreach ($p in (Get-Process)) { try { if ($t0.ContainsKey($p.Id)) { $cpu[$p.Id] = [math]::Round(100 * ($p.TotalProcessorTime.TotalMilliseconds - $t0[$p.Id]) / ($ms * $n), 1) } } catch {} }
        $cmd = @{}; Get-CimInstance Win32_Process | ForEach-Object { $cmd[[int]$_.ProcessId] = $_.CommandLine }
        $svc = @{}; Get-CimInstance Win32_Service -Filter 'ProcessId > 0' | ForEach-Object { $k = [int]$_.ProcessId; if ($svc[$k]) { $svc[$k] += ', ' + $_.Name } else { $svc[$k] = $_.Name } }
        try { $procs = Get-Process -IncludeUserName -ErrorAction Stop } catch { $procs = Get-Process; '#User names need administrator rights.' }
        $procs | ForEach-Object {
          $id = $_.Id; $c = $cpu[$id]; if ($null -eq $c) { $c = 0 }
          F $_.ProcessName $id $c ([math]::Round($_.WorkingSet64 / 1MB)) $_.UserName $_.Path $cmd[$id] (D $_.StartTime) $svc[$id] $_.Threads.Count $_.HandleCount
        }
        """;

    public const string ProcessesLinux = """
        ps -eo pid=,comm=,pcpu=,rss=,user:32=,lstart=,args= 2>/dev/null | awk '{ a = ""; for (i = 11; i <= NF; i++) a = a (i > 11 ? " " : "") $i; split(a, f, " "); printf "%s\t%s\t%s\t%d\t%s\t%s\t%s\t%s %s %s %s %s\n", $2, $1, $3, $4 / 1024, $5, f[1], a, $6, $7, $8, $9, $10 }'
        true
        """;

    /// <summary>
    /// End the selected processes. The list may be minutes old and process IDs get reused, so each one is ended only if
    /// that ID still belongs to the same program, started at the same time (rows: name, ID, ..., start time at [7]).
    /// </summary>
    public static string EndProcesses(bool w, List<string[]> rows)
    {
        if (w)
        {
            var checks = rows.Select(r => $"@({Num(r[1])}, {A(true, r[0])}, {A(true, r.Length > 7 ? r[7] : "")})");
            return $"$skipped = 0\nforeach ($w in @({string.Join(", ", checks)})) {{\n" +
                   "  $p = Get-Process -Id $w[0] -ErrorAction SilentlyContinue; if (-not $p) { continue }\n" +
                   "  if ($p.ProcessName -ne $w[1] -or (D $p.StartTime) -ne $w[2]) { \"!Process $($w[0]) isn't the same process any more (it restarted, or its ID was reused), so it wasn't ended. Refresh the list.\"; $skipped++; continue }\n" +
                   "  Stop-Process -Id $w[0] -Force -ErrorAction Stop\n}\nif ($skipped -eq 0) { 'Ended.' }";
        }
        var lines = rows.Select(r => $"sb_same {Num(r[1])} {A(false, r[0])} {A(false, r.Length > 7 ? r[7] : "")}");
        return "sb_same() {\n" +
               "  kill -0 \"$1\" 2>/dev/null || return 0\n" +
               "  c=$(ps -o comm= -p \"$1\" | sed 's/^ *//;s/ *$//'); s=$(ps -o lstart= -p \"$1\" | tr -s ' ' | sed 's/^ *//;s/ *$//')\n" +
               "  if [ \"$c\" != \"$2\" ] || [ \"$s\" != \"$3\" ]; then echo \"!Process $1 isn't the same process any more (it restarted, or its ID was reused), so it wasn't ended. Refresh the list.\"; sb_skipped=1; return 0; fi\n" +
               "  sb_pids=\"$sb_pids $1\"\n}\n" +
               "sb_pids=''; sb_skipped=0\n" + string.Join("\n", lines) + "\n" +
               "for p in $sb_pids; do kill -TERM \"$p\" 2>/dev/null; done\n" +
               "[ -n \"$sb_pids\" ] && sleep 3\n" +
               "for p in $sb_pids; do if kill -0 \"$p\" 2>/dev/null; then kill -KILL \"$p\" || return 1; fi; done\n" +
               "[ \"$sb_skipped\" = 0 ] && echo Ended.\ntrue";
    }

    // ================================================================== logs

    /// <param name="logs">Log names separated by |.</param>
    /// <param name="levels">"1,2,3" (errors and warnings), "1,2" (errors) or "" (everything).</param>
    public static string EventsWindows(string logs, string levels, int hours, string find) => Fill("""
        $logs = {{logs}} -split '\|'
        $f = @{ LogName = $logs; StartTime = (Get-Date).AddHours(-{{hours}}) }
        $lv = '{{levels}}'
        if ($lv -and -not ($logs -contains 'Security')) { $f.Level = [int[]]($lv -split ',') }
        $find = {{find}}
        $n = 0
        foreach ($e in (Get-WinEvent -FilterHashtable $f -MaxEvents 3000 -ErrorAction SilentlyContinue)) {
          $msg = $e.Message; if (-not $msg) { $msg = '(no message text)' }
          if ($find -and $msg.IndexOf($find, [StringComparison]::OrdinalIgnoreCase) -lt 0 -and ([string]$e.ProviderName).IndexOf($find, [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
          $lvl = 'Information'
          if ($e.Level -eq 1) { $lvl = 'Critical' } elseif ($e.Level -eq 2) { $lvl = 'Error' } elseif ($e.Level -eq 3) { $lvl = 'Warning' } elseif ($e.Level -eq 5) { $lvl = 'Verbose' }
          if ($e.LogName -eq 'Security') { if ($e.Keywords -band 0x10000000000000) { $lvl = 'Audit failure' } else { $lvl = 'Audit success' } }
          if ($msg.Length -gt 4000) { $msg = $msg.Substring(0, 4000) + ' ...' }
          F ($e.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')) $lvl $e.ProviderName $e.Id (($msg -split "`r?`n")[0]) $e.LogName $msg
          $n++; if ($n -ge 500) { break }
        }
        """, ("logs", A(true, logs)), ("hours", hours.ToString()), ("levels", levels), ("find", A(true, find)));

    /// <param name="source">Everything, Kernel, Sign-ins, or a unit name.</param>
    /// <param name="level">err, warning or all.</param>
    public static string JournalLinux(string source, string level, int hours, string find) => Fill("""
        src={{src}}; lvl='{{lvl}}'; find={{find}}
        if ! command -v journalctl >/dev/null 2>&1; then
          for f in /var/log/messages /var/log/syslog; do [ -f "$f" ] && tail -n 500 "$f" | awk '{print "I\t" $0}'; done
          return 0
        fi
        set -- --no-pager -o short-iso -n 500 --since "-{{hours}}h"
        case "$src" in
          Everything) ;;
          Kernel) set -- "$@" -k ;;
          Sign-ins) set -- "$@" SYSLOG_FACILITY=4 SYSLOG_FACILITY=10 ;;
          *) set -- "$@" -u "$src" ;;
        esac
        sb_j() { journalctl "$@" 2>/dev/null | grep -v '^-- ' | { if [ -n "$find" ]; then grep -i -F -- "$find"; else cat; fi; }; }
        sb_j "$@" -p err | awk '{print "E\t" $0}'
        if [ "$lvl" != "err" ]; then sb_j "$@" -p warning | awk '{print "W\t" $0}'; fi
        if [ "$lvl" = "all" ]; then sb_j "$@" | awk '{print "I\t" $0}'; fi
        true
        """, ("src", A(false, source)), ("lvl", level), ("hours", hours.ToString()), ("find", A(false, find)));

    public static string TailFile(bool w, string path, int lines) => w
        ? $"Get-Content -LiteralPath {A(true, path)} -Tail {lines} -ErrorAction Stop"
        : $"tail -n {lines} -- {A(false, path)} || return 1";

    // ================================================================== users and groups

    public const string UsersWindows = """
        $cs = Get-CimInstance Win32_ComputerSystem
        if ($cs.DomainRole -ge 4) { '!This server is a domain controller, so it has no local users. Use Active Directory tools for its accounts.'; return }
        function Members([string]$sid) {
          $name = (New-Object Security.Principal.SecurityIdentifier $sid).Translate([Security.Principal.NTAccount]).Value.Split('\')[-1]
          $g = [ADSI]"WinNT://./$name,group"
          @($g.Invoke('Members') | ForEach-Object { [string]$_.GetType().InvokeMember('AdsPath', 'GetProperty', $null, $_, $null) })
        }
        $admins = Members 'S-1-5-32-544'
        $rdp = Members 'S-1-5-32-555'
        $me = $env:COMPUTERNAME
        $lock = @{}; Get-CimInstance Win32_UserAccount -Filter 'LocalAccount=True' | ForEach-Object { $lock[$_.Name] = $_.Lockout }
        foreach ($u in (Get-LocalUser)) {
          $end = "/$me/$($u.Name)"
          $isAdmin = @($admins | Where-Object { $_.EndsWith($end, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
          $isRdp = @($rdp | Where-Object { $_.EndsWith($end, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
          F $u.Name $(if ($u.Enabled) { 'Yes' } else { 'No' }) $(if ($lock[$u.Name]) { 'Locked' } else { '' }) (D $u.LastLogon) (D $u.PasswordLastSet) $(if ($isAdmin) { 'Yes' } else { '' }) $(if ($isRdp) { 'Yes' } else { '' }) $u.FullName $u.Description (D $u.PasswordExpires) $u.SID.Value
        }
        """;

    public const string GroupsWindows = """
        foreach ($sid in 'S-1-5-32-544', 'S-1-5-32-555') {
          $name = (New-Object Security.Principal.SecurityIdentifier $sid).Translate([Security.Principal.NTAccount]).Value.Split('\')[-1]
          $g = [ADSI]"WinNT://./$name,group"
          foreach ($m in $g.Invoke('Members')) {
            $path = [string]$m.GetType().InvokeMember('AdsPath', 'GetProperty', $null, $m, $null)
            $cls = ([string]$m.GetType().InvokeMember('Class', 'GetProperty', $null, $m, $null)).ToLower()
            $parts = ($path -replace '^WinNT://', '') -split '/'
            if ($parts.Count -ge 2) { $shown = $parts[-2] + '\' + $parts[-1] } else { $shown = $parts[-1] }
            if ($parts.Count -lt 2 -and $parts[0] -like 'S-1-12-1-*') { $kind = 'Entra ID user or group' } elseif ($parts.Count -lt 2) { $kind = 'Unknown account (deleted?)' } elseif ($parts[-2] -ieq $env:COMPUTERNAME) { $kind = "Local $cls" } else { $kind = "Domain $cls" }
            F $name $shown $kind $sid $path
          }
        }
        """;

    public const string UsersLinux = """
        g=sudo; getent group sudo >/dev/null 2>&1 || g=wheel
        ll=$(lastlog 2>/dev/null)
        getent passwd | awk -F: '$3 == 0 || ($3 >= 1000 && $3 < 65534) {print $1 "|" $3 "|" $6 "|" $7 "|" $5}' | while IFS='|' read -r u uid home shell gecos; do
          st=$(passwd -S "$u" 2>/dev/null | awk '{print $2 " " $3}')
          s=${st%% *}; changed=${st#* }
          case "$s" in L|LK) locked=Locked ;; NP) locked='No password' ;; *) locked= ;; esac
          case "$shell" in */nologin|*/false) login=No ;; *) login=Yes ;; esac
          last=$(printf '%s\n' "$ll" | awk -v u="$u" 'NR == 1 {p = index($0, "Latest")} NR > 1 && $1 == u {s = substr($0, p); if (s ~ /Never/) s = "Never"; print s; exit}')
          groups=$(id -nG "$u" 2>/dev/null)
          case " $groups " in *" $g "*) sudo=Yes ;; *) sudo= ;; esac
          printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "$u" "$login" "$locked" "$last" "$changed" "$sudo" "$uid" "$groups" "$home" "$shell" "$gecos"
        done
        true
        """;

    public static string ResetPassword(bool w, string user, bool unlock) => w
        ? Fill("""
            $u = {{user}}
            Set-LocalUser -Name $u -Password (ConvertTo-SecureString $sbSecret -AsPlainText -Force)
            if ({{unlock}}) { Enable-LocalUser -Name $u; $a = [ADSI]"WinNT://./$u,user"; if ($a.IsAccountLocked) { $a.IsAccountLocked = $false; $a.SetInfo() } }
            'The password was changed.'
            """, ("user", A(true, user)), ("unlock", unlock ? "$true" : "$false"))
        : Fill("""
            u={{user}}
            printf '%s:%s\n' "$u" "$sb_secret" | chpasswd || return 1
            if {{unlock}}; then usermod -U "$u" 2>/dev/null; fi
            echo 'The password was changed.'
            """, ("user", A(false, user)), ("unlock", unlock ? "true" : "false"));

    public static string UserEnable(bool w, List<string[]> rows, bool enable) => w
        ? $"foreach ($u in {AList(true, rows.Select(r => r[0]))}) {{ {(enable ? "Enable" : "Disable")}-LocalUser -Name $u }}\n'{(enable ? "Enabled." : "Disabled.")}'"
        : $"for u in {AList(false, rows.Select(r => r[0]))}; do usermod {(enable ? "-U" : "-L")} \"$u\" || return 1; done\necho '{(enable ? "Unlocked." : "Locked.")}'";

    public static string UserUnlock(List<string[]> rows) =>
        $"foreach ($u in {AList(true, rows.Select(r => r[0]))}) {{ $a = [ADSI]\"WinNT://./$u,user\"; $a.IsAccountLocked = $false; $a.SetInfo() }}\n'Unlocked.'";

    /// <param name="admins">Windows: Administrators (else Remote Desktop Users); Linux: always the sudo/wheel group.</param>
    public static string UserGroup(bool w, List<string[]> rows, bool admins, bool add)
    {
        if (w)
        {
            string sid = admins ? "S-1-5-32-544" : "S-1-5-32-555";
            return $"foreach ($u in {AList(true, rows.Select(r => r[0]))}) {{ {(add ? "Add" : "Remove")}-LocalGroupMember -SID '{sid}' -Member $u }}\n'{(add ? "Added." : "Removed.")}'";
        }
        string cmd = add ? "usermod -aG \"$g\" \"$u\"" : "gpasswd -d \"$u\" \"$g\"";
        return $"g=sudo; getent group sudo >/dev/null 2>&1 || g=wheel\nfor u in {AList(false, rows.Select(r => r[0]))}; do {cmd} || return 1; done\necho \"{(add ? "Added to" : "Removed from")} $g.\"";
    }

    public static string CreateUser(bool w, string user, string fullName, bool admin, bool rdp, bool hasPassword) => w
        ? Fill("""
            $u = {{user}}; $full = {{full}}
            $p = @{ Name = $u; Password = (ConvertTo-SecureString $sbSecret -AsPlainText -Force); Description = 'Created by Switchboard Remote Manager' }
            if ($full) { $p.FullName = $full }
            New-LocalUser @p | Out-Null
            if ({{admin}}) { Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $u }
            if ({{rdp}}) { Add-LocalGroupMember -SID 'S-1-5-32-555' -Member $u }
            "Created $u."
            """, ("user", A(true, user)), ("full", A(true, fullName)), ("admin", admin ? "$true" : "$false"), ("rdp", rdp ? "$true" : "$false"))
        : Fill("""
            u={{user}}; full={{full}}
            useradd -m -s /bin/bash -c "$full" "$u" || return 1
            if {{haspw}}; then printf '%s:%s\n' "$u" "$sb_secret" | chpasswd || return 1; fi
            if {{admin}}; then g=sudo; getent group sudo >/dev/null 2>&1 || g=wheel; usermod -aG "$g" "$u" || return 1; fi
            echo "Created $u."
            """, ("user", A(false, user)), ("full", A(false, fullName)), ("haspw", hasPassword ? "true" : "false"), ("admin", admin ? "true" : "false"));

    public static string SshKeys(string user) => Fill("""
        u={{user}}
        h=$(getent passwd "$u" | cut -d: -f6)
        f="$h/.ssh/authorized_keys"
        if [ -f "$f" ]; then echo "Keys allowed to sign in as $u ($f):"; echo; ssh-keygen -lf "$f" 2>/dev/null || cat "$f"; else echo "$u has no authorized_keys file, so no SSH key can sign in as $u."; fi
        true
        """, ("user", A(false, user)));

    public static string GroupAdd(string sid, string member) =>
        $"Add-LocalGroupMember -SID '{sid}' -Member {A(true, member)} -ErrorAction Stop\n'Added.'";

    public static string GroupRemove(List<string[]> rows) =>
        string.Concat(rows.Select(r => $"([ADSI]\"WinNT://./$({A(true, r[0])}),group\").Remove({A(true, r[4])})\n")) + "'Removed.'";

    // ================================================================== scheduled jobs

    public static string TasksWindows(bool includeWindows) => Fill("""
        $all = @(Get-ScheduledTask -ErrorAction SilentlyContinue)
        if (-not {{all}}) { $all = @($all | Where-Object { $_.TaskPath -notlike '\Microsoft\*' }) }
        foreach ($t in $all) {
          $i = $t | Get-ScheduledTaskInfo -ErrorAction SilentlyContinue
          $last = ''; $res = ''; $next = ''
          if ($i -and $i.LastRunTime -and $i.LastRunTime.Year -gt 2000) {
            $last = D $i.LastRunTime
            $r = [int64]$i.LastTaskResult
            if ($r -eq 0) { $res = 'OK' } elseif ($r -eq 267009) { $res = 'Running' } elseif ($r -eq 267011) { $res = 'Not run yet' } elseif ($r -eq 267014) { $res = 'Stopped' } else { $res = '0x{0:X}' -f $r }
          }
          if ($i -and $i.NextRunTime) { $next = D $i.NextRunTime }
          $act = ($t.Actions | ForEach-Object { (@($_.Execute, $_.Arguments) | Where-Object { $_ }) -join ' ' }) -join '; '
          F $t.TaskName ([string]$t.State) $last $res $next $t.TaskPath $act $t.Principal.UserId $t.Author $t.Description
        }
        """, ("all", includeWindows ? "$true" : "$false"));

    public const string TasksLinux = """
        for t in $(systemctl list-units --type=timer --all --no-legend --no-pager 2>/dev/null | sed 's/^[^a-zA-Z0-9@_.-]* *//' | awk '{print $1}'); do
          systemctl show "$t" -p Unit -p UnitFileState -p NextElapseUSecRealtime -p LastTriggerUSec 2>/dev/null | awk -F= -v t="$t" '{v[$1] = substr($0, index($0, "=") + 1)} END {print t "|" v["Unit"] "|" v["UnitFileState"] "|" v["LastTriggerUSec"] "|" v["NextElapseUSecRealtime"]}'
        done | while IFS='|' read -r t svc state last next; do
          res=$(systemctl show "$svc" -p Result 2>/dev/null | cut -d= -f2)
          user=$(systemctl show "$svc" -p User 2>/dev/null | cut -d= -f2)
          case "$res" in success) res=OK ;; '') ;; *) res="Failed ($res)" ;; esac
          if [ -z "$last" ] || [ "$last" = "n/a" ]; then last=; res=; fi
          printf '%s\t%s\t%s\t%s\t%s\tsystemd timer\t%s\t%s\n' "$t" "$state" "$last" "$res" "$next" "$svc" "${user:-root}"
        done
        for f in /etc/crontab /etc/cron.d/*; do
          [ -f "$f" ] || continue
          grep -Ev '^[[:space:]]*(#|$)|^[[:space:]]*[A-Za-z_][A-Za-z0-9_]*=' "$f" | awk -v f="$f" '{ if ($1 ~ /^@/) { s = $1; u = $2; c = ""; for (i = 3; i <= NF; i++) c = c (c == "" ? "" : " ") $i } else { s = $1 " " $2 " " $3 " " $4 " " $5; u = $6; c = ""; for (i = 7; i <= NF; i++) c = c (c == "" ? "" : " ") $i } printf "%s\tScheduled\t\t\t%s\tcron (%s)\t%s\t%s\n", c, s, f, c, u }'
        done
        for f in /var/spool/cron/crontabs/* /var/spool/cron/*; do
          [ -f "$f" ] || continue
          grep -Ev '^[[:space:]]*(#|$)|^[[:space:]]*[A-Za-z_][A-Za-z0-9_]*=' "$f" | awk -v u="$(basename "$f")" '{ if ($1 ~ /^@/) { s = $1; c = ""; for (i = 2; i <= NF; i++) c = c (c == "" ? "" : " ") $i } else { s = $1 " " $2 " " $3 " " $4 " " $5; c = ""; for (i = 6; i <= NF; i++) c = c (c == "" ? "" : " ") $i } printf "%s\tScheduled\t\t\t%s\tcron (crontab of %s)\t%s\t%s\n", c, s, u, c, u }'
        done
        for p in hourly daily weekly monthly; do
          for f in /etc/cron.$p/*; do [ -f "$f" ] && printf '%s\tScheduled\t\t\t%s\tcron.%s\t%s\troot\n' "$(basename "$f")" "$p" "$p" "$f"; done
        done
        true
        """;

    /// <param name="verb">Windows: Start, Stop, Enable, Disable; Linux: run, enable, disable.</param>
    public static string TaskAction(bool w, List<string[]> rows, string verb, string done)
    {
        if (w)
            return string.Concat(rows.Select(r => $"{verb}-ScheduledTask -TaskPath {A(true, r[5])} -TaskName {A(true, r[0])} -ErrorAction Stop | Out-Null\n")) + $"'{done}'";
        return string.Concat(rows.Select(r => verb == "run"
            ? $"systemctl start {A(false, r[6])} || return 1\n"
            : $"systemctl {verb} --now {A(false, r[0])} || return 1\n")) + $"echo '{done}'";
    }

    // ================================================================== network

    private const string ProcessNamesWindows = """
        $pn = @{}; Get-Process | ForEach-Object { $pn[$_.Id] = $_.ProcessName }
        $svc = @{}; Get-CimInstance Win32_Service -Filter 'ProcessId > 0' | ForEach-Object { $k = [int]$_.ProcessId; if ($svc[$k]) { $svc[$k] += ', ' + $_.Name } else { $svc[$k] = $_.Name } }

        """;

    public const string ListeningWindows = ProcessNamesWindows + """
        Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | ForEach-Object { $p = [int]$_.OwningProcess; F 'TCP' $_.LocalPort $_.LocalAddress $pn[$p] $p $svc[$p] }
        Get-NetUDPEndpoint -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -lt 49152 } | ForEach-Object { $p = [int]$_.OwningProcess; F 'UDP' $_.LocalPort $_.LocalAddress $pn[$p] $p $svc[$p] }
        """;

    public const string ListeningLinux = """
        ss -tulpn 2>/dev/null | awk 'NR > 1 { l = $5; p = l; sub(/.*:/, "", p); a = l; sub(/:[^:]*$/, "", a); gsub(/[\[\]]/, "", a); prog = ""; pid = ""; if (match($0, /users:\(\("[^"]*"/)) prog = substr($0, RSTART + 9, RLENGTH - 10); if (match($0, /pid=[0-9]+/)) pid = substr($0, RSTART + 4, RLENGTH - 4); print toupper($1) "\t" p "\t" a "\t" prog "\t" pid "\t" }'
        true
        """;

    public const string ConnectionsWindows = ProcessNamesWindows + """
        Get-NetTCPConnection -State Established -ErrorAction SilentlyContinue | ForEach-Object { $p = [int]$_.OwningProcess; F "$($_.LocalAddress):$($_.LocalPort)" "$($_.RemoteAddress):$($_.RemotePort)" $pn[$p] $p $svc[$p] }
        """;

    public const string ConnectionsLinux = """
        ss -tnp state established 2>/dev/null | awk 'NR > 1 { prog = ""; pid = ""; if (match($0, /users:\(\("[^"]*"/)) prog = substr($0, RSTART + 9, RLENGTH - 10); if (match($0, /pid=[0-9]+/)) pid = substr($0, RSTART + 4, RLENGTH - 4); print $3 "\t" $4 "\t" prog "\t" pid "\t" }'
        true
        """;

    public const string FirewallWindows = """
        $fw = New-Object -ComObject HNetCfg.FwPolicy2
        $names = @{ 1 = 'Domain'; 2 = 'Private'; 4 = 'Public' }
        $on = foreach ($k in 1, 2, 4) { $names[$k] + ' ' + $(if ($fw.FirewallEnabled($k)) { 'on' } else { 'OFF' }) }
        '#Windows Firewall: ' + ($on -join ', ') + '.'
        $proto = @{ 6 = 'TCP'; 17 = 'UDP'; 1 = 'ICMPv4'; 58 = 'ICMPv6'; 256 = 'Any' }
        foreach ($r in $fw.Rules) {
          $pr = $proto[[int]$r.Protocol]; if (-not $pr) { $pr = [string]$r.Protocol }
          $prof = @(); if ($r.Profiles -band 1) { $prof += 'Domain' }; if ($r.Profiles -band 2) { $prof += 'Private' }; if ($r.Profiles -band 4) { $prof += 'Public' }
          if ($r.Profiles -eq 0x7FFFFFFF) { $prof = @('All') }
          $nm = [string]$r.Name; if ($nm -like '@{*') { $nm = ($nm -replace '^@\{([^_?}]+).*$', '$1') + ' (Store app)' }
          $grp = [string]$r.Grouping; if ($grp -like '@{*') { $grp = ($grp -replace '^@\{([^_?}]+).*$', '$1') + ' (Store app)' }
          F $nm $(if ($r.Enabled) { 'Yes' } else { 'No' }) $(if ($r.Action -eq 1) { 'Allow' } else { 'Block' }) $pr ([string]$r.LocalPorts) ([string]$r.RemoteAddresses) $(if ($r.Direction -eq 1) { 'In' } else { 'Out' }) $grp $r.ApplicationName $r.serviceName ($prof -join ', ') $r.Description $r.Name
        }
        """;

    public static string FirewallToggle(List<string[]> rows, bool on) => string.Concat(rows.Select(r => Fill("""
        $fw = New-Object -ComObject HNetCfg.FwPolicy2; $c = 0
        $n = {{name}}; $d = {{dir}}; $lp = {{ports}}; $app = {{app}}
        foreach ($r in $fw.Rules) { if ($r.Name -eq $n -and $r.Direction -eq $d -and [string]$r.LocalPorts -eq $lp -and [string]$r.ApplicationName -eq $app) { $r.Enabled = {{on}}; $c++ } }
        {{shown}} + ': changed ' + $c + ' rule(s).'

        """, ("name", A(true, r[12])), ("dir", r[6] == "In" ? "1" : "2"), ("ports", A(true, r[4])), ("app", A(true, r[8])), ("on", on ? "$true" : "$false"), ("shown", A(true, r[0])))));

    public const string FirewallLinux = """
        if command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -q 'Status: active'; then ufw status verbose
        elif command -v firewall-cmd >/dev/null 2>&1 && firewall-cmd --state >/dev/null 2>&1; then firewall-cmd --list-all
        elif command -v nft >/dev/null 2>&1 && [ -n "$(nft list ruleset 2>/dev/null)" ]; then nft list ruleset
        elif command -v iptables >/dev/null 2>&1; then iptables -S
        else echo "No firewall found (ufw, firewalld, nftables or iptables)."; fi
        true
        """;

    public static string IpSettings(bool w) => w
        ? "Native { ipconfig.exe /all }"
        : "ip addr 2>/dev/null || ifconfig -a\necho\necho 'DNS:'\nresolvectl status 2>/dev/null | grep -E 'Link|DNS Servers|DNS Domain' || cat /etc/resolv.conf\ntrue";

    public static string Routes(bool w) => w ? "Native { route.exe print }" : "ip route\necho\nip -6 route\ntrue";

    public static string Hosts(bool w) => w ? "Get-Content -LiteralPath \"$env:windir\\System32\\drivers\\etc\\hosts\"" : "cat /etc/hosts";

    public static string TestConnection(bool w, string host, int port) => w
        ? Fill("""
            $h = {{host}}; $p = {{port}}
            'DNS lookup of ' + $h + ':'
            try { Resolve-DnsName -Name $h -ErrorAction Stop | ForEach-Object { $t = [string]$_.Type; $v = @($_.IPAddress, $_.NameHost) | Where-Object { $_ }; '  ' + $t + '  ' + ($v -join ' ') } } catch { '  ' + $_.Exception.Message }
            ''
            if ($p -gt 0) {
              $c = New-Object Net.Sockets.TcpClient; $why = ''
              try { $ok = $c.ConnectAsync($h, $p).Wait(5000) } catch { $ok = $false; $why = $_.Exception.GetBaseException().Message }
              if ($ok -and $c.Connected) { "TCP port $p on ${h}: connected. Something is listening, and nothing in between blocks it." }
              else { "TCP port $p on ${h}: no connection within 5 seconds. $why" }
              $c.Dispose()
            } else {
              try { Test-Connection -ComputerName $h -Count 3 -ErrorAction Stop | ForEach-Object { "Ping reply from $($_.IPV4Address) in $($_.ResponseTime) ms" } } catch { 'No ping replies (ICMP may be blocked): ' + $_.Exception.Message }
            }
            """, ("host", A(true, host)), ("port", port.ToString()))
        : Fill("""
            h={{host}}; p={{port}}
            echo "DNS lookup of $h:"
            r=$(getent ahosts "$h" 2>/dev/null | awk '{print "  " $1}' | sort -u)
            if [ -n "$r" ]; then echo "$r"; else echo "  Not found."; fi
            echo
            if [ "$p" -gt 0 ]; then
              if command -v nc >/dev/null 2>&1; then
                if nc -z -w 5 "$h" "$p" 2>/dev/null; then ok=1; else ok=0; fi
              elif command -v bash >/dev/null 2>&1; then
                if timeout 5 bash -c 'exec 3<>"/dev/tcp/$1/$2"' _ "$h" "$p" 2>/dev/null; then ok=1; else ok=0; fi
              else echo "Neither nc nor bash is available to test a port."; return 0; fi
              if [ "$ok" = 1 ]; then echo "TCP port $p on $h: connected. Something is listening, and nothing in between blocks it."
              else echo "TCP port $p on $h: no connection within 5 seconds (refused, filtered, or nothing listening)."; fi
            else
              ping -c 3 -W 2 "$h" 2>&1 || echo "No ping replies (ICMP may be blocked)."
            fi
            true
            """, ("host", A(false, host)), ("port", port.ToString()));

    // ================================================================== disk space

    public static string FoldersWindows(string path) => Fill("""
        $root = {{path}}
        if (-not (Test-Path -LiteralPath $root)) { "!$root doesn't exist."; return }
        $drive = [IO.Path]::GetPathRoot((Resolve-Path -LiteralPath $root).ProviderPath).TrimEnd('\')
        $ld = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$drive'" -ErrorAction SilentlyContinue
        if ($ld -and $ld.Size) { '#Drive {0} has {1:N1} GB free of {2:N1} GB.' -f $ld.DeviceID, ($ld.FreeSpace / 1GB), ($ld.Size / 1GB) }
        function Measure-Tree([string]$p) {
          $b = 0; $n = 0
          foreach ($l in (Native { robocopy.exe $p 'C:\sbrm-nowhere' /L /S /NJH /BYTES /NC /NDL /NFL /XJ /R:0 /W:0 /NP })) {
            if ($l -match '^\s*Bytes\s*:\s*(\d+)') { $b = [int64]$matches[1] } elseif ($l -match '^\s*Files\s*:\s*(\d+)') { $n = [int64]$matches[1] }
          }
          , @($b, $n)
        }
        foreach ($d in (Get-ChildItem -LiteralPath $root -Force -Directory -ErrorAction SilentlyContinue)) {
          if ($d.Attributes -band [IO.FileAttributes]::ReparsePoint) { F ($d.Name + ' (link)') '' '' $d.FullName; continue }
          $m = Measure-Tree $d.FullName
          F $d.Name ([math]::Round($m[0] / 1MB)) $m[1] $d.FullName
        }
        $files = Get-ChildItem -LiteralPath $root -Force -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum
        if ($files.Count) { F '(files directly in this folder)' ([math]::Round($files.Sum / 1MB)) $files.Count '' }
        """, ("path", A(true, path)));

    public static string FoldersLinux(string path) => Fill("""
        root={{path}}
        if [ ! -d "$root" ]; then echo "$root isn't a folder." >&2; return 1; fi
        df -Pk "$root" 2>/dev/null | awk 'NR == 2 {printf "#%s has %.1f GB free of %.1f GB.\n", $6, $4 / 1048576, $2 / 1048576}'
        du -x -k -d 1 "$root" 2>/dev/null | sort -rn | awk -F'\t' -v r="$root" '$2 != r { n = $2; sub(".*/", "", n); printf "%s\t%d\t\t%s\n", n, $1 / 1024, $2 }'
        true
        """, ("path", A(false, path)));

    public const string CleanupCheckWindows = """
        function Size([string[]]$paths) {
          $t = 0
          foreach ($p in $paths) {
            foreach ($x in @(Get-Item -Path $p -Force -ErrorAction SilentlyContinue)) {
              if ($x.PSIsContainer) { $t += [double](Get-ChildItem -LiteralPath $x.FullName -Recurse -Force -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum } else { $t += $x.Length }
            }
          }
          [math]::Round($t / 1MB)
        }
        F 'Temporary files (Windows and every user)' (Size @("$env:windir\Temp", 'C:\Users\*\AppData\Local\Temp')) 'Files left in temp folders. Files in use are skipped.' 'temp'
        F 'Windows Update download cache' (Size @("$env:windir\SoftwareDistribution\Download")) 'Updates already downloaded. Windows downloads them again if it still needs them.' 'wu'
        $bins = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object { $_.DeviceID + '\$Recycle.Bin' })
        F 'Recycle bins (every user, every drive)' (Size $bins) 'Deleted files waiting in recycle bins.' 'recycle'
        F 'Windows error reports' (Size @("$env:ProgramData\Microsoft\Windows\WER\ReportArchive", "$env:ProgramData\Microsoft\Windows\WER\ReportQueue")) 'Crash reports, sent or not.' 'wer'
        F 'Memory dumps' (Size @("$env:windir\MEMORY.DMP", "$env:windir\Minidump")) 'Left after crashes. Keep them if someone still needs to investigate.' 'dumps'
        if (Test-Path 'C:\inetpub\logs\LogFiles') {
          $old = Get-ChildItem 'C:\inetpub\logs\LogFiles' -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-30) } | Measure-Object -Property Length -Sum
          F 'IIS logs older than 30 days' ([math]::Round([double]$old.Sum / 1MB)) 'Web server logs.' 'iislogs'
        }
        F 'Component store clean-up' '' 'Removes old versions of Windows components. Takes several minutes; installed updates can no longer be uninstalled afterwards.' 'cbs'
        """;

    public const string CleanupCheckLinux = """
        kb() { du -sk "$@" 2>/dev/null | awk '{s += $1} END {printf "%d", s / 1024}'; }
        if command -v apt-get >/dev/null 2>&1; then printf 'Package cache\t%s\tDownloaded packages already installed (apt-get clean).\tpkg\n' "$(kb /var/cache/apt/archives)"
        else printf 'Package cache\t%s\tDownloaded packages and metadata (yum or dnf clean all).\tpkg\n' "$(kb /var/cache/yum /var/cache/dnf)"; fi
        if command -v journalctl >/dev/null 2>&1; then printf 'System journal older than 14 days\t%s\tThe size of the whole journal; only entries older than 14 days are removed.\tjournal\n' "$(kb /var/log/journal /run/log/journal)"; fi
        if command -v dpkg >/dev/null 2>&1; then
          k=$(dpkg -l 'linux-image-[0-9]*' 2>/dev/null | grep -c '^ii')
          printf 'Old kernels and unused packages\t\t%s kernels installed. Runs apt-get autoremove: keeps the running and newest kernels.\tkernels\n' "$k"
        else
          k=$(rpm -q kernel 2>/dev/null | grep -c '^kernel')
          printf 'Old kernels\t\t%s kernels installed. Keeps the running one and the newest.\tkernels\n' "$k"
        fi
        t=$(find /tmp /var/tmp -xdev -type f -mtime +7 -printf '%s\n' 2>/dev/null | awk '{s += $1} END {printf "%d", s / 1048576}')
        printf 'Temporary files older than 7 days\t%s\tIn /tmp and /var/tmp.\ttmp\n' "$t"
        o=$(find /var/log -type f \( -name '*.gz' -o -name '*.[0-9]' -o -name '*.old' \) -printf '%s\n' 2>/dev/null | awk '{s += $1} END {printf "%d", s / 1048576}')
        printf 'Rotated logs\t%s\tOld log files already rotated out (*.gz, *.1, *.old in /var/log).\toldlogs\n' "$o"
        true
        """;

    private static readonly Dictionary<string, string> CleanWindows = new()
    {
        ["temp"] = "Get-ChildItem -Path \"$env:windir\\Temp\\*\", 'C:\\Users\\*\\AppData\\Local\\Temp\\*' -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue",
        ["wu"] = "Stop-Service wuauserv, bits -Force -ErrorAction SilentlyContinue; Remove-Item \"$env:windir\\SoftwareDistribution\\Download\\*\" -Recurse -Force -ErrorAction SilentlyContinue; Start-Service bits, wuauserv -ErrorAction SilentlyContinue",
        ["recycle"] = "Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object { Remove-Item -Path ($_.DeviceID + '\\$Recycle.Bin\\*') -Recurse -Force -ErrorAction SilentlyContinue }",
        ["wer"] = "Remove-Item \"$env:ProgramData\\Microsoft\\Windows\\WER\\ReportArchive\\*\", \"$env:ProgramData\\Microsoft\\Windows\\WER\\ReportQueue\\*\" -Recurse -Force -ErrorAction SilentlyContinue",
        ["dumps"] = "Remove-Item \"$env:windir\\MEMORY.DMP\", \"$env:windir\\Minidump\\*\" -Force -ErrorAction SilentlyContinue",
        ["iislogs"] = "Get-ChildItem 'C:\\inetpub\\logs\\LogFiles' -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-30) } | Remove-Item -Force -ErrorAction SilentlyContinue",
        ["cbs"] = "Native { Dism.exe /Online /Cleanup-Image /StartComponentCleanup /NoRestart } | Select-Object -Last 3",
    };

    private static readonly Dictionary<string, string> CleanLinux = new()
    {
        ["pkg"] = "if command -v apt-get >/dev/null 2>&1; then apt-get clean; elif command -v dnf >/dev/null 2>&1; then dnf clean all; else yum clean all; fi",
        ["journal"] = "journalctl --vacuum-time=14d",
        ["kernels"] = "if command -v apt-get >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive apt-get -y autoremove --purge; " +
                      "elif command -v dnf >/dev/null 2>&1; then dnf -y remove --oldinstallonly --setopt installonly_limit=2 kernel || true; " +
                      "elif command -v package-cleanup >/dev/null 2>&1; then package-cleanup -y --oldkernels --count=2; else echo \"package-cleanup (yum-utils) isn't installed.\"; fi",
        ["tmp"] = "find /tmp /var/tmp -xdev -type f -mtime +7 -delete",
        ["oldlogs"] = "find /var/log -type f \\( -name '*.gz' -o -name '*.[0-9]' -o -name '*.old' \\) -delete",
    };

    /// <param name="rows">Clean-up rows; the item's key is the last field.</param>
    public static string Clean(bool w, List<string[]> rows)
    {
        var sb = new StringBuilder();
        if (w)
        {
            sb.AppendLine("$sbBefore = (Get-CimInstance Win32_LogicalDisk -Filter \"DeviceID='C:'\").FreeSpace");
            foreach (var r in rows)
                if (CleanWindows.TryGetValue(r[^1], out var s)) sb.AppendLine(s).AppendLine($"'Done: ' + {A(true, r[0])}");
            sb.AppendLine("$sbAfter = (Get-CimInstance Win32_LogicalDisk -Filter \"DeviceID='C:'\").FreeSpace");
            sb.Append("'Drive C: has about {0:N0} MB more free space.' -f [math]::Max(0, ($sbAfter - $sbBefore) / 1MB)");
        }
        else
        {
            sb.AppendLine("sb_before=$(df -Pk / | awk 'NR == 2 {print $4}')");
            foreach (var r in rows)
                if (CleanLinux.TryGetValue(r[^1], out var s)) sb.AppendLine(s).AppendLine($"echo \"Done: $(sb_arg '{Convert.ToBase64String(Encoding.UTF8.GetBytes(r[0]))}')\"");
            sb.AppendLine("sb_after=$(df -Pk / | awk 'NR == 2 {print $4}')");
            sb.Append("echo \"/ has about $(( (sb_after - sb_before) / 1024 )) MB more free space.\"");
        }
        return sb.ToString();
    }

    // ================================================================== software

    public const string ProgramsWindows = """
        $seen = @{}
        $keys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
        Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -and -not $_.SystemComponent -and -not $_.ParentKeyName } | Sort-Object DisplayName | ForEach-Object {
          $k = $_.DisplayName + '|' + $_.DisplayVersion
          if (-not $seen[$k]) {
            $seen[$k] = 1
            $d = [string]$_.InstallDate; if ($d -match '^\d{8}$') { $d = $d.Substring(0, 4) + '-' + $d.Substring(4, 2) + '-' + $d.Substring(6, 2) }
            F $_.DisplayName $_.DisplayVersion $_.Publisher $d ([math]::Round([double]$_.EstimatedSize / 1024)) $_.InstallLocation $_.UninstallString
          }
        }
        """;

    public const string FeaturesWindows = """
        if (-not (Get-Command Get-WindowsFeature -ErrorAction SilentlyContinue)) { '!Roles and features are listed on Windows Server only.'; return }
        Get-WindowsFeature | Where-Object { $_.Installed } | ForEach-Object { F (('    ' * [math]::Max(0, $_.Depth - 1)) + $_.DisplayName) $_.Name ([string]$_.FeatureType) }
        """;

    public const string UpdatesWindows = """
        $any = $false
        try {
          $h = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
          $n = $h.GetTotalHistoryCount()
          if ($n -gt 0) {
            foreach ($u in $h.QueryHistory(0, [math]::Min($n, 300))) {
              if (-not $u.Title) { continue }
              $r = [string]$u.ResultCode
              if ($u.ResultCode -eq 1) { $r = 'In progress' } elseif ($u.ResultCode -eq 2) { $r = 'Installed' } elseif ($u.ResultCode -eq 3) { $r = 'Installed with errors' } elseif ($u.ResultCode -eq 4) { $r = 'Failed' } elseif ($u.ResultCode -eq 5) { $r = 'Cancelled' }
              if ($u.Operation -eq 2) { $r = 'Uninstall: ' + $r }
              F (D $u.Date) $u.Title $r $u.Description
              $any = $true
            }
          }
        } catch { '#Windows Update history could not be read: ' + $_.Exception.Message }
        if (-not $any) { Get-HotFix -ErrorAction SilentlyContinue | ForEach-Object { F (D $_.InstalledOn) "$($_.HotFixID) ($($_.Description))" 'Installed' '' } }
        """;

    public const string PackagesLinux = """
        if command -v dpkg-query >/dev/null 2>&1; then
          dpkg-query -W -f='${Package}\t${Version}\t${Architecture}\t${Installed-Size}\n' 2>/dev/null | awk -F'\t' '{printf "%s\t%s\t%s\t%d\t\n", $1, $2, $3, $4 / 1024}' | sort -f
        else
          rpm -qa --qf '%{NAME}\t%{VERSION}-%{RELEASE}\t%{ARCH}\t%{SIZE}\t%{INSTALLTIME:date}\n' 2>/dev/null | awk -F'\t' '{printf "%s\t%s\t%s\t%d\t%s\n", $1, $2, $3, $4 / 1048576, $5}' | sort -f
        fi
        true
        """;

    // ================================================================== windows extras

    public const string CertificatesWindows = """
        foreach ($store in 'My', 'Remote Desktop', 'WebHosting') {
          Get-ChildItem -LiteralPath "Cert:\LocalMachine\$store" -ErrorAction SilentlyContinue | ForEach-Object {
            $c = $_
            $days = [int][math]::Floor(($c.NotAfter - (Get-Date)).TotalDays)
            $dns = ($c.DnsNameList | ForEach-Object { $_.Unicode }) -join ', '
            F $c.GetNameInfo('SimpleName', $false) (D $c.NotAfter) $days $c.GetNameInfo('SimpleName', $true) $store $c.Subject $dns $c.Thumbprint $(if ($c.HasPrivateKey) { 'Yes' } else { 'No' }) (D $c.NotBefore)
          }
        }
        """;

    public const string IisWindows = """
        if (-not (Get-Module -ListAvailable WebAdministration)) { '!IIS is not installed on this server.'; return }
        Import-Module WebAdministration
        foreach ($s in (Get-Website)) {
          $b = ($s.Bindings.Collection | ForEach-Object { $_.protocol + ' ' + $_.bindingInformation }) -join ', '
          F 'Site' $s.Name ([string]$s.State) $b $s.PhysicalPath $s.applicationPool
        }
        foreach ($p in (Get-ChildItem IIS:\AppPools)) {
          $rt = 'No managed code'; if ($p.managedRuntimeVersion) { $rt = '.NET ' + $p.managedRuntimeVersion }
          F 'App pool' $p.Name ([string]$p.State) $rt '' ''
        }
        """;

    public static string IisAction(List<string[]> rows, string verb, string done) =>
        "Import-Module WebAdministration\n" + string.Concat(rows.Select(r =>
            (r[0] == "Site" ? $"{verb}-Website" : verb == "Recycle" ? "Restart-WebAppPool" : $"{verb}-WebAppPool") + $" -Name {A(true, r[1])} -ErrorAction Stop\n")) + $"'{done}'";

    public const string SharesWindows = """
        Get-SmbShare -ErrorAction Stop | ForEach-Object { F $_.Name $_.Path $_.CurrentUsers $_.Description $(if ($_.Special) { 'Windows' } else { '' }) }
        """;

    public const string OpenFilesWindows = """
        Get-SmbOpenFile -ErrorAction Stop | ForEach-Object { F $_.Path $_.ClientUserName $_.ClientComputerName $_.FileId }
        """;

    public static string CloseFiles(List<string[]> rows) =>
        string.Concat(rows.Select(r => $"Close-SmbOpenFile -FileId {Num(r[3])} -Force -ErrorAction Stop\n")) + "'Closed.'";

    public const string TrustWindows = """
        $cs = Get-CimInstance Win32_ComputerSystem
        if (-not $cs.PartOfDomain) { "This server isn't on a domain, so there's no trust to check."; return }
        try {
          if (Test-ComputerSecureChannel -ErrorAction Stop) { "The trust between this server and $($cs.Domain) is working." }
          else { "The trust between this server and $($cs.Domain) is BROKEN: domain accounts can't sign in. Repairing it needs a domain admin's credentials: sign in with a local administrator and run Test-ComputerSecureChannel -Repair -Credential (Get-Credential)." }
        } catch { 'The check failed: ' + $_.Exception.Message }
        ''
        Native { nltest.exe "/sc_query:$($cs.Domain)" }
        """;

    /// <summary>Only digits (process IDs, session IDs, file IDs): anything else would be a bug, so it fails the script.</summary>
    private static string Num(string s) => s.Length > 0 && s.All(char.IsAsciiDigit) ? s : throw new ArgumentException("Not a number: " + s);
}
