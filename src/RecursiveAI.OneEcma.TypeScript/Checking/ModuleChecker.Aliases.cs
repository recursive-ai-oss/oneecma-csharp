using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// Narrowing through names: a <c>const</c> that holds a condition narrows like the condition itself, and a <c>const</c> destructured from an object
/// stays tied to it, so testing one destructured discriminant narrows the object and the other names taken from it.
/// </summary>
internal sealed partial class ModuleChecker
{
    private int _aliasDepth;

    /// <summary>Aliases followed for the condition at hand: aliases made of aliases would otherwise multiply.</summary>
    private int _aliasExpansions;

    private TypeSymbol? _truthyUnknown;

    /// <summary>What <c>unknown</c> is once known to be neither null nor undefined.</summary>
    private TypeSymbol TruthyUnknown => _truthyUnknown ??= Store.NewObject([], [], [], null, null, []);

    private static void RecordAlias(Sym sym, VariableDeclarator declarator, string? key)
    {
        if (!sym.IsConst || declarator.Type is not null || declarator.Initializer is not { } init)
        {
            return;
        }

        if (key is not null)
        {
            sym.SourceObject = init;
            sym.SourceKey = key;
        }
        else if (declarator.Name is Identifier && init is BinaryExpression or UnaryExpression or CallExpression or MemberExpression or Identifier or ParenthesizedExpression)
        {
            sym.Condition = init;
        }
    }

    /// <summary>
    /// Names destructured from something that cannot be named again (a parameter, a call) get a hidden constant holding the whole value, so that
    /// testing one name narrows the others just as it does for names taken from a variable.
    /// </summary>
    private void TieToSource(ObjectBindingPattern pattern, Func<TypeSymbol> typeOf, Scope scope)
    {
        // a space keeps the name apart from anything source text can declare
        string hidden = "destructured from " + pattern.Span.Start;
        var sym = Declare(scope, hidden, SymKind.Variable, pattern);
        sym.HasValue = true;
        sym.IsConst = true;
        sym.ValueThunk = typeOf;
        var source = new Identifier { Name = hidden, Span = pattern.Span };
        foreach (var element in pattern.Elements)
        {
            string? key = element.PropertyName switch { null => (element.Name as Identifier)?.Name, Identifier pi => pi.Name, LiteralExpression le => le.Value, _ => null };
            if (key is not null && !element.IsRest && element.Initializer is null && element.Name is Identifier bound
                && scope.LookupAny(bound.Name) is { } boundSym)
            {
                boundSym.SourceObject = source;
                boundSym.SourceKey = key;
            }
        }
    }

    private Sym? AliasSym(Expression e) => Unparen(e) is Identifier id ? CurrentScope.LookupValue(id.Name)?.Resolved() : null;

    /// <summary>Whether what was learned from <paramref name="e"/> when the alias was declared still holds: nothing reassigns its root.</summary>
    private bool IsStableRoot(Expression e)
    {
        while (true)
        {
            switch (e)
            {
                case Identifier id:
                    return CurrentScope.LookupValue(id.Name)?.Resolved() is { } s && (s.IsConst || s.LastAssignment == 0);
                case MemberExpression m: e = m.Object; break;
                case ElementAccessExpression a: e = a.Object; break;
                case ParenthesizedExpression p: e = p.Expression; break;
                case NonNullExpression n: e = n.Expression; break;
                case ThisExpression: return true;
                default: return false;
            }
        }
    }

    /// <summary>Whether no variable named in the condition is ever reassigned.</summary>
    private bool IsStable(Node condition)
    {
        // a loop, not recursion: a condition can be a chain as long as the source
        var pending = new Stack<Node>();
        pending.Push(condition);
        while (pending.TryPop(out var node))
        {
            if (node is Identifier id && CurrentScope.LookupValue(id.Name)?.Resolved() is { IsConst: false, LastAssignment: > 0 })
            {
                return false;
            }

            SyntaxWalk.ForEachChild(node, pending.Push);
        }

        return true;
    }

    /// <summary>The <c>object.key</c> a destructured name stands for, when it can still narrow the object.</summary>
    private MemberExpression? SourceMember(Expression e) =>
        AliasSym(e) is { SourceObject: { } source, SourceKey: { } key } && IsStableRoot(source)
            ? new MemberExpression { Object = source, Property = new Identifier { Name = key, Span = e.Span }, Span = e.Span }
            : null;

    private Flow NarrowAliasedCondition(Expression e, bool truthy, Flow flow)
    {
        if (_aliasDepth == 0)
        {
            _aliasExpansions = 0;
        }

        if (_aliasDepth >= 5 || _aliasExpansions >= 64 || AliasSym(e) is not { Condition: { } condition } || !IsStable(condition))
        {
            return flow;
        }

        _aliasDepth++;
        _aliasExpansions++;
        try
        {
            return NarrowCondition(condition, truthy, flow);
        }
        finally
        {
            _aliasDepth--;
        }
    }

    /// <summary><c>if (result.ok)</c> narrows <c>result</c> when <c>ok</c> tells its members apart.</summary>
    private Flow NarrowTruthyDiscriminant(Expression e, bool truthy, Flow flow)
    {
        if (Unparen(e) is not MemberExpression { Property: Identifier property } member || RefKey(member.Object) is null)
        {
            return flow;
        }

        var whole = TypeUnder(flow, member.Object);
        if (whole.Kind != TypeKind.Union)
        {
            return flow;
        }

        var parts = Store.Constituents(whole);
        var types = parts.Select(c => Store.FindProperty(c, property.Name) is { } p ? p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type : null).ToList();
        if (!types.Any(t => t is not null && Store.Constituents(t).All(IsUnitLiteral)))
        {
            return flow;
        }

        var kept = parts.Where((_, i) => types[i] is not { } t || (truthy ? TruthyPart(t) : FalsyPart(t)).Kind != TypeKind.Never).ToList();
        return kept.Count == 0 || kept.Count == parts.Count ? flow : WithNarrowed(flow, member.Object, Store.Union(kept));
    }

    /// <summary>The type of a destructured name, taken from its object when a condition has narrowed that.</summary>
    private TypeSymbol? NarrowedThroughSource(Sym sym)
    {
        var s = sym.Resolved();
        if (s.SourceObject is not { } source || s.SourceKey is not { } key || RefKey(source) is not { } reference
            || !_ctx.Flow.Narrowed.TryGetValue(reference, out var whole))
        {
            return null;
        }

        var types = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(whole))
        {
            if (Store.FindProperty(c, key) is not { } p)
            {
                return null;
            }

            types.Add(p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type);
        }

        return types.Count == 0 ? null : Store.Union(types);
    }

    /// <summary>An equality that rules out undefined on an optional chain proves the chain was not cut short.</summary>
    private Flow NarrowChainByEquality(Expression side, Expression other, bool assumeEq, Flow flow)
    {
        var target = side is UnaryExpression { Operator: "typeof" } t ? Unparen(t.Operand) : side;
        if (target is not (MemberExpression or ElementAccessExpression or CallExpression))
        {
            return flow;
        }

        bool proves;
        if (side is UnaryExpression)
        {
            proves = other is LiteralExpression { Value: var tag } && (tag == "undefined") != assumeEq;
        }
        else if (IsNullishLiteral(other, out _))
        {
            proves = !assumeEq;
        }
        else
        {
            proves = assumeEq && Store.Constituents(TypeUnder(flow, other)).All(c => c.Kind is not (TypeKind.Undefined or TypeKind.Null or TypeKind.Any or TypeKind.Unknown or TypeKind.Void));
        }

        return proves ? NarrowOptionalChainBase(target, flow) : flow;
    }
}
