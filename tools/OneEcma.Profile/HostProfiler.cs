using System.Diagnostics;
using System.Globalization;
using System.Text;
using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>
/// Watches every engine of the process from one thread and writes, every few seconds and at exit, what script functions cost: time in
/// the script itself, in the engine's built-ins, and in the host's functions (in a browser, the DOM and the other web APIs).
/// Times are wall-clock time on the script's thread.
/// </summary>
internal sealed class HostProfiler : IDisposable
{
    private const int MaxDepth = 2_000;

    private sealed class Sample
    {
        internal long Self;
        internal long Compiled;
        internal long Builtin;
        internal long Host;
        internal long Total;
        internal long Seen;
        internal Dictionary<string, long>? Members;
    }

    private sealed class Engine(Agent agent, int number)
    {
        internal readonly Agent Agent = agent;
        internal readonly int Number = number;
        internal readonly Dictionary<FunctionCode, Sample> Functions = new(ReferenceEqualityComparer.Instance);
        internal readonly HashSet<string> Threads = new(StringComparer.Ordinal);
        internal long Time;
    }

    private sealed class Row
    {
        internal required Engine Engine;
        internal required FunctionCode Code;
        internal readonly Sample Time = new();
        internal long Calls;
        internal readonly Dictionary<string, long> HostCalls = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> Exits = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> Misses = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> Builtins = new(StringComparer.Ordinal);

        internal long Script => Time.Self - Time.Host;
    }

    private readonly string _directory;
    private readonly JitListener _jit = new();
    private readonly List<Engine> _engines = [];
    private readonly Stopwatch _clock = new();
    private long _samples;
    private long _collector;
    private volatile bool _stop;

    private HostProfiler(string directory) => _directory = directory;

    internal static void Start(string directory)
    {
        Profiling.Functions ??= new(ReferenceEqualityComparer.Instance);
        Profiling.Engines ??= [];
        var profiler = new HostProfiler(directory);
        var thread = new Thread(profiler.Loop) { IsBackground = true, Name = "script profiler" };
        thread.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            profiler._stop = true;
            thread.Join(TimeSpan.FromSeconds(10));
        };
    }

    public void Dispose() => _jit.Dispose();

    private void Loop()
    {
        long last = Stopwatch.GetTimestamp(), pause = GC.GetTotalPauseDuration().Ticks, written = last;
        while (!_stop)
        {
            Thread.Sleep(1);
            long now = Stopwatch.GetTimestamp();
            long paused = GC.GetTotalPauseDuration().Ticks;
            long time = now - last;
            long collected = Math.Min(time, (long)((paused - pause) * ((double)Stopwatch.Frequency / TimeSpan.TicksPerSecond)));
            (last, pause) = (now, paused);
            Look(time - collected, collected);
            if (now - written >= 3 * Stopwatch.Frequency)
            {
                Write(final: false);
                written = Stopwatch.GetTimestamp();
                last = written;
            }
        }

        Write(final: true);
        Dispose();
    }

    private void Look(long time, long collected)
    {
        List<Agent> engines = Profiling.Engines!;
        lock (engines)
        {
            while (_engines.Count < engines.Count)
            {
                _engines.Add(new Engine(engines[_engines.Count], _engines.Count + 1));
            }
        }

        _samples++;
        bool counted = false;
        foreach (Engine engine in _engines)
        {
            Agent agent = engine.Agent;
            var walk = new Profiling.Walk(agent);
            if (!walk.Next(out FunctionCode? code, out bool compiled) || code is null)
            {
                continue;
            }

            if (!_clock.IsRunning)
            {
                _clock.Start();
            }

            if (!counted)
            {
                _collector += collected;
                counted = true;
            }

            string? member = agent.ProfileHost;
            engine.Time += time;
            if (agent.ProfileThread is { } thread && engine.Threads.Count < 8)
            {
                engine.Threads.Add(thread.Name ?? "thread " + thread.ManagedThreadId.ToString(CultureInfo.InvariantCulture));
            }

            Sample self = Of(engine, code);
            self.Self += time;
            if (member is not null)
            {
                self.Host += time;
                (self.Members ??= new(StringComparer.Ordinal))[member] = self.Members.GetValueOrDefault(member) + time;
            }
            else
            {
                self.Compiled += compiled ? time : 0;
                self.Builtin += agent.CurrentNative is not null ? time : 0;
            }

            FunctionCode? above = code;
            for (int depth = 0; depth < MaxDepth; depth++)
            {
                if (depth > 0 && !walk.Next(out above, out _))
                {
                    break;
                }

                if (above is not null)
                {
                    Sample sample = Of(engine, above);
                    if (sample.Seen != _samples)
                    {
                        sample.Seen = _samples;
                        sample.Total += time;
                    }
                }
            }
        }
    }

    private static Sample Of(Engine engine, FunctionCode code)
    {
        if (!engine.Functions.TryGetValue(code, out Sample? sample))
        {
            engine.Functions[code] = sample = new Sample();
        }

        return sample;
    }

    private static double Seconds(long ticks) => (double)ticks / Stopwatch.Frequency;

    private void Write(bool final)
    {
        try
        {
            List<Row> rows = Rows();
            if (rows.Count == 0)
            {
                return;
            }

            string text = Text(rows);
            Directory.CreateDirectory(_directory);
            string process = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            string name = final ? "final" : string.Create(CultureInfo.InvariantCulture, $"{_clock.Elapsed.TotalSeconds:000}s");
            File.WriteAllText(Path.Combine(_directory, $"profile-{process}-{name}.txt"), text);
            File.WriteAllText(Path.Combine(_directory, $"functions-{process}-{name}.tsv"), Functions(Rows()));
        }
        // A report that cannot be made must not take the host down with it.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine("script profiler: " + e);
        }
    }

    /// <summary>One line per function for adding up: where it is, its own time and why the optimizing tier's builder refuses it.</summary>
    private static string Functions(List<Row> rows)
    {
        var text = new StringBuilder("script\tline\tcolumn\tfunction\tops\tscript_s\tbuiltin_s\tcompiled_s\tcalls\trefused\n");
        foreach (Row row in rows)
        {
            FunctionCode code = row.Code;
            var at = code.Source.GetPosition(code.SrcStart);
            string source = code.Source.Name.ReplaceLineEndings(" ").Replace('\t', ' ');
            text.Append(CultureInfo.InvariantCulture, $"{source}\t{at.Line}\t{at.Column}\t{Report.Name(code).ReplaceLineEndings(" ")}\t{(code.Pending is null ? code.Ops.Length : 0)}\t")
                .Append(CultureInfo.InvariantCulture, $"{Seconds(row.Script):F4}\t{Seconds(row.Time.Builtin):F4}\t{Seconds(row.Time.Compiled):F4}\t{row.Calls}\t{string.Join("; ", Refusal.Reasons(code))}\n");
        }

        return text.ToString();
    }

    private List<Row> Rows()
    {
        Dictionary<FunctionCode, Profiling.Counts> counts = Profiling.Snapshot();
        var rows = new List<Row>();
        foreach (Engine engine in _engines)
        {
            foreach ((FunctionCode code, Sample sample) in engine.Functions)
            {
                var row = new Row { Engine = engine, Code = code };
                row.Time.Self = sample.Self;
                row.Time.Host = sample.Host;
                row.Time.Total = sample.Total;
                row.Time.Builtin = sample.Builtin;
                row.Time.Compiled = sample.Compiled;
                row.Time.Members = sample.Members;
                if (counts.TryGetValue(code, out Profiling.Counts? c))
                {
                    row.Calls = c.Calls;
                    foreach ((var key, long n) in c.HostCalls)
                    {
                        row.HostCalls[key] = n;
                    }

                    foreach (((ProfileExit why, object? other), long n) in c.Exits)
                    {
                        Add(row.Exits, Report.Reason(why, other), n);
                    }

                    foreach (((string property, bool write), long n) in c.Misses)
                    {
                        Add(row.Misses, (write ? "write ." : "read .") + property, n);
                    }

                    foreach ((NativeFunction function, long n) in c.Builtins)
                    {
                        Add(row.Builtins, function.InitialName.Length > 0 ? function.InitialName : function.Fn.Method.Name, n);
                    }
                }

                rows.Add(row);
            }
        }

        return rows;
    }

    private static void Add(Dictionary<string, long> map, string key, long n) => map[key] = map.GetValueOrDefault(key) + n;

    private string How(Row row)
    {
        if (row.Code.Compiled is not { } compiled)
        {
            return "interpreted";
        }

        string form = Report.Form(_jit.Tier(compiled));
        double share = row.Script <= 0 ? 100 : 100.0 * row.Time.Compiled / row.Script;
        return share >= 90 ? form : share <= 10 ? "interpreted*" : string.Create(CultureInfo.InvariantCulture, $"{form} {share:N0}%");
    }

    private string Text(List<Row> rows)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.AppendLine(line.ToString(CultureInfo.InvariantCulture));

        var sources = new Dictionary<string, int>(StringComparer.Ordinal);
        string Where(FunctionCode code)
        {
            if (!sources.TryGetValue(code.Source.Name, out int source))
            {
                sources[code.Source.Name] = source = sources.Count + 1;
            }

            var at = code.Source.GetPosition(code.SrcStart);
            return string.Create(CultureInfo.InvariantCulture, $"S{source}:{at.Line}:{at.Column}");
        }

        string Function(Row row) => string.Create(CultureInfo.InvariantCulture, $"E{row.Engine.Number} {Report.Name(row.Code)} {Where(row.Code)}");

        long script = rows.Sum(r => r.Script), builtins = rows.Sum(r => r.Time.Builtin), host = rows.Sum(r => r.Time.Host);
        Line($"Script profile, {_clock.Elapsed.TotalSeconds:N1} s after the first script was seen running.");
        Line($"Time with a script running: {Seconds(script + host):N2} s = {Seconds(script):N2} s in script and the engine ({Seconds(builtins):N2} s of it in built-ins) + {Seconds(host):N2} s in host (DOM and web API) calls.");
        Line($"Garbage collection pauses during it: {Seconds(_collector):N2} s. Parsing and compiling done outside a running script are not in these figures.");
        Line($"Ex = engine (each has its own thread or frame), Sn = script (listed at the end), then line:column.");

        Line($"");
        Line($"== Engines ==");
        foreach (Engine engine in _engines.Where(e => e.Time > 0).OrderByDescending(e => e.Time))
        {
            Line($"E{engine.Number}: {Seconds(engine.Time):N2} s; threads: {string.Join(", ", engine.Threads)}");
            foreach (var group in engine.Functions.GroupBy(p => p.Key.Source.Name).Select(g => (g.Key, Time: g.Sum(p => p.Value.Self), g.First().Key)).OrderByDescending(g => g.Time).Take(8))
            {
                string at = Where(group.Item3);
                Line($"    {Seconds(group.Time),7:N2} s  {at[..at.IndexOf(':', StringComparison.Ordinal)]}");
            }
        }

        List<Row> byScript = [.. rows.OrderByDescending(r => r.Script)];
        Line($"");
        Line($"== Compiled but NOT optimized by .NET ==");
        bool any = false;
        foreach (Row row in byScript)
        {
            if (row.Code.Compiled is { } compiled && _jit.Tier(compiled) == JitListener.MinOptimized)
            {
                any = true;
                Line($"{Function(row)}: {Seconds(row.Script):N3} s in script");
                foreach (string size in Report.Sizes(compiled, _jit))
                {
                    Line($"    {size}");
                }
            }
        }

        if (!any)
        {
            Line($"none");
        }

        Line($"");
        Line($"== Functions by time in script and built-ins (host calls left out) ==");
        Line($"   # script s built-in s   host s  total s      calls  how it ran          function");
        for (int i = 0; i < Math.Min(40, byScript.Count); i++)
        {
            Row r = byScript[i];
            Line($"{i + 1,4} {Seconds(r.Script),8:N3} {Seconds(r.Time.Builtin),10:N3} {Seconds(r.Time.Host),8:N3} {Seconds(r.Time.Total),8:N3} {r.Calls,10:N0}  {How(r),-18}  {Function(r)}");
        }

        Line($"{Report.Legend}");

        Line($"");
        Line($"== Host (DOM and web API) functions by time, with the script functions that call them ==");
        var members = new Dictionary<string, List<(Row Row, long Time, long Calls)>>(StringComparer.Ordinal);
        foreach (Row row in rows)
        {
            foreach (string member in row.HostCalls.Keys.Union(row.Time.Members?.Keys ?? Enumerable.Empty<string>()))
            {
                if (!members.TryGetValue(member, out var list))
                {
                    members[member] = list = [];
                }

                list.Add((row, row.Time.Members?.GetValueOrDefault(member) ?? 0, row.HostCalls.GetValueOrDefault(member)));
            }
        }

        foreach ((string member, var callers) in members.OrderByDescending(m => m.Value.Sum(c => c.Time)).Take(25))
        {
            Line($"{Seconds(callers.Sum(c => c.Time)),8:N3} s {callers.Sum(c => c.Calls),9:N0} calls  {member}");
            foreach (var (row, time, calls) in callers.OrderByDescending(c => c.Time).ThenByDescending(c => c.Calls).Take(4))
            {
                Line($"             {Seconds(time),7:N3} s {calls,9:N0}  from {Function(row)}");
            }
        }

        Line($"");
        Line($"== Script functions by time in host calls ==");
        foreach (Row r in rows.Where(r => r.Time.Host > 0).OrderByDescending(r => r.Time.Host).Take(25))
        {
            Line($"{Seconds(r.Time.Host),8:N3} s {r.HostCalls.Values.Sum(),9:N0} calls  {Function(r)}  (its own script {Seconds(r.Script):N3} s)");
            foreach ((string member, long time) in (r.Time.Members ?? []).OrderByDescending(m => m.Value).Take(3))
            {
                Line($"             {Seconds(time),7:N3} s {r.HostCalls.GetValueOrDefault(member),9:N0}  {member}");
            }
        }

        Line($"");
        Line($"== The top 12 by script time in detail ==");
        foreach (Row r in byScript.Take(12))
        {
            Line($"");
            Line($"{Function(r)}: {Seconds(r.Script):N3} s, {r.Calls:N0} calls, {How(r)}");
            if (r.Code.Compiled is null)
            {
                Line($"   interpreted because {Report.Interpreted(r.Code)}");
            }

            foreach ((string title, Dictionary<string, long> map) in new[] { ("left compiled code", r.Exits), ("property cache misses", r.Misses), ("built-ins and host functions called", r.Builtins) })
            {
                if (map.Count > 0)
                {
                    Line($"   {title}: {map.Values.Sum():N0}; most: {string.Join("; ", map.OrderByDescending(p => p.Value).Take(4).Select(p => p.Value.ToString("N0", CultureInfo.InvariantCulture) + " " + p.Key))}");
                }
            }
        }

        Line($"");
        Line($"== Scripts ==");
        foreach ((string name, int number) in sources.OrderBy(s => s.Value))
        {
            Line($"S{number} = {(name.Length > 200 ? name[..200] + "..." : name)}");
        }

        return text.ToString();
    }
}
