using System.Security.Cryptography;
using System.Text;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>
/// One way of executing script: interpreted, compiled at given thresholds, or optimized on top of that. Everything a run can
/// show must be the same in every tier, so tests compare each with the interpreter.
/// </summary>
/// <param name="Name">What the command line calls it.</param>
/// <param name="CompileAfter">Calls and loop turns before a function is compiled; 0 never compiles; -1 leaves the engine's own settings.</param>
/// <param name="HotAfter">Further calls of compiled code before it gets its further forms.</param>
/// <param name="GuessWrong">Compiled code finds every guess it makes to be wrong, so it takes the way out each time.</param>
/// <param name="OptimizeAfter">Calls of compiled code before a function is optimized; 0 never optimizes.</param>
/// <param name="FailEvery">Optimized code checks a failing guard before each observable operation and leaves every this many times; 0 never.</param>
/// <param name="Shipped">The tier's own settings, but for the threshold; otherwise every function is optimized, with calls built into their callers.</param>
public sealed record Tier(string Name, int CompileAfter, int HotAfter = 0, bool GuessWrong = false, int OptimizeAfter = 0, int FailEvery = 0, bool Shipped = false)
{
    private const string PlainSuffix = "-plain";

    private static long s_optimized;

    /// <summary>The compiler writes no forms (fused or operand-addressed instructions): only plain instructions run.</summary>
    public bool Plain { get; init; }

    /// <summary>The reference every other tier is compared with.</summary>
    public static Tier Interpreter { get; } = new("interp", 0);

    /// <summary>
    /// The tiers there are. At threshold 1 everything is compiled but nothing has been seen, so no guess is made; a threshold of 3
    /// lets code record what it meets before it is compiled.
    /// </summary>
    public static IReadOnlyList<Tier> All { get; } =
    [
        Interpreter,
        new("jit1", 1, 1),
        new("jit", 3, 4),
        new("jit-wrong", 3, 4, GuessWrong: true),
        // As early as can be, so nearly nothing has been seen; then with something to go on; then leaving all the time.
        new("opt", 1, 1, OptimizeAfter: 2),
        new("opt-warm", 3, 4, OptimizeAfter: 8),
        new("opt-leave", 3, 4, OptimizeAfter: 8, FailEvery: 1),
        new("opt-leave-some", 3, 4, OptimizeAfter: 8, FailEvery: 13),
        // Everything optimized at once, and leaving at every guard or every seventh.
        new("opt-stress", 1, 1, OptimizeAfter: 2, FailEvery: 1),
        new("opt-stress-some", 1, 1, OptimizeAfter: 2, FailEvery: 7),
        // As a host that turns the tier on gets it, only sooner.
        new("opt-shipped", 1, 1, OptimizeAfter: 2, Shipped: true),
    ];

    /// <summary>What an application that sets nothing gets. Not in <see cref="All"/>: short scripts hardly reach its threshold.</summary>
    public static Tier Default { get; } = new("default", -1);

    /// <summary>How many methods the optimizing tier has made.</summary>
    public static long Optimized => Interlocked.Read(ref s_optimized);

    public static Tier Named(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        bool plain = name.EndsWith(PlainSuffix, StringComparison.Ordinal);
        string tiered = plain ? name[..^PlainSuffix.Length] : name;
        Tier tier = All.Append(Default).FirstOrDefault(t => t.Name == tiered)
            ?? throw new ArgumentException("unknown tier " + name + " (there are: " + string.Join(", ", All.Append(Default).Select(t => t.Name)) + ", each also with " + PlainSuffix + ")");
        return plain ? tier with { Name = name, Plain = true } : tier;
    }

    /// <summary>Sets up one engine for this tier.</summary>
    public void Apply(ScriptEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.CompileHotCode = CompileAfter != 0;
        options.CompileThreshold = Math.Max(0, CompileAfter);
        options.HotThreshold = HotAfter;

        // The engine reads this from the thread that creates it.
        OptSettings.ForThisThread = OptimizeAfter == 0 ? null
            : Shipped ? new OptSettings { Threshold = OptimizeAfter, Backend = new Counting(new Backend { Background = false }) }
            : new OptSettings
            {
                Threshold = OptimizeAfter, RecordAfter = 0, LoopsOnly = false, MaxInlineDepth = 3, InlineLeaves = true, StressEvery = FailEvery,
                Backend = new Counting(new Backend { Background = false }),
            };
    }

    /// <summary>
    /// Sets the switches that hold for the whole process, so runs of different tiers must not overlap. Every compiled method is
    /// also checked for what it carries in and out.
    /// </summary>
    public void Select()
    {
        Jit.GuessPlan.GuessWrong = GuessWrong;
        Compiler.Forms = !Plain;
        Jit.CutCheck.Enabled = true;
    }

    private sealed class Counting(IBackend backend) : IBackend
    {
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Emits IL.")]
        public Delegate? Compile(Graph graph, OptData data)
        {
            Delegate? method = backend.Compile(graph, data);
            if (method is not null)
            {
                Interlocked.Increment(ref s_optimized);
            }

            return method;
        }
    }
}

/// <summary>A host that answers the same in every run: its clock and its randomness do not depend on the machine.</summary>
public class SteadyHost : DefaultHost
{
    private double _now = 1_700_000_000_000;
    private double _monotonic;

    public SteadyHost()
        : base(5)
    {
    }

    /// <summary>What script printed.</summary>
    public StringBuilder Printed { get; } = new();

    public override double CurrentTimeMs() => _now += 13;

    public override double MonotonicMs() => _monotonic += 0.5;

    // Collecting for weak references follows the process's memory, which differs from run to run.
    public override bool WantsWeakCollection() => false;

    public override void Print(string text) => Printed.Append(text).Append('\n');
}

/// <summary>Runs a script in a tier and writes down everything it shows.</summary>
public static class TierRun
{
    /// <summary>What a run cost and recorded: fuel left, bytes billed and the record log, which tiers must agree on exactly.</summary>
    public static string Bill(ScriptEngine? engine, RecordLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        byte[] bytes = log.ToArray();
        return "fuel left " + engine?.AgentInternal.FuelRemaining + ", billed " + engine?.AgentInternal.Allocated
            + ", log " + bytes.Length + ":" + Convert.ToHexString(SHA256.HashData(bytes))[..16] + (log.IsReplayable ? "" : " (" + log.NotReplayableReason + ")");
    }

    /// <summary>
    /// Evaluates <paramref name="source"/> and then, <paramref name="iterations"/> times, its <c>__run()</c> (which returns a
    /// string, or <c>"async"</c> and leaves the string in <c>__out</c>). The result is the whole observation.
    /// </summary>
    public static string Script(string source, Tier tier, EngineLimits? limits = null, int iterations = 0, Action<ScriptEngineOptions>? setUp = null, Action<ScriptEngine>? started = null)
    {
        ArgumentNullException.ThrowIfNull(tier);
        var host = new SteadyHost();
        var log = new RecordLog();
        var options = new ScriptEngineOptions { Host = host, Limits = limits ?? new EngineLimits(), Log = log, ThrowOnUnhandledRejection = false };
        tier.Apply(options);
        setUp?.Invoke(options);
        ScriptEngine? engine = null;
        var seen = new StringBuilder();
        try
        {
            engine = new ScriptEngine(options);
            ScriptEngine e1 = engine;
            started?.Invoke(e1);
            engine.DefineGlobalFunction("print", 1, (_, a) =>
            {
                host.Print(a.Length > 0 ? e1.ToDisplayString(a[0]) : "");
                return JsValue.Undefined;
            });
            Show(engine, engine.Evaluate(source, "main.js"), seen);
            for (int i = 0; i < iterations; i++)
            {
                JsValue value = engine.Evaluate("__run()", "run.js");
                if (value.IsString && value.AsString == "async")
                {
                    value = engine.Evaluate("__out", "run.js");
                }

                Show(engine, value, seen);
            }
        }
        catch (JsException e)
        {
            seen.Append("error ").Append(e.Report?.ToString() ?? e.Message).Append('\n');
            if (e.Report is { } report)
            {
                // Every span, frame and position, also those the text form leaves out.
                seen.Append(DiagnosticJson.Render([report])).Append('\n');
            }
        }
        catch (JsLimitException e)
        {
            seen.Append("limit ").Append(e.Kind).Append(' ').Append(e.Report).Append('\n');
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // An engine fault is never the right answer, even if both tiers give it.
            seen.Append("INTERNAL ").Append(e.GetType().Name).Append(": ").Append(e.Message).Append('\n').Append(e.StackTrace).Append('\n');
        }

        return seen.Append(host.Printed).Append(Bill(engine, log)).ToString();
    }

    /// <summary>
    /// A smaller script that <paramref name="differs"/> still holds of: whole runs of lines are left out, then ever shorter runs of
    /// characters, until nothing more can go, <paramref name="attempts"/> are used up or a minute or so has passed.
    /// </summary>
    public static string Minimize(string source, Func<string, bool> differs, int attempts = 600)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(differs);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (bool lines in (ReadOnlySpan<bool>)[true, false])
        {
            List<string> parts = lines ? [.. source.Split('\n').Select(l => l + "\n")] : [.. source.Select(c => c.ToString())];
            for (int size = Math.Max(1, parts.Count / 2); size > 0; size /= 2)
            {
                for (int at = 0; at < parts.Count && attempts > 0 && clock.Elapsed.TotalSeconds < 60;)
                {
                    var rest = new List<string>(parts);
                    rest.RemoveRange(at, Math.Min(size, rest.Count - at));
                    attempts--;
                    string candidate = string.Concat(rest);
                    if (differs(candidate))
                    {
                        parts = rest;
                        source = candidate;
                    }
                    else
                    {
                        at += size;
                    }
                }
            }
        }

        return source;
    }

    /// <summary>The first line on which two observations differ, for a report.</summary>
    public static string FirstDifference(string expected, string actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        string[] a = expected.Split('\n'), b = actual.Split('\n');
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        static string Line(string[] lines, int i) => i >= lines.Length ? "(nothing)" : lines[i].Length > 300 ? lines[i][..300] + "..." : lines[i];
        return "line " + (i + 1) + ": expected " + Line(a, i) + " | got " + Line(b, i);
    }

    private static void Show(ScriptEngine engine, JsValue value, StringBuilder seen)
    {
        try
        {
            seen.Append("value ").Append(engine.ToDisplayString(value)).Append('\n');
        }
        catch (JsLimitException e)
        {
            seen.Append("value, display hit ").Append(e.Kind).Append('\n');
        }
    }
}
