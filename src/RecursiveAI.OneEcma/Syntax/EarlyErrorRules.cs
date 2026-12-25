using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>Receives the early errors found by the rules that the parser and the tree analyzer share.</summary>
internal interface IEarlyErrorSink
{
    /// <summary>Reports an early error at a source range.</summary>
    void EarlyError(string code, string message, int start, int end);

    /// <summary>Reports a name declared twice; <paramref name="first"/> is the earlier declaration when there is one.</summary>
    void Redeclared(string name, Span span, Binding? first);

    /// <summary>Where new scopes and bindings come from; null to make each one.</summary>
    NodePool? Pool => null;
}

/// <summary>A label in scope while a function body is analyzed.</summary>
internal sealed class LabelInfo
{
    internal required string Name { get; init; }

    internal bool IsLoop { get; set; }

    internal int LabelStart { get; init; }

    internal int BodyStart { get; init; }
}

/// <summary>Per-function analysis state: what the enclosing function allows and what its body used.</summary>
internal sealed class FnState
{
    internal FnState? Parent;
    internal bool IsAsync;
    internal bool IsGenerator;
    internal bool IsArrow;
    internal bool CanReturn;
    internal bool AllowSuperProperty;
    internal bool AllowSuperCall;
    internal bool AllowNewTarget;
    internal bool InClassFieldInit;
    internal bool InStaticBlock;
    internal bool UsesThis;
    internal bool UsesArguments;
    internal bool HasDirectEval;
    internal List<LabelInfo>? Labels;
    internal int LoopDepth;
    internal int BreakDepth;
    internal bool InParameters;

    // First offsets of `yield` / `await` expressions and of `await` used as an identifier, for the
    // arrow-parameter cover grammar (ECMA-262 15.3.1 Early Errors).
    internal int YieldPos = -1;
    internal int AwaitPos = -1;
    internal int AwaitIdentPos = -1;

    /// <summary>The <see cref="NodePool.Open"/> mark of the body, -1 when its nodes are not to be reused.</summary>
    internal int PoolMark = -1;

    /// <summary>How much of the function lies in bodies left out of it.</summary>
    internal int LeftOut;

    // Makes a discarded state over, as a new one would be.
    internal void Reset()
    {
        Parent = null;
        IsAsync = IsGenerator = IsArrow = CanReturn = false;
        AllowSuperProperty = AllowSuperCall = AllowNewTarget = InClassFieldInit = InStaticBlock = false;
        UsesThis = UsesArguments = HasDirectEval = InParameters = false;
        Labels = null;
        LoopDepth = BreakDepth = LeftOut = 0;
        YieldPos = AwaitPos = AwaitIdentPos = PoolMark = -1;
    }

    /// <summary>Records <c>this</c>, <c>super</c> or <c>new.target</c>: the function and the arrow functions around it use this.</summary>
    internal void MarkUsesThis()
    {
        for (FnState? f = this; f is not null; f = f.Parent)
        {
            f.UsesThis = true;
            if (!f.IsArrow)
            {
                break;
            }
        }
    }

    internal void MarkUsesArguments()
    {
        for (FnState? f = this; f is not null; f = f.Parent)
        {
            f.UsesArguments = true;
            if (!f.IsArrow)
            {
                break;
            }
        }
    }

    internal void MarkDirectEval()
    {
        for (FnState? f = this; f is not null; f = f.Parent)
        {
            f.HasDirectEval = true;
            if (!f.IsArrow)
            {
                break;
            }
        }
    }
}

/// <summary>The private names of one class body while it is analyzed, and the references that wait for a declaration.</summary>
internal sealed class ClassCtx
{
    internal Dictionary<string, PrivateKind> Declared { get; } = new(StringComparer.Ordinal);

    internal List<(string Name, Span Span)> Refs { get; } = [];

    internal bool IsOuterEval { get; init; }

    /// <summary>Declares a private name of this class (ECMA-262 15.7.1: no duplicates, except a getter and a setter of the same staticness).</summary>
    internal void Declare(string name, PrivateKind kind, Span span, IEarlyErrorSink sink)
    {
        if (name == "constructor")
        {
            sink.EarlyError("private-constructor", "Classes may not have a private field named '#constructor'", span.Start, span.End);
            return;
        }

        if (Declared.TryGetValue(name, out PrivateKind existing))
        {
            bool pair = (existing, kind) is (PrivateKind.Getter, PrivateKind.Setter) or (PrivateKind.Setter, PrivateKind.Getter)
                or (PrivateKind.StaticGetter, PrivateKind.StaticSetter) or (PrivateKind.StaticSetter, PrivateKind.StaticGetter);
            if (!pair)
            {
                sink.EarlyError("redeclaration", Messages.Format(Messages.DuplicateBinding, "#" + name), span.Start, span.End);
            }
            else
            {
                Declared[name] = PrivateKind.Method; // both halves present: no further accessor may join
            }

            return;
        }

        Declared[name] = kind;
    }

    /// <summary>Notes a use of <c>#name</c>: it must be declared by this class or one around it, which is known when the class ends.</summary>
    internal static void RecordReference(List<ClassCtx> classes, string name, Span span, IEarlyErrorSink sink)
    {
        if (classes.Count == 0)
        {
            sink.EarlyError("undeclared-private", Messages.Format(Messages.UndeclaredPrivate, "#" + name), span.Start, span.End);
            return;
        }

        classes[^1].Refs.Add((name, span));
    }

    /// <summary>Ends a class: references it did not declare move out to the class around it, or are errors at the outermost.</summary>
    internal static void EndClass(List<ClassCtx> classes, ClassCtx ctx, IEarlyErrorSink sink)
    {
        classes.RemoveAt(classes.Count - 1);
        foreach (var (name, span) in ctx.Refs)
        {
            if (ctx.Declared.ContainsKey(name))
            {
                continue;
            }

            if (classes.Count > 0)
            {
                classes[^1].Refs.Add((name, span));
            }
            else
            {
                sink.EarlyError("undeclared-private", Messages.Format(Messages.UndeclaredPrivate, "#" + name), span.Start, span.End);
            }
        }
    }

    /// <summary>At the end of eval code: references that the enclosing classes of the eval's caller did not declare.</summary>
    internal static void ResolveAtEnd(List<ClassCtx> classes, IEarlyErrorSink sink)
    {
        if (classes.Count == 1 && classes[0].IsOuterEval)
        {
            foreach (var (name, span) in classes[0].Refs)
            {
                if (!classes[0].Declared.ContainsKey(name))
                {
                    sink.EarlyError("undeclared-private", Messages.Format(Messages.UndeclaredPrivate, "#" + name), span.Start, span.End);
                }
            }
        }
    }
}

/// <summary>Declaring names in scopes (ECMA-262 8.2 and the Early Errors of 14.2.1, 14.3.2, 14.15.1, 15.2.1, B.3.2 and B.3.4), shared by the parser and the tree analyzer.</summary>
internal static class ScopeRules
{
    /// <summary>Creates a scope below <paramref name="parent"/> (when there is one).</summary>
    internal static Scope Push(Scope? parent, ScopeKind kind, int start, bool strict, NodePool? pool = null)
    {
        Scope s = pool?.Scope(kind, parent, start) ?? new Scope(kind, parent, start);
        s.IsStrict = strict;
        parent?.Children.Add(s);
        return s;
    }

    /// <summary>Closes a scope: a var scope settles which block-level functions also become vars (B.3.2.1).</summary>
    internal static void Close(Scope s)
    {
        if (s.HoistCandidates is not null)
        {
            ResolveAnnexBHoisting(s);
        }
    }

    internal static void MarkDirectEval(Scope? from)
    {
        for (Scope? s = from; s is not null && !s.ContainsDirectEval; s = s.Parent)
        {
            s.ContainsDirectEval = true;
        }
    }

    internal static void MarkWith(Scope? from)
    {
        for (Scope? s = from; s is not null; s = s.Parent)
        {
            s.ContainsWith = true;
        }
    }

    /// <summary>Declares a let, const, class or import binding in <paramref name="s"/> (ECMA-262 14.2.1, 15.1.1 and the matching Early Errors).</summary>
    internal static Binding? DeclareLexical(Scope s, string name, BindingKind kind, Span span, IEarlyErrorSink sink)
    {
        Binding? existing = s.Lookup(name);
        if (existing is not null)
        {
            sink.Redeclared(name, span, existing);
            return null;
        }

        if (s.VarThrough is { } through && through.Contains(name))
        {
            sink.Redeclared(name, span, null);
            return null;
        }

        return s.Add(name, kind, span, sink.Pool);
    }

    /// <summary>Declares a <c>var</c> (ECMA-262 14.3.2 Early Errors: no clash with lexical names of any enclosing block up to the function).</summary>
    internal static void DeclareVar(Scope current, string name, Span span, bool forOfHead, IEarlyErrorSink sink)
    {
        for (Scope s = current; ; s = s.Parent!)
        {
            Binding? existing = s.Lookup(name);
            if (s.IsVarScope)
            {
                if (existing is null)
                {
                    s.Add(name, BindingKind.Var, span, sink.Pool);
                }
                else if (existing.IsLexical)
                {
                    sink.Redeclared(name, span, existing);
                }
                else if (existing.Kind == BindingKind.Parameter)
                {
                    existing.AlsoVar = true;
                }

                return;
            }

            if (existing is not null)
            {
                // B.3.4: var may redeclare a simple catch parameter, except as the head of a for-of.
                if (existing.Kind == BindingKind.CatchParameter && s.SimpleCatchParameter && !forOfHead)
                {
                    // allowed
                }
                else
                {
                    sink.Redeclared(name, span, existing);
                    return;
                }
            }

            (s.VarThrough ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        }
    }

    internal static void DeclareParameter(Scope s, string name, Span span, NodePool? pool = null)
    {
        // Duplicates are checked after the body is known (they depend on strictness and parameter kinds).
        s.Add(name, BindingKind.Parameter, span, pool);
    }

    /// <summary>Declares a function declaration's name according to where it appears.</summary>
    internal static void DeclareFunctionName(Scope s, bool strict, FunctionDeclaration decl, string name, Span span, bool isPlain, IEarlyErrorSink sink)
    {
        if (s.IsVarScope && s.Kind != ScopeKind.Module)
        {
            Binding? existing = s.Lookup(name);
            if (existing is null)
            {
                existing = s.Add(name, BindingKind.Function, span, sink.Pool);
            }
            else if (existing.IsLexical)
            {
                sink.Redeclared(name, span, existing);
                return;
            }
            else if (existing.Kind == BindingKind.Var)
            {
                existing.Kind = BindingKind.Function;
            }
            else if (existing.Kind == BindingKind.Parameter)
            {
                existing.AlsoVar = true;
            }

            if (existing.Kind == BindingKind.Function)
            {
                existing.FunctionDeclaration = decl;
            }

            return;
        }

        Binding? prior = s.Lookup(name);
        if (prior is not null)
        {
            // B.3.2.4: in sloppy code two plain function declarations may share a name in one block.
            if (!(prior.Kind == BindingKind.LexicalFunction && prior.FunctionDeclaration is not null && !strict && isPlain && IsPlainFunction(prior.FunctionDeclaration) && s.Kind != ScopeKind.Module))
            {
                sink.Redeclared(name, span, prior);
                return;
            }

            prior.FunctionDeclaration = decl;
        }
        else
        {
            if (s.VarThrough is { } through && through.Contains(name))
            {
                sink.Redeclared(name, span, null);
                return;
            }

            Binding b = s.Add(name, BindingKind.LexicalFunction, span, sink.Pool);
            b.FunctionDeclaration = decl;
        }

        if (!strict && isPlain && s.Kind != ScopeKind.Module)
        {
            Scope v = s;
            while (!v.IsVarScope)
            {
                v = v.Parent!;
            }

            (v.HoistCandidates ??= []).Add((decl, s, name, span));
        }
    }

    private static bool IsPlainFunction(FunctionDeclaration d) => !d.Function.IsAsync && !d.Function.IsGenerator;

    // B.3.2.1 Changes to FunctionDeclarationInstantiation: a block-level function also gets a var binding
    // unless a var of the same name would be an early error.
    internal static void ResolveAnnexBHoisting(Scope varScope)
    {
        foreach (var (decl, block, name, span) in varScope.HoistCandidates!)
        {
            bool conflict = false;
            for (Scope s = block.Parent!; ; s = s.Parent!)
            {
                Binding? b = s.Lookup(name);
                if (b is not null)
                {
                    if (s.IsVarScope)
                    {
                        if (b.IsLexical)
                        {
                            conflict = true;
                        }
                    }
                    else if (b.Kind == BindingKind.CatchParameter)
                    {
                        if (!s.SimpleCatchParameter)
                        {
                            conflict = true;
                        }
                    }
                    else
                    {
                        conflict = true;
                    }
                }

                if (conflict || s.IsVarScope)
                {
                    break;
                }
            }

            if (conflict)
            {
                continue;
            }

            Binding? top = varScope.Lookup(name);
            if (top is { Kind: BindingKind.Parameter })
            {
                continue;
            }

            // FunctionDeclarationInstantiation step 22.f appends "arguments" to parameterNames when the function has an
            // arguments object, so B.3.2.1 does not hoist a block function of that name over it.
            if (name == "arguments" && varScope is { Kind: ScopeKind.Function, IsArrowFunction: false } && top is null)
            {
                continue;
            }

            decl.IsAnnexBHoisted = true;
            if (top is null)
            {
                varScope.Add(name, BindingKind.AnnexBFunctionVar, span);
            }
        }

        varScope.HoistCandidates = null;
    }
}

/// <summary>The early errors on identifiers (ECMA-262 13.1.1), shared by the parser and the tree analyzer.</summary>
internal static class IdentifierRules
{
    /// <summary>
    /// Checks a name used as an IdentifierReference, a label or a binding name. Returns false and fills <paramref name="code"/> and <paramref name="message"/>
    /// for an error; <paramref name="awaitAsIdentifier"/> is set for <c>await</c> used as a plain identifier, which an async arrow's parameters must not do.
    /// </summary>
    internal static bool IsValid(string name, bool escaped, bool strict, bool module, bool inGenerator, bool inAsync, bool inStaticBlock, out string code, out string message, out bool awaitAsIdentifier)
    {
        awaitAsIdentifier = false;
        code = "";
        message = "";
        if (escaped && Keywords.IsReserved(name))
        {
            code = "escaped-keyword";
            message = Messages.EscapedKeyword;
            return false;
        }

        switch (name)
        {
            case "yield":
                if (strict)
                {
                    code = "strict-reserved-word";
                    message = Messages.UnexpectedStrictReserved;
                    return false;
                }

                if (inGenerator)
                {
                    code = "unexpected-identifier";
                    message = "Unexpected identifier 'yield'";
                    return false;
                }

                break;
            case "await":
                if (module || inAsync || inStaticBlock)
                {
                    code = "reserved-word";
                    message = Messages.UnexpectedReserved;
                    return false;
                }

                awaitAsIdentifier = true;
                break;
            case "implements" or "interface" or "let" or "package" or "private" or "protected" or "public" or "static":
                if (strict)
                {
                    code = "strict-reserved-word";
                    message = Messages.UnexpectedStrictReserved;
                    return false;
                }

                break;
        }

        return true;
    }
}

/// <summary>The early errors on a function's parameter list (ECMA-262 15.2.1, 15.3.1 and the like), shared by the parser and the tree analyzer.</summary>
internal static class ParameterRules
{
    /// <summary>Collects the identifiers a pattern binds (ECMA-262 8.2.1 BoundNames), in source order.</summary>
    internal static void CollectBound(Node n, List<Identifier> into)
    {
        // Patterns nest as deeply as the source does, so what is still to visit is kept in a list, not on the host stack.
        List<Node>? pending = null;
        while (true)
        {
            switch (n)
            {
                case Identifier id:
                    if (id.Name.Length > 0)
                    {
                        into.Add(id);
                    }

                    break;
                case AssignmentPattern ap:
                    n = ap.Left;
                    continue;
                case RestElement re:
                    n = re.Argument;
                    continue;
                case ArrayPattern arr:
                    pending ??= [];
                    for (int i = arr.Elements.Count - 1; i >= 0; i--)
                    {
                        if (arr.Elements[i] is { } e)
                        {
                            pending.Add(e);
                        }
                    }

                    break;
                case ObjectPattern obj:
                    pending ??= [];
                    for (int i = obj.Properties.Count - 1; i >= 0; i--)
                    {
                        pending.Add(obj.Properties[i] is Property prop ? prop.Value : obj.Properties[i]);
                    }

                    break;
            }

            if (pending is not { Count: > 0 })
            {
                return;
            }

            n = pending[^1];
            pending.RemoveAt(pending.Count - 1);
        }
    }

    // 15.2.1 / 15.3.1 / 15.4.1 etc.: early errors that depend on the final strictness of the body.
    internal static void Check(int firstParameterStart, List<Identifier> bound, bool simple, bool allowDuplicates, bool viaDirective, bool useStrict, bool strictNow, Identifier? functionName, int useStrictStart, IEarlyErrorSink sink)
    {
        if (useStrict && !simple)
        {
            int p = useStrictStart >= 0 ? useStrictStart : firstParameterStart;
            sink.EarlyError("use-strict-non-simple", Messages.UseStrictNonSimple, p, p + 12);
        }

        if (!allowDuplicates && bound.Count > 1)
        {
            if (bound.Count <= 8)
            {
                for (int i = 1; i < bound.Count; i++)
                {
                    for (int j = 0; j < i; j++)
                    {
                        if (bound[i].Name == bound[j].Name)
                        {
                            sink.EarlyError("duplicate-parameter", Messages.DuplicateParameter, bound[i].Start, bound[i].End);
                            j = i;
                        }
                    }
                }
            }
            else
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (Identifier id in bound)
                {
                    if (!seen.Add(id.Name))
                    {
                        sink.EarlyError("duplicate-parameter", Messages.DuplicateParameter, id.Start, id.End);
                    }
                }
            }
        }

        if (viaDirective && strictNow)
        {
            // The parameter names and function name were accepted while the code was still sloppy.
            foreach (Identifier id in bound)
            {
                CheckStrictBindingName(id, sink);
            }

            if (functionName is not null)
            {
                CheckStrictBindingName(functionName, sink);
            }
        }
    }

    private static void CheckStrictBindingName(Identifier id, IEarlyErrorSink sink)
    {
        if (id.Name is "eval" or "arguments")
        {
            sink.EarlyError("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, id.Start, id.End);
        }
        else if (Keywords.IsStrictReserved(id.Name))
        {
            sink.EarlyError("strict-reserved-word", Messages.UnexpectedStrictReserved, id.Start, id.End);
        }
    }
}
