using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RecursiveAI.OneEcma.Shootout;

/// <summary>What one child process measured; unset numbers are zero.</summary>
internal sealed class Measurement
{
    public double LoadMs { get; set; }

    public double FirstMs { get; set; }

    public double SteadyMs { get; set; }

    public int Iterations { get; set; }

    public long ColdAllocBytes { get; set; }

    public long SteadyAllocBytes { get; set; }

    /// <summary>Share of the measured steady runs spent in garbage collection pauses (.NET engines only).</summary>
    public double SteadyGcPercent { get; set; }

    public long PeakRssKb { get; set; }

    public string? Result { get; set; }

    public string? SteadyResult { get; set; }

    public string? Error { get; set; }

    public bool Done { get; set; }
}

internal sealed class Row
{
    public string Workload { get; set; } = "";

    public string Group { get; set; } = "";

    public string Engine { get; set; } = "";

    public string Status { get; set; } = "";

    public long SourceChars { get; set; }

    public Measurement Measurement { get; set; } = new();

    [JsonIgnore]
    public double ColdMs => Measurement.LoadMs + Measurement.FirstMs;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Measurement))]
[JsonSerializable(typeof(List<Row>))]
internal sealed partial class ShootoutJson : JsonSerializerContext;

internal static class Program
{
    private const string Usage = """
        shootout [--engines a,b] [--workloads a,b|octane|npm] [--out dir] [--timeout s] [--reps n] [--warm ms] [--measure ms]
          engines: oneecma, oneecma-interpreted, oneecma-friendly, jint, niljs, yantra, jurassic, node, node-jitless
          --workloads also takes the groups es (ES2015+ programs) and load (multi-megabyte bundles, load cost only)
          --sites dir: each subdirectory holds one page's scripts, run in name order (group site)
          inputs: $ONEECMA_BENCH_INPUTS or ~/oneecma/bench-inputs; Node: $ONEECMA_NODE or the pinned install
        """;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["child", var engine, var file, var warm, var measure, ..])
        {
            return Child.Run(engine, file, double.Parse(warm), double.Parse(measure), args.Length > 5);
        }

        var options = new Dictionary<string, string>
        {
            ["--engines"] = "node,node-jitless,jint,oneecma",
            ["--workloads"] = "octane,npm",
            ["--out"] = "shootout-results",
            ["--timeout"] = "90",
            ["--reps"] = "3",
            ["--warm"] = "2000",
            ["--measure"] = "3000",
            ["--sites"] = "",
        };
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !options.ContainsKey(args[i]))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            options[args[i]] = args[i + 1];
        }

        return new Runner(options).Run();
    }
}

internal sealed class Runner(Dictionary<string, string> options)
{
    private readonly string _inputs = Environment.GetEnvironmentVariable("ONEECMA_BENCH_INPUTS")
        ?? Path.Combine(Home, "oneecma", "bench-inputs");

    private readonly string _node = Environment.GetEnvironmentVariable("ONEECMA_NODE")
        ?? Path.Combine(Home, "oneecma", "ref", "node-v24.22.1", "bin", "node");

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public int Run()
    {
        string[] engines = options["--engines"].Split(',');
        string[] wanted = options["--workloads"].Split(',');
        string outDir = Path.GetFullPath(options["--out"]);
        Directory.CreateDirectory(Path.Combine(outDir, "scripts"));
        var rows = new List<Row>();
        foreach (Workload w in Workloads.All.Concat(Workloads.Sites(options["--sites"])))
        {
            if (w.Group != "site" && !wanted.Contains(w.Name) && !wanted.Contains(w.Group))
            {
                continue;
            }

            string script = Path.Combine(outDir, "scripts", w.Name + (w.Group == "site" ? ".site" : ".js"));
            try
            {
                File.WriteAllText(script, w.Build(_inputs));
            }
            catch (IOException e)
            {
                Console.WriteLine($"{w.Name}: inputs missing ({e.Message})");
                continue;
            }

            // The first engine's result (Node, by default) is the reference the others must reproduce.
            string? expected = null;
            foreach (string engine in engines)
            {
                Row row = Measure(w, engine, script);
                row.SourceChars = w.Group == "site"
                    ? File.ReadAllLines(script).Skip(1).Sum(f => new FileInfo(f).Length)
                    : new FileInfo(script).Length;
                Measurement m = row.Measurement;
                // How far a page gets is what is being measured, so there is nothing to compare it with.
                if (w.Group != "site" && row.Status is "ok" or "partial")
                {
                    expected ??= m.Result;
                    if (m.Result != expected || (m.SteadyResult is not null && m.SteadyResult != expected))
                    {
                        row.Status = "WRONG";
                    }
                }

                rows.Add(row);
                Console.WriteLine($"{w.Name,-14} {engine,-16} {row.Status,-8} cold {row.ColdMs,9:F1} ms (load {m.LoadMs:F1})  steady {m.SteadyMs,9:F2} ms x{m.Iterations}  rss {m.PeakRssKb / 1024} MB  alloc {m.SteadyAllocBytes / 1048576.0:F1} MB"
                    + (w.Group == "site" ? "\n    " + m.Result : "")
                    + (m.Error is null ? "" : "\n    " + m.Error.ReplaceLineEndings(" | ")));
                File.WriteAllText(Path.Combine(outDir, "results.json"), JsonSerializer.Serialize(rows, ShootoutJson.Default.ListRow));
            }
        }

        string table = Tables(rows, engines);
        File.WriteAllText(Path.Combine(outDir, "results.md"), table);
        Console.WriteLine(table);
        return 0;
    }

    private Row Measure(Workload w, string engine, string script)
    {
        int reps = int.Parse(options["--reps"]);
        var runs = new List<Row>();
        for (int rep = 0; rep < reps; rep++)
        {
            // The first process also measures steady state; the others only add cold samples.
            Row row = Spawn(w, engine, script, coldOnly: rep > 0);
            runs.Add(row);
            if (row.Status is not ("ok" or "partial"))
            {
                break;
            }
        }

        Row main = runs[0];
        var cold = runs.Where(r => r.Measurement.Result is not null).OrderBy(r => r.ColdMs).ToList();
        if (cold.Count > 0)
        {
            Measurement median = cold[cold.Count / 2].Measurement;
            main.Measurement.LoadMs = median.LoadMs;
            main.Measurement.FirstMs = median.FirstMs;
        }

        return main;
    }

    private Row Spawn(Workload w, string engine, string script, bool coldOnly)
    {
        var psi = new ProcessStartInfo { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (engine.StartsWith("node", StringComparison.Ordinal))
        {
            psi.FileName = _node;
            if (engine == "node-jitless")
            {
                psi.ArgumentList.Add("--jitless");
            }

            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "node-child.js"));
        }
        else
        {
            // This same program, whether started as an executable or through the dotnet host.
            psi.FileName = Environment.ProcessPath!;
            if (Path.GetFileNameWithoutExtension(psi.FileName) == "dotnet")
            {
                psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "shootout.dll"));
            }

            psi.ArgumentList.Add("child");
            psi.ArgumentList.Add(engine);
        }

        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add(options["--warm"]);
        psi.ArgumentList.Add(options["--measure"]);
        if (coldOnly)
        {
            psi.ArgumentList.Add("cold");
        }

        // Date workloads compare local-time text across engines.
        psi.Environment["TZ"] = "UTC";

        var row = new Row { Workload = w.Name, Group = w.Group, Engine = engine };
        try
        {
            using Process p = Process.Start(psi)!;
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            bool exited = p.WaitForExit(TimeSpan.FromSeconds(double.Parse(options["--timeout"])));
            if (!exited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit();
            }

            string? last = stdout.Result.Split('\n').LastOrDefault(l => l.StartsWith("R ", StringComparison.Ordinal));
            if (last is not null)
            {
                row.Measurement = JsonSerializer.Deserialize(last.AsSpan(2), ShootoutJson.Default.Measurement)!;
            }

            Measurement m = row.Measurement;
            row.Status = m.Error is not null ? "error"
                : !exited ? (m.SteadyMs > 0 ? "partial" : "timeout")
                : p.ExitCode != 0 ? "crash"
                : "ok";
            if (row.Status == "crash")
            {
                string text = stderr.Result.Trim();
                m.Error = $"exit {p.ExitCode}: {(text.Length > 600 ? text[..600] : text)}";
            }
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            row.Status = "unavailable";
            row.Measurement.Error = e.Message;
        }

        return row;
    }

    private static string Tables(List<Row> rows, string[] engines)
    {
        var s = new StringBuilder();
        Table(s, rows, engines, "Cold: engine creation, load and first run (ms)", r => r.ColdMs, r => r.Measurement.Result is not null, "F1");
        Table(s, rows, engines, "Steady state: median run in a warmed, long-lived engine (ms)", r => r.Measurement.SteadyMs, r => r.Measurement.SteadyMs > 0, "F2");
        Table(s, rows, engines, "Peak resident memory (MB)", r => r.Measurement.PeakRssKb / 1024.0, r => r.Measurement.PeakRssKb > 0, "F0");
        Table(s, rows, engines.Where(e => !e.StartsWith("node", StringComparison.Ordinal)).ToArray(), "Allocated per steady run (MB)",
            r => r.Measurement.SteadyAllocBytes / 1048576.0, r => r.Measurement.SteadyMs > 0, "F2");
        Table(s, rows, engines.Where(e => !e.StartsWith("node", StringComparison.Ordinal)).ToArray(), "Garbage collection pauses in steady state (% of time)",
            r => r.Measurement.SteadyGcPercent, r => r.Measurement.SteadyMs > 0, "F0");
        List<Row> loads = rows.Where(r => r.Group is "load" or "site").ToList();
        if (loads.Count > 0)
        {
            Table(s, loads, engines, "Load: parse, compile and top-level run, ms per million bytes of source",
                r => r.ColdMs * 1e6 / r.SourceChars, r => r.Measurement.Result is not null, "F0");
            foreach (Row r in loads.Where(r => r.Group == "site"))
            {
                s.Append(CultureInfo.InvariantCulture, $"- {r.Workload} ({r.SourceChars / 1e6:F2} MB), {r.Engine}: {r.Status}: {r.Measurement.Result ?? r.Measurement.Error}\n");
            }
        }

        return s.ToString();
    }

    private static void Table(StringBuilder s, List<Row> rows, string[] engines, string title, Func<Row, double> value, Func<Row, bool> has, string format)
    {
        s.Append("**").Append(title).Append("**\n\n| Workload |");
        foreach (string e in engines)
        {
            s.Append(' ').Append(e).Append(" |");
        }

        s.Append("\n|---|").Append(string.Concat(Enumerable.Repeat("---:|", engines.Length))).Append('\n');
        var byWorkload = rows.GroupBy(r => r.Workload).ToList();
        foreach (var group in byWorkload)
        {
            s.Append("| ").Append(group.Key).Append(" |");
            foreach (string e in engines)
            {
                Row? r = group.FirstOrDefault(x => x.Engine == e);
                string cell = r is null ? "-"
                    : r.Status is "ok" or "partial" && has(r) ? value(r).ToString(format, CultureInfo.InvariantCulture)
                    : r.Status is "ok" or "partial" ? "-" : r.Status;
                s.Append(' ').Append(cell).Append(" |");
            }

            s.Append('\n');
        }

        // Geometric mean of this engine's value over each other engine's, over the workloads where both are correct.
        if (engines.Contains("oneecma"))
        {
            s.Append("\nGeometric mean, oneecma / other:");
            foreach (string e in engines.Where(e => e != "oneecma"))
            {
                var ratios = new List<double>();
                foreach (var group in byWorkload)
                {
                    Row? ours = group.FirstOrDefault(x => x.Engine == "oneecma");
                    Row? other = group.FirstOrDefault(x => x.Engine == e);
                    if (ours is { Status: "ok" or "partial" } && other is { Status: "ok" or "partial" } && has(ours) && has(other) && value(other) > 0 && value(ours) > 0)
                    {
                        ratios.Add(Math.Log(value(ours) / value(other)));
                    }
                }

                if (ratios.Count > 0)
                {
                    s.Append(CultureInfo.InvariantCulture, $" {e} {Math.Exp(ratios.Average()):F2} ({ratios.Count} rows);");
                }
            }

            s.Append('\n');
        }

        s.Append('\n');
    }
}
