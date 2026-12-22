using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

public sealed partial class TypeStore
{
    /// <summary>Copy of a fresh object literal type that no longer takes part in excess property checks.</summary>
    internal TypeSymbol Regular2(TypeSymbol t)
    {
        if (!t.IsFreshObject)
        {
            return t;
        }

        string key = "regobj:" + t.Id;
        if (!_intern.TryGetValue(key, out var r))
        {
            r = new TypeSymbol(this, _nextId++, TypeKind.Object)
            {
                OwnMembersRaw = t.OwnMembersRaw, CallSigsRaw = t.CallSigsRaw, ConstructSigsRaw = t.ConstructSigsRaw, StringIndexRaw = t.StringIndexRaw, NumberIndexRaw = t.NumberIndexRaw,
                OuterTypeParameters = t.OuterTypeParameters, IsGeneric = t.IsGeneric, Doc = t.Doc, Span = t.Span,
            };
            _intern[key] = r;
        }

        return r;
    }

    /// <summary>Union that drops object-like members assignable to another member (`T[] | never[]` is `T[]`), as TS does for `||`, `??` and `?:`.</summary>
    internal TypeSymbol UnionReduced(params TypeSymbol[] types)
    {
        var u = Union(types);
        if (u.Kind != TypeKind.Union)
        {
            return u;
        }

        var keep = new List<TypeSymbol>();
        foreach (var m in u.Types)
        {
            bool objectLike = m.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Tuple;
            bool subsumed = objectLike && u.Types.Any(o => !ReferenceEquals(o, m) && o.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Tuple && IsAssignable(m, o) && !IsAssignable(o, m));
            if (!subsumed)
            {
                keep.Add(m);
            }
        }

        return keep.Count == u.Types.Count ? u : Union(keep);
    }

    internal TypeSymbol? ParamTypeAtForContext(SignatureSymbol contextual, int index, bool isRest)
    {
        if (isRest)
        {
            return null;
        }

        return ParamTypeAt(contextual, index);
    }

    internal TypeSymbol? ThisParamOfIfAny(TypeSymbol decl) => _thisParams.TryGetValue(decl.Id, out var tp) ? tp : null;

    /// <summary>The <c>Generator</c> or <c>AsyncGenerator</c> type with the given yield, return and next types.</summary>
    public TypeSymbol GeneratorOf(TypeSymbol yield, TypeSymbol ret, TypeSymbol next, bool isAsync) =>
        Reference(GlobalOrThrow(isAsync ? "AsyncGenerator" : "Generator"), [yield, ret, next]);

    internal SignatureSymbol CloneSignature(SignatureSymbol s)
    {
        var c = SubstituteSignature(s, TypeMapper.Empty);
        c.TypeParameters = s.TypeParameters;
        return c;
    }

    internal static bool IsArrayLikeForView(TypeSymbol t) => (IsArrayReference(t) && !IsReadonlyArrayReference(t)) || (t.Kind == TypeKind.Tuple && !t.IsReadonlyTuple);

    /// <summary>`readonly T[]` view of an owned field read from outside its class.</summary>
    internal TypeSymbol ReadonlyView(TypeSymbol t) =>
        t.Kind == TypeKind.Tuple ? Tuple(t.Types, t.TupleElements, true) : ReadonlyArrayOf(t.TypeArguments[0]);

    internal TypeMapper PartialMapper(InferenceContext ctx)
    {
        var from = new List<TypeSymbol>();
        var to = new List<TypeSymbol>();
        for (int i = 0; i < ctx.TypeParameters.Count; i++)
        {
            from.Add(ctx.TypeParameters[i]);
            if (ctx.Candidates[i].Count > 0)
            {
                to.Add(Inferred(ctx, i, null, true));
            }
            else
            {
                // not inferred yet: a contextual type must not mention it, so it stands for its constraint or `unknown`
                var c = ctx.TypeParameters[i].Constraint;
                to.Add(c is not null && !c.IsGeneric ? c : Unknown);
            }
        }

        return new TypeMapper(from, to);
    }

    internal IReadOnlyList<TypeSymbol> TopLevelTypeParams(TypeSymbol ret)
    {
        var list = new List<TypeSymbol>();
        foreach (var c in Constituents(ret))
        {
            if (c.Kind == TypeKind.TypeParameter)
            {
                list.Add(c);
            }
        }

        return list;
    }

    // ---------- intrinsic utility types (ReturnType, Parameters, InstanceType, ConstructorParameters, Awaited) ----------

    internal TypeSymbol Intrinsic(string name, TypeSymbol arg, TypeSymbol? arg2 = null)
    {
        _ = arg2;
        if (arg.IsGeneric)
        {
            string key = "intr:" + name + ":" + arg.Id;
            if (!_intern.TryGetValue(key, out var d))
            {
                d = new TypeSymbol(this, _nextId++, TypeKind.Conditional) { Operand = arg, Index = Unknown, TrueType = Never, FalseType = Never, IsGeneric = true, IntrinsicName = name };
                _intern[key] = d;
            }

            return d;
        }

        switch (name)
        {
            case "Awaited":
                return Awaited(arg);
            case "Uppercase":
                return MapLiteral(arg, s => s.ToUpperInvariant());
            case "Lowercase":
                return MapLiteral(arg, s => s.ToLowerInvariant());
            case "Capitalize":
                return MapLiteral(arg, s => s.Length == 0 ? s : s[..1].ToUpperInvariant() + s[1..]);
            case "Uncapitalize":
                return MapLiteral(arg, s => s.Length == 0 ? s : s[..1].ToLowerInvariant() + s[1..]);
            case "ThisParameterType":
                return Distribute(arg, a => SignatureOfCallable(a, false)?.ThisType ?? Unknown);
            case "OmitThisParameter":
                return Distribute(arg, a => SignatureOfCallable(a, false) is { ThisType: not null } s ? FunctionOf(WithoutThis(s)) : a);
            case "ReturnType":
                return Distribute(arg, a => a.Kind == TypeKind.Any ? a : (SignatureOfCallable(a, false)?.ReturnType ?? Error));
            case "Parameters":
                return Distribute(arg, a =>
                {
                    var sig = SignatureOfCallable(a, false);
                    return sig is null ? (a.Kind == TypeKind.Any ? ArrayOf(Any) : Error) : ParametersTuple(sig);
                });
            case "InstanceType":
                return Distribute(arg, a => a.InstanceType ?? SignatureOfCallable(a, true)?.ReturnType ?? (a.Kind == TypeKind.Any ? a : Error));
            case "ConstructorParameters":
                return Distribute(arg, a => SignatureOfCallable(a, true) is { } s ? ParametersTuple(s) : Error);
        }

        return Error;
    }

    private TypeSymbol MapLiteral(TypeSymbol arg, Func<string, string> map) =>
        Distribute(arg, a => a is { Kind: TypeKind.StringLiteral, Value: string s } ? Literal(map(s)) : a);

    private static SignatureSymbol WithoutThis(SignatureSymbol s) => new()
    {
        TypeParameters = s.TypeParameters, Parameters = s.Parameters, Predicate = s.Predicate, IsMethod = s.IsMethod, IsAsync = s.IsAsync,
        Doc = s.Doc, Span = s.Span, ReturnThunk = () => s.ReturnType,
    };

    private TypeSymbol Distribute(TypeSymbol arg, Func<TypeSymbol, TypeSymbol> f) => Union(Constituents(arg).Select(f));

    private static SignatureSymbol? SignatureOfCallable(TypeSymbol t, bool construct)
    {
        var sigs = construct ? t.ConstructSignatures : t.CallSignatures;
        return sigs.Count == 0 ? null : sigs[^1];
    }

    private TypeSymbol ParametersTuple(SignatureSymbol sig)
    {
        var elems = new List<TypeSymbol>();
        var infos = new List<TupleElementInfo>();
        foreach (var p in sig.Parameters)
        {
            if (p.IsRest)
            {
                elems.Add(p.Type.ArrayElementType ?? p.Type);
                infos.Add(new TupleElementInfo(p.Name, false, true));
            }
            else
            {
                elems.Add(p.Type);
                infos.Add(new TupleElementInfo(p.Name, p.IsOptional, false));
            }
        }

        return Tuple(elems, infos);
    }
}
