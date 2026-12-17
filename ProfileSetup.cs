using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>Adding and editing AWS profiles, all in the app: a name and sign-in type, then that type's settings form.</summary>
internal static class ProfileSetup
{
    /// <summary>Show the Add profile dialog and start the setup. Returns the new profile's name, or null if cancelled.</summary>
    public static string Add(IWin32Window owner)
    {
        using var f = new AddProfileForm(Aws.ListProfiles());
        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        return Setup(owner, f.ProfileName, f.Choice, isNew: true) ? f.ProfileName : null;
    }

    /// <summary>The chosen type's settings form for a profile. True if saved.</summary>
    private static bool Setup(IWin32Window owner, string profile, AddProfileForm.Kind kind, bool isNew)
    {
        using Form settings = kind switch
        {
            AddProfileForm.Kind.Sso => new SsoProfileForm(profile, isNew),
            AddProfileForm.Kind.AccessKeys => new AccessKeysProfileForm(profile, isNew),
            _ => new MicrosoftProfileForm(profile, isNew),
        };
        if (settings.ShowDialog(owner) != DialogResult.OK) return false;
        if (isNew) Log.Write($"Added AWS profile {profile} ({kind})");
        return true;
    }

    /// <summary>
    /// Edit a profile's sign-in settings in the form for its kind: Microsoft, SSO, or access keys. A profile set up
    /// another way (a role, credential_process, keys another tool writes) is left as it is, with a note saying so; one
    /// with nothing yet asks which kind it should be. True if saved.
    /// </summary>
    public static bool Edit(IWin32Window owner, string profile)
    {
        profile = string.IsNullOrWhiteSpace(profile) ? "default" : profile.Trim();
        switch (Aws.KindOf(profile))
        {
            case ProfileKind.Microsoft: return Setup(owner, profile, AddProfileForm.Kind.Microsoft, isNew: false);
            case ProfileKind.Sso: return Setup(owner, profile, AddProfileForm.Kind.Sso, isNew: false);
        }
        switch (Aws.SourceOf(profile))
        {
            case Aws.KeySource.AccessKeys: return Setup(owner, profile, AddProfileForm.Kind.AccessKeys, isNew: false);
            case Aws.KeySource.None:
                {
                    // nothing set up yet: which kind?
                    using var f = new AddProfileForm(Array.Empty<string>(), profile);
                    return f.ShowDialog(owner) == DialogResult.OK && Setup(owner, profile, f.Choice, isNew: !Aws.ListProfiles().Contains(profile, StringComparer.OrdinalIgnoreCase));
                }
            default:
                MessageBox.Show(owner, $"The profile {profile} uses {Aws.DescribeSource(profile)}, set up outside Switchboard (in " +
                                       "~/.aws/config, or by the tool that writes its keys). Switchboard uses it as it is; change it there.",
                    "Edit profile", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
        }
    }

    /// <summary>Confirm, then delete the profile from this PC's AWS files. True if it was removed.</summary>
    public static bool Remove(IWin32Window owner, string profile)
    {
        if (string.IsNullOrWhiteSpace(profile)) return false;
        var answer = MessageBox.Show(owner,
            $"Remove the AWS profile \"{profile}\" from this PC?\n\n" +
            "This deletes its settings from ~/.aws/config and its keys from ~/.aws/credentials (backups of both are " +
            "saved as *.switchboard-backup). Other tools on this PC that use it, such as the AWS CLI, lose it too.\n\n" +
            "Nothing in AWS itself changes, and you can add the profile again later.",
            "Remove profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return false;

        try
        {
            int sections = Aws.RemoveProfile(profile);
            Log.Write($"Removed AWS profile {profile} ({sections} section(s))");
            if (sections == 0)
                MessageBox.Show(owner, $"\"{profile}\" wasn't in your AWS files, so there was nothing to remove.",
                    "Remove profile", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Remove profile failed: " + ex);
            MessageBox.Show(owner, "Couldn't remove the profile: " + ex.Message, "Remove profile",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }
}

/// <summary>Name and sign-in type for a new AWS profile.</summary>
internal sealed class AddProfileForm : Form
{
    public enum Kind { Microsoft, Sso, AccessKeys }
    public string ProfileName => _txtName.Text.Trim();
    public Kind Choice => (Kind)Math.Max(0, _cboType.SelectedIndex);
    private bool Sso => Choice == Kind.Sso;
    private readonly bool _fixedName;

    private readonly TextBox _txtName = new() { Width = 340, PlaceholderText = "e.g. Production, Dev" };
    private readonly ComboBox _cboType = new() { Width = 340, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _lblError = new() { AutoSize = true, Tag = "accent", Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _lblNote = new()
    {
        AutoSize = true, MaximumSize = new Size(340, 0), Tag = "muted", Margin = new Padding(0, 8, 0, 0),
    };
    private readonly HashSet<string> _existing;

    /// <summary>fixedName: choosing the kind for an existing profile name (Edit profile on a profile with nothing set up).</summary>
    public AddProfileForm(IEnumerable<string> existing, string fixedName = null)
    {
        _existing = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        _fixedName = fixedName != null;
        if (_fixedName) { _txtName.Text = fixedName; _txtName.ReadOnly = true; }

        Text = _fixedName ? $"Set up {fixedName}" : "Add AWS profile";
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _cboType.Items.AddRange(new object[] { "Microsoft sign-in (Entra ID)", "AWS IAM Identity Center (SSO)", "Access keys (IAM user)" });
        _cboType.SelectedIndex = 0;
        _cboType.SelectedIndexChanged += (_, _) => UpdateNote();
        UpdateNote();

        var ok = new Button { Text = "Next", Tag = "primary", AutoSize = true, MinimumSize = new Size(120, 32), Margin = new Padding(0, 0, 8, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(96, 32), Margin = new Padding(0), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => TryAdd();
        AcceptButton = ok;
        CancelButton = cancel;

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });

        var body = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(22, 18, 22, 18),
        };
        body.Controls.AddRange(new Control[]
        {
            new Label { Text = "Profile name", AutoSize = true, Margin = new Padding(0, 0, 0, 3) }, _txtName,
            new Label { Text = "Sign-in type", AutoSize = true, Margin = new Padding(0, 10, 0, 3) }, _cboType,
            _lblNote,
            new Label
            {
                Text = "Using a role, saml2aws, aws-vault, Granted or another sign-in tool? Set the profile up with that tool " +
                       "or in ~/.aws/config: it shows in the profile list by itself, and Switchboard uses its keys as they are.",
                AutoSize = true, MaximumSize = new Size(340, 0), Tag = "muted", Margin = new Padding(0, 10, 0, 0),
            },
            _lblError, buttons,
        });
        Controls.Add(body);
        Theme.Apply(this, Theme.Current.IsDark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    private void UpdateNote() => _lblNote.Text = Choice switch
    {
        Kind.Sso => "Next: your SSO start URL, account and role. Have your AWS access portal details ready.",
        Kind.AccessKeys => "Next: an IAM user's access key ID and secret access key (IAM > Users > Security credentials). " +
                           "They're kept in ~/.aws/credentials, as the AWS CLI does.",
        _ => "Next: your organisation's Entra tenant ID and the AWS app's ID URI (filled in for you if another " +
             "profile on this PC already has them), plus the account to sign in with.",
    };

    private void TryAdd()
    {
        string name = ProfileName;
        if (_fixedName) { DialogResult = DialogResult.OK; Close(); return; }
        if (name.Length == 0) { _lblError.Text = "Type a name for the profile."; return; }
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9._-]+$"))
        {
            _lblError.Text = "Use letters, numbers, dots, dashes and underscores only (no spaces).";
            return;
        }
        if (_existing.Contains(name))
        {
            _lblError.Text = $"There's already a profile called {name}. Pick it from the list instead.";
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}
