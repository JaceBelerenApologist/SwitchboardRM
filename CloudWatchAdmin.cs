using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;

namespace SwitchboardRM;

/// <summary>One line on a graph.</summary>
internal sealed class ChartSeries
{
    public string Name;
    public List<(DateTime Time, double Value)> Points = new();
}

/// <summary>An alarm threshold drawn across a graph.</summary>
internal sealed class ChartLine
{
    public string Name;
    public double Value;
    public bool Alarming;
}

/// <summary>One graph: a title, its unit, up to a few lines, and alarm thresholds that use the same unit.</summary>
internal sealed class ChartSpec
{
    public string Title;
    /// <summary>Shown after values ("%", "Mbit/s" ...).</summary>
    public string Unit = "";
    public List<ChartSeries> Series = new();
    /// <summary>The top of the scale when it's fixed (100 for percentages).</summary>
    public double? FixedMax;
    public List<ChartLine> Lines = new();
    /// <summary>EC2 / agent metric names whose alarms can be drawn here (same unit, no conversion).</summary>
    public HashSet<string> AlarmMetrics = new(StringComparer.Ordinal);
    public int Decimals = 1;
    /// <summary>Seconds between points; a longer gap breaks the line instead of joining across missing data.</summary>
    public int Period;

    public string Format(double v) => v.ToString("N" + Decimals) + (Unit.Length == 0 ? "" : Unit == "%" ? "%" : " " + Unit);
}

/// <summary>A CloudWatch alarm watching the server.</summary>
internal sealed class AlarmInfo
{
    public string Name, State, Condition, Reason, Description, MetricName, Namespace;
    public DateTime? Changed;
    public bool ActionsEnabled, HasActions;
    public double? Threshold;
    public string StateText => State switch { "ALARM" => "In alarm", "OK" => "OK", _ => "Not enough data" };
}

/// <summary>
/// CloudWatch for one server (3.30.0): the EC2 metrics every server has, the CloudWatch agent's memory and disk
/// space if it reports them, and the alarms that watch the server. Read-only apart from turning alarm actions off/on.
/// </summary>
internal static class CloudWatchAdmin
{
    public static readonly string[] Ranges = { "Last hour", "Last 6 hours", "Last 24 hours", "Last 3 days", "Last 7 days", "Last 30 days" };

    /// <summary>The time span and the seconds between points for a range (basic monitoring only has 5-minute points).</summary>
    public static (TimeSpan Span, int Period) RangeFor(int index, bool detailed) => index switch
    {
        0 => (TimeSpan.FromHours(1), detailed ? 60 : 300),
        1 => (TimeSpan.FromHours(6), detailed ? 60 : 300),
        3 => (TimeSpan.FromDays(3), 900),
        4 => (TimeSpan.FromDays(7), 3600),
        5 => (TimeSpan.FromDays(30), 3600),
        _ => (TimeSpan.FromHours(24), 300),
    };

    private static AmazonCloudWatchClient Client(string profile, string region) => new(Aws.Credentials(profile), Aws.Region(region));

    private sealed class Query
    {
        public string Id, Namespace, Metric, Stat;
        public List<Dimension> Dimensions;
        public Func<double, double> Convert = v => v;
    }

    /// <summary>Reads the graphs for a time range. <paramref name="noAgent"/> is true when no agent metrics were found.</summary>
    public static async Task<(List<ChartSpec> Charts, bool NoAgent)> ChartsAsync(string profile, string region, string instanceId,
        string instanceType, bool windows, int range, bool detailed, CancellationToken ct)
    {
        var (span, period) = RangeFor(range, detailed);
        var end = DateTime.UtcNow;
        var start = end - span;
        using var cw = Client(profile, region);
        var me = new List<Dimension> { new() { Name = "InstanceId", Value = instanceId } };
        Query Ec2(string id, string metric, string stat, Func<double, double> convert = null) =>
            new() { Id = id, Namespace = "AWS/EC2", Metric = metric, Stat = stat, Dimensions = me, Convert = convert ?? (v => v) };

        var queries = new List<Query>
        {
            Ec2("cpu", "CPUUtilization", "Average"),
            Ec2("cpumax", "CPUUtilization", "Maximum"),
            Ec2("netin", "NetworkIn", "Sum", v => v * 8 / period / 1e6),
            Ec2("netout", "NetworkOut", "Sum", v => v * 8 / period / 1e6),
            Ec2("ebsr", "EBSReadBytes", "Sum", v => v / period / 1e6),
            Ec2("ebsw", "EBSWriteBytes", "Sum", v => v / period / 1e6),
            Ec2("ebsrops", "EBSReadOps", "Sum", v => v / period),
            Ec2("ebswops", "EBSWriteOps", "Sum", v => v / period),
            Ec2("chksys", "StatusCheckFailed_System", "Maximum"),
            Ec2("chkinst", "StatusCheckFailed_Instance", "Maximum"),
        };
        bool burstable = (instanceType ?? "").StartsWith('t');
        if (burstable) queries.Add(Ec2("credits", "CPUCreditBalance", "Average"));

        // The CloudWatch agent publishes under its own namespace with extra dimensions; find the exact metrics first.
        var agent = await AgentMetricsAsync(cw, instanceId, ct);
        Query memory = null;
        var disks = new List<(string Name, Query Q)>();
        var mem = agent.FirstOrDefault(m => m.MetricName is "mem_used_percent" or "Memory % Committed Bytes In Use");
        if (mem != null) queries.Add(memory = new Query { Id = "mem", Namespace = "CWAgent", Metric = mem.MetricName, Stat = "Average", Dimensions = mem.Dimensions });
        int n = 0;
        foreach (var d in agent.Where(m => m.MetricName is "disk_used_percent" or "LogicalDisk % Free Space")
                     .Select(m => (Metric: m, Name: DiskName(m)))
                     .Where(x => x.Name != null)
                     .GroupBy(x => x.Name).Select(g => g.First())
                     .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(8))
        {
            bool free = d.Metric.MetricName == "LogicalDisk % Free Space";
            var q = new Query { Id = "disk" + n++, Namespace = "CWAgent", Metric = d.Metric.MetricName, Stat = "Average", Dimensions = d.Metric.Dimensions, Convert = v => free ? 100 - v : v };
            queries.Add(q);
            disks.Add((d.Name, q));
        }

        var data = await GetDataAsync(cw, queries, start, end, period, ct);
        ChartSeries S(string name, Query q) => new() { Name = name, Points = data.TryGetValue(q.Id, out var p) ? p : new() };
        Query Q(string id) => queries.First(q => q.Id == id);

        var charts = new List<ChartSpec>
        {
            new()
            {
                Title = "CPU", Unit = "%", FixedMax = 100, Period = period, AlarmMetrics = { "CPUUtilization" },
                Series = { S("Average", Q("cpu")), S("Highest", Q("cpumax")) },
            },
        };
        if (memory != null)
            charts.Add(new ChartSpec
            {
                Title = windows ? "Memory in use (committed)" : "Memory in use", Unit = "%", FixedMax = 100, Period = period,
                AlarmMetrics = { memory.Metric }, Series = { S("Memory", memory) },
            });
        if (disks.Count > 0)
            charts.Add(new ChartSpec
            {
                Title = "Disk space used", Unit = "%", FixedMax = 100, Period = period, AlarmMetrics = { "disk_used_percent" },
                Series = disks.Select(d => S(d.Name, d.Q)).ToList(),
            });
        charts.Add(new ChartSpec { Title = "Network", Unit = "Mbit/s", Period = period, Decimals = 2, Series = { S("In", Q("netin")), S("Out", Q("netout")) } });
        charts.Add(new ChartSpec { Title = "Disk throughput", Unit = "MB/s", Period = period, Decimals = 2, Series = { S("Read", Q("ebsr")), S("Write", Q("ebsw")) } });
        charts.Add(new ChartSpec { Title = "Disk operations", Unit = "per second", Period = period, Decimals = 0, Series = { S("Read", Q("ebsrops")), S("Write", Q("ebswops")) } });
        if (burstable)
            charts.Add(new ChartSpec { Title = "CPU credit balance", Unit = "credits", Period = period, Decimals = 0, AlarmMetrics = { "CPUCreditBalance" }, Series = { S("Credits", Q("credits")) } });
        charts.Add(new ChartSpec
        {
            Title = "Status check failures", FixedMax = 1, Period = period, Decimals = 0,
            AlarmMetrics = { "StatusCheckFailed_System", "StatusCheckFailed_Instance", "StatusCheckFailed" },
            Series = { S("AWS (system)", Q("chksys")), S("Server (instance)", Q("chkinst")) },
        });
        return (charts, memory == null && disks.Count == 0);
    }

    /// <summary>Linux: the mount path; Windows: the drive letter (not "_Total").</summary>
    private static string DiskName(Metric m)
    {
        string Dim(string name) => (m.Dimensions ?? new()).FirstOrDefault(d => d.Name == name)?.Value;
        if (m.MetricName == "disk_used_percent") return Dim("path");
        string drive = Dim("instance");
        return drive is null or "_Total" ? null : drive;
    }

    private static async Task<List<Metric>> AgentMetricsAsync(AmazonCloudWatchClient cw, string instanceId, CancellationToken ct)
    {
        var all = new List<Metric>();
        string token = null;
        do
        {
            var page = await cw.ListMetricsAsync(new ListMetricsRequest
            {
                Namespace = "CWAgent",
                Dimensions = new List<DimensionFilter> { new() { Name = "InstanceId", Value = instanceId } },
                NextToken = token,
            }, ct);
            all.AddRange(page.Metrics ?? new());
            token = page.NextToken;
        } while (!string.IsNullOrEmpty(token));
        return all;
    }

    private static async Task<Dictionary<string, List<(DateTime, double)>>> GetDataAsync(AmazonCloudWatchClient cw, List<Query> queries,
        DateTime start, DateTime end, int period, CancellationToken ct)
    {
        var result = queries.ToDictionary(q => q.Id, _ => new List<(DateTime, double)>());
        var byId = queries.ToDictionary(q => q.Id);
        string token = null;
        do
        {
            var page = await cw.GetMetricDataAsync(new GetMetricDataRequest
            {
                StartTime = start, EndTime = end, ScanBy = ScanBy.TimestampAscending, NextToken = token,
                MetricDataQueries = queries.Select(q => new MetricDataQuery
                {
                    Id = q.Id, ReturnData = true,
                    MetricStat = new MetricStat
                    {
                        Metric = new Metric { Namespace = q.Namespace, MetricName = q.Metric, Dimensions = q.Dimensions },
                        Period = period, Stat = q.Stat,
                    },
                }).ToList(),
            }, ct);
            foreach (var r in page.MetricDataResults ?? new())
            {
                if (r.Id == null || !byId.TryGetValue(r.Id, out var q)) continue;
                var times = r.Timestamps ?? new();
                var values = r.Values ?? new();
                for (int i = 0; i < Math.Min(times.Count, values.Count); i++)
                    result[r.Id].Add((times[i].ToUniversalTime(), q.Convert(values[i])));
            }
            token = page.NextToken;
        } while (!string.IsNullOrEmpty(token));
        foreach (var list in result.Values) list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return result;
    }

    /// <summary>The metric alarms watching this server (directly, or through a metric in a metric-math alarm).</summary>
    /// <param name="maxAge">Reuse the region's alarms read within this time (the server list's details panel reads them
    /// for every server clicked); null reads them now.</param>
    public static async Task<List<AlarmInfo>> AlarmsAsync(string profile, string region, string instanceId, CancellationToken ct, TimeSpan? maxAge = null)
    {
        var list = new List<AlarmInfo>();
        bool Mine(List<Dimension> dims) => (dims ?? new()).Any(d => d.Name == "InstanceId" && d.Value == instanceId);
        foreach (var a in await RegionAlarmsAsync(profile, region, ct, maxAge))
        {
            bool direct = Mine(a.Dimensions);
            if (!direct && !(a.Metrics ?? new()).Any(m => Mine(m.MetricStat?.Metric?.Dimensions))) continue;
            list.Add(new AlarmInfo
            {
                Name = a.AlarmName,
                State = a.StateValue?.Value ?? "",
                Condition = Condition(a),
                Reason = a.StateReason ?? "",
                Description = a.AlarmDescription ?? "",
                Changed = a.StateUpdatedTimestamp,
                ActionsEnabled = a.ActionsEnabled ?? false,
                HasActions = (a.AlarmActions?.Count ?? 0) + (a.OKActions?.Count ?? 0) + (a.InsufficientDataActions?.Count ?? 0) > 0,
                MetricName = direct ? a.MetricName : null,
                Namespace = direct ? a.Namespace : null,
                Threshold = a.Threshold,
            });
        }
        return list.OrderBy(a => a.State == "ALARM" ? 0 : a.State == "OK" ? 2 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // every metric alarm in a region, by profile and region, with when it was read
    private static readonly Dictionary<(string, string), (DateTime Read, List<MetricAlarm> Alarms)> _regionAlarms = new();
    private static readonly object _alarmLock = new();

    private static async Task<List<MetricAlarm>> RegionAlarmsAsync(string profile, string region, CancellationToken ct, TimeSpan? maxAge)
    {
        var key = (profile ?? "", region ?? "");
        lock (_alarmLock)
            if (maxAge is TimeSpan age && _regionAlarms.TryGetValue(key, out var c) && DateTime.UtcNow - c.Read < age) return c.Alarms;
        using var cw = Client(profile, region);
        var all = new List<MetricAlarm>();
        string token = null;
        do
        {
            var page = await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmTypes = new List<string> { "MetricAlarm" }, NextToken = token }, ct);
            all.AddRange(page.MetricAlarms ?? new());
            token = page.NextToken;
        } while (!string.IsNullOrEmpty(token));
        lock (_alarmLock) _regionAlarms[key] = (DateTime.UtcNow, all);
        return all;
    }

    /// <summary>Average CPU over the last hour in 1-minute periods: 60 points with detailed monitoring; without it CloudWatch
    /// only has a point every 5 minutes, and those are what come back.</summary>
    public static async Task<List<(DateTime Time, double Value)>> CpuLastHourAsync(string profile, string region, string instanceId, CancellationToken ct)
    {
        using var cw = Client(profile, region);
        var q = new Query
        {
            Id = "cpu", Namespace = "AWS/EC2", Metric = "CPUUtilization", Stat = "Average",
            Dimensions = new List<Dimension> { new() { Name = "InstanceId", Value = instanceId } },
        };
        var end = DateTime.UtcNow;
        var data = await GetDataAsync(cw, new List<Query> { q }, end.AddHours(-1), end, 60, ct);
        return data["cpu"];
    }

    /// <summary>"CPUUtilization Average > 80 for 3 of 3 periods of 5 min".</summary>
    public static string Condition(MetricAlarm a)
    {
        string op = a.ComparisonOperator?.Value switch
        {
            "GreaterThanThreshold" => ">", "GreaterThanOrEqualToThreshold" => ">=",
            "LessThanThreshold" => "<", "LessThanOrEqualToThreshold" => "<=",
            "LessThanLowerOrGreaterThanUpperThreshold" => "outside the band",
            "LessThanLowerThreshold" => "below the band", "GreaterThanUpperThreshold" => "above the band",
            var other => other ?? "?",
        };
        string metric = a.MetricName ?? "(metric math)";
        string stat = a.Statistic?.Value ?? a.ExtendedStatistic ?? "";
        string threshold = a.Threshold is double t ? " " + t.ToString("0.##") : "";
        int periods = a.EvaluationPeriods ?? 1;
        int needed = a.DatapointsToAlarm ?? periods;
        int seconds = a.Period ?? (a.Metrics ?? new()).Select(m => m.MetricStat?.Period ?? m.Period ?? 0).FirstOrDefault(p => p > 0);
        string each = seconds <= 0 ? "" : seconds % 60 == 0 ? $" of {seconds / 60} min" : $" of {seconds} s";
        string window = needed == periods ? $"for {periods} period{(periods == 1 ? "" : "s")}{each}" : $"for {needed} of {periods} periods{each}";
        return $"{metric} {stat} {op}{threshold} {window}".Replace("  ", " ").Trim();
    }

    /// <summary>Turns the alarms' actions (notifications, recovery, Auto Scaling ...) off or on. The alarms keep evaluating.</summary>
    public static async Task SetActionsAsync(string profile, string region, IEnumerable<string> names, bool enabled, CancellationToken ct)
    {
        using var cw = Client(profile, region);
        var list = names.ToList();
        if (enabled) await cw.EnableAlarmActionsAsync(new EnableAlarmActionsRequest { AlarmNames = list }, ct);
        else await cw.DisableAlarmActionsAsync(new DisableAlarmActionsRequest { AlarmNames = list }, ct);
    }
}
