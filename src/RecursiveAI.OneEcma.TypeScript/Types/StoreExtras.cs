using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

internal sealed partial class TypeStore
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
            return RestOfSignature(contextual, index);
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
            if (ctx.Candidates[i].Count > 0 || ctx.Partials[i].Count > 0 || ctx.Contra[i].Count > 0)
            {
                to.Add(Inferred(ctx, i, null, true));
            }
            else
            {
                // not inferred yet: a contextual type must not mention it, so it stands for its constraint or `unknown`
                var c = ctx.TypeParameters[i].Constraint;
                var fallback = c is not null && !c.IsGeneric ? c : Unknown;
                var expected = ExpectedFromResult(ctx, i);
                to.Add(expected is not null && (fallback == Unknown || IsAssignable(expected, fallback)) ? expected : fallback);
            }
        }

        return new TypeMapper(from, to);
    }

    /// <summary>What the type expected of a call's result says type parameter <paramref name="i"/> is, when it says anything definite.</summary>
    internal TypeSymbol? ExpectedFromResult(InferenceContext ctx, int i)
    {
        var found = ctx.ReturnCands[i].Where(t => t.Kind is not (TypeKind.Any or TypeKind.Unknown or TypeKind.Never) && !t.IsGeneric).ToList();
        return found.Count == 0 ? null : Union(found);
    }

    /// <summary>
    /// Object literals side by side in an array each get the others' property names as optional <c>undefined</c>, so that <c>[{ a: 1 }, { b: 2 }]</c> can be read
    /// by either name.
    /// </summary>
    internal List<TypeSymbol> WithEachOthersProperties(List<TypeSymbol> types)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int literals = 0;
        foreach (var t in types.Where(t => t is { Kind: TypeKind.Object, IsFreshObject: true, IsFunction: false }))
        {
            CheckCancellation.Poll();
            literals++;
            names.AddRange(AllMembersOf(t).Keys.Where(seen.Add));
        }

        // an array of very many shapes is data, not a table to read by name
        if (literals < 2 || names.Count > 100 || literals > 1000)
        {
            return types;
        }

        return types.Select(t =>
        {
            if (t is not { Kind: TypeKind.Object, IsFreshObject: true, IsFunction: false } || AllMembersOf(t) is var own && own.Count == names.Count
                || t.StringIndex is not null || t.NumberIndex is not null)
            {
                return t;
            }

            var members = own.Values.Concat(names.Where(n => !own.ContainsKey(n)).Select(n => new MemberSymbol(n, Undefined) { Kind = MemberKind.Property, IsOptional = true })).ToList();
            var filled = NewObject(members, [], [], null, null, t.OuterTypeParameters);
            filled.IsFreshObject = true;
            return filled;
        }).ToList();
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
        // a type written inside an interface carries the interface's `this` with it, which leaves nothing to wait for
        if (arg.IsGeneric && !(arg.Kind == TypeKind.Object && arg.OuterTypeParameters.Count > 0 && arg.OuterTypeParameters.All(p => p.IsThisType)))
        {
            string key = "intr:" + name + ":" + arg.Id;
            if (!_intern.TryGetValue(key, out var d))
            {
                d = new TypeSymbol(this, _nextId++, TypeKind.Conditional) { Operand = arg, Index = Unknown, TrueType = Never, FalseType = Never, IsGeneric = true, IntrinsicName = name };
                _intern[key] = d;
            }

            return d;
        }

        return EvaluateIntrinsic(name, arg);
    }

    /// <summary>A utility type's answer for an argument, taken as it stands.</summary>
    private TypeSymbol EvaluateIntrinsic(string name, TypeSymbol arg)
    {
        switch (name)
        {
            case "Uppercase" or "Lowercase" or "Capitalize" or "Uncapitalize":
                return StringMapping(name, arg);
            case "Awaited":
                return Awaited(arg);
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

    private SignatureSymbol WithoutThis(SignatureSymbol s)
    {
        var bound = new SignatureSymbol
        {
            TypeParameters = s.TypeParameters, Parameters = s.Parameters, Predicate = s.Predicate, IsMethod = s.IsMethod, IsAsync = s.IsAsync,
            Doc = s.Doc, Span = s.Span, CircularFallback = s.CircularFallback,
        };
        bound.Defer(Universe, () => s.ReturnType);
        return bound;
    }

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
