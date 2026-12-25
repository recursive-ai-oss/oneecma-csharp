namespace RecursiveAI.OneEcma.TypeScript.Types;

/// <summary>Collects candidate types for the type parameters of one generic call.</summary>
internal sealed class InferenceContext
{
    public InferenceContext(IReadOnlyList<TypeSymbol> typeParameters)
    {
        TypeParameters = typeParameters;
        Candidates = typeParameters.Select(_ => new List<TypeSymbol>()).ToArray();
        Contra = typeParameters.Select(_ => new List<TypeSymbol>()).ToArray();
        Fixed = new TypeSymbol?[typeParameters.Count];
        ReturnCands = typeParameters.Select(_ => new List<TypeSymbol>()).ToArray();
        Partials = typeParameters.Select(_ => new List<TypeSymbol>()).ToArray();
    }

    public IReadOnlyList<TypeSymbol> TypeParameters { get; }

    /// <summary>Set while one property of a mapped type is matched: candidates for what <c>T[K]</c> stands for there.</summary>
    public (TypeSymbol Object, TypeSymbol Key, List<TypeSymbol> Candidates)? Element { get; init; }

    public List<TypeSymbol>[] Candidates { get; }

    public List<TypeSymbol>[] Contra { get; }

    public TypeSymbol?[] Fixed { get; }

    /// <summary>Candidates from the contextual return type; used only when the arguments give none.</summary>
    public List<TypeSymbol>[] ReturnCands { get; }

    /// <summary>Candidates from a value that may hold only some of the parameter's properties; used when nothing gives it whole.</summary>
    public List<TypeSymbol>[] Partials { get; }

    public int IndexOf(TypeSymbol tp)
    {
        for (int i = 0; i < TypeParameters.Count; i++)
        {
            if (ReferenceEquals(TypeParameters[i], tp))
            {
                return i;
            }
        }

        return -1;
    }
}

internal sealed partial class TypeStore
{
    internal void InferFrom(TypeSymbol source, TypeSymbol target, InferenceContext ctx, bool contra = false, int depth = 0)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (depth > 12 || source.IsError)
        {
            return;
        }

        if (!target.IsGeneric)
        {
            return;
        }

        if (target.Kind == TypeKind.TypeParameter)
        {
            int i = ctx.IndexOf(target);
            if (i >= 0)
            {
                (contra ? ctx.Contra[i] : ctx.Candidates[i]).Add(source);
            }

            return;
        }

        if (target.Kind == TypeKind.Union)
        {
            // remove the parts of the source that match non-generic target members, then infer to the generic ones
            var generic = target.Types.Where(m => m.IsGeneric).ToList();
            var fixedParts = target.Types.Where(m => !m.IsGeneric).ToList();
            IEnumerable<TypeSymbol> srcParts = Constituents(source);
            var remaining = srcParts.Where(sp => !fixedParts.Any(f => IsAssignable(sp, f) && !generic.Any(g => g.Kind != TypeKind.TypeParameter))).ToList();
            if (remaining.Count == 0)
            {
                return;
            }

            var naked = generic.Where(g => g.Kind == TypeKind.TypeParameter).ToList();
            var structured = generic.Where(g => g.Kind != TypeKind.TypeParameter).ToList();
            foreach (var g in structured)
            {
                foreach (var sp in remaining)
                {
                    InferFrom(sp, g, ctx, contra, depth + 1);
                }
            }

            if (naked.Count == 1)
            {
                var rem2 = remaining.Where(sp => !structured.Any(g => IsAssignableIgnoringGenerics(sp, g))).ToList();
                if (rem2.Count > 0)
                {
                    InferFrom(Union(rem2), naked[0], ctx, contra, depth + 1);
                }
            }
            else
            {
                foreach (var n in naked)
                {
                    InferFrom(Union(remaining), n, ctx, contra, depth + 1);
                }
            }

            return;
        }

        if (target.Kind == TypeKind.Intersection)
        {
            foreach (var m in target.Types)
            {
                InferFrom(source, m, ctx, contra, depth + 1);
            }

            return;
        }

        if (source.Kind == TypeKind.Union)
        {
            foreach (var m in source.Types)
            {
                InferFrom(m, target, ctx, contra, depth + 1);
            }

            return;
        }

        if (ctx.Element is { } element && target.Kind == TypeKind.IndexedAccess && ReferenceEquals(target.Operand, element.Object) && ReferenceEquals(target.Index, element.Key))
        {
            element.Candidates.Add(source);
            return;
        }

        switch (target.Kind)
        {
            case TypeKind.KeyOf:
                // keyof T from a literal: T is unknowable; skip
                return;
            case TypeKind.Conditional when target is { IntrinsicName: "Awaited", Operand: { } awaited }:
                InferFrom(source, awaited, ctx, contra, depth + 1);
                return;
            case TypeKind.IndexedAccess or TypeKind.Conditional:
                return;
            case TypeKind.Mapped:
                InferFromMapped(source, target, ctx, contra, depth);
                return;
            case TypeKind.Tuple:
                InferFromTuple(source, target, ctx, contra, depth);
                return;
            case TypeKind.TemplateLiteral:
                InferFromTemplate(source, target, ctx, contra, depth);
                return;
        }

        if (target.Target is not null && target.TypeArguments.Count > 0)
        {
            // same generic declaration: compare arguments pairwise
            var match = FindReference(source, target.Target);
            if (match is not null)
            {
                for (int i = 0; i < Math.Min(match.TypeArguments.Count, target.TypeArguments.Count); i++)
                {
                    InferFrom(match.TypeArguments[i], target.TypeArguments[i], ctx, contra, depth + 1);
                }

                return;
            }

            if (target.Target.ModulePath == "lib" && target.Target.Name is "Iterable" or "ReadonlyArray" or "ArrayLike" or "Array" or "IterableIterator" or "Iterator")
            {
                var el = IterationElementType(source);
                if (el is not null)
                {
                    InferFrom(el, target.TypeArguments[0], ctx, contra, depth + 1);
                    return;
                }
            }

            if (target.Target.ModulePath == "lib" && target.Target.Name is "PromiseLike" or "Promise")
            {
                var inner = AwaitedElement(source);
                if (inner is not null)
                {
                    InferFrom(inner, target.TypeArguments[0], ctx, contra, depth + 1);
                    return;
                }
            }
        }

        if (target.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class)
        {
            var sApp = IsObjectKind(source.Kind) ? source : Apparent(source);
            if (sApp is null)
            {
                return;
            }

            foreach (var tm in AllMembers(target).Values)
            {
                if (!tm.Type.IsGeneric)
                {
                    continue;
                }

                var sm = FindProperty(sApp, tm.Name);
                if (sm is not null)
                {
                    InferFrom(sm.Type, tm.Type, ctx, contra, depth + 1);
                }
            }

            foreach (var tsig in target.CallSignatures)
            {
                if (sApp.CallSignatures.Count > 0)
                {
                    InferFromSignature(sApp.CallSignatures[^1], tsig, ctx, contra, depth + 1);
                }
            }

            foreach (var tsig in target.ConstructSignatures)
            {
                if (sApp.ConstructSignatures.Count > 0)
                {
                    InferFromSignature(sApp.ConstructSignatures[^1], tsig, ctx, contra, depth + 1);
                }
            }

            if (target.StringIndex is { } tsi && tsi.ValueType.IsGeneric)
            {
                if ((sApp.StringIndex ?? (sApp.Kind == TypeKind.Intersection ? sApp.Types.Select(x => x.StringIndex).FirstOrDefault(x => x is not null) : null)) is { } ssi)
                {
                    InferFrom(ssi.ValueType, tsi.ValueType, ctx, contra, depth + 1);
                }
                else if (sApp.Kind == TypeKind.Object)
                {
                    foreach (var m in AllMembers(sApp).Values)
                    {
                        InferFrom(m.Type, tsi.ValueType, ctx, contra, depth + 1);
                    }
                }
            }

            if (target.NumberIndex is { } tni && tni.ValueType.IsGeneric)
            {
                if (IsArrayReference(sApp))
                {
                    InferFrom(sApp.TypeArguments[0], tni.ValueType, ctx, contra, depth + 1);
                }
                else if (sApp.NumberIndex is { } sni)
                {
                    InferFrom(sni.ValueType, tni.ValueType, ctx, contra, depth + 1);
                }
            }
        }
    }

    private void InferFromTuple(TypeSymbol source, TypeSymbol target, InferenceContext ctx, bool contra, int depth)
    {
        int spread = -1;
        for (int i = 0; i < target.Types.Count && spread < 0; i++)
        {
            if (target.TupleElements[i].IsRest || target.TupleElements[i].IsVariadic)
            {
                spread = i;
            }
        }

        if (source.Kind != TypeKind.Tuple)
        {
            if (IsArrayReference(source) && spread >= 0)
            {
                InferFrom(target.TupleElements[spread].IsRest ? source.TypeArguments[0] : source, target.Types[spread], ctx, contra, depth + 1);
            }

            return;
        }

        if (spread < 0)
        {
            for (int i = 0; i < Math.Min(source.Types.Count, target.Types.Count); i++)
            {
                InferFrom(source.Types[i], target.Types[i], ctx, contra, depth + 1);
            }

            return;
        }

        // the elements before and after the spread match by position; it takes the rest
        int after = target.Types.Count - spread - 1;
        for (int i = 0; i < Math.Min(spread, source.Types.Count); i++)
        {
            InferFrom(source.Types[i], target.Types[i], ctx, contra, depth + 1);
        }

        int middle = Math.Max(0, source.Types.Count - spread - after);
        for (int i = 0; i < after && spread + middle + i < source.Types.Count; i++)
        {
            InferFrom(source.Types[spread + middle + i], target.Types[spread + 1 + i], ctx, contra, depth + 1);
        }

        if (target.TupleElements[spread].IsVariadic)
        {
            var elements = source.Types.Skip(spread).Take(middle).ToList();
            var infos = source.TupleElements.Skip(spread).Take(middle).ToList();
            var taken = infos is [{ IsVariadic: true }] ? elements[0] : infos is [{ IsRest: true }] ? ArrayOf(elements[0]) : Tuple(elements, infos, source.IsReadonlyTuple);
            InferFrom(taken, target.Types[spread], ctx, contra, depth + 1);
            return;
        }

        for (int i = 0; i < middle; i++)
        {
            InferFrom(source.Types[spread + i], target.Types[spread], ctx, contra, depth + 1);
        }
    }

    private bool IsAssignableIgnoringGenerics(TypeSymbol s, TypeSymbol g) =>
        g.Target is not null && FindReference(s, g.Target) is not null;

    private void InferFromMapped(TypeSymbol source, TypeSymbol target, InferenceContext ctx, bool contra, int depth)
    {
        // { [K in keyof T]: X } from an object: T is built from the object property by property (homomorphic reverse inference)
        var mi = target.Mapped!;
        if (mi.Source is { Kind: TypeKind.TypeParameter } sp && ctx.IndexOf(sp) >= 0)
        {
            var whole = ReverseMapped(source, sp, mi, depth) ?? (IsObjectKind(source.Kind) ? source : null);
            if (whole is not null)
            {
                (mi.OptionalModifier is "?" or "+?" ? ctx.Partials : ctx.Candidates)[ctx.IndexOf(sp)].Add(whole);
            }
        }
    }

    /// <summary>
    /// Where the template wraps <c>T[K]</c>, as in <c>{ [K in keyof T]: Box&lt;T[K]&gt; }</c>, what each property of <paramref name="source"/>
    /// says <c>T[K]</c> is. Null when the template is <c>T[K]</c> itself or nothing can be read out of it: then the source stands for T.
    /// </summary>
    private TypeSymbol? ReverseMapped(TypeSymbol source, TypeSymbol sp, MappedInfo mi, int depth)
    {
        var template = mi.Template;
        if (!template.IsGeneric || template.Kind == TypeKind.IndexedAccess && ReferenceEquals(template.Operand, sp) && ReferenceEquals(template.Index, mi.Parameter))
        {
            return null;
        }

        bool read = false;
        TypeSymbol Element(TypeSymbol held)
        {
            var found = new List<TypeSymbol>();
            var inner = new InferenceContext([]) { Element = (sp, mi.Parameter, found) };
            InferFrom(held, template, inner, false, depth + 1);
            if (found.Count == 0)
            {
                return Unknown;
            }

            read = true;
            return found.FirstOrDefault(x => found.All(y => IsAssignable(y, x))) ?? Union(found);
        }

        TypeSymbol result;
        if (source.Kind == TypeKind.Tuple)
        {
            result = Tuple(source.Types.Select(Element).ToList(), source.TupleElements, source.IsReadonlyTuple);
        }
        else if (IsArrayReference(source))
        {
            result = ArrayOf(Element(source.TypeArguments[0]));
        }
        else if (IsObjectKind(source.Kind))
        {
            var members = new List<MemberSymbol>();
            foreach (var m in AllMembers(source).Values)
            {
                CheckCancellation.Poll();
                members.Add(new MemberSymbol(m.Name, Element(m.Type))
                {
                    Kind = MemberKind.Property,
                    IsOptional = m.IsOptional && mi.OptionalModifier is not ("?" or "+?"),
                    IsReadonly = m.IsReadonly,
                    Span = m.Span,
                });
            }

            result = NewObject(members, [], [], null, null, []);
        }
        else
        {
            return null;
        }

        return read ? result : null;
    }

    private void InferFromSignature(SignatureSymbol source, SignatureSymbol target, InferenceContext ctx, bool contra, int depth)
    {
        source = ExpandRest(source);
        int n = Math.Max(source.Parameters.Count, target.Parameters.Count);
        if (target.HasRest && target.Parameters[^1].Type is { IsGeneric: true } gathered && !IsArrayReference(gathered))
        {
            // `(...args: A) => R`: A is the list of the source's remaining parameters
            n = target.Parameters.Count - 1;
            if (n <= source.Parameters.Count)
            {
                InferFrom(RestOfSignature(source, n), gathered, ctx, !contra, depth + 1);
            }
        }

        for (int i = 0; i < n; i++)
        {
            var sp = ParamTypeAt(source, i);
            var tp = ParamTypeAt(target, i);
            if (sp is not null && tp is not null)
            {
                InferFrom(sp, tp, ctx, !contra, depth + 1);
            }
        }

        InferFrom(source.ReturnType, target.ReturnType, ctx, contra, depth + 1);
        if (source.Predicate is { Type: { } tested } from && target.Predicate is { Type: { } asked } to && from.ParameterIndex == to.ParameterIndex)
        {
            InferFrom(tested, asked, ctx, contra, depth + 1);
        }
    }

    /// <summary>Finds the instantiation of <paramref name="decl"/> among the type and its base types.</summary>
    internal TypeSymbol? FindReference(TypeSymbol t, TypeSymbol decl, int depth = 0)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (depth > 8)
        {
            return null;
        }

        if (ReferenceEquals(t.Target, decl) || (ReferenceEquals(t, decl) && t.TypeParameters.Count == 0))
        {
            return t;
        }

        if (t.Kind == TypeKind.Tuple && decl.Name is "Array" or "ReadonlyArray" && decl.ModulePath == "lib")
        {
            return ArrayOf(Union(t.Types));
        }

        if (t.Kind is TypeKind.Interface or TypeKind.Class or TypeKind.Object)
        {
            foreach (var b in t.BaseTypes)
            {
                var r = FindReference(b, decl, depth + 1);
                if (r is not null)
                {
                    return r;
                }
            }
        }

        return null;
    }

    /// <summary>Element type produced by iterating a value (`for (x of v)`, spread), or null when not iterable.</summary>
    public TypeSymbol? IterationElementType(TypeSymbol t, bool isAsync = false)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (t.Kind == TypeKind.Union)
        {
            var parts = new List<TypeSymbol>();
            foreach (var m in t.Types)
            {
                var e = IterationElementType(m, isAsync);
                if (e is null)
                {
                    return null;
                }

                parts.Add(e);
            }

            return Union(parts);
        }

        if (t.Kind == TypeKind.Any)
        {
            return t;
        }

        if (!isAsync)
        {
            if (t.Kind is TypeKind.String or TypeKind.StringLiteral)
            {
                return String;
            }

            if (t.Kind == TypeKind.Tuple)
            {
                return Union(t.Types);
            }

            if (IsArrayReference(t))
            {
                return t.TypeArguments[0];
            }
        }

        // `...args` of `Parameters<F>` or `T[K]` iterates as what it is constrained to
        if (t.Kind is TypeKind.Conditional or TypeKind.IndexedAccess && BaseConstraint(t) is { IsGeneric: false } constraint)
        {
            return IterationElementType(constraint, isAsync);
        }

        var ap = Apparent(t);
        if (ap is null)
        {
            return null;
        }

        var iterFn = FindProperty(ap, isAsync ? "@@asyncIterator" : "@@iterator");
        if (iterFn is null)
        {
            return null;
        }

        var sig = iterFn.Type.CallSignatures is [var first, ..] ? first : null;
        if (sig is null)
        {
            return null;
        }

        var iter = sig.ReturnType;
        var next = FindProperty(iter, "next");
        var nextSig = next?.Type.CallSignatures is [var firstNext, ..] ? firstNext : null;
        if (nextSig is null)
        {
            return null;
        }

        var res = nextSig.ReturnType;
        if (isAsync)
        {
            res = AwaitedElement(res) ?? res;
        }

        // IteratorResult<T, R> = IteratorYieldResult<T> | IteratorReturnResult<R>: take `value` of the member whose `done` is not true
        var values = new List<TypeSymbol>();
        foreach (var m in Constituents(res))
        {
            var done = FindProperty(m, "done");
            if (done is not null && done.Type.Kind == TypeKind.BooleanLiteral && (bool)done.Type.Value! == true)
            {
                continue;
            }

            var v = FindProperty(m, "value");
            if (v is not null)
            {
                values.Add(v.Type);
            }
        }

        return values.Count == 0 ? Unknown : Union(values);
    }

    /// <summary>`Promise&lt;T&gt;`/`PromiseLike&lt;T&gt;`/thenable → T (one level), else null.</summary>
    public TypeSymbol? AwaitedElement(TypeSymbol t)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (t.Kind == TypeKind.Union)
        {
            return Union(t.Types.Select(m => AwaitedElement(m) ?? m));
        }

        if (t.Kind is TypeKind.Any or TypeKind.Unknown)
        {
            return null;
        }

        if (t.Target is { ModulePath: "lib", Name: "Promise" or "PromiseLike" } && t.TypeArguments.Count == 1)
        {
            return t.TypeArguments[0];
        }

        if (t.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class)
        {
            var then = FindProperty(t, "then");
            var sig = then?.Type.CallSignatures is [var firstThen, ..] ? firstThen : null;
            if (sig is not null && sig.Parameters.Count > 0)
            {
                var cb = sig.Parameters[0].Type;
                var cbNonNull = Constituents(cb).FirstOrDefault(x => x.CallSignatures.Count > 0);
                var cbSig = cbNonNull?.CallSignatures is [var firstCallback, ..] ? firstCallback : null;
                if (cbSig is not null && cbSig.Parameters.Count > 0)
                {
                    return cbSig.Parameters[0].Type;
                }
            }
        }

        return null;
    }

    /// <summary>Recursively unwraps promises: the type of `await x`.</summary>
    public TypeSymbol Awaited(TypeSymbol t, int depth = 0)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (depth > 8)
        {
            return t;
        }

        if (t.Kind == TypeKind.Union)
        {
            return Union(t.Types.Select(m => Awaited(m, depth + 1)));
        }

        var inner = AwaitedElement(t);
        return inner is null ? t : Awaited(inner, depth + 1);
    }

    /// <summary>Resolves the inferred type for type parameter <paramref name="i"/>.</summary>
    internal TypeSymbol Inferred(InferenceContext ctx, int i, TypeMapper? soFar = null, bool preserveLiterals = false)
    {
        if (ctx.Fixed[i] is { } f)
        {
            return f;
        }

        var tp = ctx.TypeParameters[i];
        var found = ctx.Candidates[i].Count > 0 ? ctx.Candidates[i] : ctx.Partials[i];
        var cands = found.Where(x => x.Kind != TypeKind.Never || found.All(y => y.Kind == TypeKind.Never)).ToList();
        TypeSymbol result;
        if (cands.Count > 0)
        {
            bool expected = ctx.ReturnCands[i].Any(r => Constituents(r).Any(x => x.IsLiteral || x.Kind == TypeKind.TemplateLiteral));
            bool keep = expected || preserveLiterals || tp.IsConstParameter || (tp.Constraint is { } c0 && MentionsPrimitive(c0));
            var list = expected ? cands.Select(Regular).ToList() : keep ? cands : cands.Select(Widen).ToList();
            // With no single supertype, literals of one primitive make a union; otherwise the first stands and the argument check reports the offending argument.
            // What the result is expected to be settles candidates that do not settle it themselves.
            result = list.FirstOrDefault(x => list.All(y => IsAssignable(y, x)))
                ?? (ExpectedFromResult(ctx, i) is { } wanted && list.All(y => IsAssignable(y, wanted)) ? wanted : tp.IsConstParameter || !tp.HasNoInfer && LiteralsOfOneBase(list) ? Union(list) : list[0]);
        }
        else if (ctx.Contra[i].Count > 0)
        {
            var list = ctx.Contra[i];
            result = list.FirstOrDefault(x => list.All(y => IsAssignable(x, y))) ?? list[0];
        }
        else if (ctx.ReturnCands[i].Count > 0)
        {
            result = Widen(ctx.ReturnCands[i][0]);
        }
        else if (tp.Default is { } d)
        {
            result = soFar is not null ? Substitute(d, soFar) : d;
        }
        else if (tp.Constraint is { } c)
        {
            result = soFar is not null ? Substitute(c, soFar) : c;
        }
        else
        {
            result = Unknown;
        }

        if (tp.Constraint is { } cons && cands.Count > 0)
        {
            var consS = Substitute(soFar is not null ? Substitute(cons, soFar) : cons, new TypeMapper([tp], [result]));
            if (!IsAssignable(result, consS))
            {
                result = consS;
            }
        }

        return result;
    }

    private bool LiteralsOfOneBase(List<TypeSymbol> types)
    {
        var first = BaseOf(types[0]);
        return types.All(t => t.IsLiteral && ReferenceEquals(BaseOf(t), first))
            || types.All(t => t.Kind == TypeKind.EnumMember && ReferenceEquals(t.Target, types[0].Target));
    }

    private bool MentionsPrimitive(TypeSymbol c) => Constituents(c).Any(x => x.Kind is TypeKind.String or TypeKind.Number or TypeKind.BigInt or TypeKind.Symbol or TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.KeyOf or TypeKind.EnumMember || (x.Kind == TypeKind.Union));

    internal TypeMapper InferredMapper(InferenceContext ctx, IReadOnlyList<TypeSymbol>? returnTopLevel = null)
    {
        var to = new List<TypeSymbol>();
        var mapper = TypeMapper.Empty;
        for (int i = 0; i < ctx.TypeParameters.Count; i++)
        {
            bool preserve = returnTopLevel is not null && returnTopLevel.Contains(ctx.TypeParameters[i]);
            var t = Inferred(ctx, i, mapper, preserve);
            to.Add(t);
            mapper = new TypeMapper(ctx.TypeParameters.Take(i + 1).ToList(), to.ToList());
        }

        return new TypeMapper(ctx.TypeParameters, to);
    }

    private SignatureSymbol InstantiateForTarget(SignatureSymbol ss, SignatureSymbol ts)
    {
        var ctx = new InferenceContext(ss.TypeParameters);
        int n = Math.Min(ss.Parameters.Count, ts.Parameters.Count);
        for (int i = 0; i < n; i++)
        {
            var sp = ParamTypeAt(ss, i);
            var tp = ParamTypeAt(ts, i);
            if (sp is not null && tp is not null)
            {
                InferFrom(tp, sp, ctx);
            }
        }

        InferFrom(ts.ReturnType, ss.ReturnType, ctx);
        var mapper = InferredMapper(ctx);
        var inst = SubstituteSignature(ss, mapper);
        inst.TypeParameters = [];
        return inst;
    }
}
