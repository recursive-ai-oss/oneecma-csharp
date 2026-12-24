using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

// What a function expression or arrow function still knows about the variables around it: what was narrowed stays narrowed when nothing assigns the variable afterwards.
internal sealed partial class ModuleChecker
{
    private Dictionary<string, List<(int Position, Node? Function)>>? _reassignments;
    private readonly List<Node> _functions = [];
    private readonly Dictionary<Sym, int> _settledAfter = [];
    private readonly Dictionary<Node, HashSet<string>> _namesIn = new(ReferenceEqualityComparer.Instance);

    private void KeepNarrowings(Ctx outer, Flow inner, Node closure)
    {
        if (closure is not (ArrowFunction or FunctionExpression))
        {
            return;
        }

        // asked by the names the function reads, not by everything narrowed around it, which can be a great many
        foreach (var name in NamesIn(closure))
        {
            if (outer.Scope.LookupValue(name)?.Resolved() is { } sym && SymKey(sym) is var key && outer.Flow.Narrowed.TryGetValue(key, out var type)
                && !inner.Narrowed.TryGetValue(key, out _) && IsSettledBefore(sym, closure.Span.Start))
            {
                inner.Narrowed[key] = type;
            }
        }
    }

    private HashSet<string> NamesIn(Node closure)
    {
        if (_namesIn.TryGetValue(closure, out var names))
        {
            return names;
        }

        names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Node>();
        pending.Push(closure);
        while (pending.TryPop(out var node))
        {
            CheckCancellation.Poll();
            if (node is Identifier id)
            {
                names.Add(id.Name);
            }

            SyntaxWalk.ForEachChild(node, pending.Push);
        }

        _namesIn[closure] = names;
        return names;
    }

    /// <summary>Whether every assignment to <paramref name="sym"/> comes before <paramref name="position"/>, in the function that declares it.</summary>
    private bool IsSettledBefore(Sym sym, int position)
    {
        if (sym.Kind is not (SymKind.Variable or SymKind.Parameter) || !ReferenceEquals(sym.Owner, this) || sym.Auto != AutoKind.None)
        {
            return false;
        }

        // worked out once for each variable: a file can hold very many assignments and very many functions
        if (!_settledAfter.TryGetValue(sym, out int last))
        {
            _settledAfter[sym] = last = LastOwnAssignment(sym);
        }

        return last < position;
    }

    // the position of the last assignment in the declaring function; past every position when another function assigns too
    private int LastOwnAssignment(Sym sym)
    {
        var assigned = _reassignments ??= CollectReassignments();
        if (!assigned.TryGetValue(sym.Name, out var places))
        {
            return -1;
        }

        int last = -1;
        var home = InnermostFunction(sym.Span.Start);
        foreach (var (at, function) in places)
        {
            CheckCancellation.Poll();
            if (home is null || at >= home.Span.Start && at < home.Span.End)
            {
                last = ReferenceEquals(function, home) ? Math.Max(last, at) : int.MaxValue;
            }

            if (last == int.MaxValue)
            {
                break;
            }
        }

        return last;
    }

    private Node? InnermostFunction(int position)
    {
        Node? best = null;
        foreach (var f in _functions)
        {
            if (f.Span.Start <= position && position < f.Span.End && (best is null || f.Span.Start >= best.Span.Start))
            {
                best = f;
            }
        }

        return best;
    }

    // By name: a shadowing variable that is assigned only costs a narrowing.
    private Dictionary<string, List<(int, Node?)>> CollectReassignments()
    {
        var found = new Dictionary<string, List<(int, Node?)>>(StringComparer.Ordinal);
        var pending = new Stack<(Node Node, Node? Function)>();
        foreach (var s in File.Statements)
        {
            pending.Push((s, null));
        }

        while (pending.TryPop(out var next))
        {
            CheckCancellation.Poll();
            var (node, function) = next;
            if (node is IFunctionLike)
            {
                function = node;
                _functions.Add(node);
            }

            var target = node switch
            {
                AssignmentExpression a => a.Left,
                UpdateExpression u => u.Operand,
                ForInStatement { Left: Expression left } => left,
                ForOfStatement { Left: Expression left } => left,
                _ => null,
            };
            if (target is not null)
            {
                var names = new HashSet<string>();
                RootNames(target, names, membersToo: false);
                foreach (var name in names)
                {
                    if (!found.TryGetValue(name, out var places))
                    {
                        found[name] = places = [];
                    }

                    places.Add((node.Span.Start, function));
                }
            }

            var inside = function;
            SyntaxWalk.ForEachChild(node, child => pending.Push((child, inside)));
        }

        return found;
    }
}

// A function that only tests one of its parameters is a type guard, without saying so.
internal sealed partial class ModuleChecker
{
    private void InferPredicate(FnInfo info, IReadOnlyList<Parameter> parameters, Expression condition, TypeSymbol result)
    {
        var declared = info.Sig.Parameters;
        // a very long condition is left alone: what it narrows costs more to work out than a guard is worth
        if (condition.Span.End - condition.Span.Start > 1000 || info.ReturnAnnotated || info.Sig.Predicate is not null || declared.Count != parameters.Count || result.Kind == TypeKind.Any || result.IsError
            || !Store.IsAssignable(result, Store.Boolean))
        {
            return;
        }

        var start = _ctx.Flow;
        for (int i = 0; i < parameters.Count; i++)
        {
            var type = declared[i].Type;
            if (parameters[i] is not { Name: Identifier name, IsRest: false } || type.Kind == TypeKind.Any || ReferenceEquals(type, Store.Boolean)
                || CurrentScope.LookupValue(name.Name)?.Resolved() is not { } symbol || (_reassignments ??= CollectReassignments()).ContainsKey(name.Name))
            {
                continue;
            }

            var tested = Speculate(() =>
            {
                var holds = TypeUnder(NarrowCondition(condition, true, start), name);
                if (ReferenceEquals(holds, type) || holds.Kind == TypeKind.Never || holds.IsError)
                {
                    return null;
                }

                // it is a guard only if `false` rules the type out: given one, the condition cannot have failed
                var given = WithNarrowed(start, name, holds);
                return TypeUnder(NarrowCondition(condition, false, given), name).Kind == TypeKind.Never ? holds : null;
            });
            if (tested is not null)
            {
                info.Sig.Predicate = new TypePredicateInfo { ParameterIndex = i, Type = tested };
                return;
            }
        }
    }
}
