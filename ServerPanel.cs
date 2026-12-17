using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>
/// The details panel under the server list (3.32.0): the selected server's tooltip card laid out flat and, for EC2
/// servers, a console screenshot thumbnail (taken as the Server window takes it, waking the display), CPU for the last
/// hour, its CloudWatch alarms, and links straight to the Server window's pages. Owner-drawn, like the tooltip card.
/// AWS is read only for the selected server, once the selection settles, and cached per server: the screenshot for
/// a minute, CPU and alarms for five (alarms are read per region and shared, see CloudWatchAdmin.AlarmsAsync).
/// </summary>
internal sealed class ServerPanel : Control
{
    // CPU every minute: CloudWatch's finest data is 1-minute (detailed monitoring) and arrives a minute or two late, so
    // asking more often shows nothing new. One GetMetricData call a minute for the selected server only costs next to
    // nothing. Alarms are read for the whole region at once and shared, so they keep a 5-minute cache.
    private static readonly TimeSpan ShotAge = TimeSpan.FromSeconds(60), InfoAge = TimeSpan.FromMinutes(1),
        AlarmAge = TimeSpan.FromMinutes(5);

    private sealed class Cache
    {
        public Image Shot;
        public DateTime ShotAt;          // when the last attempt finished (picture or not)
        public string ShotNote;          // why there's no picture (an error), when there isn't one
        public string ShotState;         // the server's state when it was taken: a start/stop makes it stale
        public bool ShotLoading;
        public List<(DateTime Time, double Value)> Cpu;
        public string CpuNote;
        public List<AlarmInfo> Alarms;
        public string AlarmNote;
        public DateTime InfoAt;
        public bool InfoLoading;
        public DateTime Used;
    }

    private enum Hit { None, Header, Open, Collapse, Thumb, Refresh, Link }

    private readonly Dictionary<string, Cache> _cache = new();
    private readonly System.Windows.Forms.Timer _settle = new() { Interval = 400 };   // the selection has stopped moving
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 10000 };   // stale pictures/figures, "20 s ago"
    private readonly ToolTip _tip = new();
    private readonly List<(Rectangle Rect, Hit Hit, ServerPage Page)> _hits = new();
    // the body scrolls under the header when it's taller than the panel (3.32.1)
    private int _scroll, _contentHeight;
    private Rectangle _bar, _thumb;          // the scroll bar's track and thumb (empty when it all fits)
    private bool _dragging, _barHover;
    private int _dragFromY, _dragFromScroll;
    // lines cut short with "...": hovering one shows it in full
    private readonly List<(Rectangle Rect, string Text)> _clipped = new();
    private CancellationTokenSource _cts = new();
    private Instance _inst;
    private string _profile;
    private bool _collapsed;
    private (Hit Hit, ServerPage Page) _hover;
    private string _tipText = "";
    private Font _bold, _small, _link;
    private ShotViewer _viewer;

    /// <summary>The selected server's card (MainForm.TipFor), so the panel and the tooltip always agree.</summary>
    public Func<Instance, TipContent> Content;
    /// <summary>Opens the Server window at a page.</summary>
    public Action<Instance, ServerPage> OpenPage;
    public event EventHandler CollapsedChanged;

    public ServerPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        _settle.Tick += async (_, _) => { _settle.Stop(); await LoadAsync(); };
        _tick.Tick += async (_, _) =>
        {
            if (!ShowingDetails()) return;
            Invalidate();   // "Screen 20 s ago"
            await LoadAsync();
        };
        _tick.Start();
        MakeFonts();
    }

    /// <summary>Only the header shows; the list gets the room.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Collapsed
    {
        get => _collapsed;
        set
        {
            if (_collapsed == value) return;
            _collapsed = value;
            Invalidate();
            CollapsedChanged?.Invoke(this, EventArgs.Empty);
            if (!value) _ = LoadAsync();
        }
    }

    public int HeaderHeight => Font.Height + Px(14);

    /// <summary>Shows a server (null = nothing selected). The same server again (a list refresh) just redraws with its
    /// new details; another one is read from AWS once the selection settles.</summary>
    public void ShowServer(Instance inst, string profile)
    {
        bool same = inst != null && _inst != null && inst.Id == _inst.Id && profile == _profile;
        _inst = inst;
        _profile = profile;
        Invalidate();
        if (same)
        {
            // started or stopped since: the picture and figures are out of date
            if (inst.IsEc2 && Get(inst) is { } c && c.ShotState != null && c.ShotState != inst.State) _ = LoadAsync();
            return;
        }
        _cts.Cancel();
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _settle.Stop();
        _scroll = 0;   // another server: from the top
        if (inst != null) _settle.Start();
    }

    private bool ShowingDetails() =>
        !_collapsed && Visible && FindForm() is { Visible: true, WindowState: not FormWindowState.Minimized };

    private Cache Get(Instance inst)
    {
        string key = (_profile ?? "") + "|" + inst.Id;
        if (!_cache.TryGetValue(key, out var c))
        {
            // keep the last few dozen servers; drop the longest unused (and its picture)
            if (_cache.Count >= 40)
            {
                var oldest = _cache.OrderBy(kv => kv.Value.Used).First();
                if (!oldest.Value.ShotLoading && !oldest.Value.InfoLoading)
                {
                    oldest.Value.Shot?.Dispose();
                    _cache.Remove(oldest.Key);
                }
            }
            _cache[key] = c = new Cache();
        }
        c.Used = DateTime.UtcNow;
        return c;
    }

    private async Task LoadAsync(bool forceShot = false)
    {
        var inst = _inst;
        if (inst == null || !inst.IsEc2 || inst.IsSaved || string.IsNullOrEmpty(_profile) || !ShowingDetails()) return;
        var c = Get(inst);
        var ct = _cts.Token;
        string profile = _profile;
        var now = DateTime.UtcNow;
        var work = new List<Task>();
        if (inst.State == "running" && !c.ShotLoading && (forceShot || now - c.ShotAt > ShotAge || c.ShotState != inst.State))
            work.Add(LoadShotAsync(inst, profile, c, ct));
        if (!c.InfoLoading && (now - c.InfoAt > InfoAge || (c.ShotState != null && c.ShotState != inst.State)))
            work.Add(LoadInfoAsync(inst, profile, c, ct));
        if (work.Count > 0) await Task.WhenAll(work);
    }

    private async Task LoadShotAsync(Instance inst, string profile, Cache c, CancellationToken ct)
    {
        c.ShotLoading = true;
        Invalidate();
        if (_viewer?.Shows(c) == true) _viewer.ShowShot();
        try
        {
            var bytes = await ServerAdmin.ScreenshotAsync(profile, inst.Region, inst.Id, ct);
            Image img = null;
            if (bytes.Length > 0)
            {
                using var ms = new MemoryStream(bytes);
                using var decoded = Image.FromStream(ms);
                img = new Bitmap(decoded);   // a copy that doesn't need the stream kept open
            }
            if (IsDisposed) { img?.Dispose(); return; }
            var old = c.Shot;
            c.Shot = img;
            old?.Dispose();
            c.ShotNote = img == null ? "AWS returned no picture." : null;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { c.ShotNote = Aws.Friendly(ex); }
        finally
        {
            c.ShotLoading = false;
            c.ShotState = inst.State;
            c.ShotAt = DateTime.UtcNow;
            if (!IsDisposed) Invalidate();
            if (_viewer?.Shows(c) == true) _viewer.ShowShot();   // the enlarged view follows every new screenshot
        }
    }

    private async Task LoadInfoAsync(Instance inst, string profile, Cache c, CancellationToken ct)
    {
        c.InfoLoading = true;
        try
        {
            var cpu = CloudWatchAdmin.CpuLastHourAsync(profile, inst.Region, inst.Id, ct);
            var alarms = CloudWatchAdmin.AlarmsAsync(profile, inst.Region, inst.Id, ct, AlarmAge);
            try { c.Cpu = await cpu; c.CpuNote = null; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { c.Cpu = null; c.CpuNote = Aws.Friendly(ex); }
            try { c.Alarms = await alarms; c.AlarmNote = null; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { c.Alarms = null; c.AlarmNote = Aws.Friendly(ex); }
            c.InfoAt = DateTime.UtcNow;
            c.ShotState ??= inst.State;
        }
        catch (OperationCanceledException) { }
        finally
        {
            c.InfoLoading = false;
            if (!IsDisposed) Invalidate();
        }
    }

    // ------------------------------------------------------------------ drawing

    private int Px(int n) => LogicalToDeviceUnits(n);

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        MakeFonts();
        Invalidate();
    }

    private void MakeFonts()
    {
        _bold?.Dispose(); _small?.Dispose(); _link?.Dispose();
        string family = Font.FontFamily.Name;
        _bold = Theme.CreateFont(family, Font.Size, FontStyle.Bold);
        _small = Theme.CreateFont(family, Math.Max(7f, Font.Size - 1f));
        _link = Theme.CreateFont(family, Font.Size, FontStyle.Underline);
    }

    private const TextFormatFlags Line = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

    private void Draw(Graphics g, string text, Font font, Color color, int x, int y, int width)
    {
        if (width <= 0 || string.IsNullOrEmpty(text)) return;
        var r = new Rectangle(x, y, width, font.Height);
        if (Measure(g, text, font) > width) _clipped.Add((r, text));
        TextRenderer.DrawText(g, text, font, r, color, Line);
        if (Theme.IsFauxBold(font))   // a font without a bold: thicken it by hand
            TextRenderer.DrawText(g, text, font, new Rectangle(x + 1, y, width, font.Height), color, Line);
    }

    private static int Measure(Graphics g, string text, Font font) =>
        string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 1;

    private void Glyph(Graphics g, string glyph, Color color, Rectangle r, float scale = 0.6f)
    {
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(Icons.Font.FontFamily, Math.Min(r.Width, r.Height) * scale, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, brush, r, fmt);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SystemDefault;
    }

    private static string Ago(DateTime utc)
    {
        var s = DateTime.UtcNow - utc;
        return s.TotalSeconds < 10 ? "just now" : s.TotalSeconds < 60 ? $"{(int)s.TotalSeconds} s ago" : $"{(int)s.TotalMinutes} min ago";
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = Theme.Current;
        _hits.Clear();
        _clipped.Clear();
        g.Clear(p.Surface);
        int pad = Px(10), hh = HeaderHeight;
        using var border = new Pen(p.Border);

        // ---- header: name, state, open, collapse. A local function: drawn again after the body, because TextRenderer
        // doesn't honour the clip, so scrolled-up body text would otherwise show over it.
        TipContent tip = _inst == null ? null : Content?.Invoke(_inst) ?? new TipContent { Title = _inst.Name };
        void Header()
        {
            using (var raised = new SolidBrush(p.Raised)) g.FillRectangle(raised, 0, 0, Width, hh);
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            if (!_collapsed) g.DrawLine(border, 0, hh - 1, Width, hh - 1);
            _hits.Add((new Rectangle(0, 0, Width, hh), Hit.Header, default));
            int btn = hh - Px(8);
            var collapse = new Rectangle(Width - pad - btn, (hh - btn) / 2, btn, btn);
            DrawButton(g, collapse, _collapsed ? Icons.ShowUp : Icons.HideDown, Hit.Collapse, p.Muted);
            int right = collapse.Left - Px(4);
            if (_inst is { IsEc2: true, IsSaved: false })
            {
                var open = new Rectangle(right - btn, collapse.Top, btn, btn);
                DrawButton(g, open, Icons.Undock, Hit.Open, p.Muted);
                right = open.Left - Px(4);
            }
            int ty = (hh - Font.Height) / 2;
            if (_inst == null)
            {
                Draw(g, "Select a server to see its details here", Font, p.Muted, pad, ty, right - pad);
                return;
            }
            var status = tip.Rows.FirstOrDefault(r => r.Label == "Status");
            int nameW = Math.Min(Measure(g, tip.Title, _bold) + 2, Math.Max(0, right - pad - Px(90)));
            Draw(g, tip.Title, _bold, p.Text, pad, ty, nameW);
            if (status.Value != null)
            {
                int sx = pad + nameW + Px(10), dot = Px(8);
                var col = status.Color ?? p.Muted;
                using (var b = new SolidBrush(col))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(b, sx, (hh - dot) / 2, dot, dot);
                    g.SmoothingMode = SmoothingMode.Default;
                }
                Draw(g, status.Value, Font, col, sx + dot + Px(6), ty, right - sx - dot - Px(6));
            }
        }
        _bar = _thumb = Rectangle.Empty;
        Header();
        if (_inst == null) return;
        if (_collapsed) return;

        // ---- body: drawn moved up by the scroll position, clipped below the header; room kept for the scroll bar
        int view = Height - hh - 1;
        bool scrolls = _contentHeight > view;
        int barW = scrolls ? Px(8) : 0;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _contentHeight - view));
        g.SetClip(new Rectangle(1, hh, Width - 2, view));
        int x = pad, y = hh + pad - _scroll, w = Width - 2 * pad - (scrolls ? barW + Px(4) : 0);
        int lineH = Font.Height + Px(3);
        var rows = tip.Rows.Where(r => r.Label is not ("Status" or "EC2 state")).ToList();
        bool ec2 = _inst.IsEc2 && !_inst.IsSaved;
        var c = ec2 ? Get(_inst) : null;

        if (ec2)
        {
            // thumbnail (4:3, as console screenshots are) with the key facts beside it
            int tw = Math.Clamp(w * 40 / 100, Px(170), Px(320)), th = tw * 3 / 4;
            var thumb = new Rectangle(x, y, tw, th);
            DrawThumb(g, thumb, c, p);
            int capY = thumb.Bottom + Px(4);
            if (c.Shot != null) Draw(g, $"Screen {Ago(c.ShotAt)} · click to enlarge", _small, p.Muted, x, capY, tw);
            int bottom = capY + _small.Height;

            int fx = thumb.Right + Px(12), fw = x + w - fx;
            int fy = y;
            var up = rows.FirstOrDefault(r => r.Label is "Running for" or "Stopped for");
            var facts = new List<(string Label, string Value)>();
            string when = null, whenLabel = null;
            if (up.Value != null)
            {
                int paren = up.Value.IndexOf("  (", StringComparison.Ordinal);
                facts.Add((up.Label, paren > 0 ? up.Value[..paren] : up.Value));
                if (paren > 0)
                {
                    // "(started 4 Dec 08:12)" -> Started: 4 Dec 08:12
                    string inner = up.Value[(paren + 3)..].TrimEnd(')');
                    int sp = inner.IndexOf(' ');
                    if (sp > 0) { whenLabel = char.ToUpper(inner[0]) + inner[1..sp]; when = inner[(sp + 1)..]; }
                }
                rows.Remove(up);
            }
            if (!string.IsNullOrWhiteSpace(tip.Subtitle)) facts.Add(("Type", tip.Subtitle.Replace("  ·  ", " · ")));
            var ip = rows.FirstOrDefault(r => r.Label is "Private IP" or "IP address");
            if (ip.Value != null) { facts.Add((ip.Label, ip.Value)); rows.Remove(ip); }
            foreach (var (label, value) in facts)
            {
                if (fy + 2 * lineH > thumb.Bottom + Px(4)) break;
                Draw(g, label, _small, p.Muted, fx, fy, fw);
                fy += _small.Height + Px(1);
                Draw(g, value, Font, p.Text, fx, fy, fw);
                fy += lineH + Px(3);
            }
            if (when != null) rows.Insert(0, (whenLabel, when, null));
            y = Math.Max(bottom, fy) + Px(8);
        }
        else if (!string.IsNullOrWhiteSpace(tip.Subtitle))
        {
            Draw(g, tip.Subtitle, Font, p.Muted, x, y, w);
            y += lineH + Px(4);
        }

        // ---- the other rows of the card
        int labelW = rows.Count == 0 ? 0 : rows.Max(r => Measure(g, r.Label, Font)) + Px(14);
        labelW = Math.Max(labelW, Px(112));
        foreach (var (label, value, color) in rows)
        {
            Draw(g, label, Font, p.Muted, x, y, labelW - Px(6));
            Draw(g, value, Font, color ?? p.Text, x + labelW, y, w - labelW);
            y += lineH;
        }

        if (ec2)
        {
            // ---- CPU for the last hour, and alarms
            y += Px(6);
            g.DrawLine(border, x, y, x + w, y);
            y += Px(8);
            Draw(g, "CPU, last hour", Font, p.Muted, x, y + Px(4), labelW - Px(6));
            int sx = x + labelW, sw = Math.Min(Px(130), Math.Max(Px(60), w - labelW - Px(150))), sh = Px(24);
            if (c.Cpu is { Count: > 0 } cpu)
            {
                DrawSpark(g, new Rectangle(sx, y, sw, sh), cpu, p);
                double avg = cpu.Average(v => v.Value), peak = cpu.Max(v => v.Value);
                Draw(g, $"avg {avg:0}% · peak {peak:0}%", Font, p.Text, sx + sw + Px(10), y + Px(4), w - labelW - sw - Px(10));
            }
            else
            {
                string none = c.CpuNote ?? (c.InfoLoading || c.InfoAt == default ? "Reading ..." : "No data in the last hour");
                Draw(g, none, Font, p.Muted, sx, y + Px(4), w - labelW);
            }
            y += sh + Px(8);
            Draw(g, "Alarms", Font, p.Muted, x, y + Px(2), labelW - Px(6));
            DrawAlarms(g, x + labelW, y, w - labelW, c, p);
            y += Font.Height + Px(10) + Px(6);

            // ---- straight to the Server window's pages
            g.DrawLine(border, x, y, x + w, y);
            y += Px(8);
            var links = _inst.State == "running"
                ? new[] { ("Overview", ServerPage.Overview), ("Screen and log", ServerPage.Screen), ("Inside the server", ServerPage.Inside),
                          ("Graphs and alarms", ServerPage.Graphs), ("Run command", ServerPage.RunCommand) }
                : new[] { ("Overview", ServerPage.Overview), ("Graphs and alarms", ServerPage.Graphs) };
            int lx = x;
            foreach (var (title, page) in links)
            {
                int lw = Measure(g, title, _link);
                if (lx > x && lx + lw > x + w) { lx = x; y += lineH; }
                bool hover = _hover == (Hit.Link, page);
                Draw(g, title, hover ? _link : Font, p.AccentFore, lx, y, lw + 2);
                _hits.Add((new Rectangle(lx, y, lw, Font.Height), Hit.Link, page));
                lx += lw + Px(16);
            }
            y += lineH + Px(6);
        }

        // ---- tags last: the first thing to go when the panel is short. Not the Name tag: it's the header already.
        var tags = tip.Tags.Where(t => !string.Equals(t.Key, "Name", StringComparison.Ordinal)).ToList();
        if (tags.Count > 0)
        {
            g.DrawLine(border, x, y, x + w, y);
            y += Px(8);
            foreach (var (key, value) in tags)
            {
                Draw(g, key, Font, p.Muted, x, y, labelW - Px(6));
                Draw(g, value, Font, p.Text, x + labelW, y, w - labelW);
                y += lineH;
            }
        }
        if (!string.IsNullOrWhiteSpace(tip.Note))
        {
            y += Px(4);
            const TextFormatFlags wrap = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
            int noteH = TextRenderer.MeasureText(g, tip.Note.Trim(), Font, new Size(w, int.MaxValue), wrap).Height;
            TextRenderer.DrawText(g, tip.Note.Trim(), Font, new Rectangle(x, y, w, noteH), p.Muted, wrap);
            y += noteH;
        }

        // how tall it all is decides the scroll bar; if that changed (other details, a resize), draw again
        int content = y + _scroll + pad - hh;
        if (content != _contentHeight)
        {
            bool changesBar = content > view != scrolls;
            _contentHeight = content;
            if (changesBar || _scroll > Math.Max(0, content - view)) { g.ResetClip(); Header(); Invalidate(); return; }
        }
        if (scrolls)
        {
            _bar = new Rectangle(Width - barW - Px(3), hh + Px(3), barW, view - Px(6));
            int thumbH = Math.Max(Px(24), _bar.Height * view / _contentHeight);
            int range = Math.Max(1, _contentHeight - view);
            _thumb = new Rectangle(_bar.X, _bar.Y + (_bar.Height - thumbH) * _scroll / range, barW, thumbH);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var track = new SolidBrush(p.Raised)) using (var path = Upright(_bar)) g.FillPath(track, path);
            using (var thumbBrush = new SolidBrush(_dragging || _barHover ? p.AccentFore : p.Muted))
            using (var path = Upright(_thumb))
                g.FillPath(thumbBrush, path);
            g.SmoothingMode = SmoothingMode.Default;
        }
        g.ResetClip();
        if (_scroll > 0) Header();   // over anything scrolled up beneath it
    }

    private void ScrollTo(int value)
    {
        int max = Math.Max(0, _contentHeight - (Height - HeaderHeight - 1));
        value = Math.Clamp(value, 0, max);
        if (value == _scroll) return;
        _scroll = value;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_collapsed || _bar.IsEmpty) return;
        ScrollTo(_scroll - e.Delta * (Font.Height + Px(3)) * 3 / 120);   // three lines a notch
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _bar.IsEmpty || !_bar.Contains(e.Location) && !_thumb.Contains(e.Location)) return;
        if (_thumb.Contains(e.Location))
        {
            _dragging = true;
            _dragFromY = e.Y;
            _dragFromScroll = _scroll;
            Capture = true;
        }
        else ScrollTo(_scroll + (e.Y < _thumb.Top ? -1 : 1) * (Height - HeaderHeight) * 9 / 10);   // a page up or down
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    private void DrawButton(Graphics g, Rectangle r, string glyph, Hit hit, Color color)
    {
        if (_hover.Hit == hit)
            using (var b = new SolidBrush(Theme.Current.Hover)) g.FillRectangle(b, r);
        Glyph(g, glyph, color, r);
        _hits.Add((r, hit, default));
    }

    private void DrawThumb(Graphics g, Rectangle r, Cache c, Palette p)
    {
        using var border = new Pen(p.Border);
        if (c.Shot != null)
        {
            g.FillRectangle(Brushes.Black, r);
            float scale = Math.Min((float)r.Width / c.Shot.Width, (float)r.Height / c.Shot.Height);
            int iw = (int)(c.Shot.Width * scale), ih = (int)(c.Shot.Height * scale);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(c.Shot, r.X + (r.Width - iw) / 2, r.Y + (r.Height - ih) / 2, iw, ih);
            g.InterpolationMode = InterpolationMode.Default;
            _hits.Add((r, Hit.Thumb, default));
        }
        else
        {
            using var b = new SolidBrush(p.Raised);
            g.FillRectangle(b, r);
            string note = _inst.State switch
            {
                "running" => c.ShotLoading || c.ShotAt == default ? "Getting the screen ..." : c.ShotNote ?? "No picture",
                "stopped" => "Stopped: no screen to show",
                "pending" => "Starting: no screen yet",
                "stopping" or "shutting-down" => "Stopping",
                _ => "No screen to show",
            };
            var inner = Rectangle.Inflate(r, -Px(8), -Px(8));
            TextRenderer.DrawText(g, note, _small, inner, p.Muted,
                TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        g.DrawRectangle(border, r.X, r.Y, r.Width - 1, r.Height - 1);
        if (_inst.State == "running")
        {
            // refresh: a dark square on the picture's corner (readable on any screenshot)
            int s = Px(22);
            var rr = new Rectangle(r.Right - s - Px(5), r.Top + Px(5), s, s);
            using (var back = new SolidBrush(Color.FromArgb(_hover.Hit == Hit.Refresh ? 210 : 150, 0, 0, 0))) g.FillRectangle(back, rr);
            Glyph(g, Icons.Refresh, c.ShotLoading ? Color.Gray : Color.White, rr);
            _hits.Insert(0, (rr, Hit.Refresh, default));   // before the picture: it sits on top
        }
    }

    private void DrawSpark(Graphics g, Rectangle r, List<(DateTime Time, double Value)> points, Palette p)
    {
        using var axis = new Pen(p.Border);
        g.DrawLine(axis, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
        var end = DateTime.UtcNow;
        var start = end.AddHours(-1);
        var pts = points.Select(v => new PointF(
            r.Left + (float)((v.Time - start).TotalSeconds / 3600.0 * r.Width),
            r.Bottom - 2 - (float)(Math.Clamp(v.Value, 0, 100) / 100.0 * (r.Height - 3)))).ToArray();
        // the first categorical colour of the Graphs page, light or dark step
        using var pen = new Pen(p.IsDark ? Color.FromArgb(0x33, 0x8c, 0xed) : Color.FromArgb(0x25, 0x7d, 0xe0), Px(2)) { LineJoin = LineJoin.Round };
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (pts.Length == 1) g.FillEllipse(pen.Brush, pts[0].X - 2, pts[0].Y - 2, 4, 4);
        else g.DrawLines(pen, pts);
        g.SmoothingMode = SmoothingMode.Default;
    }

    private void DrawAlarms(Graphics g, int x, int y, int w, Cache c, Palette p)
    {
        if (c.Alarms == null)
        {
            Draw(g, c.AlarmNote ?? "Reading ...", Font, p.Muted, x, y + Px(2), w);
            return;
        }
        if (c.Alarms.Count == 0)
        {
            Draw(g, "None watch this server", Font, p.Muted, x, y + Px(2), w);
            return;
        }
        int alarm = c.Alarms.Count(a => a.State == "ALARM"), ok = c.Alarms.Count(a => a.State == "OK");
        int other = c.Alarms.Count - alarm - ok;
        var chips = new List<(string Text, Color Dot, bool Strong)>();
        if (alarm > 0) chips.Add(($"{alarm} in alarm", p.Bad, true));
        if (ok > 0) chips.Add(($"{ok} OK", p.Good, false));
        if (other > 0) chips.Add(($"{other} not enough data", p.Muted, false));
        int cx = x, h = Font.Height + Px(4), dot = Px(7);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var (text, color, strong) in chips)
        {
            int tw = Measure(g, text, Font);
            var r = new Rectangle(cx, y, tw + dot + Px(22), h);
            if (r.Right > x + w) break;
            using (var path = Rounded(r, h / 2))
            using (var pen = new Pen(strong ? color : p.Border))
                g.DrawPath(pen, path);
            using (var b = new SolidBrush(color)) g.FillEllipse(b, r.X + Px(9), r.Y + (h - dot) / 2, dot, dot);
            Draw(g, text, Font, p.Text, r.X + Px(9) + dot + Px(5), r.Y + Px(2), tw + 2);
            _hits.Add((r, Hit.Link, ServerPage.Graphs));
            cx = r.Right + Px(6);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    /// <summary>A vertical pill (the scroll bar): round at the top and bottom.</summary>
    private static GraphicsPath Upright(Rectangle r)
    {
        int d = r.Width;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d - 1, d - 1, 180, 180);
        path.AddArc(r.X, r.Bottom - d, d - 1, d - 1, 0, 180);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 90, 180);
        path.AddArc(r.Right - d - 1, r.Y, d, d, 270, 180);
        path.CloseFigure();
        return path;
    }

    // ------------------------------------------------------------------ mouse

    private (Hit Hit, ServerPage Page) HitAt(Point pt)
    {
        bool inBody = pt.Y >= HeaderHeight && !_bar.Contains(pt);
        foreach (var (rect, hit, page) in _hits)
            if (hit != Hit.Header && rect.Contains(pt) && (inBody || hit is Hit.Open or Hit.Collapse)) return (hit, page);
        return _hits.Any(h => h.Hit == Hit.Header && h.Rect.Contains(pt)) ? (Hit.Header, default) : (Hit.None, default);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            int travel = Math.Max(1, _bar.Height - _thumb.Height);
            ScrollTo(_dragFromScroll + (e.Y - _dragFromY) * (_contentHeight - (Height - HeaderHeight - 1)) / travel);
            return;
        }
        bool overBar = !_bar.IsEmpty && _bar.Contains(e.Location);
        if (overBar != _barHover) { _barHover = overBar; Invalidate(); }
        var hit = HitAt(e.Location);
        Cursor = hit.Hit is Hit.None ? Cursors.Default : Cursors.Hand;
        if (hit != _hover) { _hover = hit; Invalidate(); }
        string text = hit.Hit switch
        {
            Hit.Open => "Open the Server window",
            Hit.Collapse or Hit.Header => _collapsed ? "Show the details" : "Hide the details (the list gets the room)",
            Hit.Refresh => "Take a new screenshot",
            Hit.Thumb => "See it full size",
            _ => "",
        };
        // over a line that didn't fit (the server's name in the header too): the whole line
        if (hit.Hit is Hit.None or Hit.Header && !overBar && _clipped.FirstOrDefault(c => c.Rect.Contains(e.Location) &&
                (c.Rect.Top < HeaderHeight) == (e.Y < HeaderHeight)).Text is { } full)
            text = full;
        if (text != _tipText) { _tipText = text; _tip.SetToolTip(this, text); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover.Hit != Hit.None || _barHover) { _hover = (Hit.None, default); _barHover = false; Invalidate(); }
    }

    protected override async void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var (hit, page) = HitAt(e.Location);
        if (_inst == null && hit is not (Hit.Collapse or Hit.Header)) return;
        switch (hit)
        {
            case Hit.Collapse or Hit.Header: Collapsed = !_collapsed; break;
            case Hit.Open: OpenPage?.Invoke(_inst, ServerPage.Overview); break;
            case Hit.Link: OpenPage?.Invoke(_inst, page); break;
            case Hit.Thumb: Enlarge(); break;
            case Hit.Refresh:
                if (Get(_inst) is { ShotLoading: false }) await LoadAsync(forceShot: true);
                break;
        }
    }

    /// <summary>
    /// The screenshot full size (up to most of the screen), in a window of its own, for the server it was opened for
    /// (selecting another server doesn't change it). Refresh / F5 takes a new one; it can also keep taking them.
    /// </summary>
    private void Enlarge()
    {
        if (_inst == null || Get(_inst) is not { Shot: not null } c) return;
        _viewer?.Close();
        var inst = _inst;
        string profile = _profile;
        var f = new ShotViewer(inst.Name, c, ct => LoadShotAsync(inst, profile, c, ct), Screen.FromControl(this).WorkingArea);
        f.FormClosed += (_, _) => { if (_viewer == f) _viewer = null; };
        _viewer = f;
        f.Show(FindForm());
    }

    private sealed class ShotViewer : Form
    {
        private const int AutoSeconds = 10;
        private readonly Cache _c;
        private readonly Func<CancellationToken, Task> _take;
        private readonly string _name;
        private readonly CancellationTokenSource _cts = new();
        private readonly PictureBox _box = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
        private readonly ThemedCheckBox _auto = new() { Text = $"Update every {AutoSeconds} seconds", AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly Button _refresh = new() { Text = "Refresh (F5)", AutoSize = true, Anchor = AnchorStyles.Right, Tag = "primary" };
        private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
        private Image _shown, _copy;

        public ShotViewer(string name, Cache c, Func<CancellationToken, Task> take, Rectangle work)
        {
            _name = name; _c = c; _take = take;
            Icon = AppIcon.Icon;
            ShowInTaskbar = false;
            MinimizeBox = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;

            var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, RowCount = 1, Padding = new Padding(8, 6, 8, 6) };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.Controls.Add(_status, 0, 0);
            bar.Controls.Add(_auto, 1, 0);
            bar.Controls.Add(_refresh, 2, 0);
            _auto.Margin = new Padding(12, 3, 12, 3);
            Controls.Add(_box);
            Controls.Add(bar);

            var size = c.Shot?.Size ?? new Size(1024, 768);
            ClientSize = new Size(Math.Min(size.Width, work.Width * 85 / 100), Math.Min(size.Height, work.Height * 85 / 100) + bar.PreferredSize.Height);

            _refresh.Click += async (_, _) => await TakeAsync();
            KeyDown += async (_, e) =>
            {
                if (e.KeyCode == Keys.Escape) Close();
                else if (e.KeyCode == Keys.F5) { e.Handled = true; await TakeAsync(); }
            };
            _tick.Tick += async (_, _) =>
            {
                ShowStatus();   // keeps "taken 20 s ago" current
                if (_auto.Checked && !_c.ShotLoading && DateTime.UtcNow - _c.ShotAt >= TimeSpan.FromSeconds(AutoSeconds)) await TakeAsync();
            };
            _tick.Start();
            Theme.Apply(this, Theme.Current.IsDark);
            ShowShot();
        }

        public bool Shows(Cache c) => ReferenceEquals(c, _c) && !IsDisposed;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(this);
        }

        private async Task TakeAsync()
        {
            if (_c.ShotLoading || _cts.IsCancellationRequested) return;
            try { await _take(_cts.Token); }
            catch (Exception ex) { Log.Write("Screen viewer: " + ex.Message); }
        }

        /// <summary>The cache's current picture and state (a new picture replaces the shown copy).</summary>
        public void ShowShot()
        {
            if (IsDisposed) return;
            if (_c.Shot != null && !ReferenceEquals(_c.Shot, _shown))
            {
                // a copy: the cache disposes its picture when it gets a newer one
                var old = _copy;
                _shown = _c.Shot;
                _copy = new Bitmap(_c.Shot);
                _box.Image = _copy;
                old?.Dispose();
            }
            ShowStatus();
        }

        private void ShowStatus()
        {
            if (IsDisposed) return;
            Text = $"Screen: {_name}";
            _status.Text = _c.ShotLoading ? "Taking a new screenshot ..."
                         : _c.ShotNote is { Length: > 0 } note ? $"Couldn't take a new screenshot: {note}"
                         : $"Taken {Ago(_c.ShotAt)}";
            _refresh.Enabled = !_c.ShotLoading;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _tick.Stop();
            _cts.Cancel();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _tick.Dispose(); _cts.Dispose(); _box.Image = null; _copy?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Cancel();
            _cts.Dispose();
            _settle.Dispose();
            _tick.Dispose();
            _tip.Dispose();
            _viewer?.Close();
            foreach (var c in _cache.Values) c.Shot?.Dispose();
            _cache.Clear();
            _bold?.Dispose(); _small?.Dispose(); _link?.Dispose();
        }
        base.Dispose(disposing);
    }
}
