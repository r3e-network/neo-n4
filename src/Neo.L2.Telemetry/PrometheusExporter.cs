using System.Globalization;
using System.Text;

namespace Neo.L2.Telemetry;

/// <summary>
/// Renders a <see cref="MetricsSnapshot"/> as Prometheus exposition format
/// (<see href="https://prometheus.io/docs/instrumenting/exposition_formats/"/>). Produces
/// counters as <c>_total</c>, gauges as plain values, and histograms as
/// <c>_count</c> + <c>_sum</c> + <c>_max</c> aggregates (no quantile buckets — this is the
/// 80% case for an in-process snapshot exporter; production deployments wire OpenTelemetry
/// for full bucketed histograms).
/// </summary>
/// <remarks>
/// Metric names are mapped 1:1 except <c>.</c> → <c>_</c> (Prometheus disallows dots).
/// Tags become labels: <c>l2.proving.generated{kind=Multisig}</c> →
/// <c>l2_proving_generated_total{kind="Multisig"} N</c>.
/// </remarks>
public static class PrometheusExporter
{
    private const string ContentTypeValue = "text/plain; version=0.0.4; charset=utf-8";

    /// <summary>HTTP <c>Content-Type</c> header value for Prometheus exposition format.</summary>
    public static string ContentType => ContentTypeValue;

    /// <summary>Render <paramref name="snapshot"/> as Prometheus text. Each metric has a HELP + TYPE preamble.</summary>
    public static string Format(MetricsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        // Defense-in-depth: MetricsSnapshot fields are `required` but `init` setters
        // accept null. Without these, WriteFamilies / GroupHistograms would NRE deep
        // inside the foreach with no link back to the bad snapshot field.
        ArgumentNullException.ThrowIfNull(snapshot.Counters);
        ArgumentNullException.ThrowIfNull(snapshot.Gauges);
        ArgumentNullException.ThrowIfNull(snapshot.Histograms);
        var sb = new StringBuilder(2048);

        // Group by base name so HELP/TYPE only appears once per family.
        WriteFamilies(sb, snapshot.Counters, "counter", static (k, v) => v.ToString(CultureInfo.InvariantCulture), nameSuffix: "_total");
        WriteFamilies(sb, snapshot.Gauges, "gauge", static (k, v) => FormatDouble(v));

        foreach (var (baseName, entries) in GroupHistograms(snapshot.Histograms))
        {
            var promBase = ToPromName(baseName);
            sb.Append("# HELP ").Append(promBase).Append(' ').Append(MetricCatalog.GetHelp(baseName)).Append('\n');
            sb.Append("# TYPE ").Append(promBase).Append(" summary\n");
            foreach (var (key, values) in entries)
            {
                var (_, labels) = SplitNameAndLabels(key);
                var count = values.Count;
                double sum = 0;
                var max = count > 0 ? double.NegativeInfinity : 0;
                for (var i = 0; i < count; i++)
                {
                    sum += values[i];
                    if (values[i] > max) max = values[i];
                }
                AppendLine(sb, promBase + "_count", labels, count.ToString(CultureInfo.InvariantCulture));
                AppendLine(sb, promBase + "_sum", labels, FormatDouble(sum));
                AppendLine(sb, promBase + "_max", labels, FormatDouble(max));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Format a double for Prometheus exposition. Replaces .NET's "Infinity" / "-Infinity"
    /// (which a Prometheus parser rejects) with the spec-mandated "+Inf" / "-Inf"; "NaN" is
    /// already correct in both.
    /// </summary>
    private static string FormatDouble(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsPositiveInfinity(v)) return "+Inf";
        if (double.IsNegativeInfinity(v)) return "-Inf";
        return v.ToString("G17", CultureInfo.InvariantCulture);
    }

    private static void WriteFamilies<TVal>(
        StringBuilder sb,
        IReadOnlyDictionary<string, TVal> entries,
        string promType,
        Func<string, TVal, string> formatValue,
        string nameSuffix = "")
    {
        var byBase = new Dictionary<string, List<KeyValuePair<string, TVal>>>(StringComparer.Ordinal);
        foreach (var kv in entries)
        {
            var (baseName, _) = SplitNameAndLabels(kv.Key);
            if (!byBase.TryGetValue(baseName, out var list))
                byBase[baseName] = list = new List<KeyValuePair<string, TVal>>();
            list.Add(kv);
        }
        foreach (var baseName in byBase.Keys.OrderBy(s => s, StringComparer.Ordinal))
        {
            var promBase = ToPromName(baseName) + nameSuffix;
            sb.Append("# HELP ").Append(promBase).Append(' ').Append(MetricCatalog.GetHelp(baseName)).Append('\n');
            sb.Append("# TYPE ").Append(promBase).Append(' ').Append(promType).Append('\n');
            foreach (var kv in byBase[baseName].OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var (_, labels) = SplitNameAndLabels(kv.Key);
                AppendLine(sb, promBase, labels, formatValue(kv.Key, kv.Value));
            }
        }
    }

    private static IEnumerable<(string BaseName, IReadOnlyList<KeyValuePair<string, IReadOnlyList<double>>> Entries)>
        GroupHistograms(IReadOnlyDictionary<string, IReadOnlyList<double>> entries)
    {
        var byBase = new Dictionary<string, List<KeyValuePair<string, IReadOnlyList<double>>>>(StringComparer.Ordinal);
        foreach (var kv in entries)
        {
            var (baseName, _) = SplitNameAndLabels(kv.Key);
            if (!byBase.TryGetValue(baseName, out var list))
                byBase[baseName] = list = new List<KeyValuePair<string, IReadOnlyList<double>>>();
            list.Add(kv);
        }
        foreach (var baseName in byBase.Keys.OrderBy(s => s, StringComparer.Ordinal))
            yield return (baseName, byBase[baseName].OrderBy(kv => kv.Key, StringComparer.Ordinal).ToArray());
    }

    private static (string BaseName, string Labels) SplitNameAndLabels(string key)
    {
        var brace = key.IndexOf('{');
        if (brace < 0) return (key, string.Empty);
        return (key[..brace], key[brace..]); // labels include the surrounding braces
    }

    private static string ToPromName(string s) => s.Replace('.', '_').Replace('-', '_');

    private static void AppendLine(StringBuilder sb, string name, string labels, string value)
    {
        sb.Append(name);
        if (labels.Length >= 2 && labels[0] == '{' && labels[^1] == '}')
        {
            var inner = labels.AsSpan(1, labels.Length - 2);
            var pairs = ParseTagPairs(inner);
            if (pairs.Count > 0)
            {
                sb.Append('{');
                for (var i = 0; i < pairs.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    AppendSanitizedLabelName(sb, pairs[i].Key);
                    sb.Append("=\"");
                    AppendEscapedLabelValue(sb, pairs[i].Value.AsSpan());
                    sb.Append('"');
                }
                sb.Append('}');
            }
        }
        sb.Append(' ').Append(value).Append('\n');
    }

    private static void AppendSanitizedLabelName(StringBuilder sb, string rawName)
    {
        if (string.IsNullOrEmpty(rawName))
        {
            sb.Append('_');
            return;
        }
        if (char.IsAsciiDigit(rawName[0])) sb.Append('_');
        foreach (var c in rawName)
            sb.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
    }

    private static List<(string Key, string Value)> ParseTagPairs(ReadOnlySpan<char> inner)
    {
        var pairs = new List<(string Key, string Value)>();
        var keySb = new StringBuilder();
        var valSb = new StringBuilder();
        var readingKey = true;
        var hasEquals = false;
        var escaped = false;

        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (escaped)
            {
                (readingKey ? keySb : valSb).Append(c);
                escaped = false;
                continue;
            }
            if (c == '\\')
            {
                escaped = true;
                continue;
            }
            if (c == ',' && !readingKey)
            {
                if (hasEquals && keySb.Length > 0)
                    pairs.Add((keySb.ToString(), valSb.ToString()));
                keySb.Clear();
                valSb.Clear();
                readingKey = true;
                hasEquals = false;
                continue;
            }
            if (c == '=' && readingKey)
            {
                readingKey = false;
                hasEquals = true;
                continue;
            }
            (readingKey ? keySb : valSb).Append(c);
        }

        if (escaped) (readingKey ? keySb : valSb).Append('\\');
        if (hasEquals && keySb.Length > 0)
            pairs.Add((keySb.ToString(), valSb.ToString()));
        return pairs;
    }

    /// <summary>
    /// Escape a Prometheus label value per the exposition spec:
    /// <list type="bullet">
    ///   <item><description><c>\</c> → <c>\\</c></description></item>
    ///   <item><description><c>"</c> → <c>\"</c></description></item>
    ///   <item><description>newline → <c>\n</c></description></item>
    /// </list>
    /// </summary>
    private static void AppendEscapedLabelValue(StringBuilder sb, ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append('\\').Append('\\'); break;
                case '"': sb.Append('\\').Append('"'); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append('\\').Append('n'); break;
                default: sb.Append(c); break;
            }
        }
    }
}
