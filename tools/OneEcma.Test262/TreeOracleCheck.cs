using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;
using SyntaxScope = RecursiveAI.OneEcma.Syntax.Scope;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>What the two ways of checking a built tree said about it.</summary>
/// <param name="Agree">True when both found the same errors, or both accepted the tree and worked out the same scopes and flags.</param>
/// <param name="Difference">What differs, or null.</param>
/// <param name="SpansDiffer">True when the errors agree but one of them is reported at a span the other does not contain.</param>
/// <param name="Errors">The number of errors the direct analysis reported.</param>
public sealed record OracleOutcome(bool Agree, string? Difference, bool SpansDiffer, int Errors);

/// <summary>
/// Checks the tree analyzer against the reference route (writing the tree as text and parsing it): both must find the same errors, or accept the tree
/// and give the same scopes, bindings and flags. Only the test tooling holds the reference route; the engine analyzes the tree directly.
/// </summary>
public static class TreeOracleCheck
{
    /// <summary>Runs both routes over a built tree and compares them.</summary>
    public static OracleOutcome Compare(Syntax.Program tree, SourceText source, ParseGoal goal, CancellationToken ct)
    {
        ParseResult direct = TreeBinder.Bind(tree, source, goal, ct);
        ParseResult reference = PrintReparse.Bind(tree, source, goal, ct);
        if (direct.HasErrors || reference.HasErrors)
        {
            return CompareErrors(direct, reference);
        }

        string? diff = CompareTrees(direct.Program, reference.Program);
        if (diff is null && direct.AsyncBody is { } fa && reference.AsyncBody is { } fb && FlagText(fa) != FlagText(fb))
        {
            diff = "async body flags differ: " + FlagText(fa) + " / " + FlagText(fb);
        }

        return new OracleOutcome(diff is null, diff, false, 0);
    }

    /// <summary>Median milliseconds to check a tree by the direct analysis and by the reference route over <paramref name="rounds"/> runs (one warm-up run each), for the bind-time measurement.</summary>
    public static (double Direct, double Reference) TimeBind(Syntax.Program tree, SourceText source, ParseGoal goal, int rounds, CancellationToken ct)
    {
        static double Median(Func<ParseResult> run, int n)
        {
            _ = run();
            var times = new List<double>();
            for (int i = 0; i < n; i++)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                ParseResult r = run();
                times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                if (r.HasErrors)
                {
                    throw new InvalidOperationException("the tree was refused: " + r.Diagnostics[0].Headline);
                }
            }

            times.Sort();
            return times[times.Count / 2];
        }

        return (Median(() => TreeBinder.Bind(tree, source, goal, ct), rounds), Median(() => PrintReparse.Bind(tree, source, goal, ct), rounds));
    }

    private static OracleOutcome CompareErrors(ParseResult direct, ParseResult reference)
    {
        var a = direct.Diagnostics.Where(d => d.Severity == Severity.Error).OrderBy(d => d.Code, StringComparer.Ordinal).ThenBy(d => d.Headline, StringComparer.Ordinal).ThenBy(d => d.PrimarySpan.Start).ToList();
        var b = reference.Diagnostics.Where(d => d.Severity == Severity.Error).OrderBy(d => d.Code, StringComparer.Ordinal).ThenBy(d => d.Headline, StringComparer.Ordinal).ThenBy(d => d.PrimarySpan.Start).ToList();
        bool same = a.Count == b.Count;
        for (int i = 0; same && i < a.Count; i++)
        {
            same = a[i].Code == b[i].Code && a[i].Headline == b[i].Headline;
        }

        if (!same)
        {
            return new OracleOutcome(false, "errors differ: analyzer [" + Describe(a) + "] reference [" + Describe(b) + "]", false, a.Count);
        }

        bool spans = false;
        for (int i = 0; i < a.Count; i++)
        {
            Span x = a[i].PrimarySpan;
            Span y = b[i].PrimarySpan;
            if (x.Start < y.Start || x.End > y.End)
            {
                spans = true;
            }
        }

        return new OracleOutcome(true, null, spans, a.Count);
    }

    private static string Describe(List<Diagnostic> list) => string.Join("; ", list.Take(6).Select(d => d.Code + ": " + d.Headline + " @" + d.PrimarySpan.Start));

    // ---- scopes and flags ------------------------------------------------------------------

    private static string? CompareTrees(Syntax.Program a, Syntax.Program b)
    {
        var ia = new Dictionary<SyntaxScope, int>(ReferenceEqualityComparer.Instance);
        var ib = new Dictionary<SyntaxScope, int>(ReferenceEqualityComparer.Instance);
        string? d = CompareScopes(a.Scope, b.Scope, ia, ib);
        if (d is not null)
        {
            return d;
        }

        var stack = new Stack<(Node A, Node B)>();
        stack.Push((a, b));
        var ka = new List<Node?>();
        var kb = new List<Node?>();
        while (stack.Count > 0)
        {
            (Node x, Node y) = stack.Pop();
            if (x.Kind != y.Kind)
            {
                return "node kinds differ at " + x.Start + ": " + x.Kind + " / " + y.Kind;
            }

            if ((d = CompareNode(x, y, ia, ib)) is not null)
            {
                return d + " (" + x.Kind + " at " + x.Start + ")";
            }

            ka.Clear();
            kb.Clear();
            NodeShape.Children(x, ka);
            NodeShape.Children(y, kb);
            if (ka.Count != kb.Count)
            {
                return "child counts differ at " + x.Kind + " " + x.Start;
            }

            for (int i = ka.Count - 1; i >= 0; i--)
            {
                if ((ka[i] is null) != (kb[i] is null))
                {
                    return "children differ at " + x.Kind + " " + x.Start;
                }

                if (ka[i] is { } c)
                {
                    stack.Push((c, kb[i]!));
                }
            }
        }

        return null;
    }

    private static SyntaxScope? ScopeOf(Node n) => n switch
    {
        Syntax.Program p => p.Scope,
        FunctionNode f => f.Scope,
        ClassNode c => c.Scope,
        BlockStatement b => b.Scope,
        ForStatement f => f.Scope,
        ForInStatement f => f.Scope,
        ForOfStatement f => f.Scope,
        CatchClause c => c.Scope,
        SwitchStatement s => s.Scope,
        PropertyDefinition p => p.Scope,
        StaticBlock s => s.Scope,
        _ => null,
    };

    private static string? CompareNode(Node x, Node y, Dictionary<SyntaxScope, int> ia, Dictionary<SyntaxScope, int> ib)
    {
        SyntaxScope? sx = ScopeOf(x);
        SyntaxScope? sy = ScopeOf(y);
        if ((sx is null) != (sy is null))
        {
            return "scope present in one tree only";
        }

        if (sx is not null && sy is not null && (!ia.TryGetValue(sx, out int px) || !ib.TryGetValue(sy, out int py) || px != py))
        {
            return "node holds a different scope";
        }

        switch (x)
        {
            case FunctionNode fx:
                {
                    var fy = (FunctionNode)y;
                    if (fx.Flavor != fy.Flavor || fx.IsStrict != fy.IsStrict || fx.HasSimpleParameterList != fy.HasSimpleParameterList || fx.UsesArguments != fy.UsesArguments
                        || fx.UsesThis != fy.UsesThis || fx.HasDirectEval != fy.HasDirectEval || fx.IsArrow != fy.IsArrow)
                    {
                        return "function flags differ: " + FlagText(fx) + " / " + FlagText(fy);
                    }

                    break;
                }

            case Syntax.Program px2 when px2.IsStrict != ((Syntax.Program)y).IsStrict:
                return "program strictness differs";
            case FunctionDeclaration dx when dx.IsAnnexBHoisted != ((FunctionDeclaration)y).IsAnnexBHoisted:
                return "Annex B hoisting differs";
            case CallExpression cx when cx.IsDirectEvalCandidate != ((CallExpression)y).IsDirectEvalCandidate:
                return "direct eval candidate differs";
            case MethodDefinition mx when mx.MemberKind != ((MethodDefinition)y).MemberKind:
                return "member kind differs";
        }

        return null;
    }

    private static string FlagText(FunctionNode f) => f.Flavor + (f.IsStrict ? " strict" : "") + (f.HasSimpleParameterList ? " simple" : "") + (f.UsesArguments ? " args" : "") + (f.UsesThis ? " this" : "") + (f.HasDirectEval ? " eval" : "");

    private static string? CompareScopes(SyntaxScope a, SyntaxScope b, Dictionary<SyntaxScope, int> ia, Dictionary<SyntaxScope, int> ib)
    {
        var stack = new Stack<(SyntaxScope A, SyntaxScope B)>();
        stack.Push((a, b));
        while (stack.Count > 0)
        {
            (SyntaxScope x, SyntaxScope y) = stack.Pop();
            ia[x] = ia.Count;
            ib[y] = ib.Count;
            if (x.Kind != y.Kind || x.IsStrict != y.IsStrict || x.ContainsDirectEval != y.ContainsDirectEval || x.ContainsWith != y.ContainsWith
                || x.IsArrowFunction != y.IsArrowFunction || x.HasParameterExpressions != y.HasParameterExpressions || x.SimpleCatchParameter != y.SimpleCatchParameter)
            {
                return "scope " + x.Kind + " at " + x.Start + " differs in kind or flags (strict " + x.IsStrict + "/" + y.IsStrict + ", eval " + x.ContainsDirectEval + "/" + y.ContainsDirectEval + ", with " + x.ContainsWith + "/" + y.ContainsWith + ", params " + x.HasParameterExpressions + "/" + y.HasParameterExpressions + ")";
            }

            if (!x.PrivateNames.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(y.PrivateNames.OrderBy(n => n, StringComparer.Ordinal)))
            {
                return "private names differ in scope " + x.Kind + " at " + x.Start;
            }

            if (x.Bindings.Count != y.Bindings.Count)
            {
                return "binding counts differ in scope " + x.Kind + " at " + x.Start + ": " + string.Join(",", x.Bindings.Select(k => k.Name)) + " / " + string.Join(",", y.Bindings.Select(k => k.Name));
            }

            for (int i = 0; i < x.Bindings.Count; i++)
            {
                Binding p = x.Bindings[i];
                Binding q = y.Bindings[i];
                if (p.Name != q.Name || p.Kind != q.Kind || p.AlsoVar != q.AlsoVar || p.Span != q.Span || (p.FunctionDeclaration is null) != (q.FunctionDeclaration is null)
                    || (p.FunctionDeclaration is not null && q.FunctionDeclaration is not null && p.FunctionDeclaration.Start != q.FunctionDeclaration.Start))
                {
                    return "binding '" + p.Name + "' differs in scope " + x.Kind + " at " + x.Start + " (" + p.Kind + "/" + q.Kind + ")";
                }
            }

            if (x.Children.Count != y.Children.Count)
            {
                return "scope child counts differ in " + x.Kind + " at " + x.Start;
            }

            for (int i = x.Children.Count - 1; i >= 0; i--)
            {
                stack.Push((x.Children[i], y.Children[i]));
            }
        }

        return null;
    }
}
