using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace SwitchboardRM;

/// <summary>
/// A themed slider (Windows' TrackBar ignores the dark theme): a thin track, filled in the accent colour up to the
/// value, and a round handle. Mouse (click, drag, wheel) and keys (arrows, Page Up/Down, Home/End) move it.
/// </summary>
internal sealed class ThemedSlider : Control
{
    private int _min, _max = 100, _value;
    private bool _dragging, _hover;

    public event EventHandler ValueChanged;

    public ThemedSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Height = 26;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum { get => _min; set { _min = value; _max = Math.Max(_max, _min); Value = _value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => _max; set { _max = Math.Max(value, _min); Value = _value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int v = Math.Clamp(value, _min, _max);
            if (v == _value) return;
            _value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private int Px(int n) => LogicalToDeviceUnits(n);
    private int Radius => Px(8);
    private int TrackLeft => Radius + 1;
    private int TrackRight => Width - Radius - 2;
    private float Fraction => _max == _min ? 0 : (_value - _min) / (float)(_max - _min);
    private int ThumbX => TrackLeft + (int)Math.Round(Fraction * (TrackRight - TrackLeft));

    private int ValueAt(int x)
    {
        int span = Math.Max(1, TrackRight - TrackLeft);
        double f = Math.Clamp((x - TrackLeft) / (double)span, 0, 1);
        return _min + (int)Math.Round(f * (_max - _min));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int cy = Height / 2, track = Px(4), x = ThumbX;
        using (var rest = new Pen(p.Border, track) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(rest, TrackLeft, cy, TrackRight, cy);
        var fill = Enabled ? p.Accent : p.Muted;
        if (x > TrackLeft)
            using (var done = new Pen(fill, track) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(done, TrackLeft, cy, x, cy);
        int r = _dragging || _hover || Focused ? Radius : Radius - Px(1);
        using (var thumb = new SolidBrush(Enabled ? (_dragging || _hover ? p.AccentFore : p.Accent) : p.Muted))
            g.FillEllipse(thumb, x - r, cy - r, r * 2, r * 2);
        if (Focused && ShowFocusCues)
            using (var ring = new Pen(p.AccentFore, Px(1)) { DashStyle = DashStyle.Dot })
                g.DrawEllipse(ring, x - r - Px(3), cy - r - Px(3), (r + Px(3)) * 2, (r + Px(3)) * 2);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _dragging = true;
        Capture = true;
        Value = ValueAt(e.X);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) { Value = ValueAt(e.X); return; }
        bool over = Math.Abs(e.X - ThumbX) <= Radius + Px(2);
        if (over != _hover) { _hover = over; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover) { _hover = false; Invalidate(); }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Value += Math.Sign(e.Delta);
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    private int PageStep => Math.Max(1, (_max - _min) / 10);

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int? to = e.KeyCode switch
        {
            Keys.Left or Keys.Down => _value - 1,
            Keys.Right or Keys.Up => _value + 1,
            Keys.PageDown => _value - PageStep,
            Keys.PageUp => _value + PageStep,
            Keys.Home => _min,
            Keys.End => _max,
            _ => null,
        };
        if (to is int v) { Value = v; e.Handled = true; }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
}
