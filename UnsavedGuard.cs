using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>
/// Asks before a window closes with changes that haven't been saved (3.30.0).
/// <para>
/// An edit counts when a box, drop-down, tick box or number changes <b>while it has the focus</b>, i.e. the user
/// changed it. Values the window fills in itself (loading lists, choosing defaults) happen without the focus there,
/// so they don't count. Read-only boxes and anything tagged <see cref="Ignore"/> (filters, search boxes) are skipped.
/// Windows whose state can be compared directly (the Server window, against what AWS reported) pass
/// <see cref="Extra"/> instead of, or as well as, the edit tracking.
/// </para>
/// Closing with OK (DialogResult.OK) never asks, nor does Windows shutting down.
/// </summary>
internal sealed class UnsavedGuard
{
    /// <summary>Tag for a control whose changes aren't something to save (a filter, a search box ...).</summary>
    public const string Ignore = "no-unsaved";

    private readonly Form _form;
    private readonly HashSet<Control> _hooked = new();
    private bool _edited;

    /// <summary>More unsaved changes the window knows about itself; returns what they are (empty = none).</summary>
    public Func<IEnumerable<string>> Extra;

    /// <summary>Called when the user chooses to keep editing (e.g. to show the page with the changes).</summary>
    public Action KeepEditing;

    /// <summary>False while the guard shouldn't ask (e.g. the window is closing because its server was terminated).</summary>
    public bool Enabled = true;

    private UnsavedGuard(Form form, bool trackEdits)
    {
        _form = form;
        if (trackEdits)
        {
            Hook(form);
        }
        form.FormClosing += OnClosing;
    }

    /// <summary>Watches every editable control in the window, including ones added later (wizard pages, rows).</summary>
    public static UnsavedGuard Attach(Form form, bool trackEdits = true) => new(form, trackEdits);

    /// <summary>The window's edits were saved (or the window was refilled from the source): nothing to ask about now.</summary>
    public void Reset() => _edited = false;

    /// <summary>The user has made a change since the last save.</summary>
    public bool Edited => _edited;

    private void Hook(Control c)
    {
        if (!_hooked.Add(c)) return;
        if ((c.Tag as string) == Ignore) return;
        switch (c)
        {
            case TextBox tb:
                if (!tb.ReadOnly) tb.TextChanged += OnChanged;
                return;   // its inner parts aren't separate inputs
            case ComboBox combo:
                combo.SelectedIndexChanged += OnChanged;
                combo.TextChanged += OnChanged;   // typed into a drop-down that allows it
                return;
            case NumericUpDown num:
                num.ValueChanged += OnChanged;
                return;
            case CheckedListBox list:
                list.ItemCheck += OnChanged;
                return;
            case CheckBox cb:   // ThemedCheckBox too
                cb.CheckedChanged += OnChanged;
                return;
            case RadioButton rb:
                rb.CheckedChanged += OnChanged;
                return;
        }
        foreach (Control child in c.Controls) Hook(child);
        c.ControlAdded += (_, e) => Hook(e.Control);
    }

    private void OnChanged(object sender, EventArgs e)
    {
        // only a change the user made: the control (or the edit box inside it) has the focus
        if (sender is Control c && c.ContainsFocus && !(c is TextBox { ReadOnly: true })) _edited = true;
    }

    private List<string> Unsaved()
    {
        var list = new List<string>();
        try { if (Extra != null) list.AddRange(Extra().Where(s => !string.IsNullOrEmpty(s))); }
        catch (Exception ex) { Log.Write("Unsaved changes check failed: " + ex.Message); }
        if (_edited && list.Count == 0) list.Add("");
        return list;
    }

    private void OnClosing(object sender, FormClosingEventArgs e)
    {
        if (e.Cancel || !Enabled || _form.DialogResult == DialogResult.OK) return;
        if (e.CloseReason is not (CloseReason.UserClosing or CloseReason.None)) return;   // Windows shutting down, the app exiting
        var unsaved = Unsaved();
        if (unsaved.Count == 0) return;
        if (Ask(_form, unsaved)) return;
        e.Cancel = true;
        KeepEditing?.Invoke();
    }

    /// <summary>True = close without saving.</summary>
    public static bool Ask(IWin32Window owner, IReadOnlyList<string> what)
    {
        var named = what.Where(w => w.Length > 0).ToList();
        string text = named.Count == 0
            ? "The changes you made in this window haven't been saved. If you close it now, they're lost."
            : "These changes haven't been saved:\n\n" + string.Join("\n", named.Select(n => "  • " + n)) + "\n\nIf you close the window now, they're lost.";
        var discard = new TaskDialogButton("Close without saving");
        var keep = new TaskDialogButton("Keep editing");
        var page = new TaskDialogPage
        {
            Caption = (owner as Form)?.Text ?? "Switchboard",
            Heading = "Close without saving?",
            Text = text,
            Icon = TaskDialogIcon.Warning,
            Buttons = { discard, keep },
            DefaultButton = keep,
            AllowCancel = true,
        };
        return TaskDialog.ShowDialog(owner, page) == discard;
    }
}
