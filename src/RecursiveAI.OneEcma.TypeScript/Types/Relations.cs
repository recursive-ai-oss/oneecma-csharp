using System.Globalization;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

public sealed partial class TypeStore
{
    private sealed class RelCtx
    {
        public readonly HashSet<(int, int)> Stack = [];
        public string? Reason;
        public int Depth;
    }

    private readonly Dictionary<(int, int, bool), bool> _relCache = [];

    /// <summary>
    /// Hard cap on relation steps for one top-level question (assignable / comparable). Instantiating generic signatures creates fresh types at every level, so the
    /// recursion guard by type id can miss a cycle and the work grows without bound; the cap turns that into a diagnostic (TS9002) instead of a hang and an out-of-memory host.
    /// Real programs stay orders of magnitude below it.
    /// </summary>
    internal const int RelationStepLimit = 200_000;

    private int _relSteps;
    private int _relEntry;

    /// <summary>Runs one top-level relation question under the step budget; nested questions share the outer budget.</summary>
    private T WithRelationBudget<T>(Func<T> f)
    {
        if (_relEntry++ == 0) _relSteps = 0;
        try { return f(); }
        finally { _relEntry--; }
    }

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

    private bool Rel(TypeSymbol s, TypeSymbol t, RelCtx c, bool cmp)
    {
        DeepSource.Check();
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
        }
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
                var sub = new RelCtx { Depth = c.Depth };
                foreach (var k in c.Stack)
                {
                    sub.Stack.Add(k);
                }

                if (Rel(s, m, sub, cmp))
                {
                    return true;
                }
            }

            return false;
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
                var sub = new RelCtx { Depth = c.Depth };
                if (Rel(m, t, sub, cmp))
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
        if (s.Kind == TypeKind.TypeParameter)
        {
            if (t.Kind == TypeKind.TypeParameter && t.IsThisType && s.IsThisType)
            {
                return true;
            }

            return s.Constraint is { } sc ? Rel(sc, t, c, cmp) : IsEmptyObjectLike(t) && false;
        }

        if (s.Kind is TypeKind.KeyOf or TypeKind.IndexedAccess)
        {
            var bc = BaseConstraint(s);
            return bc is not null && Rel(bc, t, c, cmp);
        }

        if (s.Kind == TypeKind.Conditional)
        {
            return Rel(s.TrueType!, t, c, cmp) && Rel(s.FalseType!, t, c, cmp);
        }

        if (s.Kind == TypeKind.Mapped && !IsObjectKind(t.Kind))
        {
            return false;
        }

        if (t.Kind is TypeKind.TypeParameter or TypeKind.KeyOf or TypeKind.IndexedAccess or TypeKind.Conditional or TypeKind.Mapped)
        {
            if (cmp && t.Kind == TypeKind.TypeParameter && t.Constraint is { } tc)
            {
                return Rel(s, tc, c, cmp);
            }

            return false;
        }

        switch (t.Kind)
        {
            case TypeKind.String:
                return s.Kind is TypeKind.String or TypeKind.StringLiteral || (s.Kind == TypeKind.EnumMember && s.Value is string);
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
                return s.Kind == TypeKind.Tuple && TupleRel(s, t, c, cmp);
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

                    return Rel(Union(s.Types), t.TypeArguments[0], c, cmp);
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
        int sMin = s.TupleElements.Count(e => !e.IsOptional && !e.IsRest), tMin = t.TupleElements.Count(e => !e.IsOptional && !e.IsRest);
        bool sRest = s.TupleElements.Any(e => e.IsRest), tRest = t.TupleElements.Any(e => e.IsRest);
        if (!tRest && !sRest && s.Types.Count > t.Types.Count)
        {
            c.Reason = $"Source has {s.Types.Count} element(s) but target allows only {t.Types.Count}.";
            return false;
        }

        if (sMin < tMin)
        {
            c.Reason = $"Source has {sMin} element(s) but target requires {tMin}.";
            return false;
        }

        if (s.IsReadonlyTuple && !t.IsReadonlyTuple)
        {
            c.Reason = $"The type '{s}' is 'readonly' and cannot be assigned to the mutable type '{t}'.";
            return false;
        }

        for (int i = 0; i < s.Types.Count; i++)
        {
            TypeSymbol? target = i < t.Types.Count ? t.Types[i] : (tRest ? t.Types[^1] : null);
            if (target is null)
            {
                break;
            }

            var st = s.Types[i];
            if (s.TupleElements[i].IsOptional)
            {
                st = Union(st, Undefined);
            }

            if (!Rel(st, t.TupleElements.Count > i && t.TupleElements[i].IsOptional ? Union(target, Undefined) : target, c, cmp))
            {
                return false;
            }
        }

        return true;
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
            if (sAp.StringIndex is { } ssi)
            {
                if (!Rel(ssi.ValueType, tsi.ValueType, c, cmp))
                {
                    return false;
                }
            }
            else if (sAp.Kind == TypeKind.Object && !sAp.IsStaticSide)
            {
                foreach (var m in AllMembers(sAp).Values)
                {
                    if (!Rel(m.IsOptional ? Union(m.Type, Undefined) : m.Type, tsi.ValueType, c, cmp))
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
            else if (sAp.Kind == TypeKind.Object && !sAp.IsStaticSide)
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

        if (s.MinArgs > ts.Parameters.Count && !ts.HasRest)
        {
            return false;
        }

        // a plain function is not a type guard
        if (ts.Predicate is { IsAsserts: false } && s.Predicate is null)
        {
            return false;
        }

        bool bivariant = ts.IsMethod || s.IsMethod || cmp;
        int n = Math.Max(s.Parameters.Count, ts.Parameters.Count);
        for (int i = 0; i < n; i++)
        {
            var sp = ParamTypeAt(s, i);
            var tp = ParamTypeAt(ts, i);
            if (sp is null || tp is null)
            {
                continue;
            }

            var sSub = new RelCtx { Depth = c.Depth };
            var tSub = new RelCtx { Depth = c.Depth };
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

        return Rel(s.ReturnType, tr, new RelCtx { Depth = c.Depth }, cmp);
    }

    internal TypeSymbol? ParamTypeAt(SignatureSymbol s, int i)
    {
        if (i < s.Parameters.Count)
        {
            var p = s.Parameters[i];
            if (p.IsRest)
            {
                return p.Type.ArrayElementType ?? p.Type;
            }

            return p.IsOptional ? Union(p.Type, Undefined) : p.Type;
        }

        if (s.HasRest)
        {
            var r = s.Parameters[^1].Type;
            return r.ArrayElementType ?? r;
        }

        return null;
    }
}

/// <summary>A relation between two types took more steps than <see cref="TypeStore.RelationStepLimit"/>. The checker reports it as TS9002 on the statement.</summary>
public sealed class RelationBudgetException : InvalidOperationException
{
    /// <summary>Creates the exception with its message.</summary>
    public RelationBudgetException(string source, string target)
        : base($"relating type '{Trim(source)}' to type '{Trim(target)}' took more than {TypeStore.RelationStepLimit:N0} steps") { }

    private static string Trim(string x) => x.Length > 60 ? x[..57] + "..." : x;
}
