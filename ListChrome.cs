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
/// Holds the server list and gives it thin themed scroll bars instead of Windows' own: the list is made wider (and
/// taller) than its inner clip panel by the size of its native bars, so those are clipped out of sight, and slim bars
/// in their own strips (right, and bottom when the columns don't fit) show and set the position.
/// </summary>
internal sealed class ListScrollHost : Panel
{
    private readonly ThemedListView _list;
    // the list sits in this inner panel, which clips off the native bars; the thin bars get the strips beside it
    private readonly Panel _clip = new() { Location = Point.Empty };
    private bool _hasV, _hasH;
    private Rectangle _vTrack, _vThumb, _hTrack, _hThumb;
    private int _dragging;   // 0 = none, 1 = vertical, 2 = horizontal
    private int _hover;      // same values
    private int _dragOffset;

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
    private int Strip => Px(10);   // each thin bar's own strip

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Arrange();
    }

    /// <summary>Size the list so its own bars (if any) sit just outside the clip panel, behind the thin ones.</summary>
    private void Arrange()
    {
        if (!_list.IsHandleCreated) { _clip.Bounds = ClientRectangle; _list.Bounds = _clip.ClientRectangle; return; }
        _hasV = _list.HasVerticalBar;
        _hasH = _list.HasHorizontalBar;
        int nativeV = _hasV ? SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) : 0;
        int nativeH = _hasH ? SystemInformation.GetHorizontalScrollBarHeightForDpi(DeviceDpi) : 0;
        var clip = new Rectangle(0, 0, Math.Max(0, ClientSize.Width - (_hasV ? Strip : 0)),
                                       Math.Max(0, ClientSize.Height - (_hasH ? Strip : 0)));
        if (_clip.Bounds != clip) _clip.Bounds = clip;
        var want = new Rectangle(0, 0, clip.Width + nativeV, clip.Height + nativeH);   // its own bars fall outside the clip
        if (_list.Bounds != want) _list.Bounds = want;
        PlaceThumbs();
    }

    private void PlaceThumbs()
    {
        _vTrack = _vThumb = _hTrack = _hThumb = Rectangle.Empty;
        if (_hasV && _list.GetVerticalScroll(out int min, out int max, out int page, out int pos))
        {
            int top = _list.HeaderBottom + Px(2);
            _vTrack = new Rectangle(ClientSize.Width - Strip, top, Strip, Math.Max(0, _clip.Height - top - Px(2)));
            (int at, int length) = Thumb(_vTrack.Top, _vTrack.Height, min, max, page, pos);
            _vThumb = new Rectangle(_vTrack.Left, at, _vTrack.Width, length);
        }
        if (_hasH && _list.GetHorizontalScroll(out int hMin, out int hMax, out int hPage, out int hPos))
        {
            _hTrack = new Rectangle(Px(2), ClientSize.Height - Strip, Math.Max(0, _clip.Width - Px(4)), Strip);
            (int at, int length) = Thumb(_hTrack.Left, _hTrack.Width, hMin, hMax, hPage, hPos);
            _hThumb = new Rectangle(at, _hTrack.Top, length, _hTrack.Height);
        }
    }

    private (int At, int Length) Thumb(int start, int length, int min, int max, int page, int pos)
    {
        int range = Math.Max(1, max - min + 1);
        int thumb = Math.Min(length, Math.Max(Px(24), length * Math.Max(1, page) / range));
        int span = Math.Max(1, range - Math.Max(1, page));
        return (start + (length - thumb) * Math.Clamp(pos - min, 0, span) / span, thumb);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        e.Graphics.Clear(p.Surface);
        // carry the header's bottom line across the vertical bar's strip
        int headerLine = _list.HeaderBottom - 1;
        if (headerLine > 0 && _hasV)
        {
            using var line = new Pen(p.Border);
            e.Graphics.DrawLine(line, _clip.Right, headerLine, ClientSize.Width, headerLine);
        }
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        DrawThumb(e.Graphics, _vThumb, vertical: true, active: _dragging == 1 || _hover == 1, p);
        DrawThumb(e.Graphics, _hThumb, vertical: false, active: _dragging == 2 || _hover == 2, p);
    }

    private void DrawThumb(Graphics g, Rectangle thumb, bool vertical, bool active, Palette p)
    {
        if (thumb.IsEmpty) return;
        int w = active ? Px(6) : Px(4);
        var r = vertical
            ? new Rectangle(thumb.Left + (thumb.Width - w) / 2, thumb.Top, w, thumb.Height)
            : new Rectangle(thumb.Left, thumb.Top + (thumb.Height - w) / 2, thumb.Width, w);
        using var path = new GraphicsPath();
        if (vertical)
        {
            path.AddArc(r.Left, r.Top, w, w, 180, 180);
            path.AddArc(r.Left, r.Bottom - w, w, w, 0, 180);
        }
        else
        {
            path.AddArc(r.Right - w, r.Top, w, w, 270, 180);
            path.AddArc(r.Left, r.Top, w, w, 90, 180);
        }
        path.CloseFigure();
        using var b = new SolidBrush(active ? p.AccentFore : Color.FromArgb(150, p.Muted));
        g.FillPath(b, path);
    }

    private int BarAt(Point pt) => _vTrack.Contains(pt) ? 1 : _hTrack.Contains(pt) ? 2 : 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging == 1)
        {
            int span = Math.Max(1, _vTrack.Height - _vThumb.Height);
            ScrollToFraction(true, Math.Clamp((e.Y - _dragOffset - _vTrack.Top) / (double)span, 0, 1));
            return;
        }
        if (_dragging == 2)
        {
            int span = Math.Max(1, _hTrack.Width - _hThumb.Width);
            ScrollToFraction(false, Math.Clamp((e.X - _dragOffset - _hTrack.Left) / (double)span, 0, 1));
            return;
        }
        int over = BarAt(e.Location);
        if (over != _hover) { _hover = over; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != 0 && _dragging == 0) { _hover = 0; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (!_vThumb.IsEmpty && _vThumb.Contains(e.Location)) StartDrag(1, e.Y - _vThumb.Top);
        else if (!_hThumb.IsEmpty && _hThumb.Contains(e.Location)) StartDrag(2, e.X - _hThumb.Left);
        else if (!_vThumb.IsEmpty && _vTrack.Contains(e.Location)) _list.ScrollPage(e.Y < _vThumb.Top ? -1 : 1);   // a page, like a native bar
        else if (!_hThumb.IsEmpty && _hTrack.Contains(e.Location)
                 && _list.GetHorizontalScroll(out _, out _, out int page, out _))
            _list.ScrollPixelsSideways((e.X < _hThumb.Left ? -1 : 1) * Math.Max(1, page - Px(20)));
    }

    private void StartDrag(int bar, int offset)
    {
        _dragging = bar;
        _dragOffset = offset;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging == 0) return;
        _dragging = 0;
        Capture = false;
        _hover = BarAt(e.Location);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // over the bottom bar (or with Shift) the wheel scrolls sideways, as Windows' own bars do
        if (_hTrack.Contains(e.Location) || (ModifierKeys & Keys.Shift) != 0) _list.ScrollPixelsSideways(-e.Delta * Px(60) / 120);
        else _list.ForwardWheel(e.Delta);
    }

    private void ScrollToFraction(bool vertical, double fraction)
    {
        if (vertical)
        {
            if (!_list.GetVerticalScroll(out int min, out int max, out int page, out int pos)) return;
            int span = Math.Max(0, max - min + 1 - Math.Max(1, page));
            _list.ScrollRows(min + (int)Math.Round(fraction * span) - pos);
        }
        else
        {
            if (!_list.GetHorizontalScroll(out int min, out int max, out int page, out int pos)) return;
            int span = Math.Max(0, max - min + 1 - Math.Max(1, page));
            _list.ScrollPixelsSideways(min + (int)Math.Round(fraction * span) - pos);
        }
    }
}

internal static class ListNative
{
    public const int GWL_STYLE = -16, WS_VSCROLL = 0x00200000, WS_HSCROLL = 0x00100000, SB_HORZ = 0, SB_VERT = 1, SIF_ALL = 0x17;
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
