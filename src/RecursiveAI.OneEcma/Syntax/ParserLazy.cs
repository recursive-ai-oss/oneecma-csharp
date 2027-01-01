using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>
/// A function body that is left out of the tree, or can be taken out of it later (it is still there while the block is not empty): where it is, what the parser knew there that decides how it reads, and what the code
/// around it needs from it. <paramref name="Known"/> holds every body left out of the same source, by where it starts; it is not
/// written after the first parse, so engines on different threads may read it at once.
/// </summary>
internal sealed record LazyBody(
    int BodyStart, int BodyEnd, bool Module, bool IsAsync, bool IsGenerator, bool IsArrow,
    bool AllowSuperProperty, bool AllowSuperCall, bool AllowNewTarget, bool InClassFieldInit, bool InStaticBlock,
    bool Strict, bool UsesThis, bool UsesArguments, LazyBodies Known, bool Keep)
{
    /// <summary>With <see cref="Keep"/>, the function parsed again, once some engine has called it.</summary>
    internal FunctionNode? Reparsed;

    /// <summary>
    /// Set once the body of a shared tree has been parsed again: only the next such parse is kept, so a body that one engine alone
    /// calls, which most are, costs no lasting memory. Engines may race to set it; the loser just parses once more.
    /// </summary>
    internal bool Seen;
}

/// <summary>
/// The bodies left out of one source, by where they start, and the name cache its parse filled: a reparse reads the same names,
/// and a cache of its own for each would cost more than most bodies do. Engines on other threads may share it; an entry is a
/// reference, read once and compared before use.
/// </summary>
internal sealed class LazyBodies : Dictionary<int, LazyBody>
{
    internal string?[]? Names { get; set; }

    /// <summary>Where the function expressions start that never say their own name; written by the first parse only, like the table.</summary>
    internal HashSet<int>? UnusedSelfNames { get; set; }

    /// <summary>Where the function expressions start that hold nothing of the function around them; written by the first parse only.</summary>
    internal HashSet<int>? Detached { get; set; }

    // The tables of prepared sources, so that their bodies parsed again can be let go. A table is listed when it is made and
    // held weakly, so that it goes with its source and the functions made from it. The list is changed only under the gate and
    // read without it: an entry that is taken out keeps its link to the rest, so a reader on it goes on. Nothing here has an
    // initializer, so that releasing runs no type initializer, which could allocate.
    private static Listed? s_listed;
    private static int s_count;
    private static int s_pruneAt;

    /// <summary>Set after a body parsed again is stored in this table; taken by the release that then looks for it.</summary>
    private int _holds;

    private sealed class Listed(LazyBodies table, Listed? next)
    {
        internal readonly WeakReference<LazyBodies> Table = new(table);
        internal Listed? Next = next;
    }

    private static class Gate
    {
        internal static readonly Lock Lock = new();
    }

    /// <summary>Lists <paramref name="table"/> for <see cref="ReleaseReparsed"/>.</summary>
    internal static LazyBodies List(LazyBodies table)
    {
        lock (Gate.Lock)
        {
            if (s_count >= s_pruneAt)
            {
                Prune();
            }

            Volatile.Write(ref s_listed, new Listed(table, s_listed));
            s_count++;
        }

        return table;
    }

    // Takes out the entries of tables that are gone. Done again only once the list has doubled, so listing stays cheap.
    private static void Prune()
    {
        Listed? previous = null;
        for (Listed? entry = s_listed; entry is not null; entry = entry.Next)
        {
            if (entry.Table.TryGetTarget(out _))
            {
                previous = entry;
                continue;
            }

            if (previous is null)
            {
                Volatile.Write(ref s_listed, entry.Next);
            }
            else
            {
                Volatile.Write(ref previous.Next, entry.Next);
            }

            s_count--;
        }

        s_pruneAt = Math.Max(64, s_count * 2);
    }

    /// <summary>Says that a body parsed again was stored for one of this table's functions. Call it after the store.</summary>
    internal void NoteReparsed() => Volatile.Write(ref _holds, 1);

    /// <summary>Lets go of every body parsed again in every listed table. Takes no lock and allocates nothing.</summary>
    internal static void ReleaseReparsed()
    {
        for (Listed? entry = Volatile.Read(ref s_listed); entry is not null; entry = Volatile.Read(ref entry.Next))
        {
            // A table that has stored nothing may still be filled by the parse that made it, so it is not read.
            if (!entry.Table.TryGetTarget(out LazyBodies? table) || Volatile.Read(ref table._holds) == 0 || Interlocked.Exchange(ref table._holds, 0) == 0)
            {
                continue;
            }

            // The struct enumerator: nothing is allocated. The table is not written after the parse that filled it.
            foreach (KeyValuePair<int, LazyBody> body in table)
            {
                Volatile.Write(ref body.Value.Reparsed, null);
            }
        }
    }
}

// Most functions of a large script are never called, so the engine does not keep their bodies. A body is parsed in full the
// first time, which reports every syntax and early error before anything runs, and again when the function is first called.
// A large source leaves bodies out as it is read. A small one is kept whole, so that what runs at once is read only once, and
// the engine takes out the bodies of the functions still not called when the entry that read it ends.
internal sealed partial class Parser
{
    private bool _reparsing;

    /// <summary>Where the body being parsed again starts; it is the one not to step over.</summary>
    private int _reparsedBody;
    private LazyBodies? _lazyBodies;

    /// <summary>
    /// Returns what the function node should hold instead of <paramref name="body"/>: an empty block and what is needed to parse it
    /// again, or the body itself when it has to stay. Called with the function's scope already closed.
    /// </summary>
    private BlockStatement Defer(int start, BlockStatement body, FnState fn, Scope scope, bool simple, out LazyBody? lazy, bool calledInPlace = false)
    {
        if (_reparsing)
        {
            // Skipped by <see cref="SkipBody"/> when it was left out before: it is already empty. Nothing is left out for the first
            // time here, because the table of left-out bodies may be in use on another thread.
            if (_lazyBodies!.TryGetValue(body.Start, out lazy))
            {
                scope.Forget();
            }

            return body;
        }

        lazy = null;
        bool can = _opt.LazyBodies && _diags is null && simple && body.End - body.Start >= _opt.LazyBodyMinLength
            && !fn.HasDirectEval && !scope.ContainsDirectEval && !scope.ContainsWith;
        bool leave = can && _s.Length >= _opt.LazySourceMinLength && !(_opt.LazyBodyMinLength > 0 && IsRunAtOnce(start, body.End - body.Start - fn.LeftOut));
        if (!leave)
        {
            if (fn.Parent is { } around)
            {
                around.LeftOut += fn.LeftOut;
            }

            if (can && _opt.NoteKeptBodies)
            {
                lazy = Note(body, fn, scope);

                // In a source that is kept whole, a body parsed again steps over this one too. In a large source this is a wrapper
                // kept to be read once: an outer function that is parsed again reads it in full, as it did before.
                if (_s.Length < _opt.LazySourceMinLength)
                {
                    _lazyBodies![body.Start] = lazy;
                }
            }

            return body;
        }

        lazy = Note(body, fn, scope);
        _lazyBodies![body.Start] = lazy;
        if (calledInPlace)
        {
            NoteLeftOut(start, body, scope);
        }

        scope.Forget();
        if (fn.Parent is { } outer)
        {
            outer.LeftOut += body.End - body.Start;
        }

        // Everything read for the body goes back to be used again, the block itself included.
        var stub = new BlockStatement(body.Start, body.End, [], null);
        _nodes.Release(fn.PoolMark);
        return stub;
    }

    private LazyBody Note(BlockStatement body, FnState fn, Scope scope)
    {
        if (_lazyBodies is null)
        {
            _lazyBodies = new LazyBodies { Names = _lex.Names, UnusedSelfNames = _unusedSelfNames, Detached = _detached };
            if (_opt.KeepReparsedBodies)
            {
                LazyBodies.List(_lazyBodies);
            }
        }

        return new LazyBody(
            body.Start, body.End, _module, fn.IsAsync, fn.IsGenerator, fn.IsArrow,
            fn.AllowSuperProperty, fn.AllowSuperCall, fn.AllowNewTarget, fn.InClassFieldInit, fn.InStaticBlock,
            scope.IsStrict, fn.UsesThis, fn.UsesArguments, _lazyBodies, _opt.KeepReparsedBodies);
    }

    /// <summary>
    /// <paramref name="node"/> without its body, as the parser makes a function whose body it leaves out. A new node: the tree
    /// around the old one may still be in use.
    /// </summary>
    internal static FunctionNode WithoutBody(FunctionNode node)
    {
        var scope = new Scope(ScopeKind.Function, null, node.Scope.Start) { IsStrict = node.Scope.IsStrict, IsArrowFunction = node.Scope.IsArrowFunction };
        var body = new BlockStatement(node.Body.Start, node.Body.End, [], null);
        return new FunctionNode(
            node.Start, node.End, node.Id, node.Params, body, node.IsAsync, node.IsGenerator, node.IsArrow, node.Flavor, node.IsStrict,
            node.HasSimpleParameterList, scope, node.UsesArguments, node.UsesThis, node.HasDirectEval) { Lazy = node.Lazy, SelfNameUnused = node.SelfNameUnused, Detached = node.Detached };
    }

    /// <summary>
    /// While a body is parsed again, steps over a function inside it whose body was left out the first time: it is not read
    /// until it is called, so no part of a script is parsed more than twice.
    /// </summary>
    private BlockStatement? SkipBody(FnState fn)
    {
        if (!_reparsing || !Is(TokenType.LBrace) || _tok.Start == _reparsedBody || !_lazyBodies!.TryGetValue(_tok.Start, out LazyBody? known))
        {
            return null;
        }

        int start = _tok.Start;
        fn.UsesThis |= known.UsesThis;
        fn.UsesArguments |= known.UsesArguments;
        _strict = known.Strict;
        _lex.SeekTo(known.BodyEnd - 1);
        _hasNext = false;
        Advance(); // to the closing brace
        Advance();
        return new BlockStatement(start, known.BodyEnd, [], null);
    }

    // A function written after `!`, or after a `(` that only groups (not one that starts an argument list), is usually a wrapper
    // around much of a script that is called at once; keeping its tree saves parsing all of that twice. So is one passed to a call
    // that holds a great deal of code of its own, as module loaders are given. Guessing wrong either way only costs time or memory.
    private const int WrapperCodeLength = 64 * 1024;

    private bool IsRunAtOnce(int start, int ownCode)
    {
        int i = BeforeSpace(start);
        if (i >= 0 && ownCode >= WrapperCodeLength && _s[i] is '(' or ',')
        {
            return true;
        }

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
    /// <returns>The node, or null when the host stack is too nearly full to parse and no larger one can be had.</returns>
    internal static FunctionNode? Reparse(SourceText source, FunctionNode node)
    {
        LazyBody lazy = node.Lazy!;
        FunctionNode? result = Reparse(source, node, lazy, out bool stackLow);
        return stackLow && DeepStack.CanSwitch ? DeepStack.Run(() => Reparse(source, node, lazy, out _)) : result;
    }

    private static FunctionNode? Reparse(SourceText source, FunctionNode node, LazyBody lazy, out bool stackLow)
    {
        var options = new ParseOptions { Goal = lazy.Module ? ParseGoal.Module : ParseGoal.Script, LazyBodies = true, LazySourceMinLength = 0, MaxDepth = int.MaxValue, RegExpValidator = null };
        var p = new Parser(source, options, CancellationToken.None) { _reparsing = true, _lazyBodies = lazy.Known };
        p._lex.Names = lazy.Known.Names;
        stackLow = false;
        try
        {
            return p.ParseDeferred(node, lazy);
        }
        catch (ParseAbortException)
        {
            stackLow = p.StackLow;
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

        _reparsedBody = lazy.BodyStart;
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
