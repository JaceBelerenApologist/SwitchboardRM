using System.Drawing;
using System.Security.Cryptography;
using System.Windows.Forms;
using Amazon.EC2;
using Amazon.EC2.Model;

namespace SwitchboardRM;

/// <summary>
/// The Windows Administrator password of an EC2 server (3.29.0), as the console's "Get Windows password" gives it:
/// GetPasswordData returns the password Windows set at first boot, encrypted with the key pair's public key
/// (RSA, PKCS#1 v1.5); it's decrypted here with the private key the user pastes or picks. The key is never saved,
/// logged or sent anywhere: it's only held while the dialog is open.
/// </summary>
internal static class WindowsPassword
{
    /// <summary>The server's key pair name ("" if none) and its encrypted password ("" if there isn't one yet).</summary>
    public static async Task<(string KeyName, string Encrypted)> GetAsync(string profile, string region, string instanceId, CancellationToken ct)
    {
        using var ec2 = new AmazonEC2Client(Aws.Credentials(profile), Aws.Region(region));
        var described = await ec2.DescribeInstancesAsync(new DescribeInstancesRequest { InstanceIds = new List<string> { instanceId } }, ct);
        var inst = (described.Reservations ?? new()).SelectMany(r => r.Instances ?? new()).FirstOrDefault()
                   ?? throw new InvalidOperationException($"{instanceId} wasn't found in {region}.");
        var data = await ec2.GetPasswordDataAsync(new GetPasswordDataRequest { InstanceId = instanceId }, ct);
        return (inst.KeyName ?? "", (data.PasswordData ?? "").Trim());
    }

    /// <summary>Decrypts the password data with a PEM private key; throws <see cref="WrongKeyException"/> with a plain message.</summary>
    public static string Decrypt(string encrypted, string pem, string keyName)
    {
        pem = (pem ?? "").Trim();
        if (pem.Length == 0) throw new WrongKeyException("Paste the private key, or choose its .pem file.");
        if (pem.Contains("ENCRYPTED", StringComparison.Ordinal))
            throw new WrongKeyException("This key is protected by a passphrase. Use the key file as AWS gave it (without a passphrase).");
        if (pem.Contains("OPENSSH PRIVATE KEY", StringComparison.Ordinal))
            throw new WrongKeyException("This is an OpenSSH-format key. Windows passwords need the RSA .pem key pair file AWS gave you (BEGIN RSA PRIVATE KEY).");
        byte[] cipher;
        try { cipher = Convert.FromBase64String(encrypted); }
        catch (FormatException) { throw new WrongKeyException("AWS returned password data that couldn't be read."); }

        using var rsa = RSA.Create();
        try { rsa.ImportFromPem(pem); }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            throw new WrongKeyException("That isn't an RSA private key. Paste the whole .pem file, from -----BEGIN to the END----- line.");
        }
        try
        {
            return System.Text.Encoding.UTF8.GetString(rsa.Decrypt(cipher, RSAEncryptionPadding.Pkcs1));
        }
        catch (CryptographicException)
        {
            throw new WrongKeyException(string.IsNullOrEmpty(keyName)
                ? "This key doesn't decrypt the password: it isn't the private key of this server's key pair."
                : $"This key doesn't decrypt the password: it isn't the private key of key pair {keyName}.");
        }
    }
}

internal sealed class WrongKeyException : Exception
{
    public WrongKeyException(string message) : base(message) { }
}

/// <summary>Get Windows password: paste or choose the key, decrypt, show/copy, optionally use it as the server's sign-in.</summary>
internal sealed class WindowsPasswordForm : Form
{
    private const int FieldWidth = 440;
    private readonly string _profile, _region, _instanceId;
    private readonly AppSettings _settings;
    private readonly Label _keyPair = new() { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 8, 0, 0) };
    private readonly TextBox _key = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = false, AcceptsReturn = true, Width = FieldWidth, Height = 130, Margin = new Padding(0, 3, 0, 0) };
    private readonly Button _choose = new() { Text = "Choose file ...", AutoSize = true, MinimumSize = new Size(110, 30), Margin = new Padding(0, 6, 8, 0) };
    private readonly Button _decrypt = new() { Text = "Decrypt", Tag = "primary", AutoSize = true, MinimumSize = new Size(100, 30), Margin = new Padding(0, 6, 0, 0), Enabled = false };
    private readonly Label _error = new() { AutoSize = true, UseMnemonic = false, Tag = "accent", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 8, 0, 0) };
    private readonly FlowLayoutPanel _result = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Visible = false, Margin = new Padding(0, 10, 0, 0) };
    private readonly TextBox _password = new() { ReadOnly = true, UseSystemPasswordChar = true, Width = FieldWidth, Margin = new Padding(0, 3, 0, 0) };
    private readonly Button _useIt = new() { Text = "Use it for this server's sign-in", AutoSize = true, MinimumSize = new Size(100, 30), Margin = new Padding(0, 6, 0, 0) };
    private readonly Label _saved = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 6, 0, 0) };
    private readonly CancellationTokenSource _cts = new();
    private string _keyName = "", _encrypted;

    /// <summary>True when the password was saved as the server's sign-in.</summary>
    public bool SignInChanged { get; private set; }

    public WindowsPasswordForm(string profile, string region, string instanceId, string serverName, AppSettings settings)
    {
        _profile = profile;
        _region = region;
        _instanceId = instanceId;
        _settings = settings;
        Text = $"Windows password for {serverName}";
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _keyPair.Text = "Key pair: checking ...";
        _key.PlaceholderText = "Paste the private key here (-----BEGIN RSA PRIVATE KEY----- ...), or choose its .pem file";
        Theme.AddPasswordReveal(_password);

        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
        body.Controls.Add(Muted("The Administrator password Windows set when this server first started, decrypted on this PC " +
                                "with the server's key pair. The key isn't saved anywhere and isn't sent to AWS."));
        body.Controls.Add(_keyPair);
        body.Controls.Add(Label("Private key"));
        body.Controls.Add(_key);
        var keyButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0) };
        keyButtons.Controls.AddRange(new Control[] { _choose, _decrypt });
        body.Controls.Add(keyButtons);
        body.Controls.Add(_error);

        var copy = new Button { Text = "Copy", AutoSize = true, MinimumSize = new Size(90, 30), Margin = new Padding(0, 6, 8, 0) };
        var resultButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0) };
        resultButtons.Controls.AddRange(new Control[] { copy, _useIt });
        _result.Controls.Add(Label("User: Administrator    Password:"));
        _result.Controls.Add(_password);
        _result.Controls.Add(resultButtons);
        _result.Controls.Add(Muted("This is the password from the first start. If someone has changed it since, it no longer works: " +
                                   "AWS keeps returning the original."));
        _result.Controls.Add(_saved);
        body.Controls.Add(_result);

        var close = new Button { Text = "Close", AutoSize = true, MinimumSize = new Size(90, 32), DialogResult = DialogResult.Cancel, Margin = new Padding(0, 14, 0, 0) };
        body.Controls.Add(close);
        Controls.Add(body);
        CancelButton = close;

        _key.TextChanged += (_, _) => _decrypt.Enabled = _encrypted != null && _key.Text.Trim().Length > 0;
        _choose.Click += (_, _) => ChooseFile();
        _decrypt.Click += async (_, _) => await DecryptAsync();
        copy.Click += (_, _) => SecureClipboard.Copy(_password.Text);   // out of clipboard history, cleared after 30 s
        _useIt.Click += (_, _) => UseIt();
        Theme.Apply(this, Theme.Current.IsDark);
        _key.Font = Theme.CreateFont("Consolas", 8.5F);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _key.Focus();
        await LoadAsync();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cts.Cancel();
        _key.Text = "";        // don't leave the key in the control any longer than needed
        _password.Text = "";
        base.OnFormClosed(e);
    }

    /// <summary>Reads the key pair name and the encrypted password; the password data may not exist yet.</summary>
    private async Task<bool> LoadAsync()
    {
        _error.Text = "";
        try
        {
            var (keyName, encrypted) = await WindowsPassword.GetAsync(_profile, _region, _instanceId, _cts.Token);
            if (IsDisposed) return false;
            _keyName = keyName;
            _keyPair.Text = keyName.Length > 0 ? $"Key pair: {keyName}" : "Key pair: none";
            if (keyName.Length == 0)
            {
                _error.Text = "This server was launched without a key pair, so AWS has no password for it. " +
                              "Use Run command to set one with the SSM agent, or ask whoever built it.";
                _key.Enabled = _choose.Enabled = false;
                return false;
            }
            if (encrypted.Length == 0)
            {
                _error.Text = "There's no password yet: Windows hasn't finished setting up (try again in a few minutes), " +
                              "or the image it was launched from doesn't create one.";
                _encrypted = null;
                _decrypt.Enabled = _key.Text.Trim().Length > 0;   // Decrypt asks again
                return false;
            }
            _encrypted = encrypted;
            _decrypt.Enabled = _key.Text.Trim().Length > 0;
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (IsDisposed) return false;
            _keyPair.Text = "Key pair: unknown";
            _error.Text = Aws.Friendly(ex);
            _decrypt.Enabled = _key.Text.Trim().Length > 0;
            return false;
        }
    }

    private void ChooseFile()
    {
        // a fresh dialog each time: no remembered folder or file name (RestoreDirectory keeps the app's own folder unchanged)
        using var dlg = new OpenFileDialog
        {
            Title = _keyName.Length > 0 ? $"Choose the private key of key pair {_keyName}" : "Choose the private key",
            Filter = "Private keys (*.pem)|*.pem|All files (*.*)|*.*",
            RestoreDirectory = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var info = new FileInfo(dlg.FileName);
            if (info.Length > 64 * 1024) { _error.Text = "That file is too big to be a key."; return; }
            _key.Text = File.ReadAllText(dlg.FileName);
            _error.Text = "";
        }
        catch (Exception ex) { _error.Text = "The file couldn't be read: " + ex.Message; }
    }

    private async Task DecryptAsync()
    {
        _decrypt.Enabled = false;
        try
        {
            if (_encrypted == null && !await LoadAsync()) return;
            _error.Text = "";
            string password;
            try { password = WindowsPassword.Decrypt(_encrypted, _key.Text, _keyName); }
            catch (WrongKeyException ex)
            {
                _error.Text = ex.Message;
                return;
            }
            _key.Text = "";   // done with it
            _password.Text = password;
            _saved.Text = "";
            _result.Visible = true;
        }
        finally
        {
            if (!IsDisposed) _decrypt.Enabled = _encrypted != null && _key.Text.Trim().Length > 0;
        }
    }

    private void UseIt()
    {
        try
        {
            ServerSignIn.Set(_settings, _instanceId, @".\Administrator", _password.Text);
            SignInChanged = true;
            _saved.Text = @"Saved: this server now signs in as .\Administrator with this password. Tabs already open keep their sign-in until they reconnect.";
        }
        catch (Exception ex)
        {
            Log.Write("Saving a server's sign-in: " + ex);
            _saved.Text = "It couldn't be saved: " + ex.Message;
        }
    }

    private static Label Label(string text) =>
        new() { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 10, 0, 0) };

    private static Label Muted(string text) =>
        new() { Text = text, AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(FieldWidth, 0), Margin = new Padding(0, 3, 0, 0) };
}

/// <summary>
/// Right-click a Windows EC2 server > Reset password (3.35.0): sets a new password for a local user through Run
/// Command, without the key pair. The password is encrypted for the server (InsideRunner's one-off key), never put in
/// a command's parameters, and optionally saved as the server's own sign-in (Credential Manager, this PC only).
/// Not on domain controllers: they have no local users (Set-LocalUser refuses), and changing a domain account belongs
/// in the domain's own tools.
/// </summary>
internal sealed class ResetServerPasswordForm : Form
{
    private readonly string _profile, _region, _instanceId, _serverName;
    private readonly AppSettings _settings;
    private readonly TextBox _user = new() { Width = 220 };
    private readonly TextBox _password = new() { Width = 380, UseSystemPasswordChar = true };
    private readonly ThemedCheckBox _useForSignIn = new() { Text = "Use it as this server's sign-in (saved in Windows Credential Manager on this PC)", AutoSize = true, Checked = true, Margin = new Padding(0, 12, 0, 0) };
    private readonly Label _note = new() { AutoSize = true, MaximumSize = new Size(460, 0), Tag = "muted", Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _error = new() { AutoSize = true, MaximumSize = new Size(460, 0), Tag = "accent", Margin = new Padding(0, 10, 0, 0) };
    private readonly Button _reset = new() { Text = "Reset password", Tag = "primary", AutoSize = true, MinimumSize = new Size(130, 32), Margin = new Padding(0, 0, 8, 0) };
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;

    public bool SignInChanged { get; private set; }

    public ResetServerPasswordForm(string profile, string region, string instanceId, string serverName, AppSettings settings)
    {
        _profile = profile; _region = region; _instanceId = instanceId; _serverName = serverName; _settings = settings;
        Text = $"Reset a password on {serverName}";
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        // the server's own sign-in user if it's a local one (".\name"), else Administrator
        string current = ServerSignIn.User(settings, instanceId) ?? "";
        _user.Text = current.StartsWith(@".\", StringComparison.Ordinal) ? current[2..] : "Administrator";
        _note.Text = "Set through Run Command: the password is encrypted for the server and never sent as a command parameter. " +
                     "Anyone signed in as this user stays signed in. Needs the server online with the SSM agent connected.";
        Theme.AddPasswordReveal(_password);
        _reset.Click += async (_, _) => await ResetAsync();
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(96, 32), Margin = new Padding(0), DialogResult = DialogResult.Cancel };
        AcceptButton = _reset;
        CancelButton = cancel;
        var buttons = NewServerForm.Row(_reset, cancel);
        buttons.Margin = new Padding(0, 16, 0, 0);

        Label L(string text, bool first = false) => new() { Text = text, AutoSize = true, Margin = new Padding(0, first ? 0 : 10, 0, 3) };
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(22, 18, 22, 18) };
        body.Controls.AddRange(new Control[]
        {
            L("Local user", first: true), _user,
            L("New password"), NewServerForm.Row(_password, PasswordGeneratorForm.DiceButton(settings, _password)),
            _useForSignIn, _note, _error, buttons,
        });
        Controls.Add(body);
        Theme.Apply(this, Theme.Current.IsDark);
        UnsavedGuard.Attach(this);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // the reset is already on its way: closing now would leave the user not knowing the new password
        if (_busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _password.Text = "";
        _cts.Cancel();
        _cts.Dispose();
        base.OnFormClosed(e);
    }

    private async Task ResetAsync()
    {
        _error.Text = "";
        string user = _user.Text.Trim(), password = _password.Text;
        if (!System.Text.RegularExpressions.Regex.IsMatch(user, @"^[^""/\\\[\]:;|=,+*?<>@]{1,20}$"))
        { _error.Text = "Enter the local user's name (up to 20 characters, without \" / \\ [ ] : ; | = , + * ? < > @)."; return; }
        if (password.Length == 0) { _error.Text = "Enter the new password, or generate one."; return; }
        if (!PasswordGen.MeetsWindowsComplexity(password))
        { _error.Text = "Windows usually refuses this: use at least 8 characters with three of upper case, lower case, digits and symbols."; return; }

        _busy = true;
        _reset.Enabled = false;
        UseWaitCursor = true;
        _error.Tag = "muted";
        _error.ForeColor = Theme.Current.Muted;
        _error.Text = $"Changing {user}'s password on {_serverName} ...";
        try
        {
            var runner = new InsideRunner(_profile, _region, _instanceId, windows: true);
            string output = await runner.RunAsync(InsideScripts.ResetPassword(true, user, unlock: false), _cts.Token, 300, secret: password);
            if (!output.Contains("The password was changed."))
            {
                string why = string.Join(" ", output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('!')).Select(l => l[1..]));
                throw new InvalidOperationException(why.Length > 0 ? why : "The server didn't confirm the change.");
            }
            Log.Write($"Reset password: {user} on {_serverName} ({_instanceId}) changed");
            if (_useForSignIn.Checked)
            {
                ServerSignIn.Set(_settings, _instanceId, @".\" + user, password);
                SignInChanged = true;
            }
            _busy = false;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _busy = false;
            Log.Write($"Reset password on {_instanceId} failed: {ex.Message}");
            _error.Tag = "accent";
            _error.ForeColor = Theme.Current.AccentFore;
            string text = ex is InvalidOperationException ? ex.Message : Aws.Friendly(ex);
            _error.Text = "The password wasn't changed: " + (text.Contains("domain controller", StringComparison.OrdinalIgnoreCase)
                ? "this server is a domain controller, which has no local users. Change domain accounts in Active Directory."
                : text);
            _reset.Enabled = true;
        }
        finally { UseWaitCursor = false; }
    }
}
