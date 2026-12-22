using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>Where a function body left out of the tree starts, and what the parser knew there that decides how it reads.</summary>
internal sealed record LazyBody(
    int BodyStart, bool Module, bool IsAsync, bool IsGenerator, bool IsArrow,
    bool AllowSuperProperty, bool AllowSuperCall, bool AllowNewTarget, bool InClassFieldInit, bool InStaticBlock);

// Most functions of a large script are never called, so the engine does not keep their bodies. A body is parsed in full the
// first time, which reports every syntax and early error before anything runs, and again when the function is first called.
internal sealed partial class Parser
{
    /// <summary>Bodies shorter than this stay in the tree: parsing them again would cost more than keeping them.</summary>
    private const int LazyThreshold = 128;

    private bool _reparsing;

    /// <summary>
    /// Returns what the function node should hold instead of <paramref name="body"/>: an empty block and what is needed to parse it
    /// again, or the body itself when it has to stay. Called with the function's scope already closed.
    /// </summary>
    private BlockStatement Defer(int start, BlockStatement body, FnState fn, Scope scope, bool simple, out LazyBody? lazy)
    {
        lazy = null;
        if (!_opt.LazyBodies || _diags is not null || !simple || body.End - body.Start < LazyThreshold
            || fn.HasDirectEval || scope.ContainsDirectEval || scope.ContainsWith || IsRunAtOnce(start))
        {
            return body;
        }

        lazy = new LazyBody(
            body.Start, _module, fn.IsAsync, fn.IsGenerator, fn.IsArrow,
            fn.AllowSuperProperty, fn.AllowSuperCall, fn.AllowNewTarget, fn.InClassFieldInit, fn.InStaticBlock);
        scope.Forget();
        return new BlockStatement(body.Start, body.End, [], null);
    }

    // A function written after `!`, or after a `(` that only groups (not one that starts an argument list), is usually a wrapper
    // around much of a script that is called at once; keeping its tree saves parsing all of that twice. Guessing wrong either way
    // only costs time or memory.
    private bool IsRunAtOnce(int start)
    {
        int i = BeforeSpace(start);
        if (i < 0 || _s[i] is not ('(' or '!'))
        {
            return false;
        }

        if (_s[i] == '!')
        {
            return true;
        }

        int before = BeforeSpace(i);
        return before < 0 || _s[before] is ';' or '{' or '}' or ',' or '=' or '(' or '!';
    }

    private int BeforeSpace(int offset)
    {
        int i = offset - 1;
        while (i >= 0 && _s[i] is ' ' or '\t' or '\r' or '\n')
        {
            i--;
        }

        return i;
    }

    /// <summary>
    /// Parses the body of a function that <see cref="Defer"/> left out and returns the whole function node. The text has been
    /// checked already, so nothing is reported. Bodies of functions inside it are left out again.
    /// </summary>
    /// <returns>The node, or null when the host stack is too nearly full to parse.</returns>
    internal static FunctionNode? Reparse(SourceText source, FunctionNode node)
    {
        LazyBody lazy = node.Lazy!;
        var options = new ParseOptions { Goal = lazy.Module ? ParseGoal.Module : ParseGoal.Script, LazyBodies = true, MaxDepth = int.MaxValue, RegExpValidator = null };
        var p = new Parser(source, options, CancellationToken.None) { _reparsing = true };
        try
        {
            return p.ParseDeferred(node, lazy);
        }
        catch (ParseAbortException)
        {
            return null;
        }
    }

    private FunctionNode ParseDeferred(FunctionNode node, LazyBody lazy)
    {
        _strict = node.IsStrict;
        var outer = new FnState();
        var fn = new FnState
        {
            Parent = outer,
            IsAsync = lazy.IsAsync,
            IsGenerator = lazy.IsGenerator,
            IsArrow = lazy.IsArrow,
            CanReturn = true,
            AllowSuperProperty = lazy.AllowSuperProperty,
            AllowSuperCall = lazy.AllowSuperCall,
            AllowNewTarget = lazy.AllowNewTarget,
            InClassFieldInit = lazy.InClassFieldInit,
            InStaticBlock = lazy.InStaticBlock,
        };
        _fn = outer;
        PushScope(ScopeKind.Global, 0);
        _fn = fn;
        Scope scope = PushScope(ScopeKind.Function, node.Scope.Start);
        scope.IsArrowFunction = node.Scope.IsArrowFunction;
        foreach (Node parameter in node.Params)
        {
            var id = (Identifier)parameter;
            DeclareParameter(id.Name, id.Span);
        }

        _lex.SeekTo(lazy.BodyStart);
        Advance();
        BlockStatement body = ParseFunctionBodyBlock(fn);
        scope.IsStrict = _strict;
        PopScope();
        return new FunctionNode(
            node.Start, node.End, node.Id, node.Params, body, node.IsAsync, node.IsGenerator, node.IsArrow, node.Flavor, node.IsStrict,
            true, scope, fn.UsesArguments, fn.UsesThis, fn.HasDirectEval);
    }
}
