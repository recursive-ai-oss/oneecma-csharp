using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>
/// Scope analysis and the early errors of ECMA-262 over a tree a host built, with no text: it walks the tree the way the parser's actions run (declare a
/// name where the parser would, check an identifier in the context the parser had, close a scope where the parser closes it) and makes the analyzed copy
/// the executor compiles, with the scopes, bindings, strictness and use flags the parser would have worked out. The declaration rules, the identifier
/// rules, the parameter-list rules and the private-name rules are the parser's own (<see cref="ScopeRules"/>, <see cref="IdentifierRules"/>,
/// <see cref="ParameterRules"/>, <see cref="ClassCtx"/>); the rest are the checks of each production, written to give the parser's code, wording and span.
/// A tree the caller built is never changed: nodes that need no analysis result are shared with the copy.
/// </summary>
internal sealed partial class TreeAnalyzer : IEarlyErrorSink
{
    /// <summary>The nesting depth where analysis stops, the parser's default.</summary>
    private const int MaxDepth = ParseOptions.DefaultMaxDepth;

    private const int MaxErrors = 100;

    private enum StmtCtx
    {
        /// <summary>A StatementListItem: declarations allowed.</summary>
        List,

        /// <summary>The body of if/else: a sloppy plain function declaration is allowed.</summary>
        IfBody,

        /// <summary>Any other single-statement position.</summary>
        Single,

        /// <summary>A labelled statement directly in a list.</summary>
        LabelledInList,

        /// <summary>A labelled statement in a single-statement position.</summary>
        LabelledInSingle,
    }

    private sealed class AbortException : Exception
    {
    }

    private readonly SourceText _src;
    private readonly string _s;
    private readonly ParseGoal _goal;
    private readonly bool _module;
    private readonly CancellationToken _ct;
    private readonly List<Diagnostic> _diags = [];
    private readonly List<ClassCtx> _classes = [];
    private readonly List<Node?> _scratch = [];
    private HashSet<int>? _errorStarts;
    private bool _strict;
    private Scope _scope = null!;
    private FnState _fn = null!;
    private bool _strictFromDirective;
    private bool _useStrictFound;
    private int _useStrictStart = -1;
    private int _depth;
    private bool _stackLow;

    /// <summary>True while the parameters of an arrow function written with parentheses are visited: the parser reads them as an expression first, so a parameter named <c>arguments</c> counts as a use of it.</summary>
    private bool _coverParams;
    private int _steps;
    private FunctionNode? _asyncBody;
    private Dictionary<string, Span>? _exportedNames;
    private List<(string Name, Span Span)>? _exportedLocals;

    private TreeAnalyzer(SourceText source, ParseGoal goal, CancellationToken ct)
    {
        _src = source;
        _s = source.Text;
        _goal = goal;
        _module = goal == ParseGoal.Module;
        _ct = ct;
    }

    /// <summary>Analyzes a built tree: the analyzed copy and no diagnostics, or the original tree and every error found.</summary>
    internal static ParseResult Run(Program tree, SourceText source, ParseGoal goal, CancellationToken ct)
    {
        var a = new TreeAnalyzer(source, goal, ct);
        Program? analyzed = null;
        try
        {
            analyzed = a.AnalyzeProgram(tree);
        }
        catch (AbortException)
        {
        }

        if (a._stackLow && !DeepStack.CanSwitch)
        {
            Agent.NoteSourceTooDeepForThread();
        }

        if (a._stackLow && DeepStack.CanSwitch)
        {
            return DeepStack.Run(() => Run(tree, source, goal, ct));
        }

        if (a._diags.Count > 0 || analyzed is null)
        {
            SyntaxHints.Apply(a._diags);
            return new ParseResult(tree, source, a._diags);
        }

        return new ParseResult(analyzed, source, Array.Empty<Diagnostic>(), a._asyncBody);
    }

    // ---- reporting -------------------------------------------------------------------------

    void IEarlyErrorSink.EarlyError(string code, string message, int start, int end) => Report(code, message, start, end);

    void IEarlyErrorSink.Redeclared(string name, Span span, Binding? first)
    {
        Diagnostic? d = Report("redeclaration", Messages.Format(Messages.DuplicateBinding, name), span.Start, span.End);
        if (d is not null && first is not null)
        {
            d.SecondaryLabels.Add(new Label(first.Span, "first declared here"));
            d.PrimaryLabel = "declared again here";
        }
    }

    private Diagnostic? Report(string code, string message, int start, int end)
    {
        int len = _s.Length;
        start = Math.Clamp(start, 0, len);
        end = Math.Clamp(end, start, len);

        // As in the parser, one error per place: a second error at the same offset is the same mistake seen again.
        if (!(_errorStarts ??= []).Add(start))
        {
            return null;
        }

        var d = new Diagnostic("SyntaxError", code, message, _src, new Span(start, end));
        _diags.Add(d);
        if (_diags.Count >= MaxErrors)
        {
            throw new AbortException();
        }

        return d;
    }

    private Diagnostic? ReportAt(string code, string message, Node n) => Report(code, message, n.Start, n.End);

    /// <summary>A tree no parser could produce: reported at the node, with the code the validation of a tree uses.</summary>
    private void Invalid(Node n, string what)
    {
        _diags.Add(TreeBinder.Make(_src, n, "tree-category", "Invalid syntax tree: " + what));
        if (_diags.Count >= MaxErrors)
        {
            throw new AbortException();
        }
    }

    private void Enter(Node n)
    {
        if ((++_steps & 0x3FF) == 0)
        {
            _ct.ThrowIfCancellationRequested();
        }

        if (++_depth > MaxDepth || (_stackLow = !RuntimeHelpers.TryEnsureSufficientExecutionStack()))
        {
            Report("depth-limit", Messages.DepthLimit, n.Start, Math.Max(n.End, n.Start + 1));
            throw new AbortException();
        }
    }

    private void Leave() => _depth--;

    // ---- text near a node ------------------------------------------------------------------
    // A tree has node spans only. A few errors point at a keyword or an operator that no node covers; the original text, which the spans are offsets
    // into, says where it is. When the spans do not agree with the text the error falls back to the node, so this never changes what is reported, only where.

    private int SkipTrivia(int pos, int limit)
    {
        limit = Math.Min(limit, _s.Length);
        while (pos < limit)
        {
            char c = _s[pos];
            if (char.IsWhiteSpace(c) || c == '\u2028' || c == '\u2029' || c == '\uFEFF')
            {
                pos++;
            }
            else if (c == '/' && pos + 1 < limit && _s[pos + 1] == '/')
            {
                pos += 2;
                while (pos < limit && !SourceText.IsLineTerminator(_s[pos]))
                {
                    pos++;
                }
            }
            else if (c == '/' && pos + 1 < limit && _s[pos + 1] == '*')
            {
                int close = _s.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                pos = close < 0 ? limit : Math.Min(close + 2, limit);
            }
            else
            {
                break;
            }
        }

        return pos;
    }

    private bool TextAt(int pos, string text) => pos >= 0 && pos + text.Length <= _s.Length && string.CompareOrdinal(_s, pos, text, 0, text.Length) == 0;

    /// <summary>The offset of <paramref name="text"/> found between <paramref name="from"/> and <paramref name="to"/> past spaces, comments and parentheses, or -1.</summary>
    private int FindToken(int from, int to, string text)
    {
        to = Math.Min(to, _s.Length);
        int i = from;
        while (i < to)
        {
            i = SkipTrivia(i, to);
            if (i >= to)
            {
                break;
            }

            if (TextAt(i, text))
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    // ---- scopes ----------------------------------------------------------------------------

    private Scope PushScope(ScopeKind kind, int start)
    {
        Scope s = ScopeRules.Push(_scope, kind, start, _strict);
        _scope = s;
        return s;
    }

    private void PopScope()
    {
        Scope s = _scope;
        ScopeRules.Close(s);
        _scope = s.Parent!;
    }

    private void MarkDirectEval()
    {
        ScopeRules.MarkDirectEval(_scope);
        _fn.MarkDirectEval();
    }

    // ---- the program -----------------------------------------------------------------------

    private Program AnalyzeProgram(Program tree)
    {
        if (_goal == ParseGoal.AsyncFunctionBody)
        {
            return AnalyzeAsyncBody(tree);
        }

        _strict = _module;
        _fn = new FnState { IsAsync = _module };
        Scope top = PushScope(_module ? ScopeKind.Module : ScopeKind.Global, tree.Start);
        List<Node> body = VisitBody(tree.Body);
        var program = new Program(tree.Start, tree.End, body, _module, _strict, top);
        if (_module)
        {
            CheckExports();
        }

        top.IsStrict = _strict;
        PopScope();
        ClassCtx.ResolveAtEnd(_classes, this);
        return program;
    }

    /// <summary>ECMA-262 15.8 AsyncFunctionBody as a goal: the statements are the body of an anonymous async function in an empty global scope.</summary>
    private Program AnalyzeAsyncBody(Program tree)
    {
        _strict = false;
        var outer = new FnState { CanReturn = false };
        _fn = outer;
        Scope top = PushScope(ScopeKind.Global, tree.Start);
        var fn = new FnState { Parent = outer, IsAsync = true, CanReturn = true, AllowNewTarget = true };
        _fn = fn;
        Scope scope = PushScope(ScopeKind.Function, tree.Start);
        List<Node> body = VisitBody(tree.Body);
        bool strictNow = _strict;
        scope.IsStrict = strictNow;
        PopScope();
        _fn = outer;
        _asyncBody = new FunctionNode(tree.Start, tree.End, null, [], new BlockStatement(tree.Start, tree.End, body, null), true, false, false, FunctionFlavor.Normal, strictNow, true, scope, fn.UsesArguments, fn.UsesThis, fn.HasDirectEval);
        top.IsStrict = false;
        PopScope();
        ClassCtx.ResolveAtEnd(_classes, this);
        return new Program(tree.Start, tree.End, body, false, strictNow, top);
    }

    /// <summary>Visits the statements of a program or function body, treating the leading string statements as the directive prologue (ECMA-262 11.2.1).</summary>
    private List<Node> VisitBody(IReadOnlyList<Node> list)
    {
        var result = new List<Node>(list.Count);
        bool inPrologue = true;
        foreach (Node st in list)
        {
            result.Add(VisitStmt(st, StmtCtx.List, inPrologue));
            if (inPrologue)
            {
                if (st is ExpressionStatement { Directive: { } directive })
                {
                    if (directive == "use strict")
                    {
                        _useStrictFound = true;
                        _useStrictStart = st.Start;
                        if (!_strict)
                        {
                            _strict = true;
                            _scope.IsStrict = true;
                            _strictFromDirective = true;
                        }
                    }
                }
                else
                {
                    inPrologue = false;
                }
            }
        }

        return result;
    }

    // ---- rebuilding ------------------------------------------------------------------------

    /// <summary>The node itself when every child is the same object, else the same node over the new children (given in <see cref="NodeShape.Children"/> order).</summary>
    private Node Finish(Node orig, params Node?[] kids)
    {
        _scratch.Clear();
        NodeShape.Children(orig, _scratch);
        bool same = _scratch.Count == kids.Length;
        for (int i = 0; same && i < kids.Length; i++)
        {
            same = ReferenceEquals(_scratch[i], kids[i]);
        }

        return same ? orig : NodeShape.Rebuild(orig, kids);
    }

    private T Finish<T>(T orig, params Node?[] kids)
        where T : Node => (T)Finish((Node)orig, kids);

    private Node FinishList(Node orig, List<Node?> kids)
    {
        _scratch.Clear();
        NodeShape.Children(orig, _scratch);
        bool same = _scratch.Count == kids.Count;
        for (int i = 0; same && i < kids.Count; i++)
        {
            same = ReferenceEquals(_scratch[i], kids[i]);
        }

        return same ? orig : NodeShape.Rebuild(orig, kids);
    }
}
