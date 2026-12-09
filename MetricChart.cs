using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>
/// A themed line graph for one <see cref="ChartSpec"/> (3.30.0): title, legend (two or more lines), value axis from 0,
/// time axis over the chosen range, recessive grid, 2 px lines that break across missing data, dashed alarm
/// thresholds, and a crosshair with the values at the pointer. Graphs on a page share the crosshair
/// (<see cref="HoverChanged"/> / <see cref="HoverTime"/>). Right-click copies the data as CSV.
/// </summary>
internal sealed class MetricChart : Control
{
    // categorical series colours, fixed order (validated light/dark steps of the same eight hues)
    private static readonly Color[] LightSeries = { Hex("#257de0"), Hex("#f47230"), Hex("#00b894"), Hex("#f2a600"), Hex("#ee7fac"), Hex("#008a17"), Hex("#6a4ce2"), Hex("#ec4647") };
    private static readonly Color[] DarkSeries = { Hex("#338ced"), Hex("#e76624"), Hex("#00a888"), Hex("#d28e05"), Hex("#e24d8b"), Hex("#0aac23"), Hex("#9887ef"), Hex("#eb6263") };

    private ChartSpec _spec;
    private DateTime _start, _end;
    private DateTime? _hover;
    private Rectangle _plot;

    /// <summary>The pointer moved to a time on this graph (null = left it); the page passes it to the other graphs.</summary>
    public event Action<MetricChart, DateTime?> HoverChanged;

    public MetricChart()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copy the data (CSV)", null, (_, _) => CopyData());
        menu.Opening += (_, _) => Theme.ApplyMenu(menu);
        ContextMenuStrip = menu;
    }

    private static Color Hex(string h) => ColorTranslator.FromHtml(h);
    private static Color SeriesColor(int i) => (Theme.Current.IsDark ? DarkSeries : LightSeries)[i % 8];

    public void Display(ChartSpec spec, DateTime startUtc, DateTime endUtc)
    {
        _spec = spec;
        _start = startUtc;
        _end = endUtc;
        _hover = null;
        AccessibleName = spec.Title;
        Invalidate();
    }

    /// <summary>The crosshair time from another graph (null = none).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public DateTime? HoverTime
    {
        get => _hover;
        set { if (_hover != value) { _hover = value; Invalidate(); } }
    }

    private int Px(int n) => LogicalToDeviceUnits(n);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        DateTime? t = null;
        if (_spec != null && _plot.Width > 0 && _plot.Contains(e.Location))
            t = _start + TimeSpan.FromTicks((long)((_end - _start).Ticks * (double)(e.X - _plot.Left) / _plot.Width));
        if (t == _hover) return;
        _hover = t;
        Invalidate();
        HoverChanged?.Invoke(this, t);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == null) return;
        _hover = null;
        Invalidate();
        HoverChanged?.Invoke(this, null);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(p.Surface);
        using var border = new Pen(p.Border);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (_spec == null) return;

        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        using var titleFont = Theme.CreateFont(Font.FontFamily.Name, Font.SizeInPoints, FontStyle.Bold);
        using var small = Theme.CreateFont(Font.FontFamily.Name, Math.Max(7f, Font.SizeInPoints - 1.5f));
        int pad = Px(10);
        string title = _spec.Title + (_spec.Unit.Length > 0 && _spec.Unit != "%" ? $" ({_spec.Unit})" : _spec.Unit == "%" ? " (%)" : "");
        TextRenderer.DrawText(g, title, titleFont, new Point(pad, pad - Px(2)), p.Text, flags);
        if (Theme.IsFauxBold(titleFont)) TextRenderer.DrawText(g, title, titleFont, new Point(pad + 1, pad - Px(2)), p.Text, flags);

        // legend, top right, for two or more lines: a short line in the series colour, the name in text colour
        if (_spec.Series.Count > 1)
        {
            int x = Width - pad;
            for (int i = _spec.Series.Count - 1; i >= 0; i--)
            {
                var s = _spec.Series[i];
                var size = TextRenderer.MeasureText(g, s.Name, small, Size.Empty, flags);
                x -= size.Width;
                TextRenderer.DrawText(g, s.Name, small, new Point(x, pad), p.Muted, flags);
                x -= Px(18);
                using var pen = new Pen(SeriesColor(i), Px(2));
                int y = pad + size.Height / 2;
                g.DrawLine(pen, x, y, x + Px(14), y);
                x -= Px(12);
            }
        }

        // scale
        var all = _spec.Series.SelectMany(s => s.Points).ToList();
        double max = _spec.FixedMax ?? 0;
        if (_spec.FixedMax == null)
        {
            if (all.Count > 0) max = all.Max(x => x.Value);
            foreach (var l in _spec.Lines) max = Math.Max(max, l.Value);
            max = max <= 0 ? 1 : NiceCeiling(max);
        }
        var ticks = Ticks(max);
        if (_spec.FixedMax == null) max = ticks[^1];
        int labelW = ticks.Max(t => TextRenderer.MeasureText(g, Short(t), small, Size.Empty, flags).Width);
        int textH = TextRenderer.MeasureText(g, "0", small, Size.Empty, flags).Height;
        _plot = new Rectangle(pad + labelW + Px(6), pad + textH + Px(10), 0, 0);
        _plot.Width = Width - _plot.Left - pad;
        _plot.Height = Height - _plot.Top - textH - Px(10);
        if (_plot.Width < 20 || _plot.Height < 20) return;

        float Y(double v) => _plot.Bottom - (float)(Math.Clamp(v / max, 0, 1.02) * _plot.Height);
        float X(DateTime t) => _plot.Left + (float)((t - _start).TotalSeconds / (_end - _start).TotalSeconds * _plot.Width);

        // grid and value labels (recessive)
        using (var grid = new Pen(Blend(p.Surface, p.Border, 0.7f)))
            foreach (var t in ticks)
            {
                float y = Y(t);
                g.DrawLine(grid, _plot.Left, y, _plot.Right, y);
                string s = Short(t);
                var sz = TextRenderer.MeasureText(g, s, small, Size.Empty, flags);
                TextRenderer.DrawText(g, s, small, new Point(_plot.Left - Px(6) - sz.Width, (int)y - sz.Height / 2), p.Muted, flags);
            }
        // time labels
        foreach (var t in TimeTicks())
        {
            float x = X(t);
            string s = TimeLabel(t.ToLocalTime());
            var sz = TextRenderer.MeasureText(g, s, small, Size.Empty, flags);
            int left = (int)Math.Clamp(x - sz.Width / 2f, _plot.Left, _plot.Right - sz.Width);
            TextRenderer.DrawText(g, s, small, new Point(left, _plot.Bottom + Px(4)), p.Muted, flags);
        }
        using (var axis = new Pen(p.Border)) g.DrawLine(axis, _plot.Left, _plot.Bottom, _plot.Right, _plot.Bottom);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        var clip = g.Clip;
        g.SetClip(new Rectangle(_plot.Left, _plot.Top - Px(2), _plot.Width + 1, _plot.Height + Px(3)));

        // alarm thresholds: dashed, red when the alarm is going off; named in text colour
        foreach (var l in _spec.Lines)
        {
            using var pen = new Pen(l.Alarming ? p.Bad : p.Muted, Px(1) * 1.5f) { DashStyle = DashStyle.Dash };
            float y = Y(l.Value);
            g.DrawLine(pen, _plot.Left, y, _plot.Right, y);
            string s = $"Alarm: {l.Name} ({_spec.Format(l.Value)})";
            var sz = TextRenderer.MeasureText(g, s, small, Size.Empty, flags);
            TextRenderer.DrawText(g, s, small, new Point(_plot.Left + Px(4), (int)y - sz.Height - 1), p.Muted, flags);
        }

        // the lines; a gap longer than two periods (no data) breaks the line
        double gap = Math.Max(1, _spec.Period) * 2.5;
        for (int i = 0; i < _spec.Series.Count; i++)
        {
            var pts = _spec.Series[i].Points;
            using var pen = new Pen(SeriesColor(i), Px(2)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var dot = new SolidBrush(SeriesColor(i));
            var run = new List<PointF>();
            void Flush()
            {
                if (run.Count == 1) g.FillEllipse(dot, run[0].X - Px(2), run[0].Y - Px(2), Px(4), Px(4));
                else if (run.Count > 1) g.DrawLines(pen, run.ToArray());
                run.Clear();
            }
            for (int k = 0; k < pts.Count; k++)
            {
                if (k > 0 && (pts[k].Time - pts[k - 1].Time).TotalSeconds > gap) Flush();
                run.Add(new PointF(X(pts[k].Time), Y(pts[k].Value)));
            }
            Flush();
        }
        g.Clip = clip;

        if (all.Count == 0)
        {
            TextRenderer.DrawText(g, "No data for this period.", Font, _plot, p.Muted,
                flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // crosshair and read-out at the nearest point in time
        if (_hover is DateTime h)
        {
            var nearest = all.Select(x => x.Time).OrderBy(t => Math.Abs((t - h).Ticks)).First();
            float x = X(nearest);
            using (var cross = new Pen(p.Muted) { DashStyle = DashStyle.Dot })
                g.DrawLine(cross, x, _plot.Top, x, _plot.Bottom);
            var rows = new List<(string Text, int Series, float Y)>();
            for (int i = 0; i < _spec.Series.Count; i++)
            {
                var hit = _spec.Series[i].Points.Where(pt => pt.Time == nearest).Select(pt => (double?)pt.Value).FirstOrDefault();
                if (hit is not double v) continue;
                string label = _spec.Series[i].Name.EndsWith(':') ? _spec.Series[i].Name : _spec.Series[i].Name + ":";
                rows.Add(($"{label} {_spec.Format(v)}", i, Y(v)));
                using var ring = new Pen(p.Surface, Px(2));
                using var fill = new SolidBrush(SeriesColor(i));
                float r = Px(4);
                g.FillEllipse(fill, x - r, Y(v) - r, 2 * r, 2 * r);
                g.DrawEllipse(ring, x - r, Y(v) - r, 2 * r, 2 * r);
            }
            if (rows.Count == 0) return;
            string head = nearest.ToLocalTime().ToString((_end - _start).TotalHours <= 24 ? "HH:mm" : "ddd d MMM HH:mm");
            var lines = new List<string> { head };
            lines.AddRange(rows.Select(r => r.Text));
            int w = lines.Max(l => TextRenderer.MeasureText(g, l, small, Size.Empty, flags).Width) + Px(28);
            int lh = textH + Px(2);
            int bh = lh * lines.Count + Px(10);
            int bx = x + Px(12) + w > _plot.Right ? (int)x - Px(12) - w : (int)x + Px(12);
            var box = new Rectangle(bx, _plot.Top + Px(4), w, bh);
            using (var back = new SolidBrush(p.Raised)) g.FillRectangle(back, box);
            g.SmoothingMode = SmoothingMode.None;
            g.DrawRectangle(border, box);
            TextRenderer.DrawText(g, head, small, new Point(box.Left + Px(8), box.Top + Px(5)), p.Muted, flags);
            for (int k = 0; k < rows.Count; k++)
            {
                int y = box.Top + Px(5) + lh * (k + 1);
                using var pen = new Pen(SeriesColor(rows[k].Series), Px(2));
                g.DrawLine(pen, box.Left + Px(8), y + lh / 2, box.Left + Px(18), y + lh / 2);
                TextRenderer.DrawText(g, rows[k].Text, small, new Point(box.Left + Px(22), y), p.Text, flags);
            }
        }
    }

    private static Color Blend(Color a, Color b, float t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>1, 2, 2.5 or 5 times a power of ten, at or above the value.</summary>
    public static double NiceCeiling(double v)
    {
        double pow = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (double m in new[] { 1, 2, 2.5, 5, 10 })
            if (m * pow >= v * 0.999) return m * pow;
        return 10 * pow;
    }

    /// <summary>0 up to max (or the first step past it), in about four steps.</summary>
    public static List<double> Ticks(double max)
    {
        double step = NiceCeiling(max / 4);
        var list = new List<double>();
        // up to the first step at or past the top, so the top of the scale always has a gridline and a label
        for (int i = 0; ; i++)
        {
            double t = Math.Round(i * step, 6);
            list.Add(t);
            if (t >= max * 0.9999 || i > 20) break;
        }
        return list;
    }

    /// <summary>Axis labels: 1.5k, 2M rather than long numbers.</summary>
    public static string Short(double v) => v >= 1e6 ? (v / 1e6).ToString("0.#") + "M" : v >= 1e4 ? (v / 1e3).ToString("0.#") + "k" : v.ToString("0.##");

    private List<DateTime> TimeTicks()
    {
        var span = _end - _start;
        TimeSpan step = span.TotalHours <= 1.01 ? TimeSpan.FromMinutes(15) : span.TotalHours <= 6.01 ? TimeSpan.FromHours(1)
            : span.TotalHours <= 24.01 ? TimeSpan.FromHours(4) : span.TotalDays <= 3.01 ? TimeSpan.FromHours(12)
            : span.TotalDays <= 7.01 ? TimeSpan.FromDays(1) : TimeSpan.FromDays(5);
        // round to local whole steps (whole hours / midnights), so labels read 14:00 rather than 13:47
        var local = _start.ToLocalTime();
        var first = step.TotalDays >= 1 ? local.Date.AddDays(1) : new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0).AddHours(1);
        if (step.TotalMinutes < 60) first = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute / 15 * 15, 0).AddMinutes(15);
        var list = new List<DateTime>();
        for (var t = first; t.ToUniversalTime() < _end; t += step) list.Add(t.ToUniversalTime());
        return list;
    }

    private string TimeLabel(DateTime local)
    {
        var span = _end - _start;
        if (span.TotalHours <= 24.01) return local.ToString("HH:mm");
        if (span.TotalDays <= 3.01) return local.ToString("ddd HH:mm");
        return local.ToString("d MMM");
    }

    private void CopyData()
    {
        if (_spec == null) return;
        var times = _spec.Series.SelectMany(s => s.Points.Select(x => x.Time)).Distinct().OrderBy(t => t).ToList();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Time," + string.Join(",", _spec.Series.Select(s => $"\"{s.Name} ({_spec.Unit})\"")));
        foreach (var t in times)
            sb.AppendLine(t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "," + string.Join(",", _spec.Series.Select(s =>
                s.Points.Where(x => x.Time == t).Select(x => x.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault() ?? "")));
        try { Clipboard.SetText(sb.ToString()); } catch (Exception ex) { Log.Write("Copy graph data: " + ex.Message); }
    }
}
