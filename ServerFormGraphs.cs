using System.Drawing;
using System.Windows.Forms;

namespace SwitchboardRM;

/// <summary>
/// The Server window's Graphs and alarms page (3.30.0): CloudWatch graphs for a chosen period, and the alarms that
/// watch the server (actions can be turned off for maintenance, and on again). Works whether the server runs or not.
/// </summary>
internal sealed partial class ServerForm
{
    private const int GraphsPage = 11;
    private readonly ComboBox _range = new() { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 8, 0) };
    private readonly ThemedCheckBox _autoGraphs = new() { Text = "Refresh every minute", AutoSize = true, Margin = new Padding(8, 5, 0, 0) };
    private readonly System.Windows.Forms.Timer _graphTimer = new() { Interval = 60_000 };
    private readonly FlowLayoutPanel _charts = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly Label _graphNote = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(PageWidth, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly ThemedListView _alarms = new() { Width = PageWidth, Height = 150, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false };
    private readonly TextBox _alarmDetails = Readout(PageWidth, 64);
    private readonly Button _actionsOff = new() { Text = "Turn actions off ...", AutoSize = true, MinimumSize = new Size(150, 30), Margin = new Padding(0, 6, 8, 0) };
    private readonly Button _actionsOn = new() { Text = "Turn actions on", AutoSize = true, MinimumSize = new Size(140, 30), Margin = new Padding(0, 6, 0, 0) };
    private bool _graphsLoaded, _graphsBusy;
    private List<AlarmInfo> _alarmList = new();

    private Control BuildGraphs()
    {
        _range.Items.AddRange(CloudWatchAdmin.Ranges);
        _range.SelectedIndex = 2;
        _range.SelectedIndexChanged += async (_, _) => await LoadGraphsAsync(force: true);
        var refresh = new Button { Text = "Refresh", AutoSize = true, MinimumSize = new Size(96, 28), Margin = new Padding(0) };
        refresh.Click += async (_, _) => await LoadGraphsAsync(force: true);
        _autoGraphs.CheckedChanged += (_, _) => UpdateGraphTimer();
        _graphTimer.Tick += async (_, _) => { if (WindowState != FormWindowState.Minimized) await LoadGraphsAsync(force: true, quiet: true); };

        _alarms.Columns.Add("Alarm", 170);
        _alarms.Columns.Add("State", 125);
        _alarms.Columns.Add("Actions", 75);
        _alarms.Columns.Add("Condition", 200);   // fills the rest (FillLastColumn)
        _alarms.CellColor = (item, column) => column == 1 && item.Tag is AlarmInfo a
            ? a.State == "ALARM" ? Theme.Current.Bad : a.State == "OK" ? Theme.Current.Good : Theme.Current.Warn
            : null;
        _alarms.SelectedIndexChanged += (_, _) => ShowAlarm();
        _alarms.Resize += (_, _) => FitConditionColumn();   // after the list's own OnResize (FillLastColumn)
        _actionsOff.Click += async (_, _) => await SetAlarmActionsAsync(false);
        _actionsOn.Click += async (_, _) => await SetAlarmActionsAsync(true);
        ShowAlarm();

        return Page(
            Heading("Graphs", first: true),
            Row(_range, refresh, _autoGraphs),
            _graphNote,
            _charts,
            Heading("Alarms on this server"),
            Note("CloudWatch alarms that watch this server's metrics. Thresholds also show as dashed lines on the matching graph. " +
                 "With actions off, an alarm still changes state but doesn't notify anyone or act (e.g. recover or stop the server): " +
                 "useful during maintenance. Create and change alarms in the AWS console."),
            _alarms, _alarmDetails, Row(_actionsOff, _actionsOn));
    }

    private void UpdateGraphTimer()
    {
        bool run = _current == GraphsPage && _autoGraphs.Checked && !IsDisposed;
        if (run && !_graphTimer.Enabled) _graphTimer.Start();
        else if (!run && _graphTimer.Enabled) _graphTimer.Stop();
    }

    private async Task LoadGraphsAsync(bool force = false, bool quiet = false)
    {
        if (_details == null || _graphsBusy || (_graphsLoaded && !force)) return;
        _graphsBusy = true;
        int range = Math.Max(0, _range.SelectedIndex);
        bool detailed = _details.DetailedMonitoring;
        if (!quiet) Status("Reading CloudWatch ...");
        try
        {
            var graphsTask = CloudWatchAdmin.ChartsAsync(_profile, _region, _instanceId, _details.Type, _details.IsWindows, range, detailed, _cts.Token);
            var alarmsTask = CloudWatchAdmin.AlarmsAsync(_profile, _region, _instanceId, _cts.Token);
            var (charts, noAgent) = await graphsTask;
            List<AlarmInfo> alarms;
            string alarmProblem = null;
            try { alarms = await alarmsTask; }
            catch (Exception ex) when (ex is not OperationCanceledException) { alarms = new(); alarmProblem = Aws.Friendly(ex); }
            if (IsDisposed) return;

            // alarm thresholds on the graph with the same metric and unit
            foreach (var chart in charts)
                foreach (var a in alarms.Where(a => a.Threshold != null && a.MetricName != null && chart.AlarmMetrics.Contains(a.MetricName)))
                    chart.Lines.Add(new ChartLine { Name = a.Name, Value = a.Threshold.Value, Alarming = a.State == "ALARM" });

            var (span, period) = CloudWatchAdmin.RangeFor(range, detailed);
            var end = DateTime.UtcNow;
            ShowCharts(charts, end - span, end);
            var notes = new List<string>();
            if (!detailed && range <= 1)
                notes.Add("Basic monitoring: a point every 5 minutes. Detailed monitoring (Protection page) gives a point every minute, at a small cost.");
            if (noAgent)
                notes.Add("Memory and disk space need the CloudWatch agent on the server, sending to CloudWatch (Inside the server > At a glance shows whether it's running).");
            notes.Add($"Each point is the {(period >= 3600 ? "hour" : period >= 900 ? "15 minutes" : period >= 300 ? "5 minutes" : "minute")} up to it. Hover for values; right-click a graph to copy its data.");
            _graphNote.Text = string.Join(" ", notes);

            _alarmList = alarms;
            FillAlarms(alarmProblem);
            _graphsLoaded = true;
            if (!quiet || alarmProblem != null)
                Status(alarmProblem != null ? "Graphs read; alarms couldn't be read: " + alarmProblem : $"CloudWatch read at {DateTime.Now:HH:mm:ss}.", alarmProblem != null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status("Couldn't read CloudWatch: " + Aws.Friendly(ex), accent: true); }
        finally { _graphsBusy = false; }
    }

    private void ShowCharts(List<ChartSpec> charts, DateTime start, DateTime end)
    {
        _charts.SuspendLayout();
        var existing = _charts.Controls.OfType<MetricChart>().ToList();
        // reuse the controls when the set of graphs is the same (a refresh), so the page doesn't jump
        if (existing.Count != charts.Count)
        {
            foreach (var c in existing) c.Dispose();
            _charts.Controls.Clear();
            existing.Clear();
            foreach (var _ in charts)
            {
                var chart = new MetricChart { Width = PageWidth, Height = 180, Margin = new Padding(0, 0, 0, 10), Font = Font };
                chart.HoverChanged += (from, t) =>
                {
                    foreach (var other in _charts.Controls.OfType<MetricChart>()) if (other != from) other.HoverTime = t;
                };
                _charts.Controls.Add(chart);
                existing.Add(chart);
            }
        }
        for (int i = 0; i < charts.Count; i++) existing[i].Display(charts[i], start, end);
        _charts.ResumeLayout();
    }

    private void FillAlarms(string problem)
    {
        var selected = _alarms.SelectedItems.Cast<ListViewItem>().Select(i => ((AlarmInfo)i.Tag).Name).ToHashSet();
        _alarms.BeginUpdate();
        _alarms.Items.Clear();
        foreach (var a in _alarmList)
        {
            string actions = !a.HasActions ? "None set" : a.ActionsEnabled ? "On" : "Off";
            var item = new ListViewItem(new[] { a.Name, a.StateText, actions, a.Condition }) { Tag = a, Selected = selected.Contains(a.Name) };
            _alarms.Items.Add(item);
        }
        _alarms.EndUpdate();
        FitConditionColumn();
        if (problem != null) _alarmDetails.Text = "Couldn't read the alarms: " + problem;
        else ShowAlarm();
    }

    /// <summary>Condition takes exactly the width left (FillLastColumn's auto-size would also widen it to its longest text,
    /// adding a sideways scrollbar); the full condition shows below when an alarm is selected.</summary>
    private void FitConditionColumn()
    {
        int others = _alarms.Columns.Cast<ColumnHeader>().Take(_alarms.Columns.Count - 1).Sum(c => c.Width);
        _alarms.Columns[^1].Width = Math.Max(LogicalToDeviceUnits(120), _alarms.ClientSize.Width - others);
    }

    private void ShowAlarm()
    {
        var picked = _alarms.SelectedItems.Cast<ListViewItem>().Select(i => (AlarmInfo)i.Tag).ToList();
        if (picked.Count == 1)
        {
            var a = picked[0];
            var lines = new List<string> { $"{a.StateText}{(a.Changed is DateTime t ? " since " + t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "")}: {a.Reason}" };
            if (a.Description.Length > 0) lines.Add("Description: " + a.Description);
            lines.Add("Condition: " + a.Condition);
            _alarmDetails.Text = string.Join("\r\n", lines);
        }
        else
            _alarmDetails.Text = !_graphsLoaded ? "" : _alarmList.Count == 0 ? "No CloudWatch alarms watch this server."
                : picked.Count == 0 ? "Select an alarm to see why it's in its state." : $"{picked.Count} alarms selected.";
        _actionsOff.Enabled = picked.Count > 0 && picked.Any(a => a.HasActions && a.ActionsEnabled);
        _actionsOn.Enabled = picked.Count > 0 && picked.Any(a => a.HasActions && !a.ActionsEnabled);
    }

    private async Task SetAlarmActionsAsync(bool enable)
    {
        var picked = _alarms.SelectedItems.Cast<ListViewItem>().Select(i => (AlarmInfo)i.Tag)
            .Where(a => a.HasActions && a.ActionsEnabled != enable).ToList();
        if (picked.Count == 0) return;
        string names = picked.Count == 1 ? picked[0].Name : $"{picked.Count} alarms";
        if (!enable && MessageBox.Show(this,
                $"Turn off the actions of {names}? The alarm keeps watching and changing state, but doesn't notify anyone or act " +
                "(e.g. recover, stop or scale) until its actions are turned on again. Remember to turn them back on after maintenance.",
                "Alarm actions", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        Status(enable ? "Turning actions on ..." : "Turning actions off ...");
        try
        {
            await CloudWatchAdmin.SetActionsAsync(_profile, _region, picked.Select(a => a.Name), enable, _cts.Token);
            foreach (var a in picked) a.ActionsEnabled = enable;
            FillAlarms(null);
            Status(enable ? $"Actions on for {names}." : $"Actions off for {names}. Turn them on again when you're done.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status("Not changed: " + Aws.Friendly(ex), accent: true); }
    }
}
