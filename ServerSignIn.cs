using System.Drawing;
using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>
/// Per-server sign-in for AWS servers (3.29.0): the user to sign in as instead of the default, kept in
/// AppSettings.ServerUsers by instance ID (so a rename doesn't lose it). Windows servers: Remote Desktop's user, and
/// optionally its password, saved in Windows Credential Manager under "server:&lt;instance id&gt;", one entry per server:
/// local accounts often share a name (Administrator) but not a password, so saving by user name would mix them up.
/// Linux servers: the SSH login name (the password or key is handled by ssh as usual).
/// </summary>
internal static class ServerSignIn
{
    public const string KeyPrefix = "server:";
    private static string Key(string instanceId) => KeyPrefix + instanceId;

    /// <summary>The user set for this server, or null for the default sign-in.</summary>
    public static string User(AppSettings settings, string instanceId) =>
        !string.IsNullOrEmpty(instanceId) && settings.ServerUsers.TryGetValue(instanceId, out var u) && !string.IsNullOrWhiteSpace(u)
            ? u.Trim() : null;

    /// <summary>The password saved for this server, or null.</summary>
    public static string Password(string instanceId) => CredentialStore.Read(Key(instanceId));

    public static bool HasPassword(string instanceId) => CredentialStore.Exists(Key(instanceId));

    /// <param name="password">null = leave the saved password as it is; "" = forget it; else save it.</param>
    public static void Set(AppSettings settings, string instanceId, string user, string password)
    {
        settings.ServerUsers[instanceId] = user.Trim();
        settings.Save();
        if (password == null) return;
        if (password.Length == 0) CredentialStore.Delete(Key(instanceId));
        else CredentialStore.Save(Key(instanceId), password);
    }

    /// <summary>Back to the default sign-in; the server's saved password is deleted.</summary>
    public static void Clear(AppSettings settings, string instanceId)
    {
        if (settings.ServerUsers.Remove(instanceId)) settings.Save();
        try { CredentialStore.Delete(Key(instanceId)); } catch (Exception ex) { Log.Write("Forgetting a server's password: " + ex.Message); }
    }

    /// <summary>One line for tooltips and the Server window: who this server signs in as.</summary>
    public static string Describe(AppSettings settings, string instanceId, bool windows, string defaultUser)
    {
        string user = User(settings, instanceId);
        if (user == null)
            return string.IsNullOrWhiteSpace(defaultUser) ? "the default sign-in" : $"{defaultUser.Trim()} (default)";
        return windows ? user + (HasPassword(instanceId) ? " (password saved)" : " (password asked)") : user;
    }
}

/// <summary>Sign-in for this server: the default, or an account of its own (Windows: user and password; Linux: user).</summary>
internal sealed class ServerSignInForm : Form
{
    private const int FieldWidth = 360;
    private readonly RadioButton _useDefault = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
    private readonly RadioButton _useOwn = new() { Text = "Use this account:", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
    private readonly ComboBox _user = new() { Width = FieldWidth, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems, Margin = new Padding(22, 0, 0, 0) };
    private readonly TextBox _password = new() { Width = FieldWidth, UseSystemPasswordChar = true, Margin = new Padding(22, 0, 0, 0) };
    private readonly ThemedCheckBox _save = new() { Text = "Save the password in Windows Credential Manager", AutoSize = true, Checked = true, Margin = new Padding(22, 6, 0, 0) };
    private readonly Label _error = new() { AutoSize = true, UseMnemonic = false, Tag = "accent", MaximumSize = new Size(FieldWidth + 22, 0), Margin = new Padding(0, 8, 0, 0) };
    private readonly AppSettings _settings;
    private readonly string _instanceId;
    private readonly bool _windows, _hadPassword;
    private readonly List<Control> _ownControls = new();
    private readonly SshKeyCombo _key;

    public ServerSignInForm(string serverName, string instanceId, bool windows, AppSettings settings, string defaultUser)
    {
        _settings = settings;
        _instanceId = instanceId;
        _windows = windows;
        _hadPassword = windows && ServerSignIn.HasPassword(instanceId);
        Text = $"Sign-in for {serverName}";
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        string current = ServerSignIn.User(settings, instanceId);
        _useDefault.Text = string.IsNullOrWhiteSpace(defaultUser)
            ? "Use the default sign-in"
            : $"Use the default sign-in ({defaultUser.Trim()})";
        _useDefault.Checked = current == null;
        _useOwn.Checked = current != null;
        _user.Items.AddRange(settings.RecentConnectAs.Where(u => !string.IsNullOrWhiteSpace(u)).Cast<object>().ToArray());
        _user.Text = current ?? "";
        _password.PlaceholderText = _hadPassword ? "Saved (leave empty to keep it)" : "Optional";
        _save.Checked = !_windows || _hadPassword || current == null;
        Theme.AddPasswordReveal(_password);

        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
        body.Controls.Add(Muted(windows
            ? "Who Remote Desktop signs in as on this server. Connect as can still use someone else for one tab."
            : "The login name SSH uses on this server. Connect as can still use someone else for one tab.", 0));
        body.Controls.Add(Spacer());
        body.Controls.Add(_useDefault);
        body.Controls.Add(_useOwn);
        AddOwn(body, Label("User"));
        AddOwn(body, _user);
        AddOwn(body, Muted(windows
            ? "A local account on a server that isn't on the domain: .\\user (or SERVER\\user). A domain account: DOMAIN\\user or user@domain."
            : "The password or key is asked for in the terminal, or comes from your SSH keys and ssh config, as usual."));
        if (windows)
        {
            AddOwn(body, Label("Password"));
            AddOwn(body, _password);
            AddOwn(body, _save);
            AddOwn(body, Muted("Saved for this server only, even if another server has a user with the same name. " +
                               "Not saved: Remote Desktop asks when you connect."));
        }
        if (!windows)
        {
            // which key SSH uses for this server: independent of the user choice above
            settings.ServerKeys.TryGetValue(instanceId, out var currentKey);
            _key = new SshKeyCombo(instanceConnect: instanceId.StartsWith("i-", StringComparison.OrdinalIgnoreCase), currentKey) { Width = FieldWidth + 22 };
            var keyLabel = Label("SSH key");
            keyLabel.Margin = new Padding(0, 14, 0, 3);
            body.Controls.Add(keyLabel);
            body.Controls.Add(_key);
            body.Controls.Add(Muted("A one-off key from AWS needs nothing set up on your PC: AWS puts a new key on the server for 60 seconds " +
                                    "at each connection (the server needs the ec2-instance-connect package; Amazon Linux and Ubuntu have it).", 0));
        }
        body.Controls.Add(_error);

        var ok = new Button { Text = "Save", Tag = "primary", AutoSize = true, MinimumSize = new Size(100, 32), Margin = new Padding(0, 0, 8, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(90, 32), DialogResult = DialogResult.Cancel, Margin = new Padding(0) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        body.Controls.Add(buttons);
        Controls.Add(body);
        AcceptButton = ok;
        CancelButton = cancel;

        _useDefault.CheckedChanged += (_, _) => UpdateEnabled();
        _useOwn.CheckedChanged += (_, _) => UpdateEnabled();
        _save.CheckedChanged += (_, _) => _password.Enabled = _useOwn.Checked && _save.Checked;
        ok.Click += (_, _) => Save();
        Theme.Apply(this, Theme.Current.IsDark);
        UnsavedGuard.Attach(this);   // asks before closing with unsaved edits
        UpdateEnabled();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_useOwn.Checked) _user.Focus();
    }

    private void AddOwn(Control body, Control c)
    {
        if (c.Margin.Left == 0) c.Margin = new Padding(22, c.Margin.Top, c.Margin.Right, c.Margin.Bottom);
        _ownControls.Add(c);
        body.Controls.Add(c);
    }

    private void UpdateEnabled()
    {
        foreach (var c in _ownControls) c.Enabled = _useOwn.Checked;
        _password.Enabled = _useOwn.Checked && _save.Checked;
    }

    private void Save()
    {
        _error.Text = "";
        try
        {
            if (_useDefault.Checked)
            {
                ServerSignIn.Clear(_settings, _instanceId);
            }
            else
            {
                string user = _user.Text.Trim();
                if (user.Length == 0) { _error.Text = "Enter the user to sign in as, or choose the default sign-in."; return; }
                string previous = ServerSignIn.User(_settings, _instanceId);
                bool sameUser = string.Equals(previous, user, StringComparison.OrdinalIgnoreCase);
                string password;
                if (!_windows) password = "";                                     // nothing to keep for SSH
                else if (!_save.Checked) password = "";                           // forget any saved one
                else if (_password.Text.Length > 0) password = _password.Text;    // the new one
                else if (_hadPassword && sameUser) password = null;               // keep it
                else
                {
                    _error.Text = "Enter the password to save, or untick saving it (Remote Desktop then asks).";
                    return;
                }
                ServerSignIn.Set(_settings, _instanceId, user, password);
            }
            if (_key != null)
            {
                if (_key.Choice.Length == 0) _settings.ServerKeys.Remove(_instanceId);
                else _settings.ServerKeys[_instanceId] = _key.Choice;
                _settings.Save();
            }
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            Log.Write("Saving a server's sign-in: " + ex);
            _error.Text = "It couldn't be saved: " + ex.Message;
        }
    }

    private static Label Label(string text) =>
        new() { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(22, 10, 0, 3) };

    private static Label Muted(string text, int left = 22) =>
        new() { Text = text, AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(left, 3, 0, 0) };

    private static Control Spacer() => new Panel { Height = 6, Width = 1, Margin = new Padding(0) };
}
