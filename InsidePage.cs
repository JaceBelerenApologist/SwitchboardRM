using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using static SwitchboardRM.InsideScripts;

namespace SwitchboardRM;

/// <summary>What the Inside the server page shares between its sections.</summary>
internal sealed class InsideContext
{
    public InsideRunner Runner;
    public Form Owner;
    public AppSettings Settings;
    public string Profile, Region, InstanceId, ServerName;
    public bool Windows = true;
    public bool AgentAvailable;
    public bool Busy { get; private set; }
    public CancellationToken Token;
    public Action<string, bool> Status = (_, _) => { };
    /// <summary>Availability or busy changed: tables update their buttons.</summary>
    public event Action Changed;
    private Task<List<SgRule>> _rules;

    public void SetBusy(bool busy, string text = null)
    {
        Busy = busy;
        if (text != null) Status(text, false);
        Owner.UseWaitCursor = busy;
        Changed?.Invoke();
    }

    public void Notify() => Changed?.Invoke();

    /// <summary>The server's security group rules, read once per window (again after a failure).</summary>
    public Task<List<SgRule>> RulesAsync()
    {
        if (_rules == null || _rules.IsFaulted || _rules.IsCanceled) _rules = SecurityRules.LoadAsync(Profile, Region, InstanceId, Token);
        return _rules;
    }
}

/// <summary>Something the page can show: a table of rows (from the server or AWS), or text.</summary>
internal sealed class InsideView
{
    public string Title;
    /// <summary>Null = a text view (output shown as text).</summary>
    public string[] Columns;
    public int[] Widths;
    /// <summary>Labels for the fields after the columns (null = hidden field).</summary>
    public string[] Details = Array.Empty<string>();
    public Func<string> Script;
    public Func<CancellationToken, Task<(List<string[]> Rows, string Summary)>> Fetch;
    /// <summary>Custom parsing of the data lines (default: tab-separated).</summary>
    public Func<List<string>, List<string[]>> Parse;
    /// <summary>After loading: started and ended times of the run (UTC).</summary>
    public Func<List<string[]>, DateTime, DateTime, Task<List<string[]>>> Post;
    public bool AutoLoad = true;
    public string LoadText = "Refresh";
    public Control[] Options = Array.Empty<Control>();
    public (string Name, Func<string[], bool> Keep)[] Filters;
    public Func<string[], Color?> Color;
    public int SortColumn = -1;
    public bool SortDescending, Sortable = true, Multi;
    public List<InsideAction> Actions = new();
    /// <summary>Double-click: true = load again (e.g. went into a folder).</summary>
    public Func<string[], bool> Open;
    public string Empty = "Nothing to show.";
    public string Hint;
    public int Timeout = 600;
    public bool NeedsAgent => Fetch == null;
}

internal sealed class InsideAction
{
    public string Text;
    /// <summary>Available without a selection (it may still use the selection, e.g. message selected users or everyone).</summary>
    public bool NoSelection;
    public bool Single;
    /// <summary>Every selected row must pass.</summary>
    public Func<string[], bool> When;
    /// <summary>Builds what to run (asking for input if needed); null = cancelled.</summary>
    public Func<List<string[]>, InsidePlan> Plan;
}

internal sealed class InsidePlan
{
    public string Confirm;
    public string Body;
    public string Secret;
    public string Document;
    public Dictionary<string, List<string>> Parameters = new();
    public int Timeout = 600;
    public bool Reload = true;
    public string Working;
    public Action<string> After;
}

/// <summary>Bad input in a view's options (shown in the status bar, nothing runs).</summary>
internal sealed class InsideInputException : Exception
{
    public InsideInputException(string message) : base(message) { }
}

/// <summary>
/// Inside the server (3.30.0): what's going on inside the OS, through the SSM agent. Sections across the top
/// (At a glance, Sessions, Services, Processes, Logs, Users, Scheduled jobs, Network, Disk space, Software, and
/// Windows extras); each section has one or more views (a table or text) with its own options and actions.
/// </summary>
internal sealed class InsidePage : FlowLayoutPanel
{
    public const int W = 620;
    private readonly InsideContext _ctx;
    private readonly FlowLayoutPanel _sections = new() { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 0, 0, 10) };
    private readonly Panel _body = new() { AutoSize = true, Margin = new Padding(0) };
    private readonly Label _waiting = new() { Text = "Reading the server ...", AutoSize = true, Tag = "muted" };
    private readonly List<(Button Button, Func<List<InsideView>> Build)> _defs = new();
    private readonly Dictionary<int, InsideTable> _tables = new();
    private bool? _windows;
    private int _current = -1;

    public InsidePage(InsideContext ctx)
    {
        _ctx = ctx;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        Margin = new Padding(0);
        Controls.Add(_sections);
        Controls.Add(_body);
        _body.Controls.Add(_waiting);
    }

    /// <summary>Called once the server's details are known (Windows or Linux decides the scripts).</summary>
    public void SetPlatform(bool windows)
    {
        if (_windows == windows) return;
        _windows = windows;
        _ctx.Windows = windows;
        _ctx.Runner.Windows = windows;
        _defs.Clear();
        _tables.Clear();
        _sections.Controls.Clear();
        AddSection("At a glance", Glance);
        AddSection("Sessions", Sessions);
        AddSection("Services", Services);
        AddSection("Processes", Processes);
        AddSection("Logs", Logs);
        AddSection("Users", Users);
        AddSection("Scheduled jobs", Jobs);
        AddSection("Network", Network);
        AddSection("Disk space", Disk);
        AddSection("Software", Software);
        if (windows) AddSection("Windows extras", Extras);
        ShowSection(0);
    }

    public void SetAvailable(bool agent)
    {
        bool was = _ctx.AgentAvailable;
        _ctx.AgentAvailable = agent;
        _ctx.Notify();
        if (agent && !was && _current >= 0 && _tables.TryGetValue(_current, out var t)) _ = t.LoadIfNeededAsync();
    }

    /// <summary>The page was shown (again): load the current view if it hasn't been.</summary>
    public void PageShown()
    {
        if (_current >= 0 && _tables.TryGetValue(_current, out var t)) _ = t.LoadIfNeededAsync();
    }

    private void AddSection(string title, Func<List<InsideView>> build)
    {
        int index = _defs.Count;
        var b = new Button { Text = title, AutoSize = true, MinimumSize = new Size(0, 28), Margin = new Padding(0, 0, 6, 6), Padding = new Padding(4, 0, 4, 0) };
        b.Click += (_, _) => ShowSection(index);
        _defs.Add((b, build));
        _sections.Controls.Add(b);
    }

    private void ShowSection(int index)
    {
        _current = index;
        for (int i = 0; i < _defs.Count; i++) _defs[i].Button.Tag = i == index ? "primary" : null;
        if (!_tables.TryGetValue(index, out var table))
        {
            table = new InsideTable(_ctx, _defs[index].Build());
            _tables[index] = table;
        }
        _body.SuspendLayout();
        _body.Controls.Clear();
        _body.Controls.Add(table);
        _body.ResumeLayout();
        Theme.Apply(_ctx.Owner, Theme.Current.IsDark);
        table.Restyle();
        _ = table.LoadIfNeededAsync();
    }

    private bool Win => _windows ?? true;
    private string ServerName => _ctx.ServerName;

    // ================================================================== sections

    private List<InsideView> Glance()
    {
        bool w = Win;
        var view = new InsideView
        {
            Title = "At a glance", Columns = new[] { "Item", "Value" }, Widths = new[] { 150, 450 }, Details = new string[] { null },
            Script = () => w ? GlanceWindows : GlanceLinux, Sortable = false,
            Color = r => r.Length > 2 && r[2] == "warn" ? Theme.Current.Warn : null,
            Post = (rows, started, ended) => Task.FromResult(rows.Select(r => r[0] == "CLOCK" ? Clock(r, started, ended) : r).ToList()),
        };
        view.Actions.Add(new InsideAction
        {
            Text = "Restart with a message ...", NoSelection = true,
            Plan = _ =>
            {
                var a = AskForm.Ask(_ctx.Owner, $"Restart {ServerName}",
                    "Restarts the operating system after a delay, warning everyone signed in. Cancel a pending restart stops it.",
                    new AskForm.Field { Label = "Minutes from now", Kind = AskForm.Kind.Number, Value = "5", Min = 0, Max = 1440 },
                    new AskForm.Field { Label = "Message to signed-in users (optional)", Value = "This server restarts soon for maintenance. Please save your work." });
                if (a == null) return null;
                int m = int.Parse(a[0]);
                return new InsidePlan
                {
                    Confirm = $"Restart {ServerName} in {m} minute(s)? Everyone signed in is disconnected and unsaved work is lost.",
                    Body = Restart(w, m, a[1].Length > 500 ? a[1][..500] : a[1]), Reload = false,
                };
            },
        });
        view.Actions.Add(new InsideAction { Text = "Cancel a pending restart", NoSelection = true, Plan = _ => new InsidePlan { Body = CancelRestart(w), Reload = false } });
        view.Actions.Add(new InsideAction
        {
            Text = "Update the SSM agent ...", NoSelection = true,
            Plan = _ => new InsidePlan
            {
                Confirm = $"Update {ServerName}'s SSM agent to the latest version? The agent restarts, so Systems Manager loses contact with the server for about a minute.",
                Document = "AWS-UpdateSSMAgent", Timeout = 900, Reload = false, Working = "Updating the SSM agent (this can take a few minutes) ...",
            },
        });
        return new List<InsideView> { view };
    }

    /// <summary>The server's clock against this PC's (the command ran between started and ended).</summary>
    private static string[] Clock(string[] row, DateTime started, DateTime ended)
    {
        if (!DateTime.TryParse(row[1], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var server))
            return new[] { "Clock", "unknown", "" };
        double ahead = (server - ended).TotalSeconds, behind = (started - server).TotalSeconds;
        if (ahead > 2) return new[] { "Clock", $"about {Seconds(ahead)} ahead of this PC", ahead > 60 ? "warn" : "" };
        if (behind > 2) return new[] { "Clock", $"about {Seconds(behind)} behind this PC", behind > 60 ? "warn" : "" };
        return new[] { "Clock", $"in step with this PC (within {Math.Max(1, (int)Math.Ceiling((ended - started).TotalSeconds))} s)", "" };
    }

    private static string Seconds(double s) => s < 120 ? $"{s:0} s" : s < 7200 ? $"{s / 60:0} min" : $"{s / 3600:0.#} h";

    private List<InsideView> Sessions()
    {
        bool w = Win;
        var view = new InsideView
        {
            Title = "Sessions", Columns = new[] { "User", "Session", "ID", "State", "Idle", "Signed in" }, Widths = new[] { 140, 110, 45, 95, 60, 170 },
            Details = new[] { "From" }, Script = () => w ? SessionsWindows : SessionsLinux, Multi = true,
            Empty = "Nobody is signed in.",
            Color = r => r[3] == "Disconnected" ? Theme.Current.Muted : null,
            Hint = w ? "Disconnected sessions keep their programs running and count towards Remote Desktop's limit of two administrators."
                     : "Terminal and SSH sessions (who).",
        };
        view.Actions.Add(new InsideAction
        {
            Text = "Sign out ...",
            Plan = rows => new InsidePlan
            {
                Confirm = $"Sign out {Users(rows)}? Programs they left running close, and unsaved work is lost.",
                Body = LogOff(w, rows),
            },
        });
        if (w) view.Actions.Add(new InsideAction { Text = "Disconnect", When = r => r[3] == "Active", Plan = rows => new InsidePlan { Body = Disconnect(rows) } });
        view.Actions.Add(new InsideAction
        {
            Text = "Send a message ...", NoSelection = true,
            Plan = rows =>
            {
                var a = AskForm.Ask(_ctx.Owner, "Send a message", rows.Count == 0 ? "To everyone signed in." : "To " + Users(rows) + ".",
                    new AskForm.Field { Label = "Message", Lines = 3 });
                return a == null || a[0].Trim().Length == 0 ? null : new InsidePlan { Body = Message(w, rows, a[0].Trim()), Reload = false };
            },
        });
        return new List<InsideView> { view };
    }

    private static string Users(List<string[]> rows) => string.Join(", ", rows.Select(r => r[0]).Distinct());

    private List<InsideView> Services()
    {
        bool w = Win;
        var view = new InsideView { Title = "Services", Script = () => w ? ServicesWindows : ServicesLinux, Multi = true };
        if (w)
        {
            view.Columns = new[] { "Service", "State", "Startup", "Account" };
            view.Widths = new[] { 250, 80, 140, 150 };
            view.Details = new[] { "Name", "Program", "Depends on", "Description" };
            view.Filters = new (string, Func<string[], bool>)[]
            {
                ("All services", _ => true), ("Running", r => r[1] == "Running"), ("Stopped", r => r[1] != "Running"),
                ("Automatic but not running", r => r[2].StartsWith("Automatic", StringComparison.Ordinal) && r[1] != "Running"),
            };
            view.Color = r => r[2] == "Automatic" && r[1] == "Stopped" ? Theme.Current.Warn : null;
            view.Actions.Add(new InsideAction { Text = "Start", When = r => r[1] != "Running", Plan = rows => new InsidePlan { Body = ServiceAction(true, rows, "Start", "Started.") } });
            view.Actions.Add(new InsideAction
            {
                Text = "Stop ...", When = r => r[1] == "Running",
                Plan = rows => new InsidePlan { Confirm = $"Stop {Names(rows)}? Services that depend on it stop too.", Body = ServiceAction(true, rows, "Stop", "Stopped.") },
            });
            view.Actions.Add(new InsideAction
            {
                Text = "Restart ...", When = r => r[1] == "Running",
                Plan = rows => new InsidePlan { Confirm = $"Restart {Names(rows)}? Services that depend on it restart too.", Body = ServiceAction(true, rows, "Restart", "Restarted.") },
            });
            view.Actions.Add(new InsideAction
            {
                Text = "Startup type ...",
                Plan = rows =>
                {
                    var choices = new[] { "Automatic", "Automatic (delayed start)", "Manual", "Disabled" };
                    var a = AskForm.Ask(_ctx.Owner, "Startup type", "For " + Names(rows) + ".",
                        new AskForm.Field { Label = "Start", Kind = AskForm.Kind.Choice, Choices = choices, Value = rows.Count == 1 && rows[0][2] == "Automatic (delayed)" ? choices[1] : choices.FirstOrDefault(c => c == rows[0][2]) ?? "Manual" });
                    if (a == null) return null;
                    string mode = a[0] switch { "Automatic" => "auto", "Automatic (delayed start)" => "delayed-auto", "Disabled" => "disabled", _ => "demand" };
                    return new InsidePlan { Body = ServiceStartup(rows, mode) };
                },
            });
        }
        else
        {
            view.Columns = new[] { "Service", "State", "Startup", "Description" };
            view.Widths = new[] { 210, 130, 90, 190 };
            view.Filters = new (string, Func<string[], bool>)[]
            {
                ("All services", _ => true), ("Running", r => r[1].Contains("running", StringComparison.Ordinal)),
                ("Failed", r => r[1].StartsWith("failed", StringComparison.Ordinal)),
                ("Enabled but not running", r => r[2] == "enabled" && !r[1].StartsWith("active", StringComparison.Ordinal)),
            };
            view.Color = r => r[1].StartsWith("failed", StringComparison.Ordinal) ? Theme.Current.Bad : null;
            bool active(string[] r) => r[1].StartsWith("active", StringComparison.Ordinal) || r[1].StartsWith("activating", StringComparison.Ordinal);
            view.Actions.Add(new InsideAction { Text = "Start", When = r => !active(r), Plan = rows => new InsidePlan { Body = ServiceAction(false, rows, "start", "Started.") } });
            view.Actions.Add(new InsideAction
            {
                Text = "Stop ...", When = active,
                Plan = rows => new InsidePlan { Confirm = $"Stop {Names(rows)}?", Body = ServiceAction(false, rows, "stop", "Stopped.") },
            });
            view.Actions.Add(new InsideAction
            {
                Text = "Restart ...",
                Plan = rows => new InsidePlan { Confirm = $"Restart {Names(rows)}?", Body = ServiceAction(false, rows, "restart", "Restarted.") },
            });
            view.Actions.Add(new InsideAction { Text = "Enable", When = r => r[2] == "disabled", Plan = rows => new InsidePlan { Body = ServiceAction(false, rows, "enable", "Enabled and started.") } });
            view.Actions.Add(new InsideAction
            {
                Text = "Disable ...", When = r => r[2] == "enabled",
                Plan = rows => new InsidePlan { Confirm = $"Disable {Names(rows)}? It stops now and doesn't start at boot.", Body = ServiceAction(false, rows, "disable", "Disabled and stopped.") },
            });
            view.Actions.Add(new InsideAction { Text = "Show status", Plan = rows => new InsidePlan { Body = ServiceStatus(rows), Reload = false } });
        }
        return new List<InsideView> { view };
    }

    private static string Names(List<string[]> rows) => rows.Count == 1 ? rows[0][0] : $"{rows.Count} services ({string.Join(", ", rows.Take(3).Select(r => r[0]))}{(rows.Count > 3 ? ", ..." : "")})";

    private List<InsideView> Processes()
    {
        bool w = Win;
        var view = new InsideView
        {
            Title = "Processes", Columns = new[] { "Program", "PID", "CPU %", "Memory (MB)", "User" }, Widths = new[] { 170, 60, 60, 90, 240 },
            Details = w ? new[] { "Path", "Command line", "Started", "Services", "Threads", "Handles" } : new[] { "Program", "Command line", "Started" },
            Script = () => w ? ProcessesWindows : ProcessesLinux, Multi = true, SortColumn = 2, SortDescending = true,
            Hint = "CPU % is a snapshot from when the list was read; Refresh to read it again.",
        };
        view.Actions.Add(new InsideAction
        {
            Text = "End process ...",
            Plan = rows => new InsidePlan
            {
                Confirm = $"End {(rows.Count == 1 ? $"{rows[0][0]} (PID {rows[0][1]})" : $"{rows.Count} processes")}? Unsaved work in it is lost." +
                          (rows.Any(r => r[0] is "lsass" or "csrss" or "wininit" or "winlogon" or "services" or "smss" or "systemd" or "init") ? " Ending this one can crash or restart the server." : ""),
                Body = EndProcesses(w, rows),
            },
        });
        return new List<InsideView> { view };
    }

    private List<InsideView> Logs()
    {
        bool w = Win;
        var log = new ComboBox { Width = 210, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0, 0, 6, 0) };
        log.Items.AddRange(w
            ? new object[] { "System and Application", "System", "Application", "Security", "Setup", "Microsoft-Windows-TerminalServices-LocalSessionManager/Operational", "Microsoft-Windows-TaskScheduler/Operational" }
            : new object[] { "Everything", "Kernel", "Sign-ins" });
        log.SelectedIndex = 0;
        var level = Choice(165, "Errors and warnings", "Errors only", "Everything");
        var time = Choice(110, "Last hour", "Last 6 hours", "Last 24 hours", "Last 7 days", "Last 30 days");
        time.SelectedIndex = 2;
        var find = new TextBox { Width = 120, PlaceholderText = "Containing", Margin = new Padding(0, 0, 6, 0) };
        int Hours() => time.SelectedIndex switch { 0 => 1, 1 => 6, 3 => 168, 4 => 720, _ => 24 };

        var events = new InsideView
        {
            Title = w ? "Event log" : "System journal", Columns = new[] { "Time", "Level", "Source", "ID", "Message" }, Widths = new[] { 125, 80, 140, 50, 225 },
            Details = new[] { "Log", "Message" }, Options = new Control[] { log, level, time, find }, SortColumn = 0, SortDescending = true,
            Script = () =>
            {
                string src = log.Text.Trim();
                if (src.Length == 0) throw new InsideInputException(w ? "Choose or type a log name." : "Choose a source, or type a service name.");
                if (w)
                {
                    string logs = src == "System and Application" ? "System|Application" : src;
                    string levels = level.SelectedIndex switch { 0 => "1,2,3", 1 => "1,2", _ => "" };
                    return EventsWindows(logs, levels, Hours(), find.Text.Trim());
                }
                return JournalLinux(src, level.SelectedIndex switch { 0 => "warning", 1 => "err", _ => "all" }, Hours(), find.Text.Trim());
            },
            Parse = w ? null : ParseJournal,
            Color = r => r[1] is "Error" or "Critical" or "Audit failure" ? Theme.Current.Bad : r[1] == "Warning" ? Theme.Current.Warn : null,
            Empty = "No events match.",
            Hint = w ? "Up to 500 events, newest first. The Security log ignores the level (audit events have none)."
                     : "Up to 500 entries per level, newest first. Type a service name (e.g. sshd) in the first box to see only its entries.",
        };

        var path = new TextBox { Width = 380, Margin = new Padding(0, 0, 6, 0),
            Text = w ? @"C:\ProgramData\Amazon\SSM\Logs\amazon-ssm-agent.log" : "/var/log/amazon/ssm/amazon-ssm-agent.log" };
        var lines = new NumericUpDown { Minimum = 10, Maximum = 5000, Value = 200, Width = 70, Margin = new Padding(0, 0, 6, 0) };
        var tail = new InsideView
        {
            Title = "End of a log file", Options = new Control[] { path, lines }, AutoLoad = false, LoadText = "Show",
            Script = () => path.Text.Trim().Length == 0 ? throw new InsideInputException("Type the path of a log file.") : TailFile(w, path.Text.Trim(), (int)lines.Value),
            Hint = "The last lines of any text file on the server.",
        };
        return new List<InsideView> { events, tail };
    }

    /// <summary>Journal lines (short-iso, or syslog files) prefixed E/W/I; an entry seen at a stricter level isn't repeated.</summary>
    private static List<string[]> ParseJournal(List<string> lines)
    {
        var seen = new HashSet<string>();
        var rows = new List<string[]>();
        var iso = new System.Text.RegularExpressions.Regex(@"^(\d{4}-\d\d-\d\dT[\d:]+)\S*\s+\S+\s+([^:\[\s]+)(?:\[\d+\])?:\s?(.*)$");
        var sys = new System.Text.RegularExpressions.Regex(@"^(\w{3}\s+\d+\s[\d:]+)\s+\S+\s+([^:\[\s]+)(?:\[\d+\])?:\s?(.*)$");
        foreach (var l in lines)
        {
            if (l.Length < 3 || l[1] != '\t') continue;
            string text = l[2..];
            if (!seen.Add(text)) continue;
            string level = l[0] switch { 'E' => "Error", 'W' => "Warning", _ => "Information" };
            var m = iso.Match(text);
            if (!m.Success) m = sys.Match(text);
            rows.Add(m.Success
                ? new[] { m.Groups[1].Value.Replace('T', ' '), level, m.Groups[2].Value, "", m.Groups[3].Value, "journal", m.Groups[3].Value }
                : new[] { "", level, "", "", text, "journal", text });
        }
        return rows;
    }

    private List<InsideView> Users()
    {
        bool w = Win;
        var views = new List<InsideView>();
        var users = new InsideView { Title = "Local users", Script = () => w ? UsersWindows : UsersLinux, Multi = true };
        if (w)
        {
            users.Columns = new[] { "User", "Enabled", "Locked", "Last sign-in", "Password set", "Admin", "RDP" };
            users.Widths = new[] { 140, 60, 60, 115, 115, 55, 55 };
            users.Details = new[] { "Full name", "Description", "Password expires", "SID" };
            users.Color = r => r[2] == "Locked" ? Theme.Current.Warn : r[1] == "No" ? Theme.Current.Muted : null;
            users.Hint = "Admin = in Administrators; RDP = in Remote Desktop Users (Administrators can use Remote Desktop anyway).";
        }
        else
        {
            users.Columns = new[] { "User", "Can sign in", "Locked", "Last sign-in", "Password set", "Sudo" };
            users.Widths = new[] { 140, 80, 90, 170, 90, 50 };
            users.Details = new[] { "UID", "Groups", "Home", "Shell", "Name" };
            users.Color = r => r[2] == "Locked" ? Theme.Current.Warn : r[1] == "No" ? Theme.Current.Muted : null;
            users.Hint = "root and users with an ID of 1000 or more. Sudo = in the sudo (Ubuntu) or wheel group.";
        }
        users.Actions.Add(new InsideAction { Text = "Reset password ...", Single = true, Plan = rows => ResetPasswordPlan(rows[0][0]) });
        if (w)
        {
            users.Actions.Add(new InsideAction { Text = "Unlock", When = r => r[2] == "Locked", Plan = rows => new InsidePlan { Body = UserUnlock(rows) } });
            users.Actions.Add(new InsideAction { Text = "Enable", When = r => r[1] == "No", Plan = rows => new InsidePlan { Body = UserEnable(true, rows, true) } });
            users.Actions.Add(new InsideAction
            {
                Text = "Disable ...", When = r => r[1] == "Yes",
                Plan = rows => new InsidePlan { Confirm = $"Disable {Users(rows)}? It can't sign in until it's enabled again.", Body = UserEnable(true, rows, false) },
            });
            users.Actions.Add(new InsideAction { Text = "Add to Administrators", When = r => r[5] != "Yes", Plan = rows => new InsidePlan { Body = UserGroup(true, rows, true, true) } });
            users.Actions.Add(new InsideAction
            {
                Text = "Remove from Administrators ...", When = r => r[5] == "Yes",
                Plan = rows => new InsidePlan { Confirm = $"Remove {Users(rows)} from Administrators?", Body = UserGroup(true, rows, true, false) },
            });
            users.Actions.Add(new InsideAction { Text = "Add to Remote Desktop Users", When = r => r[6] != "Yes", Plan = rows => new InsidePlan { Body = UserGroup(true, rows, false, true) } });
            users.Actions.Add(new InsideAction
            {
                Text = "Remove from Remote Desktop Users ...", When = r => r[6] == "Yes",
                Plan = rows => new InsidePlan { Confirm = $"Remove {Users(rows)} from Remote Desktop Users?", Body = UserGroup(true, rows, false, false) },
            });
        }
        else
        {
            users.Actions.Add(new InsideAction
            {
                Text = "Lock ...", When = r => r[2] != "Locked",
                Plan = rows => new InsidePlan { Confirm = $"Lock {Users(rows)}? Password sign-in stops working (SSH keys may still work).", Body = UserEnable(false, rows, false) },
            });
            users.Actions.Add(new InsideAction { Text = "Unlock", When = r => r[2] == "Locked", Plan = rows => new InsidePlan { Body = UserEnable(false, rows, true) } });
            users.Actions.Add(new InsideAction { Text = "Add to sudo group", When = r => r[5] != "Yes", Plan = rows => new InsidePlan { Body = UserGroup(false, rows, true, true) } });
            users.Actions.Add(new InsideAction
            {
                Text = "Remove from sudo group ...", When = r => r[5] == "Yes",
                Plan = rows => new InsidePlan { Confirm = $"Remove {Users(rows)} from the sudo group?", Body = UserGroup(false, rows, true, false) },
            });
            users.Actions.Add(new InsideAction { Text = "Show SSH keys", Single = true, Plan = rows => new InsidePlan { Body = SshKeys(rows[0][0]), Reload = false } });
        }
        users.Actions.Add(new InsideAction { Text = "Create user ...", NoSelection = true, Plan = _ => CreateUserPlan() });
        views.Add(users);

        if (w)
        {
            var groups = new InsideView
            {
                Title = "Administrators and Remote Desktop Users", Columns = new[] { "Group", "Member", "Type" }, Widths = new[] { 170, 280, 170 },
                Details = new string[] { null, null }, Script = () => GroupsWindows, Multi = true,
                Color = r => r[2].StartsWith("Unknown", StringComparison.Ordinal) ? Theme.Current.Warn : null,
                Hint = "Domain members are shown as the server's group lists them; nested domain groups aren't expanded.",
            };
            groups.Actions.Add(new InsideAction
            {
                Text = "Add member ...", NoSelection = true,
                Plan = _ =>
                {
                    var a = AskForm.Ask(_ctx.Owner, "Add a member", null,
                        new AskForm.Field { Label = "Group", Kind = AskForm.Kind.Choice, Choices = new[] { "Administrators", "Remote Desktop Users" }, Value = "Remote Desktop Users" },
                        new AskForm.Field { Label = "User or group", Hint = @"DOMAIN\user, user@domain.com, DOMAIN\group, or a local user's name" });
                    if (a == null || a[1].Trim().Length == 0) return null;
                    return new InsidePlan { Body = GroupAdd(a[0] == "Administrators" ? "S-1-5-32-544" : "S-1-5-32-555", a[1].Trim()) };
                },
            });
            groups.Actions.Add(new InsideAction
            {
                Text = "Remove ...",
                Plan = rows => new InsidePlan { Confirm = $"Remove {string.Join(", ", rows.Select(r => $"{r[1]} from {r[0]}"))}?", Body = GroupRemove(rows) },
            });
            views.Add(groups);
        }
        return views;
    }

    private InsidePlan ResetPasswordPlan(string user)
    {
        bool w = Win;
        var fields = new List<AskForm.Field>
        {
            new() { Label = "New password", Kind = AskForm.Kind.Password },
            new() { Label = "Type it again", Kind = AskForm.Kind.Password },
            new() { Label = w ? "Unlock and enable the account too" : "Unlock the account too", Kind = AskForm.Kind.Check, Value = "1" },
        };
        if (w) fields.Add(new AskForm.Field { Label = $@"Use it for this server's sign-in (.\{user})", Kind = AskForm.Kind.Check });
        var a = AskForm.Ask(_ctx.Owner, $"Reset the password of {user}",
            "The password is sent encrypted with a one-off key made on the server, so it doesn't appear in the Run Command history.",
            fields.ToArray(), v => v[0].Length == 0 ? "Type the new password." : v[0] != v[1] ? "The two passwords don't match." : null);
        if (a == null) return null;
        string password = a[0];
        bool useIt = w && a[3] == "1";
        return new InsidePlan
        {
            Secret = password, Body = ResetPassword(w, user, a[2] == "1"), Working = $"Changing {user}'s password ...",
            After = _ =>
            {
                if (!useIt) return;
                ServerSignIn.Set(_ctx.Settings, _ctx.InstanceId, @".\" + user, password);
                SignInChanged?.Invoke();
            },
        };
    }

    private InsidePlan CreateUserPlan()
    {
        bool w = Win;
        var fields = new List<AskForm.Field>
        {
            new() { Label = "User name" },
            new() { Label = "Full name (optional)" },
            new() { Label = w ? "Password" : "Password (optional: leave empty for SSH keys only)", Kind = AskForm.Kind.Password },
            new() { Label = "Type it again", Kind = AskForm.Kind.Password },
            new() { Label = w ? "Add to Administrators" : "Add to the sudo group", Kind = AskForm.Kind.Check },
        };
        if (w) fields.Add(new AskForm.Field { Label = "Add to Remote Desktop Users", Kind = AskForm.Kind.Check, Value = "1" });
        var a = AskForm.Ask(_ctx.Owner, "Create a local user", null, fields.ToArray(), v =>
            v[0].Trim().Length == 0 ? "Type the user name." :
            w && v[2].Length == 0 ? "Type a password." :
            v[2] != v[3] ? "The two passwords don't match." : null);
        if (a == null) return null;
        bool hasPassword = a[2].Length > 0;
        return new InsidePlan
        {
            Secret = hasPassword ? a[2] : null,
            Body = CreateUser(w, a[0].Trim(), a[1].Trim(), a[4] == "1", w && a[5] == "1", hasPassword),
            Working = $"Creating {a[0].Trim()} ...",
        };
    }

    /// <summary>A password was saved as this server's sign-in (the Server window updates its Overview).</summary>
    public event Action SignInChanged;

    private List<InsideView> Jobs()
    {
        bool w = Win;
        var all = new ThemedCheckBox { Text = "Include Windows's own tasks", AutoSize = true, Margin = new Padding(0, 4, 8, 0) };
        var view = new InsideView { Title = "Scheduled jobs", Multi = true };
        if (w)
        {
            view.Script = () => TasksWindows(all.Checked);
            view.Options = new Control[] { all };
            view.Columns = new[] { "Task", "State", "Last run", "Result", "Next run" };
            view.Widths = new[] { 210, 70, 115, 90, 115 };
            view.Details = new[] { "Folder", "Runs", "As", "Author", "Description" };
            view.Color = r => r[3] is "" or "OK" or "Running" or "Not run yet" ? (r[1] == "Disabled" ? Theme.Current.Muted : null) : Theme.Current.Warn;
            view.Hint = "Task Scheduler. A result other than OK is the task's exit code.";
            view.Actions.Add(new InsideAction { Text = "Run now", When = r => r[1] != "Disabled", Plan = rows => new InsidePlan { Body = TaskAction(true, rows, "Start", "Started.") } });
            view.Actions.Add(new InsideAction { Text = "End", When = r => r[1] == "Running", Plan = rows => new InsidePlan { Body = TaskAction(true, rows, "Stop", "Ended.") } });
            view.Actions.Add(new InsideAction { Text = "Enable", When = r => r[1] == "Disabled", Plan = rows => new InsidePlan { Body = TaskAction(true, rows, "Enable", "Enabled.") } });
            view.Actions.Add(new InsideAction
            {
                Text = "Disable ...", When = r => r[1] != "Disabled",
                Plan = rows => new InsidePlan { Confirm = $"Disable {Users(rows)}? It doesn't run again until it's enabled.", Body = TaskAction(true, rows, "Disable", "Disabled.") },
            });
            all.CheckedChanged += async (_, _) => { if (_tables.TryGetValue(_current, out var t)) await t.LoadAsync(); };
        }
        else
        {
            view.Script = () => TasksLinux;
            view.Columns = new[] { "Job", "State", "Last run", "Result", "Next run or schedule" };
            view.Widths = new[] { 210, 70, 115, 80, 135 };
            view.Details = new[] { "Kind", "Runs", "As" };
            view.Color = r => r[3].StartsWith("Failed", StringComparison.Ordinal) ? Theme.Current.Bad : r[1] == "disabled" ? Theme.Current.Muted : null;
            view.Hint = "systemd timers can be run, enabled and disabled here; cron jobs are listed for reference.";
            bool timer(string[] r) => r[5] == "systemd timer";
            view.Actions.Add(new InsideAction { Text = "Run now", When = timer, Plan = rows => new InsidePlan { Body = TaskAction(false, rows, "run", "Started.") } });
            view.Actions.Add(new InsideAction { Text = "Enable", When = r => timer(r) && r[1] != "enabled", Plan = rows => new InsidePlan { Body = TaskAction(false, rows, "enable", "Enabled.") } });
            view.Actions.Add(new InsideAction
            {
                Text = "Disable ...", When = r => timer(r) && r[1] == "enabled",
                Plan = rows => new InsidePlan { Confirm = $"Disable {Users(rows)}?", Body = TaskAction(false, rows, "disable", "Disabled.") },
            });
        }
        return new List<InsideView> { view };
    }

    private List<InsideView> Network()
    {
        bool w = Win;
        var views = new List<InsideView>
        {
            new()
            {
                Title = "Listening ports", Columns = new[] { "Protocol", "Port", "Address", "Program", "Security groups allow" }, Widths = new[] { 60, 55, 130, 130, 245 },
                Details = new[] { "Process ID", "Services" }, Script = () => w ? ListeningWindows : ListeningLinux, SortColumn = 1,
                Post = (rows, _, _) => ListeningAsync(rows),
                Color = r => r[4].StartsWith("Anyone", StringComparison.Ordinal) ? Theme.Current.Warn : null,
                Hint = "What the security groups let in from the network. Switchboard's own connections go through Session Manager and don't need any rule.",
            },
            new()
            {
                Title = "Active connections", Columns = new[] { "Local", "Remote", "Program", "PID" }, Widths = new[] { 170, 200, 180, 60 },
                Details = new[] { "Services" }, Script = () => w ? ConnectionsWindows : ConnectionsLinux, SortColumn = 1,
            },
        };

        if (w)
        {
            var fw = new InsideView
            {
                Title = "Firewall", Columns = new[] { "Rule", "On", "Action", "Protocol", "Ports", "From" }, Widths = new[] { 230, 40, 55, 60, 80, 155 },
                Details = new[] { "Direction", "Group", "Program", "Service", "Profiles", "Description", null }, Script = () => FirewallWindows, Multi = true, SortColumn = 0,
                Filters = new (string, Func<string[], bool>)[]
                {
                    ("Inbound rules that are on", r => r[6] == "In" && r[1] == "Yes"), ("All inbound rules", r => r[6] == "In"),
                    ("Outbound rules", r => r[6] == "Out"), ("Every rule", _ => true),
                },
                Color = r => r[1] == "No" ? Theme.Current.Muted : r[2] == "Block" ? Theme.Current.Warn : null,
            };
            fw.Actions.Add(new InsideAction { Text = "Turn on", When = r => r[1] == "No", Plan = rows => new InsidePlan { Body = FirewallToggle(rows, true) } });
            fw.Actions.Add(new InsideAction
            {
                Text = "Turn off ...", When = r => r[1] == "Yes",
                Plan = rows => new InsidePlan
                {
                    Confirm = $"Turn off {Users(rows)}? " + (rows.Any(r => r[2] == "Allow") ? "Traffic it allows is blocked from now on." : "Traffic it blocks is let through from now on."),
                    Body = FirewallToggle(rows, false),
                },
            });
            views.Add(fw);
        }
        else views.Add(new InsideView { Title = "Firewall", Script = () => FirewallLinux, Hint = "ufw, firewalld, nftables or iptables, whichever is in use." });

        views.Add(new InsideView
        {
            Title = "Security group rules (AWS)", Columns = new[] { "Direction", "Ports", "From or to", "Group", "Description" }, Widths = new[] { 70, 150, 170, 120, 110 },
            Details = new string[] { null }, Fetch = SecurityRowsAsync,
            Filters = new (string, Func<string[], bool>)[] { ("All rules", _ => true), ("Inbound", r => r[0] == "Inbound"), ("Outbound", r => r[0] == "Outbound") },
            Color = r => r[5] == "danger" ? Theme.Current.Bad : null,
            Hint = "Read from AWS, so this works even when the SSM agent doesn't. Red: a risky port (or everything) open to the whole internet. Change rules in the AWS console.",
        });
        views.Add(new InsideView { Title = "IP settings", Script = () => IpSettings(w) });
        views.Add(new InsideView { Title = "Routes", Script = () => Routes(w) });
        views.Add(new InsideView { Title = "Hosts file", Script = () => Hosts(w) });

        var host = new TextBox { Width = 230, PlaceholderText = "Host name or IP address", Margin = new Padding(0, 0, 6, 0) };
        var port = new TextBox { Width = 70, PlaceholderText = "Port", Margin = new Padding(0, 0, 6, 0) };
        views.Add(new InsideView
        {
            Title = "Test a connection", Options = new Control[] { host, port }, AutoLoad = false, LoadText = "Test",
            Script = () =>
            {
                string h = host.Text.Trim();
                if (h.Length == 0) throw new InsideInputException("Type a host name or IP address to test.");
                int p = 0;
                if (port.Text.Trim().Length > 0 && (!int.TryParse(port.Text.Trim(), out p) || p < 1 || p > 65535))
                    throw new InsideInputException("The port must be a number from 1 to 65535.");
                return TestConnection(w, h, p);
            },
            Hint = "From the server: looks the name up, then tries the TCP port (or pings it without a port).",
        });
        return views;
    }

    /// <summary>Listening ports: one row per program and port (IPv4 and IPv6 merged), plus what the security groups allow.</summary>
    private async Task<List<string[]>> ListeningAsync(List<string[]> rows)
    {
        List<SgRule> rules = null;
        string rulesError = null;
        try { rules = await _ctx.RulesAsync(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { rulesError = "(couldn't read the security groups: " + Aws.Friendly(ex) + ")"; }

        var merged = rows.GroupBy(r => (r[0], r[1], r[4])).Select(g =>
        {
            var first = g.First();
            string addresses = string.Join(", ", g.Select(r => r[2]).Where(a => a.Length > 0).Distinct());
            bool local = g.All(r => IsLoopback(r[2]));
            string allow;
            if (local) allow = "Only this server (loopback)";
            else if (rules == null) allow = rulesError;
            else if (!int.TryParse(first[1], out int port)) allow = "";
            else
            {
                var who = rules.Where(r => r.Inbound && r.Covers(first[0].ToLowerInvariant(), port)).ToList();
                allow = who.Count == 0 ? "Nobody (no inbound rule)"
                    : string.Join(", ", who.OrderByDescending(r => r.World).Select(r => r.World ? "Anyone (internet)" : r.Who).Distinct());
            }
            return new[] { first[0], first[1], addresses, first[3], allow, first[4], first.Length > 5 ? first[5] : "" };
        });
        return merged.ToList();
    }

    private static bool IsLoopback(string address)
    {
        string a = address.Trim('[', ']');
        int pct = a.IndexOf('%');
        if (pct >= 0) a = a[..pct];
        return a.StartsWith("127.", StringComparison.Ordinal) || a == "::1" || a == "localhost";
    }

    private async Task<(List<string[]> Rows, string Summary)> SecurityRowsAsync(CancellationToken ct)
    {
        var rules = await _ctx.RulesAsync();
        var rows = rules.Select(r => new[]
        {
            r.Inbound ? "Inbound" : "Outbound", r.Ports, r.Who, r.Group, r.Description, r.Dangerous ? "danger" : "",
        }).ToList();
        int groups = rules.Select(r => r.Group).Distinct().Count();
        int danger = rules.Count(r => r.Dangerous);
        string summary = $"{rules.Count(r => r.Inbound)} inbound and {rules.Count(r => !r.Inbound)} outbound rules in {groups} security group(s)." +
                         (danger > 0 ? $" {danger} open a risky port to the whole internet." : "");
        return (rows, summary);
    }

    private List<InsideView> Disk()
    {
        bool w = Win;
        var path = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0, 0, 6, 0), Text = w ? @"C:\" : "/" };
        path.Items.AddRange(w ? new object[] { @"C:\", @"C:\Windows", @"C:\Users", @"C:\ProgramData", @"C:\Program Files" } : new object[] { "/", "/var", "/var/log", "/home", "/usr", "/opt", "/tmp" });
        var up = new Button { Text = "Up", AutoSize = true, MinimumSize = new Size(50, 28), Margin = new Padding(0, 0, 6, 0) };
        InsideView folders = null;
        folders = new InsideView
        {
            Title = "Biggest folders", Options = new Control[] { path, up }, AutoLoad = false, LoadText = "Measure",
            Columns = w ? new[] { "Folder", "Size (MB)", "Files" } : new[] { "Folder", "Size (MB)" }, Widths = w ? new[] { 380, 110, 110 } : new[] { 470, 130 },
            Details = w ? new[] { "Path" } : new[] { null, "Path" }, SortColumn = 1, SortDescending = true, Timeout = 1800,
            Script = () => path.Text.Trim().Length == 0 ? throw new InsideInputException("Type a folder.") : w ? FoldersWindows(path.Text.Trim()) : FoldersLinux(path.Text.Trim()),
            Open = r => { string p = r[3]; if (p.Length == 0) return false; path.Text = p; return true; },
            Hint = "Double-click a folder to look inside it. Measuring a whole drive can take a few minutes." + (w ? "" : " Stays on one file system (du -x)."),
        };
        up.Click += async (_, _) =>
        {
            string p = path.Text.Trim();
            string parent = w ? (Path.GetDirectoryName(p.TrimEnd('\\') + (p.EndsWith(':') ? "\\" : "")) ?? p) : LinuxParent(p);
            if (w && parent.Length == 2 && parent[1] == ':') parent += "\\";
            if (string.IsNullOrEmpty(parent) || parent == p) return;
            path.Text = parent;
            if (_tables.TryGetValue(_current, out var t)) await t.LoadAsync();
        };

        var cleanup = new InsideView
        {
            Title = "Clean-up", Columns = new[] { "Item", "Size (MB)", "What it is" }, Widths = new[] { 230, 70, 320 }, Details = new string[] { null },
            Script = () => w ? CleanupCheckWindows : CleanupCheckLinux, AutoLoad = false, LoadText = "Check", Multi = true, Sortable = false, Timeout = 900,
            Hint = "Check measures what each item would free; nothing is deleted until you choose items and Clean up.",
        };
        cleanup.Actions.Add(new InsideAction
        {
            Text = "Clean up ...",
            Plan = rows => new InsidePlan
            {
                Confirm = "Clean up " + string.Join(", ", rows.Select(r => r[0])) + "? The files are deleted and can't be recovered.",
                Body = Clean(w, rows), Timeout = rows.Any(r => r[^1] is "cbs" or "kernels") ? 3600 : 1800, Reload = false,
                Working = "Cleaning up (this can take a while) ...",
            },
        });
        return new List<InsideView> { folders, cleanup };
    }

    private static string LinuxParent(string p)
    {
        p = p.TrimEnd('/');
        int i = p.LastIndexOf('/');
        return i <= 0 ? "/" : p[..i];
    }

    private List<InsideView> Software()
    {
        bool w = Win;
        if (!w)
            return new List<InsideView>
            {
                new()
                {
                    Title = "Packages", Columns = new[] { "Package", "Version", "Arch", "Size (MB)", "Installed" }, Widths = new[] { 200, 190, 70, 70, 90 },
                    Script = () => PackagesLinux, SortColumn = 0, Hint = "Installed packages (dpkg or rpm). Pending updates are on the Patches and agent page.",
                },
            };
        return new List<InsideView>
        {
            new()
            {
                Title = "Programs", Columns = new[] { "Program", "Version", "Publisher", "Installed" }, Widths = new[] { 270, 110, 150, 90 },
                Details = new[] { "Size (MB)", "Folder", "Uninstall command" }, Script = () => ProgramsWindows, SortColumn = 0,
                Hint = "Programs installed for the whole computer (as Apps and features lists them).",
            },
            new()
            {
                Title = "Roles and features", Columns = new[] { "Role or feature", "Name", "Type" }, Widths = new[] { 330, 190, 100 },
                Script = () => FeaturesWindows, Sortable = false,
            },
            new()
            {
                Title = "Update history", Columns = new[] { "Date", "Update", "Result" }, Widths = new[] { 115, 395, 110 },
                Details = new[] { "Description" }, Script = () => UpdatesWindows, SortColumn = 0, SortDescending = true,
                Color = r => r[2].Contains("Failed", StringComparison.Ordinal) ? Theme.Current.Bad : null,
                Hint = "The last 300 Windows Update installs. Pending updates are on the Patches and agent page.",
            },
        };
    }

    private List<InsideView> Extras()
    {
        var iis = new InsideView
        {
            Title = "IIS sites and app pools", Columns = new[] { "Kind", "Name", "State", "Bindings or .NET version" }, Widths = new[] { 70, 170, 70, 310 },
            Details = new[] { "Folder", "App pool" }, Script = () => IisWindows, Multi = true,
            Color = r => r[2] == "Stopped" ? Theme.Current.Warn : null,
        };
        iis.Actions.Add(new InsideAction { Text = "Start", When = r => r[2] != "Started", Plan = rows => new InsidePlan { Body = IisAction(rows, "Start", "Started.") } });
        iis.Actions.Add(new InsideAction
        {
            Text = "Stop ...", When = r => r[2] == "Started",
            Plan = rows => new InsidePlan { Confirm = $"Stop {string.Join(", ", rows.Select(r => r[1]))}? Its websites stop answering.", Body = IisAction(rows, "Stop", "Stopped.") },
        });
        iis.Actions.Add(new InsideAction { Text = "Recycle", When = r => r[0] == "App pool" && r[2] == "Started", Plan = rows => new InsidePlan { Body = IisAction(rows, "Recycle", "Recycled.") } });

        var files = new InsideView
        {
            Title = "Open files", Columns = new[] { "File", "User", "From" }, Widths = new[] { 320, 150, 150 }, Details = new string[] { null },
            Script = () => OpenFilesWindows, Multi = true, Empty = "Nobody has a file open on this server's shares.",
        };
        files.Actions.Add(new InsideAction
        {
            Text = "Close ...",
            Plan = rows => new InsidePlan { Confirm = $"Close {rows.Count} open file(s)? Whoever has them open may lose unsaved changes.", Body = CloseFiles(rows) },
        });

        return new List<InsideView>
        {
            new()
            {
                Title = "Certificates", Columns = new[] { "Certificate", "Expires", "Days left", "Issued by", "Store" }, Widths = new[] { 190, 110, 70, 160, 90 },
                Details = new[] { "Subject", "Names", "Thumbprint", "Private key", "Valid from" }, Script = () => CertificatesWindows, SortColumn = 2,
                Color = r => int.TryParse(r[2], out int d) ? d < 0 ? Theme.Current.Bad : d < 30 ? Theme.Current.Warn : null : null,
                Hint = "The computer's Personal, Remote Desktop and Web Hosting stores. Red: expired; amber: expires within 30 days.",
            },
            iis,
            new()
            {
                Title = "Shares", Columns = new[] { "Share", "Path", "Users", "Description" }, Widths = new[] { 140, 230, 60, 190 }, Details = new string[] { null },
                Script = () => SharesWindows,
                Filters = new (string, Func<string[], bool>)[] { ("Hide Windows's own shares", r => r[4] != "Windows"), ("All shares", _ => true) },
            },
            files,
            new() { Title = "Domain trust", Script = () => TrustWindows, Hint = "Checks this server's secure channel with its domain (\"the trust relationship failed\")." },
        };
    }

    private static ComboBox Choice(int width, params string[] items)
    {
        var c = new ComboBox { Width = width, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 6, 0) };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }
}

/// <summary>One section: a view chooser and options, the table (or text), details, actions and their output.</summary>
internal sealed class InsideTable : FlowLayoutPanel
{
    private const int W = InsidePage.W;
    private readonly InsideContext _ctx;
    private readonly List<InsideView> _views;
    private InsideView _view;
    private readonly Dictionary<InsideView, State> _states = new();

    private sealed class State
    {
        public List<string[]> Rows = new();
        public string Summary = "", Errors = "", Text = "";
        public bool Loaded;
        public int SortColumn;
        public bool Descending;
        public int Filter;
    }

    private readonly ComboBox _chooser = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250, Margin = new Padding(0, 0, 10, 0) };
    private readonly FlowLayoutPanel _top = new() { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 0, 0, 2) };
    private readonly Button _load = new() { AutoSize = true, MinimumSize = new Size(90, 28), Margin = new Padding(0) };
    private readonly FlowLayoutPanel _filterRow = new() { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
    private readonly TextBox _filter = new() { Width = 200, PlaceholderText = "Filter", Margin = new Padding(0, 0, 8, 0) };
    private readonly ComboBox _show = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(0, 0, 8, 0) };
    private readonly Label _count = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(0, 5, 0, 0) };
    private readonly Label _summary = new() { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(W, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly ThemedListView _list = new() { Width = W, Height = 340, View = View.Details, FullRowSelect = true, HideSelection = false, Margin = new Padding(0) };
    private readonly TextBox _text = Readout(340);
    private readonly TextBox _details = Readout(72);
    private readonly Label _hint = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(W, 0), Margin = new Padding(0, 4, 0, 0) };
    private readonly FlowLayoutPanel _actions = new() { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _outputHeading = new() { Text = "Result", AutoSize = true, Margin = new Padding(0, 8, 0, 2), Visible = false };
    private readonly TextBox _output = Readout(110);
    private readonly List<(Button Button, InsideAction Action)> _buttons = new();

    public InsideTable(InsideContext ctx, List<InsideView> views)
    {
        _ctx = ctx;
        _views = views;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        Margin = new Padding(0);
        _text.Font = _output.Font = new Font("Consolas", 9F);
        _text.WordWrap = _output.WordWrap = false;
        _text.ScrollBars = _output.ScrollBars = ScrollBars.Both;
        _output.Visible = false;
        _details.Visible = false;

        _chooser.Items.AddRange(views.Select(v => (object)v.Title).ToArray());
        _chooser.SelectedIndexChanged += (_, _) => ShowView(_views[_chooser.SelectedIndex]);
        _load.Click += async (_, _) => await LoadAsync();
        _filter.TextChanged += (_, _) => Populate();
        _show.SelectedIndexChanged += (_, _) => { StateOf(_view).Filter = Math.Max(0, _show.SelectedIndex); Populate(); };
        _list.ColumnClick += (_, e) => SortBy(e.Column);
        _list.CellColor = (item, _) => item.Tag is string[] r ? _view?.Color?.Invoke(r) : null;
        _list.SelectedIndexChanged += (_, _) => { ShowDetails(); UpdateButtons(); };
        _list.DoubleClick += async (_, _) =>
        {
            if (_view.Open != null && Selected() is { Count: 1 } rows && _view.Open(rows[0])) await LoadAsync();
        };
        _filterRow.Controls.AddRange(new Control[] { _filter, _show, _count });
        Controls.AddRange(new Control[] { _top, _filterRow, _summary, _list, _text, _details, _hint, _actions, _outputHeading, _output });
        _ctx.Changed += UpdateButtons;
        _chooser.SelectedIndex = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _ctx.Changed -= UpdateButtons;
        base.Dispose(disposing);
    }

    private State StateOf(InsideView v)
    {
        if (!_states.TryGetValue(v, out var s)) _states[v] = s = new State { SortColumn = v.SortColumn, Descending = v.SortDescending };
        return s;
    }

    private void ShowView(InsideView view)
    {
        _view = view;
        bool table = view.Columns != null;
        SuspendLayout();
        _top.Controls.Clear();
        if (_views.Count > 1) _top.Controls.Add(_chooser);
        foreach (var o in view.Options)
        {
            // a gap below every option, so a second row (when they wrap) doesn't sit on the first row's borders
            o.Margin = new Padding(0, o.Margin.Top, 6, 6);
            _top.Controls.Add(o);
        }
        _chooser.Margin = new Padding(0, 0, 10, 6);
        _load.Margin = new Padding(0, 0, 0, 6);
        _load.Text = view.LoadText;
        _top.Controls.Add(_load);

        _list.Visible = _filterRow.Visible = table;
        _text.Visible = !table;
        _list.MultiSelect = view.Multi;
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Columns.Clear();
        if (table)
        {
            for (int i = 0; i < view.Columns.Length; i++) _list.Columns.Add(view.Columns[i], view.Widths[i]);
            _list.FillLastColumn();   // the last column takes what's left: no sideways scrollbar for a pixel or two
        }
        _list.EndUpdate();
        _show.Items.Clear();
        _show.Visible = view.Filters != null;
        if (view.Filters != null)
        {
            _show.Items.AddRange(view.Filters.Select(f => (object)f.Name).ToArray());
            _show.SelectedIndex = Math.Min(StateOf(view).Filter, view.Filters.Length - 1);
        }
        _hint.Text = view.Hint ?? "";
        _hint.Visible = !string.IsNullOrEmpty(view.Hint);

        foreach (var (b, _) in _buttons) b.Dispose();
        _buttons.Clear();
        _actions.Controls.Clear();
        foreach (var a in view.Actions)
        {
            var b = new Button { Text = a.Text, AutoSize = true, MinimumSize = new Size(0, 28), Margin = new Padding(0, 4, 6, 0) };
            var action = a;
            b.Click += async (_, _) => await RunAsync(action);
            _buttons.Add((b, a));
            _actions.Controls.Add(b);
        }
        _actions.Visible = view.Actions.Count > 0;
        _output.Visible = _outputHeading.Visible = false;
        ResumeLayout();
        Restyle();
        // a typeable drop-down shows its text selected when it's created; nobody has clicked into it yet
        foreach (var combo in view.Options.OfType<ComboBox>().Where(c => c.DropDownStyle == ComboBoxStyle.DropDown))
            if (_ctx.Owner.IsHandleCreated) _ctx.Owner.BeginInvoke(() => { if (!combo.IsDisposed && !combo.Focused) combo.SelectionLength = 0; });
        Populate();
        UpdateButtons();
        _ = LoadIfNeededAsync();
    }

    /// <summary>Themes what was added since the window was last themed.</summary>
    public void Restyle()
    {
        if (_ctx.Owner.IsHandleCreated) Theme.Apply(_ctx.Owner, Theme.Current.IsDark);
        Fit();
        Populate();
    }

    /// <summary>
    /// Re-measures the option and filter rows. A drop-down settles on its final height only once its window exists
    /// and the theme is on; a row sized before that stayed a pixel short and cut off the drop-down's bottom border.
    /// </summary>
    private void Fit()
    {
        foreach (var row in new Control[] { _top, _filterRow })
        {
            int tallest = row.Controls.Cast<Control>().Where(c => c.Visible).Select(c => c.Height + c.Margin.Vertical).DefaultIfEmpty(0).Max();
            row.MinimumSize = new Size(0, tallest);
            row.PerformLayout();
        }
        PerformLayout();
    }

    public async Task LoadIfNeededAsync()
    {
        if (_view == null || StateOf(_view).Loaded || !_view.AutoLoad) return;
        if (_view.NeedsAgent && !_ctx.AgentAvailable) return;
        await LoadAsync();
    }

    public async Task LoadAsync()
    {
        var view = _view;
        var st = StateOf(view);
        if (_ctx.Busy) return;
        if (view.NeedsAgent && !_ctx.AgentAvailable) return;
        string script = null;
        if (view.Script != null)
        {
            try { script = view.Script(); }
            catch (InsideInputException ex) { _ctx.Status(ex.Message, true); return; }
        }
        _ctx.SetBusy(true, $"Reading {view.Title.ToLowerInvariant()} from {(view.NeedsAgent ? "the server" : "AWS")} ...");
        var started = DateTime.UtcNow;
        try
        {
            string summary = "", errors = "";
            List<string[]> rows = new();
            if (view.Fetch != null)
            {
                (rows, summary) = await view.Fetch(_ctx.Token);
            }
            else
            {
                string text = await _ctx.Runner.RunAsync(script, _ctx.Token, view.Timeout);
                var ended = DateTime.UtcNow;
                var data = new List<string>();
                var err = new List<string>();
                var sum = new List<string>();
                foreach (var raw in text.Replace("\r", "").Split('\n'))
                {
                    if (raw.StartsWith('!')) err.Add(raw[1..]);
                    else if (raw.StartsWith('#') && view.Columns != null) sum.Add(raw[1..]);   // text views show # lines (comments in files)
                    else data.Add(raw);
                }
                errors = string.Join(" ", err.Where(e => e.Trim().Length > 0));
                summary = string.Join(" ", sum);
                if (view.Columns == null)
                {
                    st.Text = string.Join("\r\n", data).TrimEnd() + (err.Count > 0 ? "\r\n\r\n" + string.Join("\r\n", err) : "");
                }
                else
                {
                    rows = view.Parse != null ? view.Parse(data) : data.Where(l => l.Length > 0).Select(l => l.Split('\t')).ToList();
                    int need = view.Columns.Length + view.Details.Length;
                    rows = rows.Select(r => r.Length >= need ? r : r.Concat(Enumerable.Repeat("", need - r.Length)).ToArray()).ToList();
                    if (view.Post != null) rows = await view.Post(rows, started, ended);
                }
            }
            st.Rows = rows;
            st.Summary = summary;
            st.Errors = errors;
            st.Loaded = true;
            if (view == _view) { Populate(); ShowDetails(); }
            _ctx.Status(errors.Length > 0 ? errors : $"{view.Title} read at {DateTime.Now:HH:mm:ss}.", errors.Length > 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            st.Errors = Aws.Friendly(ex);
            if (view == _view) Populate();
            _ctx.Status($"Couldn't read {view.Title.ToLowerInvariant()}: {st.Errors}", true);
        }
        finally
        {
            if (!IsDisposed) _ctx.SetBusy(false);
        }
    }

    private void Populate()
    {
        if (_view == null) return;
        var st = StateOf(_view);
        var p = Theme.Current;
        string summary = st.Errors.Length > 0 ? st.Errors : st.Summary;
        if (st.Loaded && st.Errors.Length == 0 && _view.Columns != null && st.Rows.Count == 0) summary = (summary + " " + _view.Empty).Trim();
        _summary.Text = summary;
        _summary.ForeColor = st.Errors.Length > 0 ? p.AccentFore : p.Text;
        _summary.Visible = summary.Length > 0;

        if (_view.Columns == null)
        {
            _text.Text = st.Loaded ? st.Text : _view.AutoLoad ? "" : "Press " + _view.LoadText + ".";
            return;
        }
        string filter = _filter.Text.Trim();
        var keep = _view.Filters != null && st.Filter < _view.Filters.Length ? _view.Filters[st.Filter].Keep : null;
        IEnumerable<string[]> rows = st.Rows.Where(r => (keep == null || keep(r)) &&
            (filter.Length == 0 || r.Any(f => f.Contains(filter, StringComparison.OrdinalIgnoreCase))));
        if (_view.Sortable && st.SortColumn >= 0 && st.SortColumn < _view.Columns.Length)
        {
            int c = st.SortColumn;
            rows = st.Descending ? rows.OrderByDescending(r => r[c], CellComparer.Instance) : rows.OrderBy(r => r[c], CellComparer.Instance);
        }
        var list = rows.ToList();
        _list.SortColumn = _view.Sortable ? st.SortColumn : -1;
        _list.SortDescending = st.Descending;
        var selected = new HashSet<string[]>(Selected());
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in list)
        {
            var item = new ListViewItem(r[0].Replace('\u001f', ' ')) { Tag = r };
            for (int i = 1; i < _view.Columns.Length; i++) item.SubItems.Add(r[i].Replace('\u001f', ' '));

            if (selected.Contains(r)) item.Selected = true;
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        _count.Text = !st.Loaded ? "" : list.Count == st.Rows.Count ? $"{list.Count} shown" : $"{list.Count} of {st.Rows.Count} shown";
        UpdateButtons();
    }

    private void SortBy(int column)
    {
        if (!_view.Sortable) return;
        var st = StateOf(_view);
        if (st.SortColumn == column) st.Descending = !st.Descending;
        else { st.SortColumn = column; st.Descending = false; }
        Populate();
    }

    private List<string[]> Selected() => _list.SelectedItems.Cast<ListViewItem>().Select(i => (string[])i.Tag).ToList();

    private void ShowDetails()
    {
        if (_view?.Columns == null || _view.Details.All(d => d == null)) { _details.Visible = false; return; }
        var rows = Selected();
        _details.Visible = true;
        if (rows.Count != 1) { _details.Text = rows.Count == 0 ? "Select a row to see its details." : $"{rows.Count} selected."; return; }
        var r = rows[0];
        var lines = new List<string>();
        for (int i = 0; i < _view.Details.Length; i++)
        {
            string label = _view.Details[i];
            int f = _view.Columns.Length + i;
            if (label == null || f >= r.Length || r[f].Length == 0) continue;
            lines.Add(label + ": " + r[f].Replace("\u001f", "\r\n    "));
        }
        _details.Text = string.Join("\r\n", lines);
    }

    private void UpdateButtons()
    {
        if (_view == null || IsDisposed) return;
        bool idle = !_ctx.Busy;
        _load.Enabled = idle && (!_view.NeedsAgent || _ctx.AgentAvailable);
        _chooser.Enabled = idle;
        var rows = Selected();
        foreach (var (b, a) in _buttons)
        {
            bool fits = a.NoSelection || (rows.Count > 0 && (!a.Single || rows.Count == 1) && (a.When == null || rows.All(a.When)));
            b.Enabled = idle && _ctx.AgentAvailable && StateOf(_view).Loaded && fits;
        }
    }

    private async Task RunAsync(InsideAction action)
    {
        if (_ctx.Busy) return;
        var rows = Selected();
        InsidePlan plan;
        try { plan = action.Plan(rows); }
        catch (InsideInputException ex) { _ctx.Status(ex.Message, true); return; }
        if (plan == null) return;
        if (plan.Confirm != null &&
            MessageBox.Show(_ctx.Owner, plan.Confirm, _ctx.ServerName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        string label = action.Text.TrimEnd('.', ' ');
        _ctx.SetBusy(true, plan.Working ?? label + " ...");
        string output;
        bool failed = false;
        try
        {
            output = plan.Document != null
                ? await _ctx.Runner.RunDocumentAsync(plan.Document, plan.Parameters, _ctx.Token, plan.Timeout)
                : await _ctx.Runner.RunAsync(plan.Body, _ctx.Token, plan.Timeout, plan.Secret);
        }
        catch (OperationCanceledException) { if (!IsDisposed) _ctx.SetBusy(false); return; }
        catch (Exception ex) { output = "!" + Aws.Friendly(ex); failed = true; }
        if (IsDisposed) return;
        _ctx.SetBusy(false);

        var lines = output.Replace("\r", "").Split('\n').Where(l => !l.StartsWith('#')).ToList();
        var errors = lines.Where(l => l.StartsWith('!')).Select(l => l[1..].Trim()).Where(l => l.Length > 0).ToList();
        failed |= errors.Count > 0;
        string shown = string.Join("\r\n", lines.Select(l => l.StartsWith('!') ? l[1..] : l)).Trim();
        _outputHeading.Visible = _output.Visible = shown.Length > 0;
        _output.Text = shown;
        string last = lines.LastOrDefault(l => l.Trim().Length > 0 && !l.StartsWith('!'))?.Trim() ?? "Done.";
        _ctx.Status(failed ? $"{label} didn't work: {errors.FirstOrDefault() ?? "see the result below."}" : last.Length > 200 ? "Done." : last, failed);
        if (!failed) plan.After?.Invoke(output);
        if (plan.Reload) await LoadAsync();
    }

    private static TextBox Readout(int height) => new()
    {
        Width = W, Height = height, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Margin = new Padding(0, 4, 0, 0),
    };

    /// <summary>Numbers as numbers (sizes, IDs, percentages), everything else as text.</summary>
    private sealed class CellComparer : IComparer<string>
    {
        public static readonly CellComparer Instance = new();
        public int Compare(string a, string b)
        {
            bool na = double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x);
            bool nb = double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double y);
            if (na && nb) return x.CompareTo(y);
            if (na != nb) return na ? -1 : 1;
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>A small themed dialog asking for a few values (text, password, number, choice, tick box).</summary>
internal sealed class AskForm : Form
{
    public enum Kind { Text, Password, Number, Choice, Check }

    public sealed class Field
    {
        public string Label;
        public Kind Kind = Kind.Text;
        public string Value = "";
        public string Hint;
        public string[] Choices;
        public int Min, Max = 100;
        public int Lines = 1;
    }

    private const int FieldWidth = 380;
    private readonly Field[] _fields;
    private readonly Control[] _controls;
    private readonly Func<string[], string> _validate;
    private readonly Label _error = new() { AutoSize = true, UseMnemonic = false, Tag = "accent", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 8, 0, 0) };

    /// <summary>The values in field order (tick boxes: "1" or ""), or null if cancelled.</summary>
    public static string[] Ask(IWin32Window owner, string title, string intro, params Field[] fields) => Ask(owner, title, intro, fields, null);

    public static string[] Ask(IWin32Window owner, string title, string intro, Field[] fields, Func<string[], string> validate)
    {
        using var f = new AskForm(title, intro, fields, validate);
        return f.ShowDialog(owner) == DialogResult.OK ? f.Values() : null;
    }

    private AskForm(string title, string intro, Field[] fields, Func<string[], string> validate)
    {
        _fields = fields;
        _validate = validate;
        Text = title;
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
        if (!string.IsNullOrEmpty(intro))
            body.Controls.Add(new Label { Text = intro, AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 0, 0, 6) });
        _controls = new Control[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            var fd = fields[i];
            Control c;
            switch (fd.Kind)
            {
                case Kind.Check:
                    c = new ThemedCheckBox { Text = fd.Label, AutoSize = true, Checked = fd.Value == "1", Margin = new Padding(0, 10, 0, 0) };
                    break;
                case Kind.Choice:
                    var combo = new ComboBox { Width = FieldWidth, DropDownStyle = ComboBoxStyle.DropDownList };
                    combo.Items.AddRange(fd.Choices.Cast<object>().ToArray());
                    combo.SelectedItem = fd.Value;
                    if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
                    c = combo;
                    break;
                case Kind.Number:
                    c = new NumericUpDown { Minimum = fd.Min, Maximum = fd.Max, Value = Math.Clamp(int.TryParse(fd.Value, out int v) ? v : fd.Min, fd.Min, fd.Max), Width = 100 };
                    break;
                default:
                    var box = new TextBox { Width = FieldWidth, Text = fd.Value ?? "", UseSystemPasswordChar = fd.Kind == Kind.Password };
                    if (fd.Lines > 1) { box.Multiline = true; box.Height = 22 * fd.Lines; box.ScrollBars = ScrollBars.Vertical; }
                    if (fd.Kind == Kind.Password) Theme.AddPasswordReveal(box);
                    c = box;
                    break;
            }
            if (fd.Kind != Kind.Check) body.Controls.Add(new Label { Text = fd.Label, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 10, 0, 3) });
            body.Controls.Add(c);
            if (!string.IsNullOrEmpty(fd.Hint))
                body.Controls.Add(new Label { Text = fd.Hint, AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 3, 0, 0) });
            _controls[i] = c;
        }
        body.Controls.Add(_error);
        var ok = new Button { Text = "OK", Tag = "primary", AutoSize = true, MinimumSize = new Size(100, 32), Margin = new Padding(0, 0, 8, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(90, 32), DialogResult = DialogResult.Cancel, Margin = new Padding(0) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        body.Controls.Add(buttons);
        Controls.Add(body);
        if (fields.All(f => f.Lines <= 1)) AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            string problem = _validate?.Invoke(Values());
            if (problem != null) { _error.Text = problem; return; }
            DialogResult = DialogResult.OK;
            Close();
        };
        Theme.Apply(this, Theme.Current.IsDark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _controls.FirstOrDefault(c => c is TextBox)?.Focus();
    }

    private string[] Values() => _controls.Select((c, i) => c switch
    {
        ThemedCheckBox cb => cb.Checked ? "1" : "",
        ComboBox combo => combo.SelectedItem as string ?? "",
        NumericUpDown n => ((int)n.Value).ToString(CultureInfo.InvariantCulture),
        TextBox t => t.Text,
        _ => "",
    }).ToArray();
}
