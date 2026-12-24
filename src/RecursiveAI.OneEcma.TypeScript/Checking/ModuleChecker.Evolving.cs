using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// Variables whose type comes from what is assigned to them: <c>let x;</c>, <c>let x = null</c> and <c>const a = []</c>. Their declared type is open, and the flow
/// carries the type at each point. Where the flow cannot say (some loop and closure positions) a read is <c>any</c> rather than a wrong type.
/// </summary>
internal sealed partial class ModuleChecker
{
    /// <summary>References that only grow or measure an array (`a.push`, `a.length`, `a[i] = v`), which do not need the element type to be known yet.</summary>
    private readonly HashSet<Node> _arrayOperands = [];

    /// <summary>Reads of such variables from nested functions, judged once every assignment has been seen.</summary>
    private readonly List<(Sym Sym, Identifier Ref)> _capturedReads = [];

    private List<Flow> _continueFlows = [];

    private static bool IsNullLiteralOrUndefined(Expression e) =>
        e is LiteralExpression { Kind: LiteralKind.Null } || e is Identifier { Name: "undefined" };

    private static AutoKind AutoKindOf(VariableDeclarator d, VariableKind kind)
    {
        if (d.Type is not null || d.Name is not Identifier)
        {
            return AutoKind.None;
        }

        if (d.Initializer is ArrayLiteral { Elements.Count: 0 })
        {
            return AutoKind.Array;
        }

        return kind is VariableKind.Var or VariableKind.Let && (d.Initializer is null || IsNullLiteralOrUndefined(d.Initializer)) ? AutoKind.Value : AutoKind.None;
    }

    private TypeSymbol EmptyEvolvingArray => Store.ArrayOf(Store.Never);

    private static bool IsEmptyEvolvingArray(TypeSymbol t) => t.IsArrayLike && t.ArrayElementType?.Kind == TypeKind.Never;

    /// <summary>Sets the flow type of an evolving variable where its declaration runs.</summary>
    private void DeclareEvolving(Sym sym, VariableDeclarator d)
    {
        var start = sym.Auto == AutoKind.Array ? EmptyEvolvingArray
            : d.Initializer is LiteralExpression { Kind: LiteralKind.Null } ? Store.Null
            : Store.Undefined;
        string key = SymKey(sym);
        _ctx.Flow.Evolving.Add(key);
        _ctx.Flow.Narrowed[key] = start;
    }

    private void AssignEvolving(Sym sym, TypeSymbol value, Node rhs)
    {
        if (!Speculating)
        {
            sym.Resolved().AssignedInClosure |= IsCaptured(sym);
            sym.Resolved().LastAssignment = Math.Max(sym.Resolved().LastAssignment, rhs.Span.Start);
        }

        string key = SymKey(sym);
        _ctx.Flow.Evolving.Add(key);
        _ctx.Flow.Narrowed[key] = rhs is ArrayLiteral { Elements.Count: 0 } ? EmptyEvolvingArray : Store.Regular2(Store.Widen(value));
    }

    /// <summary>The reference is in a function nested inside the one that declares the variable.</summary>
    private bool IsCaptured(Sym sym)
    {
        bool left = false;
        for (var s = CurrentScope; s is not null; s = s.Parent)
        {
            if (s.Symbols.TryGetValue(sym.Name, out var found) && ReferenceEquals(found, sym))
            {
                return left;
            }

            left |= s.IsFunction;
        }

        return left;
    }

    private TypeSymbol ReadEvolving(Sym sym, Identifier id)
    {
        var r = sym.Resolved();
        bool operand = _arrayOperands.Contains(id);
        var anyArray = Store.ArrayOf(Store.Any);
        if (_ctx.Flow.Narrowed.TryGetValue(SymKey(sym), out var t))
        {
            if (operand && t.IsArrayLike)
            {
                return anyArray;
            }

            if (IsEmptyEvolvingArray(t) && r.Auto == AutoKind.Array)
            {
                ReportImplicitAny(r, id, "any[]");
                return anyArray;
            }

            // a callback may have assigned it; "still undefined" is then not something the flow can claim
            return r.AssignedInClosure && RemoveNullish(t).Kind == TypeKind.Never ? Store.Any : t;
        }

        if (!operand && !Speculating && IsCaptured(sym))
        {
            _capturedReads.Add((r, id));
        }

        return r.Auto == AutoKind.Array ? anyArray : Store.Any;
    }

    private void ReportCapturedReads()
    {
        foreach (var (sym, id) in _capturedReads)
        {
            // an array grows in place, so a function can never tell what it holds; a variable is known once nothing assigns it any more
            if (sym.Auto == AutoKind.Array)
            {
                ReportImplicitAny(sym, id, "any[]");
            }
            else if (sym.AssignedInClosure || sym.LastAssignment > id.Span.Start)
            {
                ReportImplicitAny(sym, id, "any");
            }
        }

        _capturedReads.Clear();
    }

    private void ReportImplicitAny(Sym sym, Identifier id, string type)
    {
        if (Speculating)
        {
            return;
        }

        if (sym.Decl is VariableDeclarator d && !sym.ImplicitAnyReported)
        {
            sym.ImplicitAnyReported = true;
            Err("TS7034", $"Variable '{sym.Name}' implicitly has type '{type}' in some locations where its type cannot be determined.", d.Name.Span);
        }

        Err("TS7005", $"Variable '{sym.Name}' implicitly has an '{type}' type.", id);
    }

    /// <summary>`a.push(x)`, `a.unshift(x)` and `a[i] = x` add to what an evolving array holds.</summary>
    private void GrowEvolvingArray(Expression target, IEnumerable<TypeSymbol> added)
    {
        if (Speculating || Unparen(target) is not Identifier id || CurrentScope.LookupValue(id.Name) is not { } sym || sym.Resolved().Auto == AutoKind.None)
        {
            return;
        }

        string key = SymKey(sym);
        var elements = new List<TypeSymbol>();
        if (_ctx.Flow.Narrowed.TryGetValue(key, out var current))
        {
            foreach (var c in Store.Constituents(current))
            {
                if (!c.IsArrayLike || c.ArrayElementType is not { } e)
                {
                    return;
                }

                elements.Add(e);
            }
        }

        elements.AddRange(added.Select(a => Store.Regular2(Store.Widen(a))));
        _ctx.Flow.Evolving.Add(key);
        _ctx.Flow.Assigned.Add(key);
        _ctx.Flow.Narrowed[key] = Store.ArrayOf(Store.Union(elements));
        NoteAssignedInTry(key);
    }

    // ---------- loops ----------

    private sealed record LoopEntry(List<(string Key, TypeSymbol Type)> Types, List<Flow> OuterContinues, HashSet<string> Emptied);

    /// <summary>Call before a loop's assignments are forgotten.</summary>
    private LoopEntry EnterLoop(Node loop)
    {
        var types = new List<(string, TypeSymbol)>();
        foreach (var key in _ctx.Flow.Evolving)
        {
            if (_ctx.Flow.Narrowed.TryGetValue(key, out var t))
            {
                types.Add((key, t));
            }
        }

        // an array the loop adds to may hold elements on any later pass, so reading it in the loop is not reading an empty one
        var grown = GrownIn(loop);
        var emptied = new HashSet<string>();
        foreach (var name in grown)
        {
            if (CurrentScope.LookupValue(name) is { } sym && sym.Resolved().Auto != AutoKind.None
                && _ctx.Flow.Narrowed.TryGetValue(SymKey(sym), out var t) && IsEmptyEvolvingArray(t))
            {
                _ctx.Flow.Narrowed.Remove(SymKey(sym));
                emptied.Add(SymKey(sym));
            }
        }

        var entry = new LoopEntry(types, _continueFlows, emptied);
        _continueFlows = [];
        return entry;
    }

    // kept for each loop, as the assigned names are
    private readonly Dictionary<Node, HashSet<string>> _grownIn = new(ReferenceEqualityComparer.Instance);

    private HashSet<string> GrownIn(Node loop)
    {
        if (!_grownIn.TryGetValue(loop, out var names))
        {
            names = [];
            CollectGrown(loop, names);
            _grownIn[loop] = names;
        }

        return names;
    }

    private void CollectGrown(Node n, HashSet<string> names)
    {
        DeepSource.Check();
        var target = n switch
        {
            CallExpression { Callee: MemberExpression { Property: Identifier { Name: "push" or "unshift" } } m } => m.Object,
            AssignmentExpression { Left: ElementAccessExpression e } => e.Object,
            _ => null,
        };
        if (target is Identifier id)
        {
            names.Add(id.Name);
        }

        SyntaxWalk.ForEachChild(n, child =>
        {
            if (child is WhileStatement or DoWhileStatement or ForStatement or ForInStatement or ForOfStatement)
            {
                names.UnionWith(GrownIn(child));
            }
            else
            {
                CollectGrown(child, names);
            }
        });
    }

    /// <summary>After a loop a variable holds what it held on entry or what any way through the body left in it.</summary>
    private void LeaveLoop(LoopEntry entry, Flow exit, Flow? bodyEnd)
    {
        foreach (var (key, before) in entry.Types)
        {
            var t = before;
            foreach (var f in _continueFlows.Append(exit).Concat(bodyEnd is { Unreachable: false } ? [bodyEnd] : []))
            {
                if (f.Narrowed.TryGetValue(key, out var u))
                {
                    t = Flow.Merge(t, u, Store);
                }
            }

            if (IsEmptyEvolvingArray(t) && entry.Emptied.Contains(key))
            {
                exit.Narrowed.Remove(key);
            }
            else
            {
                exit.Narrowed[key] = t;
            }
        }

        _continueFlows = entry.OuterContinues;
    }
}
