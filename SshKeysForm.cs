using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Amazon.EC2;
using Amazon.EC2.Model;

namespace SwitchboardRM;

/// <summary>What the SSH keys window needs from the main window: the servers and connections a key can be used for.</summary>
internal sealed class SshKeyContext
{
    public string Profile = "";
    /// <summary>The AWS servers listed now.</summary>
    public List<Instance> Servers = new();
    /// <summary>The saved connections (the main window's own list: changed in place, then SavedChanged).</summary>
    public List<SavedConnection> Saved = new();
    public Action SavedChanged;
    /// <summary>The regions the server list covers (Import into EC2 offers these).</summary>
    public List<string> Regions = new();
    /// <summary>The login name SSH uses for a server when nothing else is given.</summary>
    public Func<Instance, string> DefaultUser = _ => "";
}

/// <summary>
/// Tools > SSH keys (3.35.0): the private keys in ~/.ssh (and ones chosen for connections), whether they have a
/// passphrase, are in the Windows SSH agent, or can be read by others; new keys, import, passphrase, agent, which
/// servers use them, putting the public key on AWS servers (Run Command) and importing it as an EC2 key pair.
/// Private keys never leave the PC: everything sent anywhere is the public key.
/// </summary>
internal sealed class SshKeysForm : Form
{
    private static SshKeysForm _open;

    public static void ShowTool(IWin32Window owner, AppSettings settings, SshKeyContext context)
    {
        if (_open is { IsDisposed: false }) { _open._context = context; _open.Activate(); return; }
        _open = new SshKeysForm(settings, context);
        _open.FormClosed += (_, _) => _open = null;
        _open.Show(owner);
    }

    private readonly AppSettings _settings;
    private SshKeyContext _context;
    private readonly ThemedListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, GridLines = false };
    private readonly Label _publicLabel = new() { Text = "Public key", AutoSize = true, Margin = new Padding(0, 0, 0, 3) };
    private readonly TextBox _public = new() { ReadOnly = true, Width = 560, Margin = new Padding(0) };
    private readonly Label _path = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 3, 0, 0) };
    private readonly Label _safety = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 3, 0, 0) };
    private readonly LinkLabel _notes = new() { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(380, 0), Margin = new Padding(0) };
    private readonly Label _agent = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(0, 8, 10, 0) };
    private readonly Button _agentOn = new() { Text = "Turn on the SSH agent ...", AutoSize = true, Visible = false, Margin = new Padding(0, 0, 12, 0) };
    private readonly Label _status = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(0, 8, 0, 0) };
    private readonly Dictionary<string, Button> _buttons = new();
    private List<SshKey> _keys = new();
    private SshKeys.AgentStatus _agentStatus = SshKeys.AgentStatus.NotRunning;
    private bool _busy;

    private SshKeysForm(AppSettings settings, SshKeyContext context)
    {
        _settings = settings;
        _context = context;
        Text = "SSH keys";
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(LogicalToDeviceUnits(1080), LogicalToDeviceUnits(600));
        MinimumSize = new Size(LogicalToDeviceUnits(820), LogicalToDeviceUnits(460));

        _list.Columns.Add("Key", 180);
        _list.Columns.Add("Type", 120);
        _list.Columns.Add("Fingerprint", 190);
        _list.Columns.Add("Passphrase", 100);
        _list.Columns.Add("In agent", 85);
        _list.Columns.Add("Used by", 260);
        // green = passphrase and safe permissions; amber = no passphrase; red = others can read it (ssh refuses it)
        _list.DotColor = item => item.Tag is SshKey k
            ? k.OthersCanRead ? Theme.Current.Bad : !k.Encrypted ? Theme.Current.Warn : Theme.Current.Good : null;
        _list.CellColor = (item, column) => item.Tag is not SshKey k ? null : column switch
        {
            3 => k.Encrypted ? Theme.Current.Good : Theme.Current.Warn,
            4 => k.InAgent ? Theme.Current.Good : null,
            _ => null,
        };
        _list.SelectedIndexChanged += (_, _) => ShowSelected();
        _list.DoubleClick += (_, _) => CopyPublic();
        _public.Font = Theme.CreateFont(Theme.TerminalFont, 9F, FontStyle.Regular);
        _notes.LinkClicked += async (_, e) => { if (!_busy && e.Link.LinkData is Func<Task> act) await act(); };

        var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Padding = new Padding(0, 0, 0, 8) };
        void Add(string key, string text, Func<Task> click, string tip, bool primary = false)
        {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(0, LogicalToDeviceUnits(32)), Margin = new Padding(0, 0, 8, 0), Tag = primary ? "primary" : null };
            b.Click += async (_, _) => { if (!_busy) await click(); };
            new ToolTip().SetToolTip(b, tip);
            _buttons[key] = b;
            top.Controls.Add(b);
        }
        Add("new", "Generate key ...", NewKeyAsync, "Make a new key pair in your .ssh folder (ed25519 or RSA)", primary: true);
        Add("import", "Import key file ...", () => { ImportFile(); return Task.CompletedTask; }, "Copy a private key file (an EC2 .pem, or one from another PC) into your .ssh folder, readable by you only");
        Add("copy", "Copy public key", () => { CopyPublic(); return Task.CompletedTask; }, "The public key line, for a server's authorized_keys (it isn't secret)");
        Add("agent", "Add to agent", AddToAgentAsync, "Load the key into the Windows SSH agent: its passphrase is typed here once, not at every connection");
        Add("put", "Put on AWS servers ...", () => { PutOnServers(); return Task.CompletedTask; }, "Add or remove the public key in a user's authorized_keys on Linux servers, through Run Command");
        Add("ec2", "Import into EC2 ...", () => { ImportIntoEc2(); return Task.CompletedTask; }, "Make it an EC2 key pair in chosen regions, for new servers (only the public key goes to AWS)");
        Add("delete", "Delete ...", DeleteAsync, "Delete the key file and its .pub file");

        // below the list: public key and file on the left, notes on the selected key on the right
        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 24, 0), Dock = DockStyle.Fill };
        var fileLabel = new Label { Text = "File", AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        left.Controls.AddRange(new Control[] { _publicLabel, _public, fileLabel, NewServerForm.Row(_path, _safety) });
        var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0), Dock = DockStyle.Fill };
        right.Controls.Add(new Label { Text = "Notes on the selected key", AutoSize = true, Margin = new Padding(0, 0, 0, 3) });
        right.Controls.Add(_notes);
        // two columns sharing the width: the public key box and the notes follow the window's size
        var details = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 14, 0, 0) };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        details.Controls.Add(left, 0, 0);
        details.Controls.Add(right, 1, 0);
        details.SizeChanged += (_, _) =>
        {
            var widths = details.GetColumnWidths();
            if (widths.Length < 2) return;
            _public.Width = Math.Max(200, widths[0] - left.Margin.Horizontal - 4);
            _notes.MaximumSize = new Size(Math.Max(160, widths[1] - 4), 0);
        };

        var close = new Button { Text = "Close", AutoSize = true, MinimumSize = new Size(96, 32), Dock = DockStyle.Right };
        close.Click += (_, _) => Close();
        CancelButton = close;
        _agentOn.Click += async (_, _) => { if (!_busy) await TurnOnAgentAsync(); };
        var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Left };
        bar.Controls.AddRange(new Control[] { _agent, _agentOn, _status });
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(46), Padding = new Padding(0, 12, 0, 0) };
        bottom.Controls.Add(bar);
        bottom.Controls.Add(close);

        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 12) };
        root.Controls.Add(_list);
        root.Controls.Add(top);
        root.Controls.Add(details);
        root.Controls.Add(bottom);
        Controls.Add(root);
        Theme.Apply(this, Theme.Current.IsDark);
        ShowSelected();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await ReloadAsync();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_keys.Count > 0 && !_busy) _ = ReloadAsync(quiet: true);   // keys made or loaded elsewhere meanwhile
    }

    // ------------------------------------------------------------------ the list

    /// <summary>Key files chosen somewhere (Settings, servers, connections) that may be outside ~/.ssh.</summary>
    private IEnumerable<string> KeysInUse() =>
        new[] { _settings.SshKeyFile }.Concat(_settings.ServerKeys.Values).Concat(_context.Saved.Select(c => c.KeyFile))
            .Where(p => !string.IsNullOrWhiteSpace(p) && p != SshKeys.InstanceConnect && p != SshKeys.UsualKeys);

    internal static bool SamePath(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || a == SshKeys.InstanceConnect || a == SshKeys.UsualKeys) return false;
        try { return string.Equals(Path.GetFullPath(a.Trim()), Path.GetFullPath(b.Trim()), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>What uses this key: Settings, AWS servers, saved connections.</summary>
    private List<string> UsedBy(SshKey key)
    {
        var used = new List<string>();
        if (SamePath(_settings.SshKeyFile, key.Path)) used.Add("Settings (every SSH connection)");
        foreach (var (id, path) in _settings.ServerKeys)
            if (SamePath(path, key.Path)) used.Add((_context.Servers.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id) + " (AWS)");
        foreach (var c in _context.Saved)
            if (SamePath(c.KeyFile, key.Path)) used.Add(string.IsNullOrWhiteSpace(c.Name) ? c.Host : c.Name);
        return used;
    }

    private static string ShortFingerprint(string fp) =>
        fp.Length > 19 ? fp[..11] + "..." + fp[^4..] : fp;

    private async Task ReloadAsync(bool quiet = false, string select = null)
    {
        select ??= Selected()?.Path;
        if (!quiet) Status("Reading keys ...");
        var keys = await Task.Run(() => SshKeys.Scan(KeysInUse()));
        var (status, inAgent) = await SshKeys.AgentAsync();
        if (IsDisposed) return;
        _keys = keys;
        _agentStatus = status;
        foreach (var k in _keys) k.InAgent = k.Fingerprint.Length > 0 && inAgent.Contains(k.Fingerprint);

        _agent.Text = status switch
        {
            SshKeys.AgentStatus.Running => $"SSH agent: running, {inAgent.Count} key{(inAgent.Count == 1 ? "" : "s")} loaded.",
            SshKeys.AgentStatus.NoTools => "The OpenSSH client isn't installed (Windows Settings > Apps > Optional features).",
            _ => "SSH agent: off.",
        };
        _agentOn.Visible = status == SshKeys.AgentStatus.NotRunning;

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var k in _keys)
        {
            var used = UsedBy(k);
            var item = new ListViewItem(new[]
            {
                k.Name, k.Type.Length > 0 ? k.Type : "?", ShortFingerprint(k.Fingerprint),
                k.Encrypted ? "yes" : "none \u26A0",
                k.InAgent ? "loaded" : "no",
                used.Count == 0 ? "nothing" : string.Join(", ", used),
            }) { Tag = k, ToolTipText = k.Path };
            _list.Items.Add(item);
            if (SamePath(k.Path, select)) item.Selected = true;
        }
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;
        _list.EndUpdate();
        if (!quiet || _status.Text.StartsWith("Reading")) Status(_keys.Count == 0 ? $"No keys in {SshKeys.Folder} yet: make one with Generate key." : "");
        ShowSelected();
    }

    private SshKey Selected() => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as SshKey : null;

    private void ShowSelected()
    {
        var k = Selected();
        _publicLabel.Text = k == null ? "Public key" : $"Public key ({k.Name})";
        _public.Text = k == null ? "" : k.PublicKey.Length > 0 ? k.PublicKey : "(not known: there's no .pub file, and the key has a passphrase)";
        _path.Text = k?.Path ?? "";
        _safety.Text = k == null ? "" : k.OthersCanRead ? "·  others can read it" : "·  only you can read it";
        _safety.ForeColor = k is { OthersCanRead: true } ? Theme.Current.Bad : Theme.Current.Good;

        // notes: what's worth knowing about this key, with the fix as a link
        var parts = new List<(string Text, Func<Task> Act)>();
        if (k != null)
        {
            if (k.OthersCanRead) { parts.Add(("Other users on this PC can read it, so OpenSSH refuses it: ", null)); parts.Add(("Fix permissions", () => { FixPermissions(); return Task.CompletedTask; })); parts.Add((". ", null)); }
            if (!k.Encrypted) { parts.Add(("No passphrase: anyone who copies the file can use it. ", null)); parts.Add(("Add a passphrase ...", PassphraseAsync)); parts.Add((" ", null)); }
            else { parts.Add(("Has a passphrase. ", null)); parts.Add(("Change it ...", PassphraseAsync)); parts.Add((" ", null)); }
            if (k.OldFormat && !k.Encrypted) parts.Add(("(Old PEM format; adding a passphrase rewrites it in OpenSSH's format.) ", null));
            if (!k.InAgent && k.Encrypted && _agentStatus == SshKeys.AgentStatus.Running) parts.Add(("Add it to the agent to type the passphrase only once. ", null));
            if (!k.Path.StartsWith(SshKeys.Folder, StringComparison.OrdinalIgnoreCase)) parts.Add(("It's outside your .ssh folder. ", null));
            parts.Add(("Show in folder", () => { ShowInFolder(); return Task.CompletedTask; }));
        }
        _notes.Links.Clear();
        _notes.Text = string.Concat(parts.Select(p => p.Text));
        int at = 0;
        foreach (var (text, act) in parts)
        {
            if (act != null) _notes.Links.Add(at, text.Length, act);
            at += text.Length;
        }

        bool has = k != null, pub = has && k.PublicKey.Length > 0;
        _buttons["copy"].Enabled = pub;
        _buttons["agent"].Enabled = has && !k.InAgent && _agentStatus == SshKeys.AgentStatus.Running;
        _buttons["put"].Enabled = pub;
        _buttons["ec2"].Enabled = pub && !k.Type.StartsWith("ECDSA") && !k.Type.Contains("security key");   // EC2 takes RSA and ed25519
        _buttons["delete"].Enabled = has;
        _buttons["new"].Enabled = SshKeys.Tool("ssh-keygen.exe") != null;
    }

    private void Status(string text, bool accent = false)
    {
        _status.ForeColor = accent ? Theme.Current.AccentFore : Theme.Current.Muted;
        _status.Text = text;
    }

    private async Task Busy(string what, Func<Task> work)
    {
        _busy = true;
        UseWaitCursor = true;
        Status(what);
        try { await work(); }
        finally { _busy = false; UseWaitCursor = false; }
    }

    // ------------------------------------------------------------------ actions

    private async Task TurnOnAgentAsync()
    {
        await Busy("Waiting for Windows' administrator prompt ...", async () =>
        {
            bool ok = await SshKeys.EnableAgentAsync();
            Status(ok ? "The SSH agent is running, and starts with Windows from now on." : "The SSH agent wasn't turned on (the prompt was declined, or it failed).", !ok);
        });
        await ReloadAsync(quiet: true);
    }

    private async Task NewKeyAsync()
    {
        using var f = new NewSshKeyForm(_settings, _agentStatus == SshKeys.AgentStatus.Running);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        string path = f.KeyPath, passphrase = f.Passphrase;
        await Busy("Making the key ...", async () =>
        {
            string error = await SshKeys.GenerateAsync(path, f.Rsa, f.Comment, passphrase);
            if (error != null) { Status(error, true); return; }
            if (f.AddToAgent)
            {
                string agentError = await SshKeys.AddToAgentAsync(path, passphrase.Length > 0 ? passphrase : null);
                Status(agentError == null ? $"Made {Path.GetFileName(path)} and added it to the SSH agent." : $"Made {Path.GetFileName(path)}, but: {agentError}", agentError != null);
            }
            else Status($"Made {Path.GetFileName(path)}.");
        });
        await ReloadAsync(quiet: true, select: path);
    }

    private void ImportFile()
    {
        using var dlg = new OpenFileDialog { Title = "Import a private key", Filter = "Private keys (*.pem;*.key;id_*)|*.pem;*.key;id_*|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var key = SshKeys.Read(dlg.FileName);
        if (key == null) { Status("That file isn't a private key (a .pub file is the public half: choose the file without .pub).", true); return; }
        try
        {
            if (SamePath(Path.GetDirectoryName(dlg.FileName), SshKeys.Folder)) { Status("That key is already in your .ssh folder."); return; }
            Directory.CreateDirectory(SshKeys.Folder);
            string name = Path.GetFileName(dlg.FileName);
            string target = Path.Combine(SshKeys.Folder, name);
            for (int n = 2; File.Exists(target) || File.Exists(target + ".pub"); n++)
                target = Path.Combine(SshKeys.Folder, Path.GetFileNameWithoutExtension(name) + "-" + n + Path.GetExtension(name));
            File.Copy(dlg.FileName, target);
            SshKeys.RestrictToMe(target);
            if (key.PublicKey.Length > 0) File.WriteAllText(target + ".pub", key.PublicKey + "\n");
            Log.Write($"SSH keys: imported {dlg.FileName} as {target}");
            Status($"Copied to {target}, readable by you only. The original is unchanged: delete it if it was a download.");
            _ = ReloadAsync(quiet: true, select: target);
        }
        catch (Exception ex) { Status("Couldn't import it: " + ex.Message, true); }
    }

    private void CopyPublic()
    {
        if (Selected() is not { PublicKey.Length: > 0 } k) return;
        try { Clipboard.SetText(k.PublicKey); Status("Public key copied."); }
        catch (Exception ex) { Status("Couldn't copy: " + ex.Message, true); }
    }

    private async Task AddToAgentAsync()
    {
        if (Selected() is not { } k) return;
        string passphrase = null;
        if (k.Encrypted)
        {
            passphrase = SecretPrompt.Ask(this, "Add to SSH agent", $"Passphrase of {k.Name}:",
                "The agent keeps the key unlocked for your Windows account, so connections don't ask for it.");
            if (passphrase == null) return;
        }
        await Busy("Adding the key to the SSH agent ...", async () =>
        {
            string error = await SshKeys.AddToAgentAsync(k.Path, passphrase);
            Status(error ?? $"{k.Name} is in the SSH agent.", error != null);
        });
        await ReloadAsync(quiet: true);
    }

    private async Task PassphraseAsync()
    {
        if (Selected() is not { } k) return;
        if (SshKeys.Tool("ssh-keygen.exe") == null) { Status("ssh-keygen wasn't found (Windows' OpenSSH Client isn't installed).", true); return; }
        using var f = new PassphraseForm(_settings, k);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        await Busy("Changing the passphrase ...", async () =>
        {
            string error = await SshKeys.SetPassphraseAsync(k.Path, k.Encrypted ? f.Current : null, f.NewPassphrase);
            Status(error ?? (f.NewPassphrase.Length == 0 ? $"{k.Name} has no passphrase now." : $"{k.Name}'s passphrase is set."), error != null);
        });
        await ReloadAsync(quiet: true);
    }

    private void FixPermissions()
    {
        if (Selected() is not { } k) return;
        try
        {
            SshKeys.RestrictToMe(k.Path);
            Log.Write($"SSH keys: permissions fixed on {k.Path}");
            Status($"{k.Name} is readable by you only now.");
        }
        catch (Exception ex) { Status("Couldn't change the permissions: " + ex.Message, true); }
        _ = ReloadAsync(quiet: true);
    }

    private void PutOnServers()
    {
        if (Selected() is not { PublicKey.Length: > 0 } k) return;
        using (var f = new PutKeyForm(k, _settings, _context)) f.ShowDialog(this);
        _ = ReloadAsync(quiet: true);   // "Use this key for these servers' SSH tabs" changes Used by
    }

    private void ImportIntoEc2()
    {
        if (Selected() is not { PublicKey.Length: > 0 } k) return;
        using var f = new ImportKeyPairForm(k, _context);
        f.ShowDialog(this);
    }

    private void ShowInFolder()
    {
        if (Selected() is not { } k) return;
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{k.Path}\""); } catch { }
    }

    private async Task DeleteAsync()
    {
        if (Selected() is not { } k) return;
        var used = UsedBy(k);
        string text = $"Delete {k.Name} and its .pub file?\n\n{k.Path}\n\n" +
                      "This can't be undone. Servers that only accept this key can't be reached with it any more." +
                      (used.Count > 0 ? "\n\nUsed by: " + string.Join(", ", used) + ". They go back to the usual key." : "");
        if (MessageBox.Show(this, text, "Delete key", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await Busy("Deleting ...", async () =>
        {
            if (k.InAgent) await SshKeys.RemoveFromAgentAsync(k.Path);
            try
            {
                File.Delete(k.Path);
                if (File.Exists(k.Path + ".pub")) File.Delete(k.Path + ".pub");
            }
            catch (Exception ex) { Status("Couldn't delete it: " + ex.Message, true); return; }
            if (SamePath(_settings.SshKeyFile, k.Path)) _settings.SshKeyFile = "";
            foreach (var id in _settings.ServerKeys.Where(e => SamePath(e.Value, k.Path)).Select(e => e.Key).ToList()) _settings.ServerKeys.Remove(id);
            _settings.Save();
            bool savedChanged = false;
            foreach (var c in _context.Saved.Where(c => SamePath(c.KeyFile, k.Path))) { c.KeyFile = ""; savedChanged = true; }
            if (savedChanged) _context.SavedChanged?.Invoke();
            Log.Write($"SSH keys: deleted {k.Path}");
            Status($"Deleted {k.Name}.");
        });
        await ReloadAsync(quiet: true);
    }
}

/// <summary>A small themed dialog: a column of controls, an error line and OK / Cancel.</summary>
internal class KeyDialog : Form
{
    protected readonly FlowLayoutPanel Body = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
    protected readonly Label Error = new() { AutoSize = true, UseMnemonic = false, Tag = "accent", MaximumSize = new Size(480, 0), Margin = new Padding(0, 8, 0, 0) };
    protected readonly Button Ok;
    protected readonly Button Cancel = new() { Text = "Cancel", AutoSize = true, MinimumSize = new Size(90, 32), DialogResult = DialogResult.Cancel, Margin = new Padding(0) };

    protected KeyDialog(string title, string okText)
    {
        Text = title;
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Ok = new Button { Text = okText, Tag = "primary", AutoSize = true, MinimumSize = new Size(110, 32), Margin = new Padding(0, 0, 8, 0) };
        AcceptButton = Ok;
        CancelButton = Cancel;
        Controls.Add(Body);
    }

    /// <summary>Call at the end of the constructor: adds the error line and buttons, themes it.</summary>
    protected void Finish()
    {
        Body.Controls.Add(Error);
        var buttons = NewServerForm.Row(Ok, Cancel);
        buttons.Margin = new Padding(0, 14, 0, 0);
        Body.Controls.Add(buttons);
        Theme.Apply(this, Theme.Current.IsDark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected static Label Field(string text, bool first = false) => new() { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, first ? 0 : 10, 0, 3) };
    protected static Label Muted(string text, int top = 4) => new() { Text = text, AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(480, 0), Margin = new Padding(0, top, 0, 0) };
}

/// <summary>Asks for one secret (a passphrase); null if cancelled. The box is cleared when the dialog closes.</summary>
internal sealed class SecretPrompt : KeyDialog
{
    private readonly TextBox _box = new() { Width = 360, UseSystemPasswordChar = true };

    private SecretPrompt(string title, string prompt, string note) : base(title, "OK")
    {
        Body.Controls.Add(Field(prompt, first: true));
        Body.Controls.Add(_box);
        if (note != null) Body.Controls.Add(Muted(note, 8));
        Theme.AddPasswordReveal(_box);
        Ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        Finish();
    }

    public static string Ask(IWin32Window owner, string title, string prompt, string note = null)
    {
        using var f = new SecretPrompt(title, prompt, note);
        string value = f.ShowDialog(owner) == DialogResult.OK ? f._box.Text : null;
        f._box.Text = "";
        return value;
    }
}

/// <summary>New key: type, file name, comment, passphrase (with the generator), add to the agent.</summary>
internal sealed class NewSshKeyForm : KeyDialog
{
    private readonly ComboBox _type = new() { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _name = new() { Width = 360 };
    private readonly TextBox _comment = new() { Width = 360 };
    private readonly TextBox _pass = new() { Width = 320, UseSystemPasswordChar = true };
    private readonly TextBox _again = new() { Width = 320, UseSystemPasswordChar = true };
    private readonly ThemedCheckBox _agent = new() { Text = "Add it to the Windows SSH agent (type the passphrase once, not at every connection)", AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
    private readonly ThemedCheckBox _none = new() { Text = "No passphrase (not recommended)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private bool _nameEdited;

    public bool Rsa => _type.SelectedIndex == 1;
    public string KeyPath => Path.Combine(SshKeys.Folder, _name.Text.Trim());
    public string Comment => _comment.Text.Trim();
    public string Passphrase => _none.Checked ? "" : _pass.Text;
    public bool AddToAgent => _agent.Checked && _agent.Enabled;

    public NewSshKeyForm(AppSettings settings, bool agentRunning) : base("Generate SSH key", "Generate")
    {
        _type.Items.AddRange(new object[] { "ed25519 (recommended)", "RSA 4096 (for older servers)" });
        _type.SelectedIndex = 0;
        _type.SelectedIndexChanged += (_, _) => { if (!_nameEdited) _name.Text = FreeName(Rsa ? "id_rsa" : "id_ed25519"); };
        _name.Text = FreeName("id_ed25519");
        _name.TextChanged += (_, _) => _nameEdited = _name.Focused;
        _comment.Text = $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant();
        _agent.Enabled = agentRunning;
        _agent.Checked = agentRunning;

        Body.Controls.Add(Field("Type", first: true));
        Body.Controls.Add(_type);
        Body.Controls.Add(Field($"File name (in {SshKeys.Folder})"));
        Body.Controls.Add(_name);
        Body.Controls.Add(Field("Comment (shown on servers next to the key)"));
        Body.Controls.Add(_comment);
        Body.Controls.Add(Field("Passphrase"));
        Body.Controls.Add(NewServerForm.Row(_pass, PasswordGeneratorForm.DiceButton(settings, _pass, _again)));
        Body.Controls.Add(Field("Again"));
        Body.Controls.Add(_again);
        Body.Controls.Add(_agent);
        Body.Controls.Add(_none);
        _none.CheckedChanged += (_, _) => _pass.Enabled = _again.Enabled = !_none.Checked;
        if (!agentRunning) Body.Controls.Add(Muted("The SSH agent is off: turn it on in the SSH keys window to use this.", 2));
        Theme.AddPasswordReveal(_pass);
        Ok.Click += (_, _) => Check();
        Finish();
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { _again.Text = ""; base.OnFormClosed(e); }

    private static string FreeName(string stem)
    {
        string name = stem;
        for (int n = 2; File.Exists(Path.Combine(SshKeys.Folder, name)) || File.Exists(Path.Combine(SshKeys.Folder, name + ".pub")); n++) name = stem + "_" + n;
        return name;
    }

    private void Check()
    {
        Error.Text = "";
        string name = _name.Text.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
        { Error.Text = "Enter a file name (no folders, not ending in .pub)."; return; }
        if (File.Exists(KeyPath) || File.Exists(KeyPath + ".pub")) { Error.Text = "A key with that name already exists."; return; }
        if (_comment.Text.Contains('"')) { Error.Text = "The comment can't contain \"."; return; }
        if (!_none.Checked)
        {
            if (_pass.Text.Length == 0) { Error.Text = "Enter a passphrase (or generate one), or tick No passphrase."; return; }
            if (_pass.Text != _again.Text) { Error.Text = "The two passphrases aren't the same."; return; }
            if (_pass.Text.Length < 5) { Error.Text = "ssh-keygen needs a passphrase of at least 5 characters."; return; }
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}

/// <summary>Add, change or remove a key's passphrase.</summary>
internal sealed class PassphraseForm : KeyDialog
{
    private readonly TextBox _current = new() { Width = 360, UseSystemPasswordChar = true };
    private readonly TextBox _new = new() { Width = 320, UseSystemPasswordChar = true };
    private readonly TextBox _again = new() { Width = 320, UseSystemPasswordChar = true };
    private readonly bool _encrypted;
    public string Current => _current.Text;
    public string NewPassphrase => _new.Text;

    public PassphraseForm(AppSettings settings, SshKey key) : base($"Passphrase of {key.Name}", key.Encrypted ? "Change" : "Add passphrase")
    {
        _encrypted = key.Encrypted;
        bool first = true;
        if (key.Encrypted)
        {
            Body.Controls.Add(Field("Current passphrase", first: true));
            Body.Controls.Add(_current);
            Theme.AddPasswordReveal(_current);
            first = false;
        }
        Body.Controls.Add(Field("New passphrase", first));
        Body.Controls.Add(NewServerForm.Row(_new, PasswordGeneratorForm.DiceButton(settings, _new, _again)));
        Body.Controls.Add(Field("Again"));
        Body.Controls.Add(_again);
        Body.Controls.Add(Muted(key.Encrypted
            ? "Leave both empty to remove the passphrase (anyone who copies the file could then use the key)."
            : "The key file is rewritten in OpenSSH's own format, protected by the passphrase."));
        Theme.AddPasswordReveal(_new);
        Ok.Click += (_, _) => Check();
        Finish();
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { _again.Text = ""; base.OnFormClosed(e); }

    private void Check()
    {
        Error.Text = "";
        if (_encrypted && _current.Text.Length == 0) { Error.Text = "Enter the current passphrase."; return; }
        if (_new.Text != _again.Text) { Error.Text = "The two new passphrases aren't the same."; return; }
        if (!_encrypted && _new.Text.Length == 0) { Error.Text = "Enter the new passphrase."; return; }
        if (_new.Text.Length is > 0 and < 5) { Error.Text = "ssh-keygen needs a passphrase of at least 5 characters."; return; }
        if (_encrypted && _new.Text.Length == 0 &&
            MessageBox.Show(this, "Remove the passphrase? Anyone who copies the key file could then use it.", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        DialogResult = DialogResult.OK;
        Close();
    }
}

/// <summary>
/// Put on AWS servers: add (or remove) the public key in a user's ~/.ssh/authorized_keys on online Linux servers,
/// through Run Command, as root. Only the public key is sent. Optionally the ticked servers' SSH tabs use this key.
/// </summary>
internal sealed class PutKeyForm : KeyDialog
{
    // a plain list: ThemedListView draws its own rows and has no tick boxes
    private readonly ListView _list = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, Width = 720, Height = 260 };
    private readonly TextBox _user = new() { Width = 220 };
    private readonly ThemedCheckBox _useKey = new() { Text = "Use this key for these servers' SSH tabs", AutoSize = true, Checked = true, Margin = new Padding(0, 10, 0, 0) };
    private readonly Button _removeButton = new() { Text = "Remove from them instead", AutoSize = true, MinimumSize = new Size(0, 32), Margin = new Padding(0, 0, 8, 0) };
    private readonly SshKey _key;
    private readonly AppSettings _settings;
    private readonly SshKeyContext _context;
    private readonly CancellationTokenSource _cts = new();
    private bool _running;

    public PutKeyForm(SshKey key, AppSettings settings, SshKeyContext context) : base($"Put {key.Name} on AWS servers", "Put on servers")
    {
        _key = key; _settings = settings; _context = context;
        _list.Columns.Add("Server", 170);
        _list.Columns.Add("Where", 220);
        _list.Columns.Add("User", 100);
        _list.Columns.Add("Result", 220);
        var servers = context.Servers.Where(s => !s.IsSaved && s.Platform != "Windows" && s.Online).OrderBy(s => s.Name).ToList();
        foreach (var s in servers)
            _list.Items.Add(new ListViewItem(new[] { s.Name, string.Join(", ", new[] { s.Region, s.Os }.Where(v => !string.IsNullOrWhiteSpace(v))), context.DefaultUser(s) ?? "", "" })
            {
                Tag = s,
                // ticked already: the servers whose SSH tabs use this key
                Checked = settings.ServerKeys.TryGetValue(s.Id, out var own) && SshKeysForm.SamePath(own, key.Path),
            });
        _list.ItemChecked += (_, _) => Count();
        _user.PlaceholderText = "Each server's usual user (shown)";
        _user.TextChanged += (_, _) =>
        {
            foreach (ListViewItem item in _list.Items)
                item.SubItems[2].Text = _user.Text.Trim().Length > 0 ? _user.Text.Trim() : context.DefaultUser((Instance)item.Tag) ?? "";
        };

        Body.Controls.Add(Muted("Adds the public key to a user's authorized_keys through Run Command (no SSH needed), creating it with " +
                                "the right permissions if it's missing. Only the public key is sent. Linux servers that are online.", 0));
        Body.Controls.Add(Field("User on the servers"));
        Body.Controls.Add(_user);
        Body.Controls.Add(Field("Servers"));
        _list.Margin = new Padding(0);
        Body.Controls.Add(servers.Count == 0 ? Muted("No online Linux servers are listed for this profile.", 0) : _list);
        Body.Controls.Add(_useKey);
        Ok.Click += async (_, _) => await RunAsync(add: true);
        _removeButton.Click += async (_, _) => await RunAsync(add: false);
        Cancel.Text = "Close";
        Body.Controls.Add(Error);
        var buttons = NewServerForm.Row(Ok, _removeButton, Cancel);
        buttons.Margin = new Padding(0, 14, 0, 0);
        Body.Controls.Add(buttons);
        Theme.Apply(this, Theme.Current.IsDark);
        Count();
    }

    private List<ListViewItem> Ticked() => _list.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();

    private void Count()
    {
        int n = Ticked().Count;
        Ok.Text = n == 0 ? "Put on servers" : $"Put on {n} server{(n == 1 ? "" : "s")}";
        Ok.Enabled = _removeButton.Enabled = n > 0 && !_running;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_running) _cts.Cancel();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { _cts.Cancel(); _cts.Dispose(); base.OnFormClosed(e); }

    private async Task RunAsync(bool add)
    {
        Error.Text = "";
        var items = Ticked();
        if (items.Count == 0) { Error.Text = "Tick the servers to change."; return; }
        if (_user.Text.Trim().Length > 0 && !SshKeys.ValidUser(_user.Text.Trim())) { Error.Text = "Enter a Linux user name (letters, digits, _ . -, starting with a letter or _)."; return; }
        _running = true;
        Count();
        UseWaitCursor = true;
        int done = 0;
        try
        {
            using var gate = new SemaphoreSlim(5);
            await Task.WhenAll(items.Select(async item =>
            {
                var s = (Instance)item.Tag;
                string user = item.SubItems[2].Text.Trim();
                if (!SshKeys.ValidUser(user)) { item.SubItems[3].Text = "No valid user name"; return; }
                await gate.WaitAsync(_cts.Token);
                try
                {
                    item.SubItems[3].Text = "Running ...";
                    string output = await ServerAdmin.RunScriptAsync(_context.Profile, s.Region, s.Id, windows: false,
                        SshKeys.AuthorizedKeysScript(user, _key.PublicKey, add), _cts.Token, 120);
                    var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                    string bad = lines.FirstOrDefault(l => l.StartsWith('!'));
                    item.SubItems[3].Text = bad?[1..] ?? lines.LastOrDefault() ?? "Done";
                    if (bad == null)
                    {
                        done++;
                        if (_useKey.Checked)
                        {
                            // adding: the tabs use it; removing: tabs that used it go back to the usual key
                            if (add) _settings.ServerKeys[s.Id] = _key.Path;
                            else if (_settings.ServerKeys.TryGetValue(s.Id, out var own) && SshKeysForm.SamePath(own, _key.Path)) _settings.ServerKeys.Remove(s.Id);
                        }
                    }
                    Log.Write($"SSH keys: {(add ? "add" : "remove")} {_key.Fingerprint} for {user} on {s.Id}: {item.SubItems[3].Text}");
                }
                catch (OperationCanceledException) { item.SubItems[3].Text = "Stopped"; }
                catch (Exception ex)
                {
                    item.SubItems[3].Text = ex.Message.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith('!'))?[1..] ?? Aws.Friendly(ex);
                }
                finally { gate.Release(); }
            }));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (done > 0 && _useKey.Checked) _settings.Save();
            _running = false;
            if (!IsDisposed) { Count(); UseWaitCursor = false; }
        }
    }
}

/// <summary>Import into EC2: the public key as an EC2 key pair in chosen regions (for new servers).</summary>
internal sealed class ImportKeyPairForm : KeyDialog
{
    private readonly TextBox _name = new() { Width = 300 };
    private readonly ListView _regions = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, Width = 460, Height = 200 };
    private readonly SshKey _key;
    private readonly SshKeyContext _context;

    public ImportKeyPairForm(SshKey key, SshKeyContext context) : base($"Import {key.Name} into EC2", "Import")
    {
        _key = key; _context = context;
        Cancel.Text = "Close";
        _name.Text = Regex.Replace(Path.GetFileNameWithoutExtension(key.Name), @"[^A-Za-z0-9 ._\-]", "-");
        _regions.Columns.Add("Region", 160);
        _regions.Columns.Add("Result", 280);
        var withServers = context.Servers.Select(s => s.Region).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in context.Regions.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r))
            _regions.Items.Add(new ListViewItem(new[] { r, "" }) { Tag = r, Checked = withServers.Contains(r) });
        Body.Controls.Add(Field("Key pair name", first: true));
        Body.Controls.Add(_name);
        Body.Controls.Add(Field("Regions"));
        _regions.Margin = new Padding(0);
        Body.Controls.Add(_regions);
        Body.Controls.Add(Muted("Only the public key goes to AWS. New servers launched with this key pair accept this key for " +
                                "their default user. Needs ec2:ImportKeyPair."));
        Ok.Click += async (_, _) => await ImportAsync();
        Finish();
    }

    private async Task ImportAsync()
    {
        Error.Text = "";
        string name = _name.Text.Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9 ._\-]{1,255}$")) { Error.Text = "Use letters, digits, spaces and . _ - for the name."; return; }
        var items = _regions.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
        if (items.Count == 0) { Error.Text = "Tick at least one region."; return; }
        Ok.Enabled = false;
        UseWaitCursor = true;
        // the public key line without its comment: EC2 stores its own name
        string material = string.Join(' ', _key.PublicKey.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2));
        await Task.WhenAll(items.Select(async item =>
        {
            item.SubItems[1].Text = "Importing ...";
            try
            {
                using var ec2 = new AmazonEC2Client(Aws.Credentials(_context.Profile), Aws.Region((string)item.Tag));
                await ec2.ImportKeyPairAsync(new ImportKeyPairRequest { KeyName = name, PublicKeyMaterial = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(material)) });   // the API wants it base64-encoded
                item.SubItems[1].Text = "Imported";
                Log.Write($"SSH keys: imported {_key.Fingerprint} as key pair {name} in {item.Tag}");
            }
            catch (AmazonEC2Exception ex) when (ex.ErrorCode == "InvalidKeyPair.Duplicate")
            {
                item.SubItems[1].Text = "A key pair with this name already exists";
            }
            catch (Exception ex) { item.SubItems[1].Text = Aws.Friendly(ex); }
        }));
        if (IsDisposed) return;
        Ok.Enabled = true;
        UseWaitCursor = false;
    }
}

/// <summary>
/// A connection's or server's SSH key choice (3.35.0): as in Settings, a one-off key (AWS EC2 servers), ssh's usual
/// keys, a key from ~/.ssh, or another file. <see cref="Choice"/> is the stored value ("" = as in Settings).
/// </summary>
internal sealed class SshKeyCombo : ComboBox
{
    private sealed record Option(string Text, string Value) { public override string ToString() => Text; }
    private const string Browse = "\u0001browse";
    private readonly bool _instanceConnect;
    private Option _last;

    public SshKeyCombo(bool instanceConnect, string current)
    {
        _instanceConnect = instanceConnect;
        DropDownStyle = ComboBoxStyle.DropDownList;
        Width = 360;
        Fill(current);
        SelectedIndexChanged += (_, _) =>
        {
            if (SelectedItem is Option { Value: Browse })
            {
                using var dlg = new OpenFileDialog { Title = "Private key for this connection", Filter = "Private keys (*.pem;*.key;id_*)|*.pem;*.key;id_*|All files (*.*)|*.*",
                    InitialDirectory = Directory.Exists(SshKeys.Folder) ? SshKeys.Folder : "" };
                if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Fill(dlg.FileName);
                else SelectedItem = _last;
                return;
            }
            _last = SelectedItem as Option;
        };
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Choice => (SelectedItem as Option)?.Value is { } v && v != Browse ? v : "";

    private void Fill(string current)
    {
        current = (current ?? "").Trim();
        Items.Clear();
        Items.Add(new Option("As in Settings > Terminal & SSH", ""));
        if (_instanceConnect) Items.Add(new Option("One-off key from AWS (EC2 Instance Connect)", SshKeys.InstanceConnect));
        Items.Add(new Option("Your ~/.ssh keys and the SSH agent", SshKeys.UsualKeys));
        var paths = SshKeys.Scan(current.Length > 0 && current != SshKeys.InstanceConnect && current != SshKeys.UsualKeys ? new[] { current } : null)
            .Select(k => k.Path).ToList();
        foreach (var p in paths) Items.Add(new Option(p.StartsWith(SshKeys.Folder, StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(p) : p, p));
        if (current.Length > 0 && current != SshKeys.InstanceConnect && current != SshKeys.UsualKeys &&
            !paths.Any(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase)))
            Items.Add(new Option(current + " (not found)", current));
        Items.Add(new Option("Other key file ...", Browse));
        SelectedItem = Items.Cast<Option>().FirstOrDefault(o => string.Equals(o.Value, current, StringComparison.OrdinalIgnoreCase)) ?? Items[0];
        _last = SelectedItem as Option;
    }
}
