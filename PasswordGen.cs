using System.Drawing;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>What the password generator makes (remembered in AppSettings.PasswordOptions).</summary>
internal sealed class PasswordOptions
{
    public bool Words { get; set; }               // a passphrase of random words instead of random characters
    public int Length { get; set; } = 20;         // characters
    public int WordCount { get; set; } = 5;       // words
    public bool Upper { get; set; } = true;
    public bool Lower { get; set; } = true;
    public bool Digits { get; set; } = true;
    public bool Symbols { get; set; } = true;
    public bool NoLookAlikes { get; set; } = true;
    public bool NoScriptBreakers { get; set; }
}

/// <summary>
/// Passwords and passphrases from Windows' cryptographic random number generator (RandomNumberGenerator: no modulo
/// bias). Characters: every ticked set appears at least once (drawn again until it does, which keeps every password
/// equally likely among those that qualify). Words: the EFF large word list (7,776 words, 12.9 bits each, CC BY 3.0),
/// capitalised and joined by dashes, with one digit added so it meets Windows' complexity rules too.
/// </summary>
internal static class PasswordGen
{
    public const int MinLength = 8, MaxLength = 128, MinWords = 3, MaxWords = 12;
    private const string UpperSet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ", LowerSet = "abcdefghijklmnopqrstuvwxyz", DigitSet = "0123456789";
    private const string SymbolSet = "!@#$%^&*-_=+?~.:,;()[]{}<>|/\\\"'`";
    /// <summary>Characters that look alike in many fonts.</summary>
    public const string LookAlikes = "0Oo1lI|`'";
    /// <summary>Characters that need escaping in scripts, command lines, URLs or config files.</summary>
    public const string ScriptBreakers = "\"'`\\/&%$^|<>;";

    private static string[] _words;

    /// <summary>The word list, embedded in the exe.</summary>
    internal static string[] Words()
    {
        if (_words != null) return _words;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SwitchboardRM.wordlist.eff_large_wordlist.txt");
        using var r = new StreamReader(s);
        return _words = r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>The character sets the options allow, each already filtered.</summary>
    internal static List<string> Sets(PasswordOptions o)
    {
        string Filter(string set) => new(set.Where(c => !(o.NoLookAlikes && LookAlikes.Contains(c)) &&
                                                        !(o.NoScriptBreakers && ScriptBreakers.Contains(c))).ToArray());
        var sets = new List<string>();
        if (o.Upper) sets.Add(Filter(UpperSet));
        if (o.Lower) sets.Add(Filter(LowerSet));
        if (o.Digits) sets.Add(Filter(DigitSet));
        if (o.Symbols) sets.Add(Filter(SymbolSet));
        sets.RemoveAll(s => s.Length == 0);
        if (sets.Count == 0) sets.Add(Filter(LowerSet));   // nothing ticked: lower case rather than nothing
        return sets;
    }

    public static string Generate(PasswordOptions o)
    {
        if (o.Words)
        {
            var list = Words();
            int count = Math.Clamp(o.WordCount, MinWords, MaxWords);
            var words = Enumerable.Range(0, count).Select(_ => list[RandomNumberGenerator.GetInt32(list.Length)])
                                  .Select(w => char.ToUpperInvariant(w[0]) + w[1..]).ToArray();
            int at = RandomNumberGenerator.GetInt32(count);
            words[at] += RandomNumberGenerator.GetInt32(10).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return string.Join("-", words);
        }
        var sets = Sets(o);
        string all = string.Concat(sets);
        int length = Math.Clamp(o.Length, Math.Max(MinLength, sets.Count), MaxLength);
        while (true)
        {
            var chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
            if (sets.All(set => chars.Any(set.Contains))) return new string(chars);
        }
    }

    /// <summary>Roughly how many bits of randomness a password made with these options has (a guessing estimate).</summary>
    public static double Bits(PasswordOptions o)
    {
        if (o.Words)
        {
            int count = Math.Clamp(o.WordCount, MinWords, MaxWords);
            return count * Math.Log2(Words().Length) + Math.Log2(10 * count);
        }
        int pool = string.Concat(Sets(o)).Length;
        return Math.Clamp(o.Length, MinLength, MaxLength) * Math.Log2(Math.Max(2, pool));
    }

    public static string Strength(double bits) => bits switch
    {
        < 50 => "Weak",
        < 70 => "Fair",
        < 100 => "Strong",
        _ => "Very strong",
    };

    /// <summary>Windows' "meets complexity requirements": at least 3 of upper case, lower case, digits, other characters.</summary>
    public static bool MeetsWindowsComplexity(string password) =>
        password.Length >= 8 &&
        new[] { password.Any(char.IsUpper), password.Any(char.IsLower), password.Any(char.IsDigit),
                password.Any(c => !char.IsLetterOrDigit(c)) }.Count(x => x) >= 3;
}

/// <summary>
/// Copying a password: kept out of Windows clipboard history and cloud clipboard sync (the formats Windows checks for
/// that), and cleared after a while if it's still what's on the clipboard.
/// </summary>
internal static class SecureClipboard
{
    private static System.Windows.Forms.Timer _clear;
    private static string _copied;

    public static void Copy(string text, int seconds = 30)
    {
        if (string.IsNullOrEmpty(text)) return;
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        var no = BitConverter.GetBytes(0);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(no));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(no));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(no));
        try { Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 100); }
        catch (Exception ex) { Log.Write("Copy password: " + ex.Message); return; }
        _copied = text;
        _clear?.Dispose();
        _clear = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        _clear.Tick += (_, _) => { ClearNow(); };
        _clear.Start();
    }

    /// <summary>Clear the clipboard now if it still holds the copied password (also on exit).</summary>
    public static void ClearNow()
    {
        _clear?.Dispose();
        _clear = null;
        if (_copied == null) return;
        try { if (Clipboard.ContainsText() && Clipboard.GetText() == _copied) Clipboard.Clear(); }
        catch (Exception ex) { Log.Write("Clear copied password: " + ex.Message); }
        _copied = null;
    }
}

/// <summary>
/// Tools > Password generator (a window of its own), and the dice button beside boxes for a new password
/// (Pick: Use fills the box). The options are remembered.
/// </summary>
internal sealed class PasswordGeneratorForm : Form
{
    private readonly AppSettings _settings;
    private readonly PasswordOptions _o;
    private readonly TextBox _result = new() { Width = 440, ReadOnly = true, Font = new Font("Consolas", 12F) };
    private readonly ProgressBar _bar = new() { Width = 440, Height = 6, Maximum = 128, Margin = new Padding(0, 6, 0, 0) };
    // as wide as the password box, wrapping if needed: the window sizes itself to its contents, so a longer line grew it
    private readonly Label _strength = new() { AutoSize = true, Tag = "muted", Margin = new Padding(0, 4, 0, 0), MinimumSize = new Size(440, 0), MaximumSize = new Size(440, 0) };
    private readonly RadioButton _chars = new() { Text = "Random characters", AutoSize = true };
    private readonly RadioButton _words = new() { Text = "Words (passphrase)", AutoSize = true };
    // a slider with the number beside it; together as wide as the password box
    private readonly ThemedSlider _length = new() { Width = 400, Margin = new Padding(0, 2, 8, 0) };
    private readonly Label _lengthValue = new() { AutoSize = false, Width = 32, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(0, 2, 0, 0) };
    private readonly Label _lengthLabel = new() { AutoSize = true, Margin = new Padding(0, 10, 0, 3) };
    private readonly ThemedCheckBox _upper = new() { Text = "A-Z", AutoSize = true }, _lower = new() { Text = "a-z", AutoSize = true },
        _digits = new() { Text = "0-9", AutoSize = true }, _symbols = new() { Text = "!@#$ ...", AutoSize = true };
    private readonly ThemedCheckBox _lookAlikes = new() { Text = "Leave out look-alikes (0 O o 1 l I)", AutoSize = true };
    private readonly ThemedCheckBox _breakers = new() { Text = "Leave out characters that break scripts or URLs (\" ' ` \\ / & % $ ^ | < > ;)", AutoSize = true };
    private readonly FlowLayoutPanel _setsRow;
    private bool _loading;

    /// <summary>The password chosen with Use (Pick only).</summary>
    public string Chosen { get; private set; }

    private PasswordGeneratorForm(AppSettings settings, bool pick)
    {
        _settings = settings;
        _o = settings.PasswordOptions ??= new PasswordOptions();
        Text = "Password generator";
        if (AppIcon.Icon != null) Icon = AppIcon.Icon;
        Font = new Font("Segoe UI", 9.5F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = !pick;
        ShowInTaskbar = !pick;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _lengthLabel.UseMnemonic = _breakers.UseMnemonic = false;

        _setsRow = NewServerForm.Row(_upper, _lower, _digits, _symbols);
        foreach (Control c in _setsRow.Controls) c.Margin = new Padding(0, 4, 14, 0);
        var copy = new Button { Text = "Copy", Tag = "primary", AutoSize = true, MinimumSize = new Size(100, 32), Margin = new Padding(0, 0, 8, 0) };
        var close = new Button { Text = pick ? "Cancel" : "Close", AutoSize = true, MinimumSize = new Size(96, 32), Margin = new Padding(0), DialogResult = DialogResult.Cancel };
        // DialogResult only closes a modal dialog: from the Tools menu this is an ordinary window
        close.Click += (_, _) => Close();
        copy.Click += async (_, _) =>
        {
            SecureClipboard.Copy(_result.Text);
            // a moment's confirmation on the button itself (the note below says it's cleared after 30 s)
            copy.Text = "Copied";
            await Task.Delay(1500);
            if (!copy.IsDisposed) copy.Text = "Copy";
        };
        // a new password: the circular-arrow button at the end of the password box (and F5)
        Theme.AddBoxButton(_result, Icons.Refresh, "New password (F5)", Make);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.F5) { Make(); e.Handled = true; } };
        CancelButton = close;
        var buttons = NewServerForm.Row(copy, close);
        if (pick)
        {
            var use = new Button { Text = "Use this password", Tag = "primary", AutoSize = true, MinimumSize = new Size(140, 32), Margin = new Padding(0, 0, 8, 0) };
            use.Click += (_, _) => { Chosen = _result.Text; DialogResult = DialogResult.OK; Close(); };
            copy.Tag = null;
            buttons.Controls.Add(use);
            buttons.Controls.SetChildIndex(use, 0);
            AcceptButton = use;
        }
        buttons.Margin = new Padding(0, 16, 0, 0);

        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(22, 18, 22, 18) };
        body.Controls.AddRange(new Control[]
        {
            _result, _bar, _strength,
            NewServerForm.Row(_chars, _words),
            _lengthLabel, NewServerForm.Row(_length, _lengthValue),
            _setsRow, _lookAlikes, _breakers,
            NewServerForm.Note("Copied passwords are kept out of Windows clipboard history and cleared from the clipboard after 30 seconds.", width: 440),
            buttons,
        });
        // the same left edge as the A-Z row above them (a CheckBox's default margin would push them 3 px right)
        _lookAlikes.Margin = _breakers.Margin = new Padding(0, 3, 3, 3);
        _chars.Margin = new Padding(0, 12, 18, 0);
        _words.Margin = new Padding(0, 12, 0, 0);
        Controls.Add(body);

        _loading = true;
        _words.Checked = _o.Words;
        _chars.Checked = !_o.Words;
        _upper.Checked = _o.Upper; _lower.Checked = _o.Lower; _digits.Checked = _o.Digits; _symbols.Checked = _o.Symbols;
        _lookAlikes.Checked = _o.NoLookAlikes; _breakers.Checked = _o.NoScriptBreakers;
        _loading = false;
        ModeChanged();
        foreach (var c in new Control[] { _upper, _lower, _digits, _symbols, _lookAlikes, _breakers })
            ((CheckBox)c).CheckedChanged += (_, _) => OptionsChanged();
        _chars.CheckedChanged += (_, _) => { if (!_loading) ModeChanged(); };
        _length.ValueChanged += (_, _) => { _lengthValue.Text = _length.Value.ToString(); OptionsChanged(); };
        Theme.Apply(this, Theme.Current.IsDark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    private void ModeChanged()
    {
        _loading = true;
        _o.Words = _words.Checked;
        _lengthLabel.Text = _o.Words ? "Words" : "Length";
        _length.Minimum = _o.Words ? PasswordGen.MinWords : PasswordGen.MinLength;
        _length.Maximum = _o.Words ? PasswordGen.MaxWords : PasswordGen.MaxLength;
        _length.Value = Math.Clamp(_o.Words ? _o.WordCount : _o.Length, _length.Minimum, _length.Maximum);
        _lengthValue.Text = _length.Value.ToString();
        _setsRow.Enabled = _lookAlikes.Enabled = _breakers.Enabled = !_o.Words;
        _loading = false;
        OptionsChanged();
    }

    private void OptionsChanged()
    {
        if (_loading) return;
        if (_o.Words) _o.WordCount = _length.Value; else _o.Length = _length.Value;
        _o.Upper = _upper.Checked; _o.Lower = _lower.Checked; _o.Digits = _digits.Checked; _o.Symbols = _symbols.Checked;
        _o.NoLookAlikes = _lookAlikes.Checked; _o.NoScriptBreakers = _breakers.Checked;
        _settings.Save();
        Make();
    }

    private string StrengthText()
    {
        double bits = PasswordGen.Bits(_o);
        return $"{PasswordGen.Strength(bits)}: about {bits:0} bits" +
               (PasswordGen.MeetsWindowsComplexity(_result.Text) ? "  ·  meets Windows complexity rules" : "  ·  doesn't meet Windows complexity rules");
    }

    private void Make()
    {
        _result.Text = PasswordGen.Generate(_o);
        _bar.Value = (int)Math.Clamp(PasswordGen.Bits(_o), 0, _bar.Maximum);
        _strength.Text = StrengthText();
    }

    private static PasswordGeneratorForm _open;

    /// <summary>Tools > Password generator: one window, brought forward if already open.</summary>
    public static void ShowTool(IWin32Window owner, AppSettings settings)
    {
        if (_open is { IsDisposed: false }) { _open.Activate(); return; }
        _open = new PasswordGeneratorForm(settings, pick: false);
        _open.FormClosed += (_, _) => _open = null;
        _open.StartPosition = FormStartPosition.CenterScreen;
        _open.Show(owner);
    }

    /// <summary>A new password for a box: null if cancelled.</summary>
    public static string Pick(IWin32Window owner, AppSettings settings)
    {
        using var f = new PasswordGeneratorForm(settings, pick: true);
        return f.ShowDialog(owner) == DialogResult.OK ? f.Chosen : null;
    }

    /// <summary>A small dice button to put beside a new-password box: fills the box (and its confirmation box) from Pick.</summary>
    public static Button DiceButton(AppSettings settings, params TextBox[] boxes)
    {
        var b = new Button { Text = "\uE8B1", Font = new Font("Segoe MDL2 Assets", 10F), Width = 30, Height = 26, Margin = new Padding(4, 0, 0, 0) };
        new ToolTip().SetToolTip(b, "Generate a password");
        b.Click += (_, _) =>
        {
            if (Pick(b.FindForm(), settings) is not { } pw) return;
            foreach (var box in boxes) box.Text = pw;
        };
        return b;
    }
}
