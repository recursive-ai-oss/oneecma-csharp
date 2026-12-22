using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.TsConformance;

internal sealed class Counts
{
    private static readonly string[] Order =
    [
        "tests",
        "parse.accept", "parse.reject", "parse.deferred", "parse.false-reject", "parse.false-accept", "parse.skipped",
        "check.tests", "check.clean-baseline", "check.clean-baseline-with-false-errors", "check.with-false-errors", "check.with-missed-errors",
        "check.matched", "check.other-code", "check.false", "check.missed", "check.skipped",
        "run.same", "run.different", "run.different-clean-baseline", "run.not-lowered", "run.skipped",
        "failure.crash", "failure.hang", "failure.memory", "failure.internal",
    ];

    public SortedDictionary<string, int> Values { get; set; } = new(StringComparer.Ordinal);

    public void Add(string key, int count = 1)
    {
        if (count != 0)
        {
            Values[key] = Values.GetValueOrDefault(key) + count;
        }
    }

    public void Add(TestResult r)
    {
        Add("tests");
        if (r.Parse is not null)
        {
            Add("parse." + r.Parse);
        }
        else if (r.ParseSkip is not null)
        {
            Add("parse.skipped");
        }

        if (r.Checked)
        {
            Add("check.tests");
            Add("check.clean-baseline", r.BaselineClean ? 1 : 0);
            Add("check.clean-baseline-with-false-errors", r.BaselineClean && r.FalseCount > 0 ? 1 : 0);
            Add("check.with-false-errors", r.FalseCount > 0 ? 1 : 0);
            Add("check.with-missed-errors", r.Missed.Count > 0 ? 1 : 0);
            Add("check.matched", r.Matched);
            Add("check.other-code", r.OtherCode);
            Add("check.false", r.FalseCount);
            Add("check.missed", r.Missed.Count);
        }
        else if (r.CheckSkip is not null)
        {
            Add("check.skipped");
        }

        if (r.Run is not null)
        {
            Add("run." + r.Run);
            Add("run.different-clean-baseline", r.Run == "different" && r.BaselineClean ? 1 : 0);
        }
        else if (r.RunSkip is not null)
        {
            Add("run.skipped");
        }

        if (r.Failure is not null)
        {
            Add("failure." + r.Failure);
        }
    }

    public IEnumerable<string> Lines() => Order.Where(Values.ContainsKey).Select(k => string.Create(CultureInfo.InvariantCulture, $"{k,-42}{Values[k],8}"));
}

internal sealed record CauseRow(string Cause, int Tests, List<string> Examples);

internal sealed class Summary
{
    public Counts Total { get; set; } = new();

    /// <summary>Per top-level and second-level directory (or per package).</summary>
    public SortedDictionary<string, Counts> Areas { get; set; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> Skipped { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Ranked causes by kind of finding. A test counts once for each of its causes.</summary>
    public SortedDictionary<string, List<CauseRow>> Causes { get; set; } = new(StringComparer.Ordinal);

    public static Summary Of(List<TestResult> results, bool corpus)
    {
        var summary = new Summary();
        var causes = new SortedDictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
        foreach (var r in results)
        {
            summary.Total.Add(r);
            var parts = r.Id.Split('/');
            int depth = corpus ? 1 : Math.Min(2, parts.Length - 1);
            for (int d = 1; d <= depth; d++)
            {
                string area = string.Join('/', parts[..d]);
                if (!summary.Areas.TryGetValue(area, out var counts))
                {
                    summary.Areas[area] = counts = new Counts();
                }

                counts.Add(r);
            }

            Skip("parse", r.ParseSkip);
            Skip("check", r.CheckSkip);
            Skip("run", r.RunSkip);
            foreach (var (kind, cause) in TsConformance.Causes.Of(r).Distinct())
            {
                Count(kind, cause, r.Id);

                // Where the reference compiler is happy, a finding stops good code; listed again on its own.
                if (r.BaselineClean && kind is "false errors" or "behaviour" or "rejected syntax")
                {
                    Count(kind + ", clean tests", cause, r.Id);
                }
            }
        }

        foreach (var (kind, byCause) in causes)
        {
            summary.Causes[kind] = byCause
                .OrderByDescending(c => c.Value.Count).ThenBy(c => c.Key, StringComparer.Ordinal)
                .Take(120)
                .Select(c => new CauseRow(c.Key, c.Value.Count, c.Value.Take(3).ToList()))
                .ToList();
        }

        return summary;

        void Count(string kind, string cause, string test)
        {
            if (!causes.TryGetValue(kind, out var byCause))
            {
                causes[kind] = byCause = new(StringComparer.Ordinal);
            }

            if (!byCause.TryGetValue(cause, out var tests))
            {
                byCause[cause] = tests = [];
            }

            tests.Add(test);
        }

        void Skip(string stage, string? reason)
        {
            if (reason is not null)
            {
                string key = stage + ": " + (reason.StartsWith("the emitted JavaScript does not run", StringComparison.Ordinal) ? "the emitted JavaScript does not run" : reason);
                summary.Skipped[key] = summary.Skipped.GetValueOrDefault(key) + 1;
            }
        }
    }

    public string Text()
    {
        var text = new StringBuilder("== total ==\n");
        foreach (var line in Total.Lines())
        {
            text.Append(line).Append('\n');
        }

        text.Append("\n== by directory: tests | parse false-reject/false-accept | check false/missed (tests with) | run same/different/not-lowered | failures ==\n");
        foreach (var (area, c) in Areas)
        {
            int V(string k) => c.Values.GetValueOrDefault(k);
            text.Append(CultureInfo.InvariantCulture, $"{area,-58}{V("tests"),5} | {V("parse.false-reject")}/{V("parse.false-accept")} | {V("check.with-false-errors")}/{V("check.with-missed-errors")} of {V("check.tests")} | {V("run.same")}/{V("run.different")}/{V("run.not-lowered")} | {V("failure.crash") + V("failure.hang") + V("failure.memory") + V("failure.internal")}\n");
        }

        text.Append("\n== skipped ==\n");
        foreach (var (reason, count) in Skipped)
        {
            text.Append(CultureInfo.InvariantCulture, $"{count,6}  {reason}\n");
        }

        foreach (var (kind, rows) in Causes)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n== causes: {kind} ==\n");
            foreach (var row in rows.Take(40))
            {
                text.Append(CultureInfo.InvariantCulture, $"{row.Tests,6}  {row.Cause}  [{string.Join(", ", row.Examples)}]\n");
            }
        }

        return text.ToString();
    }
}
