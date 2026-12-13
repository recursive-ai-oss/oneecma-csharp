using System.Collections.Concurrent;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>
/// The <c>--via-factory</c> route: parse a script or module, rebuild the tree through the public <see cref="SyntaxFactory"/> only, and hand the
/// built tree to the engine instead of the text. Source with a syntax error takes the built route only when its tree still carries the error
/// (an early error): the recovering parser's tree for a grammar error can be a valid program (a dropped trailing comma, a skipped token), and
/// such a tree cannot say what was wrong, so that test takes the text route and is counted in <see cref="Lossy"/>.
/// </summary>
internal static class FactoryRoute
{
    /// <summary>Codes of the first parse error of tests whose recovered tree is a valid program, with how many tests had each.</summary>
    internal static ConcurrentDictionary<string, int> Lossy { get; } = new();

    internal static ConcurrentDictionary<string, List<string>> Samples { get; } = new();

    /// <summary>The number of programs, scripts and modules, that ran as built trees.</summary>
    internal static int Built;

    /// <summary>With <c>--oracle</c>, every rebuilt tree is also checked by the reference route (write as text, parse) and the two answers are compared.</summary>
    internal static bool Oracle;

    internal static int OracleAgreed;
    internal static int OracleSpanDiffs;
    internal static ConcurrentQueue<string> OracleDisagreements { get; } = new();

    /// <summary>The program to run as a tree, or null when the text route must be used (no buildable tree, or a recovered tree that lost its error).</summary>
    internal static Syntax.Program? Rebuild(string text, string name, ParseGoal goal, CancellationToken ct)
    {
        ParseResult parsed = JsParser.Parse(text, new ParseOptions { Goal = goal, FileName = name }, ct);
        Syntax.Program built;
        try
        {
            built = (Syntax.Program)TreeCopier.Copy(parsed.Program);
        }
        catch (NotSupportedException)
        {
            return null;
        }

        if (Oracle && !parsed.HasErrors)
        {
            OracleOutcome o = TreeOracleCheck.Compare(built, new SourceText(text, name), goal, ct);
            if (o.Agree && o.Errors == 0)
            {
                Interlocked.Increment(ref OracleAgreed);
                if (o.SpansDiffer)
                {
                    Interlocked.Increment(ref OracleSpanDiffs);
                }
            }
            else if (OracleDisagreements.Count < 200)
            {
                OracleDisagreements.Enqueue(name + ": " + (o.Difference ?? "the direct analysis refused a program that parses"));
            }
        }

        if (parsed.HasErrors && ScriptEngine.Check(built, new SourceText(text, name), goal, ct).Count == 0)
        {
            Lossy.AddOrUpdate(parsed.Diagnostics[0].Code, 1, static (_, n) => n + 1);
            Samples.AddOrUpdate(parsed.Diagnostics[0].Code, _ => [name], (_, l) => l.Count < 4 ? [.. l, name] : l);
            return null;
        }

        Interlocked.Increment(ref Built);
        return built;
    }

    internal static JsValue Evaluate(ScriptEngine engine, string text, string name, bool viaFactory, CancellationToken ct)
    {
        if (viaFactory && Rebuild(text, name, ParseGoal.Script, ct) is { } program)
        {
            return engine.Evaluate(program, new SourceText(text, name), ct);
        }

        return engine.Evaluate(text, name, ct);
    }

    internal static IReadOnlyList<Diagnostic>? Check(string text, string name, ParseGoal goal, CancellationToken ct)
    {
        return Rebuild(text, name, goal, ct) is { } program ? ScriptEngine.Check(program, new SourceText(text, name), goal, ct) : null;
    }

    internal static HostModule Module(string id, string text, bool viaFactory)
    {
        if (viaFactory && Rebuild(text, id, ParseGoal.Module, default) is { } program)
        {
            return new HostModule(id, program, new SourceText(text, id));
        }

        return new HostModule(id, text);
    }
}
