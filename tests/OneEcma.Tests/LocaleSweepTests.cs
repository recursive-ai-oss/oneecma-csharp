using System.IO.Compression;
using System.Text;
using Xunit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Runs tools/intl-diff/locale-sweep.js (Intl probes over 101 locales) in the engine and compares every row with the
/// recorded output of the reference Node. A row may differ only when testdata/intl/sweep-deviations.txt lists it with a reason;
/// a listed row that now matches must be removed from the list, so the list never goes stale.
/// </summary>
public sealed class LocaleSweepTests
{
    private static readonly char[] Tab = ['\t'];

    // The reference prints U+0020 where CLDR has U+202F before a day period; both count as equal.
    private static string Norm(string s) => s.Replace('\u202f', ' ');

    private static Dictionary<string, string> Rows(string text)
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in text.Split('\n'))
        {
            string[] parts = line.Split(Tab, 2);
            if (parts.Length == 2)
            {
                rows[parts[0]] = parts[1];
            }
        }

        return rows;
    }

    [Fact]
    public void EveryRowMatchesTheRecordedReferenceOrIsDocumented()
    {
        string dir = Path.Combine(RepoPaths.Root, "testdata", "intl");
        using var gz = new GZipStream(File.OpenRead(Path.Combine(dir, "locale-sweep.node24.txt.gz")), CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        Dictionary<string, string> reference = Rows(reader.ReadToEnd());

        var documented = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(Path.Combine(dir, "sweep-deviations.txt")))
        {
            if (line.Length > 0 && line[0] != '#')
            {
                int bar = line.IndexOf('|', StringComparison.Ordinal);
                documented[line[..bar].Trim()] = line[(bar + 1)..].Trim();
            }
        }

        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "tools", "intl-diff", "locale-sweep.js"));
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 4_000_000_000, MaxAllocatedBytes = 1L << 30 } });
        var output = new StringBuilder();
        engine.DefineGlobalFunction("print", 1, (_, a) =>
        {
            output.Append(engine.ToDisplayString(a[0])).Append('\n');
            return JsValue.Undefined;
        });
        engine.Evaluate("globalThis.console = { log: print };", cancellationToken: TestContext.Current.CancellationToken);
        engine.Evaluate(source, "locale-sweep.js", TestContext.Current.CancellationToken);
        Dictionary<string, string> ours = Rows(output.ToString());

        var unexplained = new List<string>();
        var stale = new List<string>();
        foreach ((string id, string expected) in reference)
        {
            bool same = ours.TryGetValue(id, out string? got) && Norm(got) == Norm(expected);
            if (!same && !documented.ContainsKey(id))
            {
                unexplained.Add(id);
            }
            else if (same && documented.ContainsKey(id))
            {
                stale.Add(id);
            }
        }

        Assert.True(reference.Count > 6000, "the recorded sweep is missing rows");
        Assert.True(unexplained.Count == 0, "rows that differ from the reference without a documented reason: " + string.Join(", ", unexplained.Take(20)));
        Assert.True(stale.Count == 0, "documented rows that now match (remove them): " + string.Join(", ", stale.Take(20)));
    }
}
