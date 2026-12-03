namespace SwitchboardRM;

/// <summary>File > Export settings: what to put in the file, and the password for saved passwords.</summary>
internal sealed class ExportForm : VolumeDialog
{
    private readonly ThemedCheckBox _settings = Box("Settings (appearance, columns, regions, SSH, recent commands ...)");
    private readonly ThemedCheckBox _connections;
    private readonly ThemedCheckBox _profiles;
    private readonly ThemedCheckBox _tabs;
    private readonly ThemedCheckBox _passwords;
    private readonly TextBox _pass = new() { Width = 220, UseSystemPasswordChar = true, Enabled = false, Margin = new Padding(22, 0, 0, 0) };
    private readonly TextBox _confirm = new() { Width = 220, UseSystemPasswordChar = true, Enabled = false, Margin = new Padding(22, 0, 0, 0) };
    private readonly Label _problem = Problem();

    public bool WithSettings => _settings.Checked;
    public bool WithConnections => _connections.Checked;
    public bool WithProfiles => _profiles.Checked;
    public bool WithTabs => _tabs.Checked;
    public bool WithPasswords => _passwords.Checked;
    public string Password => _pass.Text;

    public ExportForm(int connections, int profiles, int tabs, int passwords) : base("Export settings", "Export ...")
    {
        _connections = Box($"Saved connections ({connections})", connections > 0);
        _profiles = Box($"AWS profiles ({profiles}): their sign-in settings, never AWS keys", profiles > 0);
        _tabs = Box($"Open tabs ({tabs}): reopened when the file is imported", tabs > 0);
        _passwords = Box($"Saved passwords ({passwords}): RDP and VNC, encrypted with a password you choose", passwords > 0, check: false);
        _settings.Checked = true;
        _passwords.CheckedChanged += (_, _) => _pass.Enabled = _confirm.Enabled = _passwords.Checked;

        var passLabel = Caption("Password for the saved passwords");
        passLabel.Margin = new Padding(22, 8, 0, 3);
        var confirmLabel = Caption("Type it again");
        confirmLabel.Margin = new Padding(22, 8, 0, 3);
        var passHint = Hint("You'll need it to import them. It can't be recovered: without it, the passwords in the file can't be read.");
        passHint.Margin = new Padding(22, 4, 0, 0);

        Body.Controls.AddRange(new Control[]
        {
            new Label { Text = "Choose what to put in the export file. Everything except the saved passwords is plain text: " +
                              "keep the file somewhere private all the same, since it lists your servers.",
                        AutoSize = true, UseMnemonic = false, MaximumSize = new Size(Width1, 0), Margin = new Padding(0, 0, 0, 6) },
            _settings, _connections, _profiles, _tabs, _passwords,
            passLabel, _pass, confirmLabel, _confirm, passHint,
            _problem,
        });
        Finish();
    }

    private static ThemedCheckBox Box(string text, bool enabled = true, bool check = true) =>
        new() { Text = text, AutoSize = true, Checked = enabled && check, Enabled = enabled, Margin = new Padding(0, 6, 0, 0) };

    protected override bool Accept()
    {
        string why = null;
        if (!WithSettings && !WithConnections && !WithProfiles && !WithTabs && !WithPasswords) why = "Tick at least one thing to export.";
        else if (WithPasswords && _pass.Text.Length < 8) why = "Choose a password of at least 8 characters for the saved passwords.";
        else if (WithPasswords && _pass.Text != _confirm.Text) why = "The two passwords don't match.";
        _problem.Text = why ?? "";
        _problem.Visible = why != null;
        return why == null;
    }
}

/// <summary>File > Import settings: what the file holds, what to bring in, and how.</summary>
internal sealed class ImportForm : VolumeDialog
{
    private readonly BackupContents _file;
    private readonly ThemedCheckBox _settings = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly ThemedCheckBox _connections = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly RadioButton _merge = new() { Text = "Add them, and update ones I already have", AutoSize = true, Checked = true, Margin = new Padding(22, 2, 0, 0) };
    private readonly RadioButton _replace = new() { Text = "Replace all my saved connections with the file's", AutoSize = true, Margin = new Padding(22, 0, 0, 0) };
    private readonly ThemedCheckBox _profiles = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly ThemedCheckBox _tabs = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly ThemedCheckBox _passwords = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly TextBox _pass = new() { Width = 220, UseSystemPasswordChar = true, Margin = new Padding(22, 0, 0, 0) };
    private readonly Label _problem = Problem();

    public bool WithSettings => _settings.Checked;
    public bool WithConnections => _connections.Checked;
    public bool ReplaceConnections => _replace.Checked;
    public bool WithProfiles => _profiles.Checked;
    public bool WithTabs => _tabs.Checked;
    /// <summary>The decrypted passwords (when ticked and the password was right), else null.</summary>
    public List<SavedSecret> Secrets { get; private set; }

    public ImportForm(BackupContents file, string fileName) : base("Import settings", "Import")
    {
        _file = file;
        var m = file.Manifest;
        Body.Controls.Add(new Label
        {
            Text = $"{fileName}\nExported by Switchboard {m.AppVersion} on {m.Created:d MMM yyyy, HH:mm}. Choose what to bring in:",
            AutoSize = true, UseMnemonic = false, MaximumSize = new Size(Width1, 0), Margin = new Padding(0, 0, 0, 6),
        });

        if (file.Settings != null)
        {
            _settings.Text = "Settings (replace mine; window position and the AWS profile in use stay as they are)";
            _settings.Checked = true;
            Body.Controls.Add(_settings);
        }
        if (file.Connections != null)
        {
            _connections.Text = $"Saved connections ({file.Connections.Count})";
            _connections.Checked = file.Connections.Count > 0;
            _connections.CheckedChanged += (_, _) => _merge.Enabled = _replace.Enabled = _connections.Checked;
            Body.Controls.AddRange(new Control[] { _connections, _merge, _replace });
        }
        if (file.AwsProfiles != null)
        {
            int profiles = file.AwsProfiles.Count(s => !s.IsSsoSession), sessions = file.AwsProfiles.Count - profiles;
            _profiles.Text = $"AWS profiles ({profiles}{(sessions > 0 ? $", and {sessions} SSO session(s)" : "")}): " +
                             "added, or updated if the name exists; you sign in to them as usual";
            _profiles.Checked = file.AwsProfiles.Count > 0;
            Body.Controls.Add(_profiles);
        }
        if (file.Tabs != null)
        {
            _tabs.Text = $"Tabs ({file.Tabs.Tabs.Count}): opened now, next to the ones already open";
            _tabs.Checked = file.Tabs.Tabs.Count > 0;
            Body.Controls.Add(_tabs);
        }
        if (file.PasswordsBlob != null)
        {
            _passwords.Text = "Saved passwords (RDP and VNC; a saved one with the same name is replaced)";
            _passwords.Checked = true;
            _passwords.CheckedChanged += (_, _) => _pass.Enabled = _passwords.Checked;
            var label = Caption("The password chosen when the file was exported");
            label.Margin = new Padding(22, 8, 0, 3);
            Body.Controls.AddRange(new Control[] { _passwords, label, _pass });
        }
        Body.Controls.Add(Hint("Before anything changes, the current saved connections and ~/.aws/config are copied to " +
                               "*.switchboard-backup files next to them."));
        Body.Controls.Add(_problem);
        Finish();
    }

    protected override bool Accept()
    {
        string why = null;
        Secrets = null;
        if (!WithSettings && !WithConnections && !WithProfiles && !WithTabs && !_passwords.Checked) why = "Tick at least one thing to import.";
        else if (_passwords.Checked)
        {
            if (_pass.Text.Length == 0) why = "Type the password for the saved passwords, or untick them.";
            else
            {
                Cursor = Cursors.WaitCursor;
                try
                {
                    Secrets = Backup.DecryptSecrets(_file.PasswordsBlob, _pass.Text);
                    if (Secrets == null) why = "That password doesn't open the saved passwords. Try again, or untick them.";
                }
                catch (Exception ex) { why = "The saved passwords can't be read: " + ex.Message; }
                finally { Cursor = Cursors.Default; }
            }
        }
        _problem.Text = why ?? "";
        _problem.Visible = why != null;
        return why == null;
    }
}
