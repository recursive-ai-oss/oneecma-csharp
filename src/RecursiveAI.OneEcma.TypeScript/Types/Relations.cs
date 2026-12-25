using System.Globalization;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

internal sealed partial class TypeStore
{
    private sealed class RelCtx
    {
        public readonly HashSet<(int, int)> Stack = [];
        public readonly Dictionary<(object, object), int> Expanding = [];
        public string? Reason;
        public int Depth;
    }

    private readonly Dictionary<(int, int, bool), bool> _relCache = [];

    /// <summary>
    /// Hard cap on relation steps for one top-level question (assignable / comparable). Instantiating generic signatures creates fresh types at every level, so the
    /// recursion guard by type id can miss a cycle and the work grows without bound; the cap turns that into a diagnostic (OETS0004) instead of a hang and an out-of-memory host.
    /// Real programs stay orders of magnitude below it.
    /// </summary>
    internal const int RelationStepLimit = 200_000;

    private int _relSteps;
    private int _relEntry;

    /// <summary>Runs one top-level relation question under the step budget; nested questions share the outer budget.</summary>
    private T WithRelationBudget<T>(Func<T> f)
    {
        if (_relEntry == 0)
        {
            _relSteps = 0;
        }
        else if (_relEntry >= RelationNestingLimit)
        {
            throw RelationBudgetException.Nested(RelationNestingLimit);
        }

        _relEntry++;
        try { return f(); }
        finally { _relEntry--; }
    }

    // Comparing a generic signature asks whether what was inferred satisfies its constraint, which is a question of its own
    // with its own depth. A constraint that leads back to the signature asks without end, and the thousands of stack frames it
    // would take to run out of stack also take seconds to unwind, past any deadline.
    private const int RelationNestingLimit = 100;

    // what was found related may rest on a type that was only half there
    internal void ForgetRelations() => _relCache.Clear();

    /// <summary>Whether a value of type <paramref name="source"/> can be assigned to <paramref name="target"/>.</summary>
    public bool IsAssignable(TypeSymbol source, TypeSymbol target) => IsAssignable(source, target, out _);

    /// <summary>Structural assignability (strict null checks on). <paramref name="reason"/> explains the first mismatch, TS-style.</summary>
    public bool IsAssignable(TypeSymbol source, TypeSymbol target, out string? reason)
    {
        reason = null;
        if (ReferenceEquals(source, target) || source.IsError || target.IsError)
        {
            return true;
        }

        var key = (source.Id, target.Id, false);
        if (_relCache.TryGetValue(key, out bool cached) && (cached || false))
        {
            return true;
        }

        var c = new RelCtx();
        bool r = WithRelationBudget(() => Rel(source, target, c, false));
        if (r)
        {
            _relCache[key] = true;
        }
        else
        {
            reason = c.Reason;
        }

        return r;
    }

    /// <summary>Whether two types overlap enough to be compared with `===` or asserted with `as` (either direction assignable).</summary>
    public bool IsComparable(TypeSymbol a, TypeSymbol b)
    {
        if (a.IsError || b.IsError || a.Kind is TypeKind.Any or TypeKind.Unknown || b.Kind is TypeKind.Any or TypeKind.Unknown)
        {
            return true;
        }

        return WithRelationBudget(() =>
        {
            foreach (var x in Constituents(a))
            {
                foreach (var y in Constituents(b))
                {
                    var rx = Regular(x);
                    var ry = Regular(y);
                    if (new RelCtx() is var c1 && Rel(rx, ry, c1, true) || new RelCtx() is var c2 && Rel(ry, rx, c2, true))
                    {
                        return true;
                    }
                }
            }

            return false;
        });
    }

    /// <summary>
    /// Whether <c>===</c>, <c>switch</c> or <c>as</c> may set the two side by side: they are comparable, or one is a type parameter (or
    /// a property read through one) that nothing bounds, which could turn out to be the other.
    /// </summary>
    public bool MayOverlap(TypeSymbol a, TypeSymbol b) => IsComparable(a, b) || Unbounded(a, b) || Unbounded(b, a);

    // two type parameters are never taken to be each other
    private bool Unbounded(TypeSymbol open, TypeSymbol other) =>
        Constituents(open).Any(x => IsUnbounded(x, 0)) && Constituents(other).Any(y => y.Kind != TypeKind.TypeParameter);

    private bool IsUnbounded(TypeSymbol t, int depth)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (depth > 8)
        {
            return false;
        }

        if (t.Kind is TypeKind.Unknown or TypeKind.Any)
        {
            return true;
        }

        if (t.Kind == TypeKind.TypeParameter)
        {
            return t.Constraint is not { } bound || IsUnbounded(bound, depth + 1);
        }

        if (t.Kind != TypeKind.IndexedAccess)
        {
            return false;
        }

        // `Partial<T>[K]` and the like read what the template says
        if (t.Operand is { Kind: TypeKind.Mapped, Mapped: { NameType: null } mapped })
        {
            var read = Substitute(mapped.Template, new TypeMapper([mapped.Parameter], [t.Index!]));
            return Constituents(read).Any(x => IsUnbounded(x, depth + 1));
        }

        if (IsUnbounded(t.Operand!, depth + 1))
        {
            return true;
        }

        // whichever key is meant, a constraint does not say what the keys it does not name hold
        var holder = BaseConstraint(t.Operand!) ?? t.Operand!;
        bool anyKey = t.Index!.Kind == TypeKind.KeyOf || t.Index is { Kind: TypeKind.TypeParameter, Constraint.Kind: TypeKind.KeyOf };
        return anyKey && (holder.StringIndex is not { } index || index.ValueType.Kind is TypeKind.Unknown or TypeKind.Any);
    }

    private bool Rel(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (ReferenceEquals(s, t) || s.IsError || t.IsError)
        {
            return true;
        }

        if (c.Depth > 40)
        {
            return true;
        }

        if (++_relSteps > RelationStepLimit)
        {
            throw new RelationBudgetException(s.ToString(), t.ToString());
        }

        var key = (s.Id, t.Id);
        if (c.Depth > 0 && !c.Stack.Add(key))
        {
            return true; // recursive type: assume related while it is being checked
        }

        // `Array<T>` has methods returning `Array<T[]>`, which has methods returning `Array<T[][]>`: a pair of declarations that keeps
        // recurring with new types is assumed related, as a repeated pair of types is
        // an open instantiation of a conditional type unfolds without end against any one type, so that type need not recur itself
        var rs = Recursion(s) ?? (t.ConditionalRoot is null ? null : s);
        var rt = Recursion(t) ?? (s.ConditionalRoot is null ? null : t);
        (object, object)? generic = rs is not null && rt is not null ? (rs, rt) : null;
        if (generic is { } g)
        {
            int seen = c.Expanding.GetValueOrDefault(g);
            if (seen >= ExpansionLimit)
            {
                c.Stack.Remove(key);
                return true;
            }

            c.Expanding[g] = seen + 1;
        }

        c.Depth++;
        try
        {
            bool r = RelCore(s, t, c, cmp);
            if (!r && c.Reason is null)
            {
                c.Reason = $"Type '{s}' is not assignable to type '{t}'.";
            }

            return r;
        }
        finally
        {
            c.Depth--;
            c.Stack.Remove(key);
            if (generic is { } done)
            {
                c.Expanding[done]--;
            }
        }
    }

    private const int ExpansionLimit = 3;

    /// <summary>What an instantiation was made from, or null for a type that is not one.</summary>
    private static object? Recursion(TypeSymbol t) => (object?)t.Target ?? t.Origin ?? t.ConditionalRoot ?? (object?)t.AliasInstantiate?.Target;

    // A generic signature makes new types each time it is instantiated, so what has already unfolded has to stay known or relating
    // its methods does not end. A plain signature starts afresh.
    private static RelCtx Parameter(RelCtx c, SignatureSymbol source) =>
        source.TypeParameters.Count > 0 ? Fork(c) : new RelCtx { Depth = c.Depth };

    /// <summary>A context for one alternative: its failure must not leave a reason or an assumption behind.</summary>
    private static RelCtx Fork(RelCtx c)
    {
        var sub = new RelCtx { Depth = c.Depth };
        sub.Stack.UnionWith(c.Stack);
        foreach (var (k, v) in c.Expanding)
        {
            sub.Expanding[k] = v;
        }

        return sub;
    }

    private static bool IsObjectKind(TypeKind k) => k is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Tuple;

    private bool RelCore(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        if (s.IsFresh && s.Kind != TypeKind.EnumMember)
        {
            s = Regular(s);
            if (ReferenceEquals(s, t))
            {
                return true;
            }
        }

        if (t.Kind is TypeKind.Any or TypeKind.Unknown)
        {
            return true;
        }

        if (s.Kind == TypeKind.Any)
        {
            return t.Kind != TypeKind.Never;
        }

        if (s.Kind == TypeKind.Never)
        {
            return true;
        }

        if (s.Kind == TypeKind.Unknown)
        {
            return cmp;
        }

        if (t.Kind == TypeKind.Never)
        {
            return false;
        }

        // unions and enums on the source side
        if (s.Kind == TypeKind.Union || (s.Kind == TypeKind.Enum && s.Types.Count > 0))
        {
            if (t.Kind == TypeKind.Enum && ReferenceEquals(s, t))
            {
                return true;
            }

            foreach (var m in s.Types)
            {
                bool ok = Rel(m, t, c, cmp);
                if (cmp)
                {
                    if (ok)
                    {
                        return true;
                    }
                }
                else if (!ok)
                {
                    return false;
                }
            }

            return !cmp;
        }

        if (t.Kind == TypeKind.Union)
        {
            foreach (var m in t.Types)
            {
                if (Rel(s, m, Fork(c), cmp))
                {
                    return true;
                }
            }

            // no single member takes it, but what a generic source stands for may be covered by the whole union
            return s.Kind switch
            {
                TypeKind.TypeParameter => s.Constraint is { } uc && Rel(uc, t, c, cmp),
                TypeKind.KeyOf or TypeKind.IndexedAccess => BaseConstraint(s) is { } ub && Rel(ub, t, c, cmp),
                TypeKind.Conditional => ConditionalSource(s, t, c, cmp),
                _ => false,
            };
        }

        if (t.Kind == TypeKind.Intersection)
        {
            foreach (var m in t.Types)
            {
                if (!Rel(s, m, c, cmp))
                {
                    return false;
                }
            }

            return true;
        }

        if (s.Kind == TypeKind.Intersection)
        {
            foreach (var m in s.Types)
            {
                if (Rel(m, t, Fork(c), cmp))
                {
                    return true;
                }
            }

            if (IsObjectKind(t.Kind) || t.Kind == TypeKind.NonPrimitive)
            {
                return Structural(s, t, c, cmp);
            }

            return false;
        }

        // type parameters and deferred types
        if (t.Kind is TypeKind.KeyOf or TypeKind.IndexedAccess or TypeKind.Conditional or TypeKind.Mapped or TypeKind.Tuple
            && GenericTarget(s, t, Fork(c), cmp))
        {
            return true;
        }

        if (s.Kind == TypeKind.TypeParameter)
        {
            if (t.Kind == TypeKind.TypeParameter && t.IsThisType && s.IsThisType)
            {
                return true;
            }

            return s.Constraint is { } sc && Rel(sc, t, c, cmp);
        }

        if (s.Kind is TypeKind.KeyOf or TypeKind.IndexedAccess)
        {
            var bc = BaseConstraint(s);
            return bc is not null && Rel(bc, t, c, cmp);
        }

        if (s.Kind == TypeKind.Conditional)
        {
            return ConditionalSource(s, t, c, cmp);
        }

        if (s.Kind == TypeKind.Mapped)
        {
            return MappedSourceRel(s, t, c, cmp);
        }

        if (s.Kind == TypeKind.Tuple && s.TupleElements is [{ IsVariadic: true }] && !IsObjectKind(t.Kind))
        {
            return Rel(s.Types[0], t, c, cmp);
        }

        if (t.Kind is TypeKind.TypeParameter or TypeKind.KeyOf or TypeKind.IndexedAccess or TypeKind.Conditional or TypeKind.Mapped)
        {
            if (cmp && t.Kind == TypeKind.TypeParameter && t.Constraint is { } tc)
            {
                return Rel(s, tc, c, cmp);
            }

            return false;
        }

        if (s.Kind == TypeKind.TemplateLiteral && t.Kind == TypeKind.StringLiteral)
        {
            return cmp && MatchesTemplate(t, s);
        }

        switch (t.Kind)
        {
            case TypeKind.String:
                return s.Kind is TypeKind.String or TypeKind.StringLiteral or TypeKind.TemplateLiteral || (s.Kind == TypeKind.EnumMember && s.Value is string);
            case TypeKind.TemplateLiteral:
                return s.Kind is TypeKind.StringLiteral or TypeKind.TemplateLiteral || (s.Kind == TypeKind.EnumMember && s.Value is string)
                    ? MatchesTemplate(s, t)
                    : cmp && s.Kind == TypeKind.String;
            case TypeKind.Number:
                return s.Kind is TypeKind.Number or TypeKind.NumberLiteral || (s.Kind == TypeKind.EnumMember && s.Value is double);
            case TypeKind.BigInt:
                return s.Kind is TypeKind.BigInt or TypeKind.BigIntLiteral;
            case TypeKind.Symbol:
                return s.Kind == TypeKind.Symbol;
            case TypeKind.StringLiteral:
                return (s.Kind == TypeKind.StringLiteral && (string)s.Value! == (string)t.Value!) || (cmp && s.Kind == TypeKind.String);
            case TypeKind.NumberLiteral:
                return (s.Kind == TypeKind.NumberLiteral && (double)s.Value! == (double)t.Value!) || (cmp && s.Kind == TypeKind.Number);
            case TypeKind.BooleanLiteral:
                return (s.Kind == TypeKind.BooleanLiteral && (bool)s.Value! == (bool)t.Value!);
            case TypeKind.BigIntLiteral:
                return s.Kind == TypeKind.BigIntLiteral && (string)s.Value! == (string)t.Value!;
            case TypeKind.Undefined:
                return s.Kind == TypeKind.Undefined;
            case TypeKind.Void:
                return s.Kind is TypeKind.Void or TypeKind.Undefined;
            case TypeKind.Null:
                return s.Kind == TypeKind.Null;
            case TypeKind.NonPrimitive:
                return IsObjectKind(s.Kind) || s.Kind == TypeKind.NonPrimitive;
            case TypeKind.EnumMember:
                return s.Kind == TypeKind.EnumMember && ReferenceEquals(s.Target, t.Target) && Equals(s.Value, t.Value);
            case TypeKind.Enum:
                if (s.Kind == TypeKind.EnumMember)
                {
                    return ReferenceEquals(s.Target, t);
                }

                return t.Types.Count > 0 && t.Types[0].Value is double && s.Kind is TypeKind.Number or TypeKind.NumberLiteral;
        }

        // object-like targets
        if (IsObjectKind(t.Kind))
        {
            if (s.Kind is TypeKind.Undefined or TypeKind.Null or TypeKind.Void)
            {
                return false;
            }

            if (t.Kind == TypeKind.Tuple)
            {
                if (s.Kind != TypeKind.Tuple)
                {
                    return t.TupleElements is [{ IsVariadic: true }] && Rel(s, t.Types[0], c, cmp);
                }

                return TupleRel(s, t, c, cmp);
            }

            if (s.Kind == TypeKind.NonPrimitive)
            {
                return IsEmptyObjectLike(t);
            }

            // arrays and tuples against arrays
            if (IsArrayReference(t))
            {
                bool tReadonly = IsReadonlyArrayReference(t);
                if (s.Kind == TypeKind.Tuple)
                {
                    if (s.IsReadonlyTuple && !tReadonly)
                    {
                        c.Reason = $"The type '{s}' is 'readonly' and cannot be assigned to the mutable type '{t}'.";
                        return false;
                    }

                    return Rel(ElementUnion(s), t.TypeArguments[0], c, cmp);
                }

                if (IsArrayReference(s))
                {
                    if (IsReadonlyArrayReference(s) && !tReadonly)
                    {
                        c.Reason = $"The type '{s}' is 'readonly' and cannot be assigned to the mutable type '{t}'.";
                        return false;
                    }

                    return Rel(s.TypeArguments[0], t.TypeArguments[0], c, cmp);
                }
            }

            if (s.Target is not null && ReferenceEquals(s.Target, t.Target) && s.TypeArguments.Count == t.TypeArguments.Count)
            {
                bool all = true;
                for (int i = 0; i < s.TypeArguments.Count && all; i++)
                {
                    all = Rel(s.TypeArguments[i], t.TypeArguments[i], c, cmp);
                }

                if (all)
                {
                    return true;
                }

                if (t.Target!.Name is "Promise" or "Set" or "Map" or "Iterable" or "AsyncIterable" or "Iterator" or "ReadonlyMap" or "ReadonlySet" && t.Target.ModulePath == "lib")
                {
                    return false;
                }

                c.Reason = null;
            }

            return Structural(s, t, c, cmp);
        }

        return false;
    }

    private static bool IsEmptyObjectLike(TypeSymbol t) =>
        t.Kind == TypeKind.Object && t.OwnMembers.Count == 0 && t.CallSignatures.Count == 0 && t.ConstructSignatures.Count == 0 && t.StringIndex is null && t.NumberIndex is null && t.BaseTypes.Count == 0;

    private bool TupleRel(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        if (s.IsReadonlyTuple && !t.IsReadonlyTuple)
        {
            c.Reason = $"The type '{s}' is 'readonly' and cannot be assigned to the mutable type '{t}'.";
            return false;
        }

        var se = s.TupleElements;
        var te = t.TupleElements;
        if (se.Any(e => e.IsVariadic) || te.Any(e => e.IsVariadic))
        {
            // generic spreads can only be matched against each other in the same places
            return s.Types.Count == t.Types.Count
                && Enumerable.Range(0, s.Types.Count).All(i => se[i].IsVariadic == te[i].IsVariadic && se[i].IsRest == te[i].IsRest && Rel(s.Types[i], t.Types[i], c, cmp));
        }

        int sMin = se.Count(e => !e.IsOptional && !e.IsRest), tMin = te.Count(e => !e.IsOptional && !e.IsRest);
        int rest = -1;
        for (int i = 0; i < te.Count && rest < 0; i++)
        {
            if (te[i].IsRest)
            {
                rest = i;
            }
        }

        bool sRest = se.Any(e => e.IsRest);
        if (rest < 0 && !sRest && s.Types.Count > t.Types.Count)
        {
            c.Reason = $"Source has {s.Types.Count} element(s) but target allows only {t.Types.Count}.";
            return false;
        }

        if (sMin < tMin)
        {
            c.Reason = $"Source has {sMin} element(s) but target requires {tMin}.";
            return false;
        }

        int after = rest < 0 ? 0 : t.Types.Count - rest - 1;
        for (int i = 0; i < s.Types.Count; i++)
        {
            int j = rest < 0 || i < rest ? i : !se[i].IsRest && i >= s.Types.Count - after ? t.Types.Count - (s.Types.Count - i) : rest;
            if (j >= t.Types.Count)
            {
                break;
            }

            var st = s.Types[i];
            if (se[i].IsOptional)
            {
                st = Union(st, Undefined);
            }

            if (!Rel(st, te[j].IsOptional ? Union(t.Types[j], Undefined) : t.Types[j], c, cmp))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A conditional type that is still open is assignable when both of its outcomes are.</summary>
    private bool ConditionalSource(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        if (t.Kind == TypeKind.Conditional && s.IntrinsicName is null && t.IntrinsicName is null
            && ReferenceEquals(s.Index, t.Index) && Rel(s.Operand!, t.Operand!, Fork(c), cmp)
            && Rel(s.TrueType!, t.TrueType!, Fork(c), cmp) && Rel(s.FalseType!, t.FalseType!, Fork(c), cmp))
        {
            return true;
        }

        if (s.IntrinsicName is not null)
        {
            return BaseConstraint(s) is { } b && Rel(b, t, c, cmp);
        }

        // in the true branch the checked type is also known to fit the `extends` type
        var yes = ReferenceEquals(s.TrueType, s.Operand) && !s.Index!.IsGeneric ? Intersection(s.TrueType!, s.Index) : s.TrueType!;
        return Rel(yes, t, c, cmp) && Rel(s.FalseType!, t, c, cmp);
    }

    /// <summary>The ways a value can be known to fit a type that is still generic.</summary>
    private bool GenericTarget(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        switch (t.Kind)
        {
            case TypeKind.Tuple:
                return s.Kind == TypeKind.TypeParameter && t.TupleElements is [{ IsVariadic: true }] && Rel(s, t.Types[0], c, cmp);

            case TypeKind.KeyOf:
                if (s.Kind == TypeKind.KeyOf)
                {
                    return Rel(t.Operand!, s.Operand!, c, cmp);
                }

                // a key that every type within the constraint has
                return t.Operand!.Constraint is { } known && KeyOf(known) is var keys && !keys.IsGeneric && s.Kind != TypeKind.TypeParameter && Rel(s, keys, c, cmp);

            case TypeKind.IndexedAccess:
                {
                    if (s.Kind == TypeKind.IndexedAccess)
                    {
                        return Rel(s.Operand!, t.Operand!, c, cmp) && Rel(s.Index!, t.Index!, c, cmp);
                    }

                    // writing `O[K]` with K unknown: the value has to fit every property K may name
                    if (t.Operand!.Kind == TypeKind.TypeParameter || t.Operand.IsGeneric || t.Index!.Constraint is not { } index || index.IsGeneric)
                    {
                        return false;
                    }

                    var targets = Constituents(index).Select(k => EvaluateIndexedAccess(t.Operand, k)).ToList();
                    return targets.Count > 0 && targets.All(x => x is not null && Rel(s, x, Fork(c), cmp));
                }

            case TypeKind.Conditional:
                if (s.Kind == TypeKind.Conditional)
                {
                    return ConditionalSource(s, t, c, cmp);
                }

                // without `infer` and distribution, a value that fits both outcomes fits whichever is picked
                return t.IntrinsicName is null && t.InferParameters.Count == 0 && !t.IsDistributive
                    && Rel(s, t.TrueType!, c, cmp) && Rel(s, t.FalseType!, c, cmp);

            case TypeKind.Mapped:
                {
                    var m = t.Mapped!;
                    if (m.NameType is not null || m.OptionalModifier == "-?")
                    {
                        return false;
                    }

                    if (s.Kind == TypeKind.Mapped)
                    {
                        var sm = s.Mapped!;
                        // what may be missing cannot stand in for what has to be there
                        bool mayLack = sm.OptionalModifier is "?" or "+?" && m.OptionalModifier is null;
                        return sm.NameType is null && !mayLack && Rel(m.Constraint, sm.Constraint, c, cmp)
                            && Rel(Substitute(sm.Template, new TypeMapper([sm.Parameter], [m.Parameter])), m.Template, c, cmp);
                    }

                    // nothing is missing from `{}` where every property may be
                    if (m.OptionalModifier is "?" or "+?" && s.Kind == TypeKind.Object && !s.IsFunction && s.StringIndex is null && s.NumberIndex is null && AllMembersOf(s).Count == 0)
                    {
                        return true;
                    }

                    // `{ [K in C]: X[K] }` is a part of X: anything that is an X fits it
                    return m.Template.Kind == TypeKind.IndexedAccess && ReferenceEquals(m.Template.Index, m.Parameter)
                        && Rel(s, m.Template.Operand!, c, cmp);
                }
        }

        return false;
    }

    private bool MappedSourceRel(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        var m = s.Mapped!;
        if (m.NameType is null && m.Source is { } source && m.Template.Kind == TypeKind.IndexedAccess && ReferenceEquals(m.Template.Index, m.Parameter)
            && ReferenceEquals(m.Template.Operand, source) && m.OptionalModifier is null or "-?")
        {
            // `Readonly<T>` and `Required<T>` have what T has
            return Rel(source, t, c, cmp);
        }

        if (t.Kind == TypeKind.NonPrimitive || IsEmptyObjectLike(t))
        {
            return true;
        }

        if (t.Kind is TypeKind.Object or TypeKind.Interface && t.StringIndex is { } index && t.Members.Count == 0)
        {
            return index.ValueType.Kind is TypeKind.Any or TypeKind.Unknown || Rel(m.Template, index.ValueType, c, cmp);
        }

        return IsObjectKind(t.Kind) && Structural(s, t, c, cmp);
    }

    private bool Structural(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        var sObj = IsObjectKind(s.Kind) || s.Kind == TypeKind.Intersection ? s : Apparent(s);
        if (sObj is null)
        {
            return false;
        }

        // `{}` and `Object` accept everything except null and undefined
        if (IsEmptyObjectLike(t))
        {
            return true;
        }

        // `RegExpMatchArray` is an `Array<string>` by declaration: no member-by-member walk of Array's generic methods
        if (ExtendsReference(s, t))
        {
            return true;
        }

        foreach (var tm in AllMembers(t).Values)
        {
            var sm = FindProperty(sObj, tm.Name);
            if (sm is null)
            {
                if (tm.IsOptional)
                {
                    continue;
                }

                c.Reason = $"Property '{tm.Name}' is missing in type '{s}' but required in type '{t}'.";
                return false;
            }

            if (tm.Access != AccessLevel.Public || sm.Access != AccessLevel.Public || tm.IsPrivateName || sm.IsPrivateName)
            {
                if (tm.Owner?.Declaration != sm.Owner?.Declaration && !(sm.Owner is not null && tm.Owner is not null && DerivesFrom(sm.Owner, tm.Owner)))
                {
                    c.Reason = $"Property '{tm.Name}' is {(tm.Access == AccessLevel.Private || tm.IsPrivateName ? "private" : "protected")} in type '{t}' but not in type '{s}'.";
                    return false;
                }
            }

            if (ReferenceEquals(sm, tm))
            {
                continue;   // the very same member (both types inherit it from one base): nothing to compare
            }

            if (sm.IsOptional && !tm.IsOptional)
            {
                c.Reason = $"Property '{tm.Name}' is optional in type '{s}' but required in type '{t}'.";
                return false;
            }

            var st = MemberTypeFor(sm, s);
            var tt = MemberTypeFor(tm, t);
            if (sm.IsOptional)
            {
                st = Union(st, Undefined);
            }

            if (tm.IsOptional)
            {
                tt = Union(tt, Undefined);
            }

            string? saved = c.Reason;
            c.Reason = null;
            if (!Rel(st, tt, c, cmp))
            {
                string inner = c.Reason ?? $"Type '{st}' is not assignable to type '{tt}'.";
                c.Reason = $"Types of property '{tm.Name}' are incompatible.\n  {inner.Replace("\n", "\n  ", StringComparison.Ordinal)}";
                return false;
            }

            c.Reason = saved;
        }

        var sAp = Apparent(sObj) ?? sObj;
        foreach (var tsig in t.CallSignatures)
        {
            if (!sAp.CallSignatures.Any(ss => SigRel(ss, tsig, c, cmp)))
            {
                c.Reason = $"Type '{s}' provides no match for the signature '{tsig}'.";
                return false;
            }
        }

        foreach (var tsig in t.ConstructSignatures)
        {
            if (!sAp.ConstructSignatures.Any(ss => SigRel(ss, tsig, c, cmp)))
            {
                c.Reason = $"Type '{s}' provides no match for the signature 'new {tsig}'.";
                return false;
            }
        }

        if (t.StringIndex is { } tsi)
        {
            if ((sAp.StringIndex ?? (sAp.Kind == TypeKind.Intersection ? sAp.Types.Select(x => x.StringIndex).FirstOrDefault(x => x is not null) : null)) is { } ssi)
            {
                if (!Rel(ssi.ValueType, tsi.ValueType, c, cmp))
                {
                    return false;
                }
            }
            else if (sAp.Kind == TypeKind.Object && (!sAp.IsStaticSide || sAp.InstanceType is { Kind: TypeKind.Enum }))
            {
                // a member named by a symbol has no string key for the signature to cover
                foreach (var m in AllMembers(sAp).Values.Where(m => !m.Name.StartsWith("@@", StringComparison.Ordinal)))
                {
                    // an optional property may be left out, which an index signature allows: only what it holds when present counts
                    if (!Rel(m.Type, tsi.ValueType, c, cmp))
                    {
                        return false;
                    }
                }
            }
            else
            {
                c.Reason = $"Index signature for type 'string' is missing in type '{s}'.";
                return false;
            }
        }

        if (t.NumberIndex is { } tni)
        {
            if (sAp.NumberIndex is { } sni)
            {
                if (!Rel(sni.ValueType, tni.ValueType, c, cmp))
                {
                    return false;
                }
            }
            else if (sAp.StringIndex is { } ssi2)
            {
                if (!Rel(ssi2.ValueType, tni.ValueType, c, cmp))
                {
                    return false;
                }
            }
            else if (IsArrayReference(sAp))
            {
                if (!Rel(sAp.TypeArguments[0], tni.ValueType, c, cmp))
                {
                    return false;
                }
            }
            else if (sAp.Kind == TypeKind.Object && (!sAp.IsStaticSide || sAp.InstanceType is { Kind: TypeKind.Enum }))
            {
                foreach (var m in AllMembers(sAp).Values.Where(m => m.Name.Length > 0 && m.Name.All(char.IsAsciiDigit)))
                {
                    if (!Rel(m.Type, tni.ValueType, c, cmp))
                    {
                        return false;
                    }
                }
            }
            else
            {
                c.Reason = $"Index signature for type 'number' is missing in type '{s}'.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// True when the non-generic class or interface <paramref name="s"/> lists, directly or through other non-generic bases, exactly the instantiated base <paramref name="t"/>
    /// (the same interned reference, so the same type arguments). That is what the declaration says, so it holds structurally too.
    /// </summary>
    private static bool ExtendsReference(TypeSymbol s, TypeSymbol t)
    {
        if (t.Kind is not (TypeKind.Interface or TypeKind.Class) || s.Kind is not (TypeKind.Interface or TypeKind.Class) || s.TypeArguments.Count > 0 || s.IsGeneric) return false;
        var seen = new HashSet<TypeSymbol>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<TypeSymbol>();
        stack.Push(s.Declaration);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (!seen.Add(d)) continue;
            foreach (var b in d.BaseTypes)
            {
                if (ReferenceEquals(b, t)) return true;
                if (b.TypeArguments.Count == 0 && !b.IsGeneric) stack.Push(b.Declaration);
            }
        }

        return false;
    }

    internal static bool DerivesFrom(TypeSymbol sub, TypeSymbol baseDecl)
    {
        DeepSource.Check();
        var b = baseDecl.Declaration;
        if (ReferenceEquals(sub.Declaration, b))
        {
            return true;
        }

        foreach (var bt in sub.Declaration.BaseTypes)
        {
            if (DerivesFrom(bt, b))
            {
                return true;
            }
        }

        return false;
    }

    private bool SigRel(SignatureSymbol ss, SignatureSymbol ts, RelCtx c, bool cmp)
    {
        var s = ss;
        if (ss.TypeParameters.Count > 0)
        {
            s = InstantiateForTarget(ss, ts);
        }

        s = ExpandRest(s);
        ts = ExpandRest(ts);

        if (s.MinArgs > ts.Parameters.Count && !ts.HasRest)
        {
            return false;
        }

        // a plain function is not a type guard
        if (ts.Predicate is { IsAsserts: false } && s.Predicate is null)
        {
            return false;
        }

        // `(...args: any[]) => R` accepts a function of any parameters
        bool anyParameters = ts.Parameters is [{ IsRest: true } only] && IsArrayReference(only.Type) && only.Type.TypeArguments[0].Kind == TypeKind.Any;
        bool bivariant = ts.IsMethod || s.IsMethod || cmp;
        int n = Math.Max(s.Parameters.Count, ts.Parameters.Count);

        // a rest parameter that is one of several tuples: the source's remaining parameters must take every one of them
        if (ts.HasRest && ts.Parameters[^1].Type is { Kind: TypeKind.Union } shapes && shapes.Types.Any(x => x.Kind == TypeKind.Tuple))
        {
            n = ts.Parameters.Count - 1;
            if (!Rel(shapes, RestOfSignature(s, Math.Min(n, s.Parameters.Count)), Fork(c), cmp))
            {
                return false;
            }
        }

        for (int i = 0; i < n; i++)
        {
            var sp = ParamTypeAt(s, i);
            var tp = ParamTypeAt(ts, i);
            if (sp is null || tp is null || anyParameters)
            {
                continue;
            }

            var sSub = Parameter(c, ss);
            var tSub = Parameter(c, ss);
            bool ok = Rel(tp, sp, sSub, cmp) || (bivariant && Rel(sp, tp, tSub, cmp));
            if (!ok)
            {
                return false;
            }
        }

        var tr = ts.ReturnType;
        if (tr.Kind == TypeKind.Void)
        {
            return true;
        }

        return Rel(s.ReturnType, tr, Parameter(c, ss), cmp);
    }

    internal TypeSymbol? ParamTypeAt(SignatureSymbol s, int i)
    {
        int fixedCount = s.HasRest ? s.Parameters.Count - 1 : s.Parameters.Count;
        if (i < fixedCount)
        {
            var p = s.Parameters[i];
            return p.IsOptional ? Union(p.Type, Undefined) : p.Type;
        }

        return s.HasRest ? RestElementAt(s.Parameters[^1].Type, i - fixedCount) : null;
    }

    /// <summary>The type of the argument <paramref name="offset"/> places into a rest parameter of type <paramref name="rest"/>.</summary>
    internal TypeSymbol RestElementAt(TypeSymbol rest, int offset)
    {
        DeepSource.Check();
        if (IsArrayReference(rest))
        {
            return rest.TypeArguments[0];
        }

        switch (rest.Kind)
        {
            case TypeKind.Tuple:
                if (offset < rest.Types.Count && !rest.TupleElements.Take(offset + 1).Any(e => e.IsRest || e.IsVariadic))
                {
                    var e = rest.Types[offset];
                    return rest.TupleElements[offset].IsOptional ? Union(e, Undefined) : e;
                }

                return ElementUnion(rest);
            case TypeKind.Union:
                return Union(rest.Types.Select(t => RestElementAt(t, offset)));
            case TypeKind.TypeParameter or TypeKind.Conditional or TypeKind.Mapped or TypeKind.IndexedAccess when rest.IsGeneric:
                return IndexedAccess(rest, Number);
        }

        return rest;
    }

    /// <summary>Whether a rest parameter may have this type.</summary>
    internal static bool IsRestType(TypeSymbol t, int depth = 0)
    {
        if (t.IsArrayLike || t.IsError || t.Kind == TypeKind.Any || depth > 8)
        {
            return true;
        }

        return t.Kind switch
        {
            TypeKind.TypeParameter => t.Constraint is { } c && IsRestType(c, depth + 1),
            TypeKind.Union or TypeKind.Intersection => t.Types.Count > 0 && t.Types.All(x => IsRestType(x, depth + 1)),
            TypeKind.Conditional or TypeKind.Mapped or TypeKind.IndexedAccess => t.IsGeneric,
            TypeKind.Interface => t.BaseTypes.Any(IsArrayReference),
            _ => false,
        };
    }

    /// <summary>Where the arguments gathered into one type parameter start, or -1 when the signature has no such rest parameter.</summary>
    internal static int GenericRestIndex(SignatureSymbol s)
    {
        if (!s.HasRest)
        {
            return -1;
        }

        var t = s.Parameters[^1].Type;
        bool generic = (t.Kind == TypeKind.TypeParameter && s.TypeParameters.Contains(t))
            || (t.Kind == TypeKind.Tuple && t.TupleElements.Any(e => e.IsVariadic));
        return generic ? s.Parameters.Count - 1 : -1;
    }

    /// <summary>Whether literals passed to a gathered rest parameter keep their literal types (its constraint names primitives).</summary>
    internal bool KeepsLiterals(TypeSymbol rest) =>
        rest.Constraint is { } c && IsArrayReference(c) && MentionsPrimitive(c.TypeArguments[0]);

    /// <summary>The parameters from <paramref name="start"/> on, as the one type a rest parameter in their place would have.</summary>
    internal TypeSymbol RestOfSignature(SignatureSymbol s, int start)
    {
        if (s.HasRest && start == s.Parameters.Count - 1)
        {
            return s.Parameters[^1].Type;
        }

        var elements = new List<TypeSymbol>();
        var infos = new List<TupleElementInfo>();
        for (int i = start; i < s.Parameters.Count; i++)
        {
            var p = s.Parameters[i];
            if (p.IsRest && p.Type.IsGeneric && !IsArrayReference(p.Type))
            {
                elements.Add(p.Type);
                infos.Add(new TupleElementInfo(p.Name, false, false) { IsVariadic = true });
            }
            else
            {
                elements.Add(p.IsRest ? RestElementAt(p.Type, 0) : p.Type);
                infos.Add(new TupleElementInfo(p.Name, p.IsOptional && !p.IsRest, p.IsRest));
            }
        }

        return elements.Count == 1 && infos[0].IsRest ? ArrayOf(elements[0]) : Tuple(elements, infos);
    }

    /// <summary>A signature whose rest parameter is a tuple, rewritten with one parameter per element.</summary>
    internal SignatureSymbol ExpandRest(SignatureSymbol s)
    {
        if (!s.HasRest || s.Parameters[^1].Type is not { Kind: TypeKind.Tuple } tuple)
        {
            return s;
        }

        var parameters = s.Parameters.Take(s.Parameters.Count - 1).ToList();
        for (int i = 0; i < tuple.Types.Count; i++)
        {
            var e = tuple.TupleElements[i];
            bool rest = e.IsRest || e.IsVariadic;
            if (rest && i != tuple.Types.Count - 1)
            {
                return s; // something follows the spread: a parameter list cannot say that
            }

            var type = e.IsRest ? ArrayOf(tuple.Types[i]) : tuple.Types[i];
            parameters.Add(new ParameterSymbol(e.Name ?? $"{s.Parameters[^1].Name}_{i}", type, e.IsOptional, rest));
        }

        var spread = new SignatureSymbol
        {
            TypeParameters = s.TypeParameters, Parameters = parameters, ThisType = s.ThisType, Predicate = s.Predicate, IsMethod = s.IsMethod, IsAsync = s.IsAsync,
            Doc = s.Doc, Span = s.Span, CircularFallback = s.CircularFallback,
        };
        spread.Defer(Universe, () => s.ReturnType);
        return spread;
    }
}

/// <summary>A relation between two types took more steps than <see cref="TypeStore.RelationStepLimit"/>. The checker reports it as OETS0004 on the statement.</summary>
internal sealed class RelationBudgetException : InvalidOperationException
{
    /// <summary>Creates the exception with its message.</summary>
    public RelationBudgetException(string source, string target)
        : base($"These types are too large or too alike to compare: relating type '{Trim(source)}' to type '{Trim(target)}' took more than {TypeStore.RelationStepLimit:N0} steps. Give the value a simpler or explicit type (an annotation or a narrower cast) so the typechecker does not need to relate them.") { }

    private RelationBudgetException(string message)
        : base(message) { }

    public static RelationBudgetException Nested(int limit) => new(
        $"Comparing these types was given up after {limit} comparisons of type parameter constraints, each started inside the one before. A constraint probably leads back to itself, as in a method whose type parameter is constrained by the type that declares it. Write that constraint without naming the declaring type.");

    private static string Trim(string x) => x.Length > 60 ? x[..57] + "..." : x;
}
