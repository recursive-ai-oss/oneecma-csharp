using System.Globalization;
using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>Puts counts, samples and the JIT's tiers together, one row per script function, and writes them as text.</summary>
internal sealed class Report(Sampler sampler, JitListener jit, int top, TextWriter output)
{
    private sealed class Row
    {
        internal readonly List<FunctionCode> Codes = [];
        internal readonly Cell Samples = new();
        internal long Calls;
        internal long FreeCalls;
        internal long NewFrames;
        internal readonly Dictionary<string, long> Exits = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> Misses = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> Builtins = new(StringComparer.Ordinal);

        internal FunctionCode Code => Codes[0];
    }

    /// <summary>The file name of the profiler's own few lines of script, which are left out of the tables.</summary>
    internal const string Own = "<profiler>";

    private bool _instructions;

    internal void Write(string program, PhaseResult first, PhaseResult warm, int warmup, bool instructions)
    {
        _instructions = instructions;
        Line($"Profile of {program}");
        Line($"first run: {first.Milliseconds:N1} ms{Executed(first.Instructions)} (loading the script included)");
        Line($"warm runs: {warm.Milliseconds / warm.Runs:N2} ms{Executed(warm.Instructions / warm.Runs)} each, {warm.Runs} measured after {warmup} unmeasured");
        Line(instructions
            ? "Ranked by instructions the script's thread executed."
            : "Ranked by time. (No instruction counts: they need Linux and kernel.perf_event_paranoid of 2 or less.)");
        Line("self = in the function itself, built-ins it calls included; total = with the functions it calls.");

        List<Row> rows = Rows(warm, Phase.Warm);
        Findings(rows, Phase.Warm);
        Line();
        Line("== Warm runs ==");
        Table(rows, warm, Phase.Warm, Math.Max(top * 2, 20));
        Line(Legend);
        Line();
        Line($"== The top {Math.Min(top, rows.Count)} of the warm runs in detail (counts are per run) ==");
        for (int i = 0; i < Math.Min(top, rows.Count); i++)
        {
            Detail(i + 1, rows[i], warm.Runs, Phase.Warm);
        }

        List<Row> cold = Rows(first, Phase.First);
        Line();
        Line("== First run ==");
        Line("Time here includes .NET compiling the engine's own methods as they are first used.");
        Table(cold, first, Phase.First, top * 2);
        Line();
        Line($"== The top {Math.Min(top / 2, cold.Count)} of the first run in detail ==");
        for (int i = 0; i < Math.Min(top / 2, cold.Count); i++)
        {
            Detail(i + 1, cold[i], 1, Phase.First);
        }
    }

    private void Line(FormattableString text) => output.WriteLine(text.ToString(CultureInfo.InvariantCulture));

    private void Line(string text = "") => output.WriteLine(text);

    private string Executed(long instructions) => _instructions ? string.Create(CultureInfo.InvariantCulture, $", {instructions / 1e6:N1} M instructions") : "";

    private List<Row> Rows(PhaseResult result, Phase phase)
    {
        PhaseSamples samples = sampler[phase];
        var rows = new Dictionary<(string, int, FunctionKind), Row>();
        foreach (FunctionCode code in result.Counts.Keys.Union<FunctionCode>(samples.Functions.Keys, ReferenceEqualityComparer.Instance))
        {
            if (code.Source.Name == Own)
            {
                continue;
            }

            var key = (code.Source.Name, code.SrcStart, code.Kind);
            if (!rows.TryGetValue(key, out Row? row))
            {
                rows[key] = row = new Row();
            }

            row.Codes.Add(code);
            if (samples.Functions.TryGetValue(code, out Cell? cell))
            {
                row.Samples.Time += cell.Time;
                row.Samples.Instructions += cell.Instructions;
                row.Samples.CompiledTime += cell.CompiledTime;
                row.Samples.BuiltinTime += cell.BuiltinTime;
                row.Samples.TotalTime += cell.TotalTime;
                row.Samples.TotalInstructions += cell.TotalInstructions;
                row.Samples.Allocated += cell.Allocated;
            }

            if (result.Counts.TryGetValue(code, out Profiling.Counts? counts))
            {
                row.Calls += counts.Calls;
                row.FreeCalls += counts.FreeCalls;
                row.NewFrames += counts.NewFrames;
                foreach (((ProfileExit why, object? other), long n) in counts.Exits)
                {
                    Add(row.Exits, Reason(why, other), n);
                }

                foreach (((string name, bool write), long n) in counts.Misses)
                {
                    Add(row.Misses, (write ? "write ." : "read .") + name, n);
                }

                foreach ((NativeFunction function, long n) in counts.Builtins)
                {
                    Add(row.Builtins, function.InitialName.Length > 0 ? function.InitialName : function.Fn.Method.Name, n);
                }
            }
        }

        return [.. rows.Values.OrderByDescending(r => _instructions ? r.Samples.Instructions : r.Samples.Time).ThenByDescending(r => r.Calls)];
    }

    private static void Add(Dictionary<string, long> map, string key, long n) => map[key] = map.GetValueOrDefault(key) + n;

    internal static string Reason(ProfileExit why, object? other)
    {
        string callee = other is FunctionCode code ? Name(code) + " (" + Where(code) + ")" : "";
        return why switch
        {
            ProfileExit.CalleeNotCompiled => "called " + callee + ", which is not compiled",
            ProfileExit.CalleeLeft => "its callee " + callee + " left compiled code, so it had to as well",
            ProfileExit.NoHostStack => "too little host stack left to stay compiled",
            ProfileExit.Caught => "an exception was caught here; the handler runs in the interpreter",
            ProfileExit.PartNotCompiled => "reached a part of it that was not compiled yet (it is compiled as several methods)",
            _ => "reached " + other + ", an instruction only the interpreter runs",
        };
    }

    internal static string Name(FunctionCode code) =>
        code.Kind == FunctionKind.Script ? "(top level)" : code.Name.Length > 0 ? code.Name : code.InferredName is { Length: > 0 } inferred ? inferred : "(anonymous)";

    private static string Where(FunctionCode code)
    {
        var at = code.Source.GetPosition(code.SrcStart);
        return string.Create(CultureInfo.InvariantCulture, $"{code.Source.Name}:{at.Line}:{at.Column}");
    }

    // Every code of a row is the same source; any that was compiled speaks for it.
    private static CompiledCode? Compiled(Row row) => row.Codes.Select(c => c.Compiled).FirstOrDefault(c => c is not null);

    private bool Unoptimized(Row row) => Compiled(row) is { } compiled && jit.Tier(compiled) == JitListener.MinOptimized;

    private string How(Row row)
    {
        double share = row.Samples.Time == 0 ? -1 : 100.0 * row.Samples.CompiledTime / row.Samples.Time;
        if (Compiled(row) is null)
        {
            return "interpreted";
        }

        string form = Form(jit.Tier(Compiled(row)!));
        return share < 0 ? form
            : share >= 90 ? form
            : share <= 10 ? "interpreted*"
            : string.Create(CultureInfo.InvariantCulture, $"{form} {share:N0}%");
    }

    /// <summary>What a compiled method is called, by the tier the JIT gave it; the event that tells it can be lost.</summary>
    internal static string Form(int? tier) => tier switch
    {
        null => "compiled (?)",
        JitListener.MinOptimized => "NOT OPTIMIZED",
        _ => "compiled",
    };

    /// <summary>The marks the how-it-ran column uses.</summary>
    internal const string Legend = "interpreted* = has a compiled form, but spent 10% of its time in it or less. (?) = the runtime did not say whether it optimized it.";

    private (double Self, double Total) Share(Row row, Phase phase)
    {
        PhaseSamples samples = sampler[phase];
        long all = samples.Outside.Cost(_instructions) + samples.Collector.Cost(_instructions) + samples.Functions.Values.Sum(c => c.Cost(_instructions));
        all = Math.Max(all, 1);
        return (100.0 * row.Samples.Cost(_instructions) / all, 100.0 * (_instructions ? row.Samples.TotalInstructions : row.Samples.TotalTime) / all);
    }

    private void Findings(List<Row> rows, Phase phase)
    {
        List<Row> big = [.. rows.Where(Unoptimized)];
        Line();
        Line("== Compiled but NOT optimized by .NET ==");
        if (big.Count == 0)
        {
            Line("none");
        }

        foreach (Row row in big)
        {
            (double self, _) = Share(row, phase);
            Line($"{Name(row.Code)}  {Where(row.Code)}  {self:N1}% of a warm run, rank {rows.IndexOf(row) + 1} of {rows.Count}");
            foreach (string line in Sizes(Compiled(row)!, jit))
            {
                Line("  " + line);
            }
        }
    }

    internal static string Optimized(int? tier) => tier switch
    {
        null => "not known whether .NET optimized it",
        JitListener.MinOptimized => ".NET did NOT optimize it",
        _ => ".NET optimized it",
    };

    /// <summary>Whether .NET optimized a compiled function: its one method, or each of the methods a large function is made of.</summary>
    internal static string Optimized(CompiledCode compiled, JitListener jit)
    {
        if (compiled.Target is not SplitCode split)
        {
            return Optimized(jit.Tier(compiled.Method.Name));
        }

        int all = 0, waiting = 0, unoptimized = 0, unknown = 0;
        foreach ((_, _, CompiledCode? method) in split.Ranges())
        {
            all++;
            int? tier = method is null ? null : jit.Tier(method.Method.Name);
            waiting += method is null ? 1 : 0;
            unoptimized += tier == JitListener.MinOptimized ? 1 : 0;
            unknown += method is not null && tier is null ? 1 : 0;
        }

        string text = unoptimized > 0 ? $".NET did NOT optimize {unoptimized} of its {all} methods"
            : unknown > 0 ? $"not known whether .NET optimized {unknown} of its {all} methods"
            : $".NET optimized each of its {all - waiting} methods";
        return string.Create(CultureInfo.InvariantCulture, $"{text}{(waiting > 0 ? $"; {waiting} of {all} not compiled yet" : "")}");
    }

    /// <summary>
    /// The size of a compiled function against the JIT's limits. A function too large for one method the JIT optimizes is compiled
    /// as several, one for each part of its bytecode: then a line for each, with its tier, after a line that says so.
    /// </summary>
    internal static List<string> Sizes(CompiledCode compiled, JitListener jit)
    {
        if (compiled.Target is not SplitCode split)
        {
            return [Why(compiled)];
        }

        List<(int From, int To, CompiledCode? Method)> ranges = [.. split.Ranges()];
        var lines = new List<string> { string.Create(CultureInfo.InvariantCulture, $"compiled as {ranges.Count} methods, each for a part of its bytecode, because one method would be past the JIT's limits:") };
        foreach ((int from, int to, CompiledCode? method) in ranges)
        {
            string part = string.Create(CultureInfo.InvariantCulture, $"  instructions {from:N0} to {to - 1:N0}: ");
            lines.Add(part + (method is null ? "not compiled yet; the interpreter runs them" : Optimized(jit.Tier(method.Method.Name)) + "; " + Why(method)));
        }

        return lines;
    }

    internal static string Why(CompiledCode compiled)
    {
        if (IlSize.Of(compiled) is not { } size)
        {
            return "its size could not be read";
        }

        var passed = new List<string>();
        var near = new List<string>();
        for (int i = 0; i < IlSize.Limits.Length; i++)
        {
            (string name, int limit) = IlSize.Limits[i];
            (size[i] > limit ? passed : near).Add(string.Create(CultureInfo.InvariantCulture, $"{name} {size[i]:N0} of {limit:N0} ({100.0 * size[i] / limit:N0}%)"));
        }

        return (passed.Count > 0 ? "past the JIT's limit: " + string.Join(", ", passed) : "under every size limit known here")
            + (near.Count > 0 ? "; under it: " + string.Join(", ", near) : "");
    }

    private void Table(List<Row> rows, PhaseResult result, Phase phase, int count)
    {
        PhaseSamples samples = sampler[phase];
        long ticks = Math.Max(1, samples.Outside.Time + samples.Collector.Time + samples.Functions.Values.Sum(c => c.Time));
        double Milliseconds(long t) => result.Milliseconds * t / ticks / result.Runs;
        string unit = _instructions ? "self M instr" : "";
        Line($"{"#",3} {"self%",6} {"total%",6} {"self ms",9} {unit,12} {"calls",10}  {"how it ran",-18} function");
        for (int i = 0; i < Math.Min(count, rows.Count); i++)
        {
            Row row = rows[i];
            (double self, double total) = Share(row, phase);
            string executed = _instructions ? string.Create(CultureInfo.InvariantCulture, $"{self / 100 * result.Instructions / result.Runs / 1e6:N2}") : "";
            Line($"{i + 1,3} {self,6:N1} {total,6:N1} {Milliseconds(row.Samples.Time),9:N3} {executed,12} {(double)row.Calls / result.Runs,10:N0}  {How(row),-18} {Name(row.Code)}  {Where(row.Code)}");
        }

        long all = samples.Outside.Cost(_instructions) + samples.Collector.Cost(_instructions) + samples.Functions.Values.Sum(c => c.Cost(_instructions));
        Line($"    not in any function (parsing, compiling bytecode, jobs): {100.0 * samples.Outside.Cost(_instructions) / Math.Max(1, all):N1}%, {Milliseconds(samples.Outside.Time):N3} ms");
        Line($"    garbage collection pauses: {Milliseconds(samples.Collector.Time):N3} ms; {samples.Count:N0} samples");
    }

    private void Detail(int rank, Row row, int runs, Phase phase)
    {
        FunctionCode code = row.Code;
        Line();
        Line($"{rank}. {Name(code)}  {Where(code)}");
        CompiledCode? compiled = Compiled(row);
        double share = row.Samples.Time == 0 ? 0 : 100.0 * row.Samples.CompiledTime / row.Samples.Time;
        Line(compiled is null
            ? "   ran: interpreted, because " + Interpreted(code)
            : string.Create(CultureInfo.InvariantCulture, $"   ran: {share:N0}% of its time in compiled code, {100 - share:N0}% in the interpreter\n   compiled method: {Optimized(compiled, jit)}"));
        if (compiled is not null)
        {
            List<string> sizes = Sizes(compiled, jit);
            Line("   size: " + sizes[0]);
            foreach (string line in sizes.Skip(1))
            {
                Line("   " + line);
            }
        }

        Line($"   calls {(double)row.Calls / runs:N1}, {(double)row.FreeCalls / runs:N1} of them without a frame; frames newly allocated, not reused: {(double)row.NewFrames / runs:N1}");
        Line($"   in built-ins {(row.Samples.Time == 0 ? 0 : 100.0 * row.Samples.BuiltinTime / row.Samples.Time):N0}% of its time; .NET memory allocated while in it: {row.Samples.Allocated / 1024.0 / runs:N0} KB");
        List("left compiled code", row.Exits, runs);
        List("property accesses that missed the cache", row.Misses, runs);
        List("built-ins called", row.Builtins, runs);
    }

    private void List(string title, Dictionary<string, long> counts, int runs)
    {
        if (counts.Count == 0)
        {
            return;
        }

        Line($"   {title}: {(double)counts.Values.Sum() / runs:N1}");
        foreach ((string what, long n) in counts.OrderByDescending(p => p.Value).Take(5))
        {
            Line($"     {(double)n / runs,10:N1}  {what}");
        }
    }

    internal static string Interpreted(FunctionCode code)
    {
        if (code.IsAsync || code.IsGenerator)
        {
            return "the compiler does not take async functions or generators";
        }

        if (code.Kind is FunctionKind.Module or FunctionKind.Eval)
        {
            return "the compiler does not take module or eval code";
        }

        if (Analysis.Of(code) is null)
        {
            return string.Create(CultureInfo.InvariantCulture, $"the compiler does not take it: {code.Ops.Length:N0} instructions, {code.NumLocals + code.StackSize} slots (limits 12,000 and 400), or a construct it lacks");
        }

        return code.Heat == int.MaxValue
            ? "its compiled form was asked for and had not arrived"
            : string.Create(CultureInfo.InvariantCulture, $"it is not hot yet: {code.Heat:N0} calls and loop turns of the {ScriptEngine.DefaultCompileThreshold:N0} that start compiling");
    }
}

internal static class Cells
{
    internal static long Cost(this Cell cell, bool instructions) => instructions ? cell.Instructions : cell.Time;
}
