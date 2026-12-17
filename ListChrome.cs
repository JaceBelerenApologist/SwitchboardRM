using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace SwitchboardRM;

/// <summary>
/// A filter toggle drawn as a small pill ("✓ Hide offline"): outlined when off, accent-tinted when on. A CheckBox
/// underneath, so Checked / CheckedChanged / keyboard (Space) work as usual.
/// </summary>
internal sealed class ChipToggle : CheckBox
{
    private bool _hover;

    public ChipToggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        AutoSize = false;
        Cursor = Cursors.Hand;
    }

    private int Px(int n) => LogicalToDeviceUnits(n);
    private string Label => (Checked ? "✓ " : "") + Text;

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Label, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        return new Size(text.Width + Px(20), text.Height + Px(6));
    }

    private void Fit() => Size = GetPreferredSize(Size.Empty);
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Fit(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Fit(); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float d = r.Height;
        using var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 90, 180);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
        path.CloseFigure();
        Color fill = Checked ? p.Hover : _hover ? p.Raised : p.Back;
        Color edge = Checked ? p.Accent : _hover ? p.Muted : p.Border;
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        using (var pen = new Pen(edge)) g.DrawPath(pen, path);
        g.SmoothingMode = SmoothingMode.Default;
        TextRenderer.DrawText(g, Label, Font, ClientRectangle, Enabled ? p.Text : p.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
        {
            using var focus = new Pen(p.AccentFore) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(focus, Px(3), 2, Width - Px(6) - 1, Height - 5);
        }
    }
}

/// <summary>
/// Holds the server list and gives it a thin themed scroll bar instead of Windows' own: the list is made wider than
/// this panel by the width of its native vertical bar, so that bar is clipped out of sight, and a slim bar in its own
/// strip at the right shows and sets the position. The horizontal bar (only when columns don't fit) is left as it is.
/// </summary>
internal sealed class ListScrollHost : Panel
{
    private readonly ThemedListView _list;
    // the list sits in this inner panel, which clips off the native bar; the thin bar gets the strip to its right
    private readonly Panel _clip = new() { Location = Point.Empty };
    private bool _hasBar, _dragging, _hover;
    private int _dragOffset;
    private Rectangle _track, _thumb;

    public ListScrollHost(ThemedListView list)
    {
        _list = list;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        list.Dock = DockStyle.None;
        list.BorderStyle = BorderStyle.None;   // Windows' 3D edge showed as a light frame around the flat list
        _clip.Controls.Add(list);
        Controls.Add(_clip);
        list.ScrollChanged += () => { Arrange(); Invalidate(); };
    }

    private int Px(int n) => LogicalToDeviceUnits(n);
    private int Strip => Px(10);   // the bar's own strip at the right

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Arrange();
    }

    /// <summary>Size the list so its own vertical bar (if any) sits just outside this panel, behind the thin one.</summary>
    private void Arrange()
    {
        if (!_list.IsHandleCreated) { _clip.Bounds = ClientRectangle; _list.Bounds = _clip.ClientRectangle; return; }
        _hasBar = _list.HasVerticalBar;
        int native = _hasBar ? SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) : 0;
        int strip = _hasBar ? Strip : 0;
        var clip = new Rectangle(0, 0, Math.Max(0, ClientSize.Width - strip), ClientSize.Height);
        if (_clip.Bounds != clip) _clip.Bounds = clip;
        var want = new Rectangle(0, 0, clip.Width + native, clip.Height);   // its own bar falls just outside the clip
        if (_list.Bounds != want) _list.Bounds = want;
        PlaceThumb();
    }

    private void PlaceThumb()
    {
        _track = _thumb = Rectangle.Empty;
        if (!_hasBar || !_list.GetVerticalScroll(out int min, out int max, out int page, out int pos)) return;
        int top = _list.HeaderBottom + Px(2);
        _track = new Rectangle(ClientSize.Width - Strip, top, Strip, Math.Max(0, ClientSize.Height - top - Px(2)));
        int range = Math.Max(1, max - min + 1);
        int thumbH = Math.Max(Px(24), _track.Height * Math.Max(1, page) / range);
        int span = Math.Max(1, range - Math.Max(1, page));
        int y = _track.Top + (_track.Height - thumbH) * Math.Clamp(pos - min, 0, span) / span;
        _thumb = new Rectangle(_track.Left, y, _track.Width, thumbH);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        e.Graphics.Clear(p.Surface);
        // carry the header's bottom line across the bar's strip
        int headerLine = _list.HeaderBottom - 1;
        if (headerLine > 0)
        {
            using var line = new Pen(p.Border);
            e.Graphics.DrawLine(line, _clip.Right, headerLine, ClientSize.Width, headerLine);
        }
        if (_thumb.IsEmpty) return;
        int w = _dragging || _hover ? Px(6) : Px(4);
        var r = new Rectangle(_thumb.Left + (_thumb.Width - w) / 2, _thumb.Top, w, _thumb.Height);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, w, w, 180, 180);
        path.AddArc(r.Left, r.Bottom - w, w, w, 0, 180);
        path.CloseFigure();
        using var b = new SolidBrush(_dragging || _hover ? p.AccentFore : Color.FromArgb(150, p.Muted));
        e.Graphics.FillPath(b, path);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            int span = Math.Max(1, _track.Height - _thumb.Height);
            double fraction = Math.Clamp((e.Y - _dragOffset - _track.Top) / (double)span, 0, 1);
            ScrollToFraction(fraction);
            return;
        }
        bool over = _track.Contains(e.Location);
        if (over != _hover) { _hover = over; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover && !_dragging) { _hover = false; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _thumb.IsEmpty) return;
        if (_thumb.Contains(e.Location)) { _dragging = true; _dragOffset = e.Y - _thumb.Top; Capture = true; Invalidate(); }
        else if (_track.Contains(e.Location)) _list.ScrollPage(e.Y < _thumb.Top ? -1 : 1);   // a page, like a native bar
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        _hover = _track.Contains(e.Location);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e) => _list.ForwardWheel(e.Delta);

    private void ScrollToFraction(double fraction)
    {
        if (!_list.GetVerticalScroll(out int min, out int max, out int page, out int pos)) return;
        int span = Math.Max(0, max - min + 1 - Math.Max(1, page));
        _list.ScrollRows(min + (int)Math.Round(fraction * span) - pos);
    }
}

internal static class ListNative
{
    public const int GWL_STYLE = -16, WS_VSCROLL = 0x00200000, SB_VERT = 1, SIF_ALL = 0x17;
    public const int LVM_SCROLL = 0x1014, LVM_GETHEADER = 0x101F;

    [StructLayout(LayoutKind.Sequential)]
    public struct SCROLLINFO { public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos; }

    [DllImport("user32.dll")] public static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref RECT lParam);
    [DllImport("user32.dll")] public static extern IntPtr BeginPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] public static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
}
