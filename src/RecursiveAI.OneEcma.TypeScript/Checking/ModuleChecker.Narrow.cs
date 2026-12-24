using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    // ---------- references ----------

    /// <summary>Stable key for narrowable references: `s12`, `s12.kind`, `this.x`, `s3.items.0`.</summary>
    // a reference longer than this is not narrowed: building its key again at every link would take quadratic time
    private const int MaxReferenceLinks = 128;

    internal string? RefKey(Expression e) => RefKey(e, 0);

    private string? RefKey(Expression e, int links)
    {
        if (links > MaxReferenceLinks)
        {
            return null;
        }

        switch (e)
        {
            case Identifier id:
                {
                    var sym = CurrentScope.LookupValue(id.Name);
                    return sym is null ? null : SymKey(sym);
                }

            case ThisExpression:
                return "this";
            case SuperExpression:
                return "super";
            case AssignmentExpression { Operator: "=" } assignment:
                return RefKey(assignment.Left, links + 1);
            case ParenthesizedExpression p:
                return RefKey(p.Expression, links + 1);
            case NonNullExpression nn:
                return RefKey(nn.Expression, links + 1);
            case MemberExpression { Property: Identifier pid } m:
                {
                    var b = RefKey(m.Object, links + 1);
                    return b is null ? null : b + "." + pid.Name;
                }

            case ElementAccessExpression { Index: LiteralExpression { Kind: LiteralKind.String } sl } ea:
                {
                    var b = RefKey(ea.Object, links + 1);
                    return b is null ? null : b + "." + sl.Value;
                }

            case ElementAccessExpression { Index: LiteralExpression { Kind: LiteralKind.Number } nl } ea2:
                {
                    var b = RefKey(ea2.Object, links + 1);
                    return b is null ? null : b + "." + nl.Raw;
                }

            case ElementAccessExpression { Index: TemplateExpression { Expressions.Count: 0, Quasis: [var quasi, ..] } } ea3:
                {
                    var b = RefKey(ea3.Object, links + 1);
                    return b is null ? null : b + "." + quasi.Cooked;
                }

            // `obj[key]` is the same reference each time while neither name can change
            case ElementAccessExpression { Index: Identifier index } ea4 when CurrentScope.LookupValue(index.Name)?.Resolved() is { } key && (key.IsConst || key.LastAssignment == 0):
                {
                    var b = RefKey(ea4.Object, links + 1);
                    return b is null ? null : b + ".[" + SymKey(key) + "]";
                }
        }

        return null;
    }

    private bool RootIsConst(Expression e)
    {
        while (true)
        {
            switch (e)
            {
                case Identifier id: return CurrentScope.LookupValue(id.Name)?.Resolved() is { IsConst: true };
                case MemberExpression m: e = m.Object; break;
                case ElementAccessExpression ea: e = ea.Object; break;
                case NonNullExpression nn: e = nn.Expression; break;
                case ParenthesizedExpression p: e = p.Expression; break;
                default: return false;
            }
        }
    }

    private T WithFlow<T>(Flow flow, Func<T> f)
    {
        var branch = flow;
        var saved = _ctx;
        _ctx = _ctx with { Flow = branch };
        T r;
        try
        {
            r = f();
        }
        finally
        {
            _ctx = saved;
        }

        foreach (var k in branch.Assigned)
        {
            saved.Flow.Invalidate(k);
        }

        return r;
    }

    private TypeSymbol TypeUnder(Flow flow, Expression e)
    {
        var saved = _ctx;
        _ctx = _ctx with { Flow = flow };
        try
        {
            return Speculate(() => CheckExpr(e, null));
        }
        finally
        {
            _ctx = saved;
        }
    }

    private static Flow Unreachable(Flow f)
    {
        var c = f.Clone();
        c.Unreachable = true;
        return c;
    }

    private Flow WithNarrowed(Flow flow, Expression refExpr, TypeSymbol t)
    {
        string? key = RefKey(refExpr);
        if (key is null)
        {
            return flow;
        }

        var c = flow.Clone();
        c.Invalidate(key + ".");
        c.Set(key, t, RootIsConst(refExpr));
        return c;
    }

    // ---------- conditions ----------

    /// <summary>A condition that is not put together from other conditions.</summary>
    private Flow NarrowSimple(Expression e, bool truthy, Flow flow)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        Store.ConditionSteps++;
        if (flow.Unreachable)
        {
            return flow;
        }

        switch (e)
        {
            case LiteralExpression { Kind: LiteralKind.True }:
                return truthy ? flow : Unreachable(flow);
            case LiteralExpression { Kind: LiteralKind.False }:
                return truthy ? Unreachable(flow) : flow;
            case BinaryExpression b:
                switch (b.Operator)
                {
                    case "==" or "!=" or "===" or "!==":
                        return NarrowEquality(b, truthy == (b.Operator is "==" or "==="), b.Operator is "==" or "!=", flow);
                    case "instanceof":
                        return NarrowInstanceof(b, truthy, flow);
                    case "in":
                        return NarrowIn(b, truthy, flow);
                }

                return flow;
            case CallExpression call:
                return NarrowCall(call, truthy, flow);
            default:
                return NarrowTruthiness(e, truthy, NarrowAliasedCondition(e, truthy, flow));
        }
    }

    private Flow NarrowTruthiness(Expression e, bool truthy, Flow flow)
    {
        var result = flow;
        if (truthy)
        {
            result = NarrowOptionalChainBase(e, flow);
        }

        if (RefKey(e) is null)
        {
            return result;
        }

        var t = TypeUnder(result, e);
        var n = truthy ? TruthyNarrow(t) : FalsyNarrow(t);
        result = WithNarrowed(result, e, n);
        return NarrowTruthyDiscriminant(SourceMember(e) ?? e, truthy, result);
    }

    private TypeSymbol TruthyNarrow(TypeSymbol t)
    {
        if (t.Kind == TypeKind.Unknown)
        {
            return TruthyUnknown;
        }

        if (t.Kind == TypeKind.Any || t.IsError)
        {
            return t;
        }

        var r = TruthyPart(t);
        return r;
    }

    private TypeSymbol FalsyNarrow(TypeSymbol t)
    {
        if (t.Kind is TypeKind.Any or TypeKind.Unknown || t.IsError)
        {
            return t;
        }

        return FalsyPart(t);
    }

    private Flow NarrowOptionalChainBase(Expression e, Flow flow)
    {
        // `a?.b` or `a?.()` being truthy proves `a` is not nullish
        var cur = e;
        var bases = new List<Expression>();
        while (true)
        {
            switch (cur)
            {
                case MemberExpression { IsOptional: true } m: bases.Add(m.Object); cur = m.Object; continue;
                case ElementAccessExpression { IsOptional: true } ea: bases.Add(ea.Object); cur = ea.Object; continue;
                case CallExpression { IsOptional: true } c: bases.Add(c.Callee); cur = c.Callee; continue;
                case MemberExpression m2: cur = m2.Object; continue;
                case ElementAccessExpression ea2: cur = ea2.Object; continue;
                case CallExpression c2: cur = c2.Callee; continue;
                case NonNullExpression nn: cur = nn.Expression; continue;
                case ParenthesizedExpression p: cur = p.Expression; continue;
            }

            break;
        }

        // the innermost base first, so that the ones built on it are read through its narrowed type
        for (int i = bases.Count - 1; i >= 0; i--)
        {
            if (RefKey(bases[i]) is not null)
            {
                flow = WithNarrowed(flow, bases[i], RemoveNullish(TypeUnder(flow, bases[i])));
            }
        }

        return flow;
    }

    // ---------- equality ----------

    private static bool IsNullishLiteral(Expression e, out bool isNull)
    {
        DeepSource.Check();
        isNull = false;
        switch (e)
        {
            case LiteralExpression { Kind: LiteralKind.Null }: isNull = true; return true;
            case Identifier { Name: "undefined" }: return true;
            case UnaryExpression { Operator: "void" }: return true;
            case ParenthesizedExpression p: return IsNullishLiteral(p.Expression, out isNull);
        }

        return false;
    }

    private Flow NarrowEquality(BinaryExpression b, bool assumeEq, bool loose, Flow flow)
    {
        var l = Unparen(b.Left);
        var r = Unparen(b.Right);
        flow = NarrowChainByEquality(r, l, assumeEq, NarrowChainByEquality(l, r, assumeEq, flow));

        // typeof x === "string"
        if (l is UnaryExpression { Operator: "typeof" } tl && r is LiteralExpression { Kind: LiteralKind.String } rs)
        {
            return NarrowTypeof(tl.Operand, rs.Value, assumeEq, flow);
        }

        if (r is UnaryExpression { Operator: "typeof" } tr && l is LiteralExpression { Kind: LiteralKind.String } ls)
        {
            return NarrowTypeof(tr.Operand, ls.Value, assumeEq, flow);
        }

        // x === null / undefined
        if (IsNullishLiteral(r, out bool rNull))
        {
            return NarrowNullish(l, rNull, loose, assumeEq, flow);
        }

        if (IsNullishLiteral(l, out bool lNull))
        {
            return NarrowNullish(r, lNull, loose, assumeEq, flow);
        }

        var result = flow;
        var lt = TypeUnder(flow, l);
        var rt = TypeUnder(flow, r);
        result = NarrowByUnit(l, lt, rt, assumeEq, result);
        result = NarrowByUnit(r, rt, lt, assumeEq, result);

        // discriminant: x.kind === "a" narrows x
        result = NarrowDiscriminant(l, rt, assumeEq, result);
        result = NarrowDiscriminant(r, lt, assumeEq, result);
        if (SourceMember(l) is { } leftSource)
        {
            result = NarrowDiscriminant(leftSource, rt, assumeEq, result);
        }

        if (SourceMember(r) is { } rightSource)
        {
            result = NarrowDiscriminant(rightSource, lt, assumeEq, result);
        }

        return result;
    }

    private static Expression Unparen(Expression e)
    {
        while (e is ParenthesizedExpression p)
        {
            e = p.Expression;
        }

        return e;
    }

    private static bool IsUnitLiteral(TypeSymbol t) => t.Kind is TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigIntLiteral or TypeKind.Null or TypeKind.Undefined or TypeKind.EnumMember;

    private Flow NarrowByUnit(Expression target, TypeSymbol targetType, TypeSymbol otherType, bool assumeEq, Flow flow)
    {
        if (RefKey(target) is null || targetType.Kind is TypeKind.Any || targetType.IsError)
        {
            return flow;
        }

        var other = Store.Regular(otherType);
        if (IsUnitLiteral(other))
        {
            var cs = Store.Constituents(targetType);
            if (assumeEq)
            {
                var kept = new List<TypeSymbol>();
                foreach (var c in cs)
                {
                    if (c.Kind == TypeKind.Unknown || c.Kind == TypeKind.TypeParameter)
                    {
                        kept.Add(other);
                    }
                    else if (Store.IsComparable(c, other))
                    {
                        kept.Add(IsUnitLiteral(c) ? c : other);
                    }
                }

                return WithNarrowed(flow, target, Store.Union(kept));
            }

            return WithNarrowed(flow, target, Store.Union(cs.Where(c => !(IsUnitLiteral(c) && ReferenceEquals(Store.Regular(c), other)))));
        }

        if (assumeEq && otherType.Kind is not (TypeKind.Any or TypeKind.Unknown) && targetType.Kind == TypeKind.Union)
        {
            var kept = Store.Constituents(targetType).Where(c => Store.IsComparable(c, otherType)).ToList();
            if (kept.Count > 0)
            {
                return WithNarrowed(flow, target, Store.Union(kept));
            }
        }

        return flow;
    }

    private Flow NarrowDiscriminant(Expression discr, TypeSymbol valueType, bool assumeEq, Flow flow)
    {
        var (subject, name) = DiscriminantParts(discr);
        if (subject is null || name is null || RefKey(subject) is null)
        {
            return flow;
        }

        var other = Store.Regular(valueType);
        if (!IsUnitLiteral(other))
        {
            return flow;
        }

        var objType = TypeUnder(flow, subject);
        // a union already narrowed to its last member can still be ruled out
        if (objType.Kind != TypeKind.Union && objType.Kind != TypeKind.Enum && TypeUnder(Flow.Empty(), subject).Kind != TypeKind.Union)
        {
            return flow;
        }

        var kept = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(objType))
        {
            if (DiscriminantType(c, name) is not { } pt)
            {
                kept.Add(c);
                continue;
            }

            if (assumeEq)
            {
                if (Store.IsComparable(pt, other))
                {
                    kept.Add(c);
                }
            }
            else
            {
                // removed only when the property can have no other value
                bool exact = Store.Constituents(pt).All(x => IsUnitLiteral(x) && ReferenceEquals(Store.Regular(x), other));
                if (!exact)
                {
                    kept.Add(c);
                }
            }
        }

        return WithNarrowed(flow, subject, Store.Union(kept));
    }

    /// <summary><c>x.kind</c> or <c>x[0]</c> as the object and the key that tells its types apart.</summary>
    private static (Expression? Subject, string? Name) DiscriminantParts(Expression discriminant) => discriminant switch
    {
        MemberExpression { Property: Identifier property } member => (member.Object, property.Name),
        ElementAccessExpression { Index: LiteralExpression { Kind: LiteralKind.Number or LiteralKind.String } index } access => (access.Object, index.Value),
        _ => (null, null),
    };

    private TypeSymbol? DiscriminantType(TypeSymbol holder, string name)
    {
        if (holder.Kind == TypeKind.Tuple && int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int at))
        {
            return at >= holder.Types.Count ? null : holder.TupleElements[at].IsOptional ? Store.Union(holder.Types[at], Store.Undefined) : holder.Types[at];
        }

        return Store.FindProperty(holder, name) is not { } p ? null : p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type;
    }

    private Flow NarrowNullish(Expression target, bool isNullLiteral, bool loose, bool assumeEq, Flow flow)
    {
        if (RefKey(target) is null)
        {
            return flow;
        }

        var t = TypeUnder(flow, target);
        var result = flow;
        if (t.Kind == TypeKind.Any || t.IsError)
        {
            return flow;
        }

        var cs = Store.Constituents(t);
        bool Matches(TypeSymbol c) => loose
            ? c.Kind is TypeKind.Null or TypeKind.Undefined or TypeKind.Void
            : (isNullLiteral ? c.Kind == TypeKind.Null : c.Kind is TypeKind.Undefined or TypeKind.Void);
        if (assumeEq)
        {
            var kept = cs.Where(Matches).ToList();
            if (cs.Any(c => c.Kind is TypeKind.Unknown or TypeKind.TypeParameter))
            {
                kept.AddRange(cs.Where(c => c.Kind is TypeKind.Unknown or TypeKind.TypeParameter));
            }

            if (kept.Count == 0 && !loose)
            {
                kept.Add(isNullLiteral ? Store.Null : Store.Undefined);
                return WithNarrowed(result, target, Store.Never);
            }

            return WithNarrowed(result, target, Store.Union(kept));
        }

        // `unknown` that is not null can be told apart by `typeof` like any other value
        result = WithNarrowed(result, target, t.Kind == TypeKind.Unknown && (loose || isNullLiteral) ? TruthyUnknown : Store.Union(cs.Where(c => !Matches(c))));
        return result;
    }

    private Flow NarrowTypeof(Expression operand, string tag, bool assumeEq, Flow flow)
    {
        if (RefKey(operand) is null)
        {
            return flow;
        }

        var t = TypeUnder(flow, operand);
        if (t.IsError)
        {
            return flow;
        }

        var kept = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(t))
        {
            if (ReferenceEquals(c, _truthyUnknown))
            {
                var tagged = assumeEq ? TypeForTag(tag) : null;
                kept.Add(tagged is null ? c : RemoveNullish(tagged));
                continue;
            }

            switch (c.Kind)
            {
                case TypeKind.Any:
                    kept.Add(assumeEq ? TypeForTag(tag) ?? c : c);
                    break;
                case TypeKind.Unknown:
                    if (assumeEq)
                    {
                        kept.Add(TypeForTag(tag) ?? c);
                    }
                    else
                    {
                        kept.Add(c);
                    }

                    break;
                case TypeKind.TypeParameter:
                    kept.Add(c);
                    break;
                default:
                    {
                        string? ct = TypeofTag(c);
                        bool matches = ct == tag;
                        if (assumeEq ? matches : !matches)
                        {
                            kept.Add(c);
                        }

                        break;
                    }
            }
        }

        return WithNarrowed(flow, operand, Store.Union(kept));
    }

    private TypeSymbol? TypeForTag(string tag) => tag switch
    {
        "string" => Store.String,
        "number" => Store.Number,
        "bigint" => Store.BigInt,
        "boolean" => Store.Boolean,
        "symbol" => Store.Symbol,
        "undefined" => Store.Undefined,
        "object" => Store.Union(Store.NonPrimitive, Store.Null),
        "function" => Store.GlobalType("Function"),
        _ => null,
    };

    private static string? TypeofTag(TypeSymbol c)
    {
        switch (c.Kind)
        {
            case TypeKind.String or TypeKind.StringLiteral: return "string";
            case TypeKind.Number or TypeKind.NumberLiteral: return "number";
            case TypeKind.EnumMember: return c.Value is string ? "string" : "number";
            case TypeKind.Enum: return c.Types.Count > 0 && c.Types[0].Value is string ? "string" : "number";
            case TypeKind.BigInt or TypeKind.BigIntLiteral: return "bigint";
            case TypeKind.BooleanLiteral: return "boolean";
            case TypeKind.Symbol: return "symbol";
            case TypeKind.Undefined or TypeKind.Void: return "undefined";
            case TypeKind.Null: return "object";
            case TypeKind.NonPrimitive or TypeKind.Tuple: return "object";
            case TypeKind.Object or TypeKind.Interface or TypeKind.Class:
                return c.CallSignatures.Count > 0 || c.ConstructSignatures.Count > 0 ? "function" : "object";
        }

        return null;
    }

    private Flow NarrowInstanceof(BinaryExpression b, bool truthy, Flow flow)
    {
        var left = Unparen(b.Left);
        if (RefKey(left) is null)
        {
            return flow;
        }

        var rt = TypeUnder(flow, b.Right);
        var inst = InstanceTypeOf(rt);
        if (inst is null)
        {
            return flow;
        }

        var t = TypeUnder(flow, left);
        var cs = Store.Constituents(t);
        if (truthy)
        {
            var kept = new List<TypeSymbol>();
            foreach (var c in cs)
            {
                if (c.Kind is TypeKind.Any or TypeKind.Unknown)
                {
                    kept.Add(inst);
                }
                else if (Store.IsAssignable(c, inst))
                {
                    kept.Add(c);
                }
                else if (Store.IsAssignable(inst, c))
                {
                    kept.Add(inst);
                }
                else if (c.Kind is TypeKind.TypeParameter)
                {
                    kept.Add(Store.Intersection(c, inst));
                }
            }

            return WithNarrowed(flow, left, kept.Count == 0 ? inst : Store.Union(kept));
        }

        return WithNarrowed(flow, left, Store.Union(cs.Where(c => c.Kind is TypeKind.Any or TypeKind.Unknown || !Store.IsAssignable(c, inst))));
    }

    private TypeSymbol? InstanceTypeOf(TypeSymbol ctor)
    {
        if (ctor.InstanceType is { } it && ctor.Kind == TypeKind.Object)
        {
            var d = it.Declaration;
            return d.TypeParameters.Count > 0 ? Store.Reference(d, d.TypeParameters.Select(_ => Store.Any).ToList()) : d;
        }

        var sigs = ctor.ConstructSignatures;
        if (sigs.Count > 0)
        {
            var r = sigs[0].ReturnType;
            return r.IsGeneric ? Store.Substitute(r, new TypeMapper(sigs[0].TypeParameters, sigs[0].TypeParameters.Select(_ => (TypeSymbol)Store.Any).ToList())) : r;
        }

        var proto = Store.FindProperty(ctor, "prototype");
        return proto?.Type;
    }

    private Flow NarrowIn(BinaryExpression b, bool truthy, Flow flow)
    {
        var right = Unparen(b.Right);
        if (RefKey(right) is null || Unparen(b.Left) is not LiteralExpression { Kind: LiteralKind.String } lit)
        {
            return flow;
        }

        var t = TypeUnder(flow, right);
        var kept = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(t))
        {
            var p = Store.FindProperty(c, lit.Value);
            if (truthy)
            {
                if (p is not null || c.Kind is TypeKind.Any or TypeKind.Unknown || c.StringIndex is not null)
                {
                    kept.Add(c);
                }
            }
            else if (p is null || p.IsOptional)
            {
                kept.Add(c);
            }
        }

        if (kept.Count == 0 && truthy && t.Kind != TypeKind.Never)
        {
            // no member of the type has the property, so the test adds it
            var added = Store.NewObject([new MemberSymbol(lit.Value, Store.Unknown) { Kind = MemberKind.Property }], [], [], null, null, []);
            kept.AddRange(Store.Constituents(t).Select(c => Store.Intersection(c, added)));
        }

        return kept.Count == 0 ? flow : WithNarrowed(flow, right, Store.Union(kept));
    }

    private SignatureSymbol? PredicateSignature(CallExpression call, Flow flow)
    {
        var saved = _ctx;
        _ctx = _ctx with { Flow = flow };
        try
        {
            var callee = Speculate(() => CheckExpr(call.Callee, null));
            foreach (var part in Store.Constituents(callee))
            {
                var sigs = part.CallSignatures;
                foreach (var sig in sigs)
                {
                    if (sig.Predicate is not null && ArityFits(sig, call.Arguments.Count) && InstantiatePredicate(sig, call) is { } found)
                    {
                        return found;
                    }
                }
            }
        }
        finally
        {
            _ctx = saved;
        }

        return null;
    }

    // `x is NonNullable<T>` means nothing until `T` is what this call passes
    private SignatureSymbol? InstantiatePredicate(SignatureSymbol sig, CallExpression call)
    {
        if (sig.TypeParameters.Count == 0 || sig.Predicate?.Type is not { IsGeneric: true })
        {
            return sig;
        }

        var inference = new InferenceContext(sig.TypeParameters);
        if (call.TypeArguments.Count == 0)
        {
            for (int i = 0; i < call.Arguments.Count; i++)
            {
                if (Store.ParamTypeAt(sig, i) is { IsGeneric: true } parameter)
                {
                    var argument = call.Arguments[i];
                    var expected = Store.Substitute(parameter, Store.PartialMapper(inference));
                    Store.InferFrom(Speculate(() => CheckExpr(argument, expected)), parameter, inference);
                }
            }
        }

        var types = call.TypeArguments.Count > 0 ? call.TypeArguments.Select(ResolveType).ToList() : null;
        if (types is null && inference.Candidates.All(c => c.Count == 0))
        {
            // nothing says what was tested: a guard on `this` then says nothing, one on an argument stays as declared
            return sig.Predicate.ParameterIndex < 0 ? null : sig;
        }

        var mapper = types is not null && types.Count == sig.TypeParameters.Count ? new TypeMapper(sig.TypeParameters, types) : Store.InferredMapper(inference);
        var instance = Store.SubstituteSignature(sig, mapper);
        instance.TypeParameters = [];
        return instance;
    }

    private static bool ArityFits(SignatureSymbol s, int n) => n >= s.MinArgs && (s.HasRest || n <= s.Parameters.Count);

    private Flow NarrowCall(CallExpression call, bool truthy, Flow flow)
    {
        var sig = PredicateSignature(call, flow);
        if (sig?.Predicate is not { } pr)
        {
            return NarrowOptionalCall(call, truthy, flow);
        }

        Expression? argExpr = pr.ParameterIndex >= 0 && pr.ParameterIndex < call.Arguments.Count ? Unparen(call.Arguments[pr.ParameterIndex]) : null;
        if (pr.ParameterIndex == -1 && call.Callee is MemberExpression me)
        {
            argExpr = Unparen(me.Object);
        }

        if (argExpr is null)
        {
            return flow;
        }

        if (pr.Type is null)
        {
            // `asserts x`: the argument is true, whatever condition it is
            return NarrowCondition(argExpr, truthy, flow);
        }

        if (RefKey(argExpr) is null)
        {
            return flow;
        }

        var predType = pr.Type;
        var t = TypeUnder(flow, argExpr);
        var cs = Store.Constituents(t);
        if (truthy)
        {
            var kept = new List<TypeSymbol>();
            foreach (var c in cs)
            {
                if (c.Kind is TypeKind.Any or TypeKind.Unknown)
                {
                    kept.Add(predType);
                }
                else if (Store.IsAssignable(c, predType))
                {
                    kept.Add(c);
                }
                else if (Store.IsAssignable(predType, c))
                {
                    kept.Add(predType);
                }
            }

            return WithNarrowed(flow, argExpr, kept.Count == 0 ? predType : Store.Union(kept));
        }

        return WithNarrowed(flow, argExpr, Store.Union(cs.Where(c => c.Kind is TypeKind.Any || !Store.IsAssignable(c, predType))));
    }

    private Flow NarrowOptionalCall(CallExpression call, bool truthy, Flow flow) => truthy ? NarrowOptionalChainBase(call, flow) : flow;

    /// <summary>`assertIsString(x)` as a statement narrows for the code that follows.</summary>
    private void ApplyAssertion(CallExpression call)
    {
        var sig = PredicateSignature(call, _ctx.Flow);
        if (sig?.Predicate is not { IsAsserts: true })
        {
            return;
        }

        var narrowed = NarrowCall(call, true, _ctx.Flow);
        AdoptNarrowing(narrowed);
    }

    private void AdoptNarrowing(Flow narrowed)
    {
        foreach (var (k, v) in narrowed.Narrowed)
        {
            _ctx.Flow.Narrowed[k] = v;
        }

        foreach (var k in narrowed.ConstKeys)
        {
            _ctx.Flow.ConstKeys.Add(k);
        }

        if (narrowed.Unreachable)
        {
            _ctx.Flow.Unreachable = true;
        }
    }

    // ---------- narrowing on assignment ----------

    private TypeSymbol NarrowByAssignment(TypeSymbol declared, TypeSymbol assigned)
    {
        if (declared.Kind is TypeKind.Any or TypeKind.Unknown || declared.IsError || assigned.IsError)
        {
            return declared;
        }

        var cs = Store.Constituents(declared);
        if (cs.Count == 1)
        {
            return declared;
        }

        // each member of an assigned union counts: `c ? 'a' : 'b'` leaves both
        var given = Store.Constituents(Store.Regular(assigned)).Select(Store.Regular).ToList();
        var kept = cs.Where(c => given.Any(g => Store.IsAssignable(g, c))).ToList();
        if (kept.Count == 0 || kept.Count > 1 && kept.All(c => c.Kind is TypeKind.Null or TypeKind.Undefined))
        {
            return declared;
        }

        return Store.Union(kept);
    }
}
