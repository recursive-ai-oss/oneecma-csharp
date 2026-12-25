using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    /// <summary>Types of every checked expression (last check wins); read by lowering.</summary>
    public Dictionary<Node, TypeSymbol> ExprTypes { get; } = [];

    private static readonly string[] sourceArray = new[] { "string", "number", "bigint", "boolean", "symbol", "undefined", "object", "function" };
    private readonly Dictionary<Node, MemberSymbol> _memberOf = [];
    private readonly HashSet<Node> _shortCircuited = [];

    private TypeSymbol Record(Expression e, TypeSymbol t)
    {
        if (!Speculating)
        {
            ExprTypes[e] = t;
        }

        return t;
    }

    internal TypeSymbol CheckExpr(Expression e, TypeSymbol? ctxType)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        TypeSymbol t = e switch
        {
            Identifier id => CheckIdentifier(id),
            LiteralExpression l => CheckLiteral(l),
            TemplateExpression te => CheckTemplate(te, ctxType),
            TaggedTemplateExpression tt => CheckTagged(tt),
            ArrayLiteral al => CheckArrayLiteral(al, ctxType),
            ObjectLiteral ol => CheckObjectLiteral(ol, ctxType),
            FunctionExpression fe => CheckFunctionExpr(fe, ctxType),
            ArrowFunction af => CheckArrow(af, ctxType),
            ClassExpression ce => CheckClassExpr(ce),
            UnaryExpression { Operator: "!" } not => CheckChain(not, ctxType),
            UnaryExpression u => CheckUnary(u, ctxType),
            UpdateExpression up => CheckUpdate(up),
            BinaryExpression b => CheckBinary(b, ctxType),
            AssignmentExpression a => CheckAssignment(a),
            ConditionalExpression c => CheckChain(c, ctxType),
            CallExpression call => CheckCall(call, ctxType),
            NewExpression n => CheckNew(n, ctxType),
            MemberExpression m => CheckMember(m),
            ElementAccessExpression ea => CheckElementAccess(ea),
            SequenceExpression s => CheckSequence(s),
            YieldExpression y => CheckYield(y, ctxType),
            AwaitExpression aw => CheckAwait(aw, ctxType),
            ThisExpression th => CheckThis(th),
            SuperExpression su => _ctx.SuperInstance ?? Unsupported("`super` outside a class or object", su),
            MetaProperty mp => CheckMeta(mp),
            ImportCall ic => CheckImportCall(ic),
            ParenthesizedExpression p => CheckChain(p, ctxType),
            AsExpression asx => CheckAs(asx),
            SatisfiesExpression sx => CheckSatisfies(sx),
            NonNullExpression nn => CheckNonNull(nn),
            TypeAssertionExpression ta => CheckTypeAssertion(ta),
            InstantiationExpression ie => CheckInstantiation(ie),
            SpreadElement sp => Unsupported("Spread outside an array, call or object literal", sp),
            PrivateIdentifier pi => Unsupported("Bare private name", pi),
            ErrorExpression => Store.Error,
            _ => Unsupported($"Expression {e.GetType().Name}", e),
        };
        return Record(e, t);
    }

    // ---------- identifiers & literals ----------

    private TypeSymbol CheckIdentifier(Identifier id)
    {
        if (id.Name.Length == 0)
        {
            return Store.Error;
        }

        var sym = CurrentScope.LookupValue(id.Name);
        if (sym is null)
        {
            var provided = Session.Symbols?.ResolveGlobal(id.Name);
            if (provided is not null)
            {
                return provided;
            }

            if (CurrentScope.LookupAny(id.Name)?.Resolved().Namespace is not null)
            {
                Err("TS2708", $"Cannot use namespace '{id.Name}' as a value.", id);
            }
            else
            {
                Err("TS2304", $"Cannot find name '{id.Name}'." + SuggestName(id.Name), id);
            }

            return Store.Error;
        }

        if (IsImportedAsTypeOnly(sym))
        {
            Err("TS1361", $"'{id.Name}' cannot be used as a value because it was imported using 'import type'.", id);
        }

        CheckUsedBeforeDeclaration(id, sym);
        var t = sym.GetValueType();
        if (t is null)
        {
            if (sym.Resolved().HasType)
            {
                Err("TS2693", $"'{id.Name}' only refers to a type, but is being used as a value here.", id);
            }

            return Store.Error;
        }

        if (sym.Resolved().Auto != AutoKind.None)
        {
            return ReadEvolving(sym, id);
        }

        if (_ctx.Flow.Narrowed.TryGetValue(SymKey(sym), out var narrowed))
        {
            // a destructured name tested for itself can still be narrowed by what its siblings have said since
            if (NarrowedThroughSource(sym) is { } through && Store.Constituents(narrowed).Where(c => Store.IsAssignable(c, through)).ToList() is { Count: > 0 } both)
            {
                return Store.Union(both);
            }

            return narrowed;
        }

        return NarrowedThroughSource(sym) ?? t;
    }

    /// <summary>
    /// TS2448/TS2449: a let, const or class read in straight-line code before the line that declares it. A function body or a class member runs later, so only code that
    /// runs while the declaring code runs counts. Without this a cell would hit a TypeError at run time (the cell's globals are vars, so there is no TDZ error to rely on).
    /// </summary>
    private void CheckUsedBeforeDeclaration(Identifier id, Sym sym)
    {
        if (_ctx.Fn is not null || _ctx.Classes.Count > 0 || !ReferenceEquals(sym.Owner, this) || !ReferenceEquals(sym.Resolved(), sym) || IsLib)
        {
            return;
        }

        if (sym.Kind == SymKind.Class && sym.Decl is ClassDeclaration cd && !cd.IsAmbient && id.Span.Start < cd.Span.Start)
        {
            Err("TS2449", $"Class '{id.Name}' used before its declaration.", id);
        }
        else if (sym.Kind == SymKind.Variable && sym.Keyword is "let" or "const" && !sym.IsAmbient && sym.Decl is VariableDeclarator vd)
        {
            bool inOwnInitializer = vd.Initializer is { } init && id.Span.Start >= init.Span.Start && id.Span.End <= init.Span.End;
            if (id.Span.Start < sym.Span.Start || inOwnInitializer)
            {
                Err("TS2448", $"Block-scoped variable '{id.Name}' used before its declaration.", id);
            }
        }
    }

    private static string SymKey(Sym s) => "s" + s.Resolved().Id;

    private string SuggestName(string name)
    {
        string? best = null;
        int bestD = 3;
        for (var s = CurrentScope; s is not null; s = s.Parent)
        {
            foreach (var kv in s.Symbols)
            {
                if (!kv.Value.HasValueFacet || kv.Key == name)
                {
                    continue;
                }

                int d = Edit(name, kv.Key);
                if (name.Length >= 3 && d < bestD && d <= Math.Max(1, name.Length * 2 / 5))
                {
                    bestD = d;
                    best = kv.Key;
                }
            }
        }

        return best is null ? "" : $" Did you mean '{best}'?";
    }

    private static int Edit(string a, string b)
    {
        var dp = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) { dp[i, 0] = i; }
        for (int j = 0; j <= b.Length; j++) { dp[0, j] = j; }
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
                dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 2]) && char.ToLowerInvariant(a[i - 2]) == char.ToLowerInvariant(b[j - 1]))
                {
                    dp[i, j] = Math.Min(dp[i, j], dp[i - 2, j - 2] + 1);
                }
            }
        }

        return dp[a.Length, b.Length];
    }

    private TypeSymbol CheckLiteral(LiteralExpression l)
    {
        switch (l.Kind)
        {
            case LiteralKind.String: return _ctx.InConstContext ? Store.Literal(l.Value) : Store.Fresh(Store.Literal(l.Value));
            case LiteralKind.Number: return _ctx.InConstContext ? Store.Literal(l.Number) : Store.Fresh(Store.Literal(l.Number));
            case LiteralKind.True: return _ctx.InConstContext ? Store.True : Store.Fresh(Store.True);
            case LiteralKind.False: return _ctx.InConstContext ? Store.False : Store.Fresh(Store.False);
            case LiteralKind.Null: return Store.Null;
            case LiteralKind.BigInt: return Store.Fresh(Store.BigIntLiteral(l.Raw.TrimEnd('n').Replace("_", "", StringComparison.Ordinal)));
            case LiteralKind.Regex: return Store.GlobalType("RegExp") ?? Store.Error;
        }

        return Store.Error;
    }

    private TypeSymbol CheckTemplate(TemplateExpression te, TypeSymbol? ctxType)
    {
        var parts = new List<TypeSymbol>(te.Expressions.Count);
        foreach (var x in te.Expressions)
        {
            var t = CheckExpr(x, null);
            parts.Add(t);
            if (t.Kind == TypeKind.Symbol)
            {
                Err("TS2731", "Implicit conversion of a 'symbol' to a 'string' will fail at runtime.", x);
            }
        }

        // with nothing substituted it is a string literal like any other
        if (te.Expressions.Count == 0 && te.Quasis is [{ Cooked: { } text }])
        {
            return Store.Literal(text, fresh: true);
        }

        // where a literal or template type is asked for, the template keeps its shape
        if ((_ctx.InConstContext || PreserveLit(ctxType)) && te.Quasis.All(q => q.Cooked is not null) && parts.All(FitsTemplate))
        {
            return Store.TemplateType(te.Quasis.Select(q => q.Cooked!).ToList(), parts.Select(Store.Regular).ToList());
        }

        return Store.String;
    }

    private bool FitsTemplate(TypeSymbol t) => Store.Constituents(t).All(x => x.IsLiteral
        || x.Kind is TypeKind.String or TypeKind.Number or TypeKind.BigInt or TypeKind.Null or TypeKind.Undefined or TypeKind.TemplateLiteral);

    private TypeSymbol CheckTagged(TaggedTemplateExpression tt)
    {
        var tag = CheckExpr(tt.Tag, null);
        var strings = Store.GlobalType("TemplateStringsArray") ?? Store.Error;
        // the substitutions are checked against the tag's parameters, so functions among them are contextually typed
        var args = new List<(Expression Node, TypeSymbol? Type)> { (tt.Template, strings) };
        args.AddRange(tt.Template.Expressions.Select(x => (x, (TypeSymbol?)null)));

        if (tag.Kind == TypeKind.Any)
        {
            foreach (var x in tt.Template.Expressions)
            {
                CheckExpr(x, null);
            }

            return tag;
        }

        var sigs = CallSignaturesOf(tag, tt.Tag, isNew: false);
        if (sigs is null)
        {
            return Store.Error;
        }

        return ResolveCall(sigs, args.Select(a => a.Node).ToList(), tt, tag, null, tt.TypeArguments, precheckedArgs: args.Select(a => a.Type).ToList());
    }

    // ---------- arrays & objects ----------

    private TypeSymbol CheckArrayLiteral(ArrayLiteral al, TypeSymbol? ctxType)
    {
        bool isConst = _ctx.InConstContext;
        var ctxCons = ctxType is { Kind: TypeKind.TypeParameter, Constraint: { } tcons } ? tcons : ctxType;
        TypeSymbol? ctxTuple = ctxCons is null ? null : Store.Constituents(ctxCons).FirstOrDefault(x => x.Kind == TypeKind.Tuple);
        TypeSymbol? ctxElem = ctxType is null ? null : ContextualElementType(ctxType);
        var types = new List<TypeSymbol>();
        var infos = new List<TupleElementInfo>();
        var keepLit = new List<bool>();
        bool anySpreadNonTuple = false;
        for (int i = 0; i < al.Elements.Count; i++)
        {
            var el = al.Elements[i];
            if (el is null)
            {
                types.Add(Store.Undefined);
                infos.Add(new TupleElementInfo(null, false, false));
                keepLit.Add(false);
                continue;
            }

            if (el is SpreadElement sp)
            {
                var st = CheckExpr(sp.Expression, null);
                if (st.Kind == TypeKind.Tuple)
                {
                    for (int k = 0; k < st.Types.Count; k++)
                    {
                        types.Add(st.Types[k]);
                        infos.Add(st.TupleElements[k]);
                        keepLit.Add(false);
                    }
                }
                else if (st.Kind == TypeKind.Any || st.IsError)
                {
                    types.Add(st);
                    infos.Add(new TupleElementInfo(null, false, true));
                    keepLit.Add(false);
                    anySpreadNonTuple = true;
                }
                else
                {
                    var elem = Store.IterationElementType(st);
                    if (elem is null)
                    {
                        Err("TS2488", $"Type '{st}' must have a '[Symbol.iterator]()' method that returns an iterator.", sp.Expression);
                        elem = Store.Error;
                    }

                    types.Add(elem);
                    infos.Add(new TupleElementInfo(null, false, true));
                    keepLit.Add(false);
                    anySpreadNonTuple = true;
                }

                continue;
            }

            var slots = ctxTuple is null ? null : TupleSlots(ctxCons!, types.Count);
            // one tuple alone says what each position is; several members of a union are all asked
            TypeSymbol? ec = slots is null ? ctxElem
                : Store.Constituents(ctxCons!).Count(x => x.Kind == TypeKind.Tuple || TypeStore.IsArrayReference(x) || x.Kind == TypeKind.Interface && x.NumberIndex is not null) > 1
                    ? Store.Union(slots.Where(x => !x.Variadic).Select(x => x.Type))
                    : i < ctxTuple!.Types.Count ? (ctxTuple.TupleElements[i].IsVariadic ? null : ctxTuple.Types[i]) : ctxElem;
            var t = CheckExpr(el, ec);
            keepLit.Add(slots is not null && slots.Any(x => x.Variadic ? x.Type.Constraint is { } vc && ContextualElementType(vc) is { } ve && AsksForPrimitive(ve) : PreserveLit(x.Type)));
            types.Add(t);
            infos.Add(new TupleElementInfo(null, false, false));
        }

        bool asTuple = ctxTuple is not null || isConst;
        if (asTuple && !anySpreadNonTuple)
        {
            var elems = types.Select((t, i) => isConst || keepLit[i] ? Store.Regular(t) : Store.Widen(t)).ToList();
            return Store.Tuple(elems, infos, isConst);
        }

        if (types.Count == 0)
        {
            return Store.ArrayOf(Store.Never);
        }

        bool keep = ctxElem is not null && PreserveLit(ctxElem);
        var all = Store.WithEachOthersProperties(types.Select(t => keep ? Store.Regular(t) : Store.Widen(t)).ToList());
        return Store.ArrayOf(Store.Union(all));
    }

    /// <summary>
    /// What the tuples and arrays the context allows hold at <paramref name="index"/> of an array literal read as a tuple. Every member of a union counts, so that
    /// <c>['a', 1] | ['b', 2]</c> takes either.
    /// </summary>
    private List<(TypeSymbol Type, bool Variadic)> TupleSlots(TypeSymbol ctx, int index)
    {
        DeepSource.Check();
        var slots = new List<(TypeSymbol, bool)>();
        foreach (var c in Store.Constituents(ctx))
        {
            if (c.Kind == TypeKind.Tuple)
            {
                int rest = -1;
                for (int k = 0; k < c.TupleElements.Count && rest < 0; k++)
                {
                    rest = c.TupleElements[k].IsRest || c.TupleElements[k].IsVariadic ? k : -1;
                }

                // From a rest element on, positions depend on the literal's length, so any of the remaining element types may apply.
                int from = rest >= 0 && index >= rest ? rest : index;
                int to = rest >= 0 && index >= rest ? c.Types.Count : Math.Min(index + 1, c.Types.Count);
                for (int k = from; k < to; k++)
                {
                    slots.Add((c.Types[k], c.TupleElements[k].IsVariadic));
                }
            }
            else if (TypeStore.IsArrayReference(c))
            {
                slots.Add((c.TypeArguments[0], false));
            }
            else if (c.Kind == TypeKind.Interface && c.NumberIndex is { } ni)
            {
                slots.Add((ni.ValueType, false));
            }
        }

        return slots;
    }

    private bool AsksForPrimitive(TypeSymbol t) => PreserveLit(t) || Store.Constituents(t).Any(x => x.Kind is TypeKind.String or TypeKind.Number);

    private bool PreserveLit(TypeSymbol? ctx) =>
        ctx is not null && Store.Constituents(ctx).Any(x => x.IsLiteral || x.Kind is TypeKind.EnumMember or TypeKind.TemplateLiteral || x.Kind == TypeKind.TypeParameter && x.Constraint is { } c && Store.Constituents(c).Any(y => y.IsLiteral || y.Kind is TypeKind.String or TypeKind.Number)) || ctx is { Kind: TypeKind.Enum };

    private TypeSymbol? ContextualElementType(TypeSymbol ctx)
    {
        DeepSource.Check();
        var parts = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(ctx))
        {
            if (c.Kind == TypeKind.Tuple)
            {
                parts.Add(Store.Union(c.Types));
            }
            else if (TypeStore.IsArrayReference(c))
            {
                parts.Add(c.TypeArguments[0]);
            }
            else if (c.Kind == TypeKind.TypeParameter && c.Constraint is { } cc && ContextualElementType(cc) is { } ce)
            {
                parts.Add(ce);
            }
            else if (c.Kind == TypeKind.Interface && (c.NumberIndex?.ValueType ?? Store.IterationElementType(c)) is { } held)
            {
                parts.Add(held);
            }
        }

        return parts.Count == 0 ? null : Store.Union(parts);
    }

    private TypeSymbol? ContextualPropertyType(TypeSymbol? ctx, string name)
    {
        if (ctx is null)
        {
            return null;
        }

        var parts = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(ctx))
        {
            var target = c.Kind == TypeKind.TypeParameter && c.Constraint is { } cc ? cc : c;
            var p = Store.FindProperty(target, name);
            if (p is not null)
            {
                parts.Add(p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type);
            }
            else if (target.StringIndex is { } si)
            {
                parts.Add(si.ValueType);
            }
        }

        return parts.Count == 0 ? null : Store.Union(parts);
    }

    private TypeSymbol CheckObjectLiteral(ObjectLiteral ol, TypeSymbol? ctxType)
    {
        bool isConst = _ctx.InConstContext;
        var members = new List<MemberSymbol>();
        var indexValues = new List<TypeSymbol>();
        var setters = new List<AccessorDeclaration>();
        var deferred = new List<(FnInfo Info, Node Node)>();
        bool spreadAny = false;
        var genericSpreads = new List<TypeSymbol>();
        var spread = new SpreadIndexes(Store);
        int literalValues = 0;
        bool literalProperties = false;

        // what was written out since the last spread is one object of its own, with an index signature only for computed names
        void EndLiteralGroup()
        {
            if (literalProperties)
            {
                spread.Add(indexValues.Count > literalValues ? Store.Union(indexValues.Skip(literalValues).Concat(members.Select(m => m.Type))) : null, null);
            }

            literalProperties = false;
            literalValues = indexValues.Count;
        }

        void Add(MemberSymbol m)
        {
            members.RemoveAll(x => x.Name == m.Name);
            members.Add(m);
        }

        foreach (var prop in ol.Properties)
        {
            literalProperties |= prop is not SpreadElement;
            switch (prop)
            {
                case PropertyAssignment pa:
                    {
                        string? name = PropertyKeyName(pa.Name);
                        if (name is null)
                        {
                            Unsupported("Property name", pa);
                            break;
                        }

                        if (pa.Name is ComputedPropertyName computed)
                        {
                            CheckKeyExpression(computed);
                            if (IsDynamicName(name))
                            {
                                indexValues.Add(Store.Widen(CheckExpr(pa.Value, ContextualPropertyType(ctxType, name))));
                                break;
                            }
                        }

                        var cp = ContextualPropertyType(ctxType, name);
                        var vt = CheckExpr(pa.Value, cp);
                        TypeSymbol pt = isConst ? Store.Regular(vt) : (PreserveLit(cp) ? Store.Regular(vt) : Store.Widen(vt));
                        Add(new MemberSymbol(name, pt) { Kind = MemberKind.Property, IsReadonly = isConst, Span = pa.Name.Span, Doc = MemberDoc(pa.JsDoc, []) });
                        break;
                    }

                case ShorthandProperty sh:
                    {
                        var t = CheckIdentifier(sh.Name);
                        Record(sh.Name, t);
                        var cp = ContextualPropertyType(ctxType, sh.Name.Name);
                        TypeSymbol pt = isConst ? Store.Regular(t) : (PreserveLit(cp) ? Store.Regular(t) : Store.Widen(t));
                        Add(new MemberSymbol(sh.Name.Name, pt) { Kind = MemberKind.Property, IsReadonly = isConst, Span = sh.Span });
                        break;
                    }

                case SpreadElement sp:
                    {
                        EndLiteralGroup();
                        var st = CheckExpr(sp.Expression, null);

                        // what a generic value holds is not known yet, so the result is that value's type and the rest together
                        if (st.IsGeneric && (st.Kind is TypeKind.TypeParameter or TypeKind.Mapped or TypeKind.Intersection
                            || st.Kind == TypeKind.Union && st.Types.Any(t => t.Kind == TypeKind.TypeParameter)))
                        {
                            genericSpreads.Add(st.Kind == TypeKind.Union ? RemoveFromUnion(st, t => t.Kind is TypeKind.Null or TypeKind.Undefined) : st);
                            break;
                        }

                        spread.Add(Store.Constituents(st));
                        foreach (var part in Store.Constituents(st))
                        {
                            if (part.Kind is TypeKind.Any)
                            {
                                spreadAny = true;
                            }
                            else if (part.Kind is TypeKind.Null or TypeKind.Undefined)
                            {
                                continue;
                            }
                            else if (part.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Tuple or TypeKind.Intersection or TypeKind.NonPrimitive || part.IsError || part.Kind == TypeKind.TypeParameter)
                            {
                                if (part.Kind == TypeKind.TypeParameter && part.Constraint is null)
                                {

                                    Err("TS2698", "Spread types may only be created from object types.", sp.Expression);
                                    continue;
                                }

                                var src = part.Kind == TypeKind.TypeParameter ? part.Constraint! : part;
                                foreach (var m in Store.AllMembersOf(src).Values)
                                {
                                    if (m.Access == AccessLevel.Public && !m.IsPrivateName && m.Kind != MemberKind.Method && !m.IsStatic)
                                    {
                                        // a property that may be absent leaves what was there before
                                        var under = m.IsOptional ? members.FirstOrDefault(x => x.Name == m.Name) : null;
                                        var type = under is null ? m.Type : Store.Union(under.Type, RemoveFromUnion(m.Type, x => x.Kind == TypeKind.Undefined));
                                        Store.Charge(TypeStore.MemberSize);
                                        Add(new MemberSymbol(m.Name, type) { Kind = MemberKind.Property, IsOptional = under?.IsOptional ?? m.IsOptional, Span = sp.Span, Doc = m.Doc, FromSpread = true });
                                    }
                                }
                            }
                            else if (part.Kind is TypeKind.String or TypeKind.Number or TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral || ReferenceEquals(part, Store.Boolean))
                            {
                                // spreading a primitive adds nothing
                            }
                            else
                            {
                                Err("TS2698", "Spread types may only be created from object types.", sp.Expression);
                            }
                        }

                        break;
                    }

                case MethodDeclaration md:
                    {
                        string? name = PropertyKeyName(md.Name);
                        if (name is null)
                        {
                            Unsupported("Method name", md);
                            break;
                        }

                        if (md.Name is ComputedPropertyName methodKey)
                        {
                            CheckKeyExpression(methodKey);
                        }

                        var cp = ContextualPropertyType(ctxType, name);
                        var ctxSig = GetContextualSignature(cp);
                        var info = GetFn(md, md.TypeParameters, md.Parameters, md.ReturnType, md.IsAsync, md.IsGenerator, MemberDoc(md.JsDoc, []), true, ctxSig);
                        deferred.Add((info, md));
                        var fnType = Store.FunctionOf(info.Sig, _ctx.Scope.TypeParamsInScope);
                        if (IsDynamicName(name))
                        {
                            indexValues.Add(fnType);
                            break;
                        }

                        Add(new MemberSymbol(name, fnType) { Kind = MemberKind.Method, IsGetterOnly = true, Span = md.Name.Span, Doc = MemberDoc(md.JsDoc, []) });
                        break;
                    }

                case AccessorDeclaration ad:
                    {
                        string? name = PropertyKeyName(ad.Name);
                        if (name is null)
                        {
                            Unsupported("Accessor name", ad);
                            break;
                        }

                        if (ad.Name is ComputedPropertyName accessorKey)
                        {
                            CheckKeyExpression(accessorKey);
                        }

                        PairAccessors(ol.Properties.OfType<AccessorDeclaration>().Where(x => PropertyKeyName(x.Name) == name));
                        if (_getterOf.ContainsKey(ad) && ad.Parameters is [{ Type: null }])
                        {
                            // its value takes the getter's type, which needs the finished object as `this`
                            setters.Add(ad);
                            break;
                        }

                        var info = GetFn(ad, [], ad.Parameters, ad.IsGetter ? ad.ReturnType : null, false, false, DocInfo.Empty, true);
                        deferred.Add((info, ad));
                        var existing = members.FirstOrDefault(x => x.Name == name);
                        Func<TypeSymbol> thunk = () => ad.IsGetter ? info.Sig.ReturnType : (info.Sig.Parameters.Count > 0 ? info.Sig.Parameters[0].Type : Store.Error);
                        var m = new MemberSymbol(Session.Universe, name, thunk) { Kind = MemberKind.Property, IsReadonly = ad.IsGetter && existing is null || (existing?.IsReadonly ?? false) && ad.IsGetter, Span = ad.Name.Span };
                        if (existing is not null && !ad.IsGetter)
                        {
                            m = new MemberSymbol(Session.Universe, name, () => existing.Type) { Kind = MemberKind.Property, IsReadonly = false, Span = ad.Name.Span };
                        }

                        if (IsDynamicName(name))
                        {
                            indexValues.Add(Store.Any);
                            break;
                        }

                        Add(m);
                        break;
                    }
            }
        }

        if (spreadAny)
        {
            return Store.Any;
        }

        IndexInfo? si = indexValues.Count > 0 ? new IndexInfo(Store.String, Store.Union(indexValues.Concat(members.Select(m => m.Type))), false) : null;
        IndexInfo? ni = null;
        if (spread.Any)
        {
            EndLiteralGroup();
            si = spread.String is { } s ? new IndexInfo(Store.String, s, isConst) : null;
            ni = spread.Number is { } n ? new IndexInfo(Store.Number, n, isConst) : null;
        }

        var obj = Store.NewObject(members, [], [], si, ni, _ctx.Scope.TypeParamsInScope);
        obj.IsFreshObject = true;
        foreach (var (info, node) in deferred)
        {
            info.ThisOverride = obj;
        }

        foreach (var (info, _) in deferred)
        {
            CheckFunctionBody(info, info.Ctx, info.ThisOverride);
        }

        foreach (var setter in setters)
        {
            var info = GetFn(setter, [], setter.Parameters, null, false, false, DocInfo.Empty, true, SetterContext(setter, _ctx));
            info.ThisOverride = obj;
            CheckFunctionBody(info, info.Ctx, obj);
        }

        if (genericSpreads.Count == 0)
        {
            return obj;
        }

        return Store.Intersection(members.Count == 0 && si is null ? genericSpreads : genericSpreads.Append(obj));
    }

    /// <summary>
    /// The index signatures of an object literal that spreads: one survives only when everything put into the literal has it, so
    /// that spreading a map keeps it a map, and adding named properties makes it an object with just those.
    /// </summary>
    private struct SpreadIndexes(TypeStore store)
    {
        private bool _started;

        public bool Any { get; private set; }

        public TypeSymbol? String { get; private set; }

        public TypeSymbol? Number { get; private set; }

        public void Add(TypeSymbol? text, TypeSymbol? number)
        {
            String = !_started ? text : String is not null && text is not null ? store.Union(String, text) : null;
            Number = !_started ? number : Number is not null && number is not null ? store.Union(Number, number) : null;
            _started = true;
        }

        /// <summary>One spread value: it has a signature when each object it can be has it; next to such an object `{}` says nothing.</summary>
        public void Add(IEnumerable<TypeSymbol> constituents)
        {
            Any = true;
            var objects = constituents.Where(c => c.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Intersection).ToList();
            if (objects.Count > 1)
            {
                objects.RemoveAll(o => o is { Kind: TypeKind.Object, StringIndex: null, NumberIndex: null } && TypeStore.AllMembers(o).Count == 0);
            }

            if (objects.Count > 0)
            {
                Add(Common(objects, static t => t.StringIndex), Common(objects, static t => t.NumberIndex));
            }
        }

        private TypeSymbol? Common(List<TypeSymbol> objects, Func<TypeSymbol, IndexInfo?> index)
        {
            var values = new List<TypeSymbol>();
            foreach (var o in objects)
            {
                if (Declared(o, index, 0) is not { } found)
                {
                    return null;
                }

                values.Add(found.ValueType);
            }

            return store.Union(values);
        }

        private static IndexInfo? Declared(TypeSymbol t, Func<TypeSymbol, IndexInfo?> index, int depth) =>
            index(t) ?? (depth > 8 ? null : (t.Kind == TypeKind.Intersection ? t.Types : t.BaseTypes).Select(b => Declared(b, index, depth + 1)).FirstOrDefault(i => i is not null));
    }

    private void CheckKeyExpression(ComputedPropertyName key)
    {
        var type = CheckExpr(key.Expression, null);
        if (!type.IsError && !Store.IsAssignable(type, Store.Union(Store.String, Store.Number, Store.Symbol)))
        {
            Err("TS2464", "A computed property name must be of type 'string', 'number', 'symbol', or 'any'.", key.Expression);
        }
    }

    // ---------- functions ----------

    private SignatureSymbol? GetContextualSignature(TypeSymbol? ctx)
    {
        if (ctx is null)
        {
            return null;
        }

        var sigs = new List<SignatureSymbol>();
        foreach (var c in Store.Constituents(ctx))
        {
            var target = c.Kind == TypeKind.TypeParameter && c.Constraint is { } cc ? cc : c;
            if (target.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class && target.CallSignatures.Count > 0)
            {
                sigs.AddRange(target.CallSignatures);
            }
        }

        if (sigs.Count == 0)
        {
            return null;
        }

        if (sigs.Count == 1 || sigs.All(s => s.Parameters.Count == sigs[0].Parameters.Count))
        {
            return sigs[0];
        }

        // overloads that only differ by how many parameters they take: the longest one types them all
        var longest = sigs.MaxBy(s => s.Parameters.Count)!;
        bool agree = sigs.All(s => s.Parameters.Select((p, i) => ReferenceEquals(p.Type, longest.Parameters[i].Type) && p.IsRest == longest.Parameters[i].IsRest).All(x => x));
        return agree ? longest : null;
    }

    private readonly Dictionary<(Node, string), (FnInfo Info, TypeSymbol Type)> _lambdaCache = [];

    private TypeSymbol CheckFunctionExpr(FunctionExpression fe, TypeSymbol? ctxType)
    {
        var ctxSig = GetContextualSignature(ctxType);
        string key = LambdaKey(ctxSig);
        if (_lambdaCache.TryGetValue((fe, key), out var cached) && cached.Info.Checked)
        {
            return cached.Type;
        }

        var scope = NewScope(isFunction: true);
        var info = GetFn(fe, fe.TypeParameters, fe.Parameters, fe.ReturnType, fe.IsAsync, fe.IsGenerator, DocInfo.Empty, false, ctxSig, cache: false);
        if (fe.Name is not null)
        {
            // a named function expression sees its own name
            var self = new Sym(fe.Name.Name, SymKind.Function, this) { HasValue = true, Decl = fe, Span = fe.Name.Span };
            info.Scope.Symbols.TryAdd(fe.Name.Name, self);
            self.SetValueType(Store.FunctionOf(info.Sig, _ctx.Scope.TypeParamsInScope));
        }

        _ = scope;
        CheckFunctionBody(info, info.Ctx, null, ctxSig?.ReturnType);
        var t = Store.FunctionOf(info.Sig, _ctx.Scope.TypeParamsInScope);
        _lambdaCache[(fe, key)] = (info, t);
        return t;
    }

    private static string LambdaKey(SignatureSymbol? sig) =>
        sig is null ? "-" : string.Join(",", sig.Parameters.Select(p => p.Type.Id)) + "=>" + sig.ReturnType.Id;

    private TypeSymbol CheckArrow(ArrowFunction af, TypeSymbol? ctxType)
    {
        var ctxSig = GetContextualSignature(ctxType);
        string key = LambdaKey(ctxSig);
        if (_lambdaCache.TryGetValue((af, key), out var cached) && cached.Info.Checked)
        {
            ReplayLambdaDiagnostics(cached.Info);
            return cached.Type;
        }

        var info = GetFn(af, af.TypeParameters, af.Parameters, af.ReturnType, af.IsAsync, false, DocInfo.Empty, false, ctxSig, cache: false);
        CheckFunctionBody(info, info.Ctx, null, ctxSig?.ReturnType);
        var t = Store.FunctionOf(info.Sig, _ctx.Scope.TypeParamsInScope);
        _lambdaCache[(af, key)] = (info, t);
        return t;
    }

    private static void ReplayLambdaDiagnostics(FnInfo info) { }

    private TypeSymbol CheckClassExpr(ClassExpression ce)
    {
        var name = ce.Name?.Name ?? "(Anonymous class)";
        var st = CreateClassState(ce, name, _ctx.Scope, BuildDoc(null, ce.Decorators));
        CheckClassBody(st);
        return ClassValueType(st.Decl, st.Static);
    }

    // ---------- operators ----------

    private bool IsNumberLike(TypeSymbol t) => t.Kind == TypeKind.Any || t.IsError || Store.Constituents(t).All(x => EveryPrimitive(x, IsNumberPrimitive));

    private bool IsStringLike(TypeSymbol t) => t.Kind != TypeKind.Any && Store.Constituents(t).All(x => EveryPrimitive(x, IsStringPrimitive));

    private bool IsBigIntLike(TypeSymbol t) => t.Kind != TypeKind.Any && Store.Constituents(t).All(x => EveryPrimitive(x, IsBigIntPrimitive));

    private static bool IsNumberPrimitive(TypeSymbol x) => x.Kind is TypeKind.Number or TypeKind.NumberLiteral or TypeKind.Never or TypeKind.Any || (x.Kind == TypeKind.EnumMember && x.Value is double);

    private static bool IsStringPrimitive(TypeSymbol x) => x.Kind is TypeKind.String or TypeKind.StringLiteral || (x.Kind == TypeKind.EnumMember && x.Value is string);

    private static bool IsBigIntPrimitive(TypeSymbol x) => x.Kind is TypeKind.BigInt or TypeKind.BigIntLiteral;

    /// <summary>An operator sees a type parameter as its constraint and a branded primitive (<c>number &amp; { brand }</c>) as the primitive.</summary>
    private bool EveryPrimitive(TypeSymbol t, Func<TypeSymbol, bool> test)
    {
        DeepSource.Check();
        return t switch
        {
            { Kind: TypeKind.TypeParameter, Constraint: { } c } => Store.Constituents(c).All(x => EveryPrimitive(x, test)),
            { Kind: TypeKind.Intersection } => t.Types.Any(x => EveryPrimitive(x, test)),
            // `T[K]` is what its constraint says it can be
            { Kind: TypeKind.IndexedAccess } when Store.BaseConstraint(t) is { } b => Store.Constituents(b).All(x => EveryPrimitive(x, test)),
            _ => test(t),
        };
    }

    private TypeSymbol CheckUnary(UnaryExpression u, TypeSymbol? ctxType)
    {
        if (u.Operator == "typeof")
        {
            CheckExpr(u.Operand, null);
            return TypeofResultType;
        }

        if (u.Operator == "delete")
        {
            CheckExpr(u.Operand, null);
            CheckWriteTarget(u.Operand, null, u.Operand, isDelete: true);
            return Store.Boolean;
        }

        var t = CheckExpr(u.Operand, u.Operator is "-" or "+" ? ctxType : null);
        switch (u.Operator)
        {
            case "void":
                return Store.Undefined;
            case "-" or "+" or "~":
                if (t.Kind == TypeKind.NumberLiteral && t.IsFresh && u.Operator == "-")
                {
                    return Store.Fresh(Store.Literal(-(double)t.Value!));
                }

                if (t.Kind == TypeKind.NumberLiteral && t.IsFresh && u.Operator == "+")
                {
                    return t;
                }

                if (IsBigIntLike(t) && u.Operator != "+")
                {
                    return t.IsFresh && t.Kind == TypeKind.BigIntLiteral && u.Operator == "-" ? Store.Fresh(Store.BigIntLiteral("-" + t.Value)) : Store.BigInt;
                }

                // the operators convert their operand, so any value will do except a symbol, a missing one, or `+` on a bigint
                if (Store.Constituents(t).Any(x => x.Kind == TypeKind.Symbol))
                {
                    Err("TS2469", $"The '{u.Operator}' operator cannot be applied to type 'symbol'.", u.Operand);
                }
                else if (u.Operator == "+" && t.Kind != TypeKind.Never && IsBigIntLike(t))
                {
                    Err("TS2736", $"Operator '+' cannot be applied to type '{t}'.", u.Operand);
                }
                else if (t.Kind != TypeKind.Any && HasNullish(t))
                {
                    Err("TS18048", $"'{(u.Operand is Identifier i ? i.Name : "value")}' is possibly 'undefined'.", u.Operand);
                }

                return Store.Number;
        }

        return Store.Error;
    }

    private TypeSymbol? _typeofResult;

    private TypeSymbol TypeofResultType => _typeofResult ??= Store.Union(sourceArray.Select(s => Store.Literal(s)));

    private TypeSymbol CheckUpdate(UpdateExpression up)
    {
        var t = CheckExpr(up.Operand, null);
        if (!IsNumberLike(t) && !IsBigIntLike(t) && !t.IsError && t.Kind != TypeKind.Any)
        {
            Err("TS2356", "An arithmetic operand must be of type 'any', 'number', 'bigint' or an enum type.", up.Operand);
        }

        CheckWriteTarget(up.Operand, null, up.Operand);
        return IsBigIntLike(t) ? Store.BigInt : Store.Number;
    }

    // gives up on a long chain: an error at each of its links would otherwise take quadratic time and memory
    private static string ExprText(Expression e, int links = 0) => links > 64 ? "Object" : e switch
    {
        Identifier i => i.Name,
        ThisExpression => "this",
        MemberExpression { Property: Identifier p } m => ExprText(m.Object, links + 1) + (m.IsOptional ? "?." : ".") + p.Name,
        NonNullExpression nn => ExprText(nn.Expression, links + 1),
        ParenthesizedExpression p => ExprText(p.Expression, links + 1),
        _ => "Object",
    };

    private TypeSymbol CheckBinary(BinaryExpression b, TypeSymbol? ctxType)
    {
        string op = b.Operator;
        if (op == "in" && b.Left is PrivateIdentifier pn)
        {
            // `#p in obj` (ergonomic brand check): `#p` must be declared by an enclosing class; no narrowing of obj
            if (!_ctx.Classes.Any(c => c.OwnMembers.Any(m => m.IsPrivateName && m.Name == "#" + pn.Name)))
            {
                Err("TS18016", $"Private identifier '#{pn.Name}' is not allowed outside class bodies.", pn);
            }

            var obj = CheckExpr(b.Right, null);
            if (obj.Kind is TypeKind.String or TypeKind.Number or TypeKind.StringLiteral or TypeKind.NumberLiteral || Store.Constituents(obj).Any(x => x.Kind is TypeKind.String or TypeKind.Number or TypeKind.Null or TypeKind.Undefined))
            {
                Err("TS2638", $"Type '{obj}' may represent a primitive value, which is not permitted as the right operand of the 'in' operator.", b.Right);
            }

            return Store.Boolean;
        }

        switch (op)
        {
            case "&&" or "||" or "??":
                return CheckChain(b, ctxType);

            case ",":
                CheckExpr(b.Left, null);
                return CheckExpr(b.Right, ctxType);
        }

        var left = CheckExpr(b.Left, op is "+" or "-" ? null : null);
        var right = CheckExpr(b.Right, null);
        if (left.IsError || right.IsError)
        {
            return op is "==" or "!=" or "===" or "!==" or "<" or ">" or "<=" or ">=" or "in" or "instanceof" ? Store.Boolean : (op == "+" ? Store.Error : Store.Number);
        }

        switch (op)
        {
            case "+":
                if (left.Kind == TypeKind.Any || right.Kind == TypeKind.Any)
                {
                    return IsStringLike(left) || IsStringLike(right) ? Store.String : Store.Any;
                }

                if (IsStringLike(left) || IsStringLike(right))
                {
                    var other = IsStringLike(left) ? right : left;
                    if (Store.Constituents(other).Any(x => x.Kind == TypeKind.Symbol))
                    {
                        Err("TS2365", $"Operator '+' cannot be applied to types '{left}' and '{right}'.", b);
                    }

                    return Store.String;
                }

                if (IsNumberLike(left) && IsNumberLike(right))
                {
                    return Store.Number;
                }

                if (IsBigIntLike(left) && IsBigIntLike(right))
                {
                    return Store.BigInt;
                }

                Err("TS2365", $"Operator '+' cannot be applied to types '{Store.Widen(left)}' and '{Store.Widen(right)}'.", b);
                return Store.Error;
            case "-" or "*" or "/" or "%" or "**" or "<<" or ">>" or ">>>" or "&" or "|" or "^":
                if (IsNumberLike(left) && IsNumberLike(right))
                {
                    return Store.Number;
                }

                if (IsBigIntLike(left) && IsBigIntLike(right))
                {
                    return Store.BigInt;
                }

                if (!IsNumberLike(left) && !IsBigIntLike(left))
                {
                    Err("TS2362", "The left-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type.", b.Left);
                }
                else if (!IsNumberLike(right) && !IsBigIntLike(right))
                {
                    Err("TS2363", "The right-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type.", b.Right);
                }
                else
                {
                    Err("TS2365", $"Operator '{op}' cannot be applied to types '{Store.Widen(left)}' and '{Store.Widen(right)}'.", b);
                }

                return Store.Number;
            case "<" or ">" or "<=" or ">=":
                if (left.Kind == TypeKind.Any || right.Kind == TypeKind.Any)
                {
                    return Store.Boolean;
                }

                if ((IsNumberLike(left) && IsNumberLike(right)) || (IsStringLike(left) && IsStringLike(right)) || (IsBigIntLike(left) && IsBigIntLike(right)) || (IsBigIntLike(left) && IsNumberLike(right)) || (IsNumberLike(left) && IsBigIntLike(right)))
                {
                    return Store.Boolean;
                }

                // other values are ordered too, as long as the two sides are of related types (two dates, say)
                if (!IsNumberLike(left) && !IsNumberLike(right) && !IsBigIntLike(left) && !IsBigIntLike(right) && !HasNullish(left) && !HasNullish(right)
                    && (Store.IsAssignable(Store.Widen(left), Store.Widen(right)) || Store.IsAssignable(Store.Widen(right), Store.Widen(left))))
                {
                    return Store.Boolean;
                }

                Err("TS2365", $"Operator '{op}' cannot be applied to types '{Store.Widen(left)}' and '{Store.Widen(right)}'.", b);
                return Store.Boolean;
            case "==" or "!=" or "===" or "!==":
                {
                    if (left.Kind is TypeKind.Null or TypeKind.Undefined || right.Kind is TypeKind.Null or TypeKind.Undefined)
                    {
                        return Store.Boolean;
                    }

                    if (!Store.MayOverlap(Store.Regular(left), Store.Regular(right)))
                    {
                        Err("TS2367", $"This comparison appears to be unintentional because the types '{Store.Regular(left)}' and '{Store.Regular(right)}' have no overlap.", b);
                    }

                    return Store.Boolean;
                }

            case "in":
                {
                    if (!(Store.IsAssignable(left, Store.Union(Store.String, Store.Number, Store.Symbol))))
                    {
                        Err("TS2322", $"Type '{left}' is not assignable to type 'string | number | symbol'.", b.Left);
                    }

                    if (right.Kind is TypeKind.String or TypeKind.Number or TypeKind.StringLiteral or TypeKind.NumberLiteral || Store.Constituents(right).Any(x => x.Kind is TypeKind.String or TypeKind.Number or TypeKind.Null or TypeKind.Undefined))
                    {
                        Err("TS2638", $"Type '{right}' may represent a primitive value, which is not permitted as the right operand of the 'in' operator.", b.Right);
                    }

                    return Store.Boolean;
                }

            case "instanceof":
                {
                    bool ok = right.Kind == TypeKind.Any || right.ConstructSignatures.Count > 0 || right.IsStaticSide || (Store.GlobalType("Function") is { } fn && Store.IsAssignable(right, fn));
                    if (!ok)
                    {
                        Err("TS2359", "The right-hand side of an 'instanceof' expression must be of type 'any' or of a type assignable to the 'Function' interface type.", b.Right);
                    }

                    if (Store.Constituents(left).Any(x => x.Kind is TypeKind.String or TypeKind.Number or TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral) && !Store.Constituents(left).Any(x => x.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class))
                    {
                        Err("TS2358", "The left-hand side of an 'instanceof' expression must be of type 'any', an object type or a type parameter.", b.Left);
                    }

                    return Store.Boolean;
                }
        }

        return Unsupported($"Operator '{op}'", b);
    }

    private TypeSymbol FalsyPart(TypeSymbol t)
    {
        var parts = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(t))
        {
            switch (c.Kind)
            {
                case TypeKind.Null or TypeKind.Undefined or TypeKind.Void: parts.Add(c); break;
                case TypeKind.String: parts.Add(Store.Literal("")); break;
                case TypeKind.Number: parts.Add(Store.Literal(0)); break;
                case TypeKind.BigInt: parts.Add(Store.BigIntLiteral("0")); break;
                case TypeKind.StringLiteral when (string)c.Value! == "": parts.Add(c); break;
                case TypeKind.NumberLiteral when (double)c.Value! == 0: parts.Add(c); break;
                case TypeKind.BooleanLiteral when !(bool)c.Value!: parts.Add(c); break;
                case TypeKind.Any or TypeKind.Unknown or TypeKind.TypeParameter: parts.Add(c); break;
            }
        }

        return Store.Union(parts);
    }

    private TypeSymbol TruthyPart(TypeSymbol t)
    {
        var parts = new List<TypeSymbol>();
        foreach (var c in Store.Constituents(t))
        {
            switch (c.Kind)
            {
                case TypeKind.Null or TypeKind.Undefined or TypeKind.Void: break;
                case TypeKind.StringLiteral when (string)c.Value! == "": break;
                case TypeKind.NumberLiteral when (double)c.Value! == 0: break;
                case TypeKind.BooleanLiteral when !(bool)c.Value!: break;
                default: parts.Add(c); break;
            }
        }

        return Store.Union(parts);
    }

    private bool HasNullish(TypeSymbol t) => Store.Constituents(t).Any(x => x.Kind is TypeKind.Null or TypeKind.Undefined or TypeKind.Void);

    internal TypeSymbol RemoveNullish(TypeSymbol t) => t.Kind is TypeKind.Null or TypeKind.Undefined ? Store.Never : Store.Union(Store.Constituents(t).Where(x => x.Kind is not (TypeKind.Null or TypeKind.Undefined)));

    private TypeSymbol CheckSequence(SequenceExpression s)
    {
        TypeSymbol last = Store.Undefined;
        for (int i = 0; i < s.Expressions.Count; i++)
        {
            last = CheckExpr(s.Expressions[i], null);
        }

        return last;
    }

    private TypeSymbol CheckYield(YieldExpression y, TypeSymbol? ctxType)
    {
        var fn = _ctx.Fn;
        if (fn is null || !fn.IsGenerator)
        {
            Err("TS1163", "A 'yield' expression is only allowed in a generator body.", y);
            return Store.Error;
        }

        TypeSymbol? yieldCtx = fn.DeclaredReturn is { } dr ? GeneratorYieldType(dr) : null;
        // what `next` is handed: the declared generator says, and without one the place the result goes to does
        var sent = fn.DeclaredReturn is { } generator
            ? generator.Target is { ModulePath: "lib" } && generator.TypeArguments.Count > 2 ? generator.TypeArguments[2] : Store.Unknown
            : ctxType ?? Store.Unknown;
        if (y.Argument is null)
        {
            fn.Yields.Add(Store.Undefined);
            return sent;
        }

        var t = CheckExpr(y.Argument, yieldCtx);
        if (y.IsDelegate)
        {
            var el = Store.IterationElementType(t, fn.IsAsync);
            if (el is null && fn.IsAsync)
            {
                // an async generator may delegate to a sync iterable too; its values are awaited
                el = Store.IterationElementType(t, false) is { } sync ? Store.Awaited(sync) : null;
            }

            if (el is null)
            {
                Err("TS2488", $"Type '{t}' must have a '[Symbol.iterator]()' method that returns an iterator.", y.Argument);
                el = Store.Error;
            }

            fn.Yields.Add(el);
            return Store.Unknown;
        }

        if (fn.DeclaredReturn is not null && yieldCtx is not null)
        {
            CheckAssignable(t, yieldCtx, y.Argument);
        }

        fn.Yields.Add(t);
        return sent;
    }

    private TypeSymbol? GeneratorYieldType(TypeSymbol declared) =>
        declared.Target is { ModulePath: "lib" } && declared.TypeArguments.Count > 0 ? declared.TypeArguments[0] : Store.IterationElementType(declared, _ctx.Fn?.IsAsync ?? false);

    private TypeSymbol CheckAwait(AwaitExpression aw, TypeSymbol? ctxType)
    {
        var t = CheckExpr(aw.Argument, ctxType is null ? null : Store.Union(ctxType, Store.PromiseOf(ctxType)));
        return Store.Awaited(t);
    }

    private TypeSymbol CheckThis(ThisExpression th)
    {
        if (_ctx.This is { } t)
        {
            if (_ctx.Flow.Narrowed.TryGetValue("this", out var n))
            {
                return n;
            }

            return t;
        }

        Err("TS2683", "'this' implicitly has type 'any' because it does not have a type annotation.", th);
        return Store.Error;
    }

    private TypeSymbol CheckMeta(MetaProperty mp)
    {
        if (mp.Meta == "import")
        {
            return Store.NewObject([new MemberSymbol("url", Store.String) { Kind = MemberKind.Property, IsReadonly = true }], [], [], null, null, []);
        }

        return Store.Union(Store.GlobalType("Function") ?? Store.Error, Store.Undefined);
    }

    private TypeSymbol CheckImportCall(ImportCall ic)
    {
        var arg = CheckExpr(ic.Argument, null);
        if (ic.Argument is LiteralExpression { Kind: LiteralKind.String } lit)
        {
            var m = Session.LoadFrom(Path, lit.Value);
            if (m is null)
            {
                Err("TS2307", $"Cannot find module '{lit.Value}' or its corresponding type declarations.", ic.Argument);
                return Store.PromiseOf(Store.Error);
            }

            return Store.PromiseOf(ModuleNamespaceType(m));
        }

        if (!Store.IsAssignable(arg, Store.String))
        {
            Err("TS2345", $"Argument of type '{arg}' is not assignable to parameter of type 'string'.", ic.Argument);
        }

        return Store.PromiseOf(Store.Unknown);
    }

    // ---------- assertions ----------

    private TypeSymbol CheckAs(AsExpression a)
    {
        if (a.Type is TypeReferenceType { Name: Identifier { Name: "const" } })
        {
            var t = Run(_ctx with { InConstContext = true }, () => CheckExpr(a.Expression, null));
            return Store.Regular(t);
        }

        var target = ResolveType(a.Type);
        var s = CheckExpr(a.Expression, target);
        CheckAssertion(s, target, a);
        return target;
    }

    private void CheckAssertion(TypeSymbol s, TypeSymbol target, Node at)
    {
        if (s.IsError || target.IsError)
        {
            return;
        }

        var sw = Store.Widen(s);
        if (!Store.MayOverlap(sw, target) && !Store.MayOverlap(Store.Regular(s), target))
        {
            Err("TS2352", $"Conversion of type '{sw}' to type '{target}' may be a mistake because neither type sufficiently overlaps with the other. If this was intentional, convert the expression to 'unknown' first.", at);
        }
    }

    private TypeSymbol CheckSatisfies(SatisfiesExpression sx)
    {
        var target = ResolveType(sx.Type);
        var s = CheckExpr(sx.Expression, target);
        if (!s.IsError && !target.IsError && !Store.IsAssignable(s, target, out string? reason))
        {
            Err("TS1360", $"Type '{s}' does not satisfy the expected type '{target}'." + (reason is null ? "" : "\n  " + reason), sx.Expression);
        }
        else if (s.IsFreshObject)
        {
            ReportExcess(s, target);
        }

        return s;
    }

    private TypeSymbol CheckNonNull(NonNullExpression nn)
    {
        var t = CheckExpr(nn.Expression, null);
        if (t.Kind is TypeKind.Null or TypeKind.Undefined)
        {
            return Store.Never;
        }

        var r = RemoveNullish(t);
        if (_ctx.Flow.Narrowed.Count >= 0 && RefKey(nn.Expression) is { } key && _ctx.Flow.Narrowed.TryGetValue(key, out var nar))
        {
            return RemoveNullish(nar);
        }

        return r.Kind == TypeKind.Never && t.Kind != TypeKind.Never ? t : r;
    }

    private TypeSymbol CheckTypeAssertion(TypeAssertionExpression ta)
    {
        if (ta.Type is TypeReferenceType { Name: Identifier { Name: "const" } })
        {
            var t = Run(_ctx with { InConstContext = true }, () => CheckExpr(ta.Expression, null));
            return Store.Regular(t);
        }

        var target = ResolveType(ta.Type);
        var s = CheckExpr(ta.Expression, target);
        CheckAssertion(s, target, ta);
        return target;
    }

    // ---------- assignability reporting ----------

    /// <summary>Reports TS2322 (and excess-property errors) when <paramref name="source"/> cannot be assigned to <paramref name="target"/>.</summary>
    internal bool CheckAssignable(TypeSymbol source, TypeSymbol target, Node at)
    {
        if (source.IsError || target.IsError)
        {
            return true;
        }

        if (Store.IsAssignable(source, target, out string? reason))
        {
            if (source.IsFreshObject && !ReportExcess(source, target))
            {
                return false;
            }

            return true;
        }

        string msg = $"Type '{source}' is not assignable to type '{target}'.";
        if (reason is not null && !reason.StartsWith($"Type '{source}' is not assignable", StringComparison.Ordinal))
        {
            msg += "\n  " + reason.Replace("\n", "\n  ", StringComparison.Ordinal);
        }

        Err("TS2322", msg, at);
        return false;
    }

    private bool ReportExcess(TypeSymbol fresh, TypeSymbol target)
    {
        DeepSource.Check();
        var constituents = Store.Constituents(target).Where(x => x.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Intersection or TypeKind.Tuple or TypeKind.Mapped).ToList();
        if (constituents.Count == 0 || Store.Constituents(target).Any(x => x.Kind is TypeKind.Any or TypeKind.Unknown or TypeKind.NonPrimitive or TypeKind.TypeParameter))
        {
            return true;
        }

        if (constituents.Any(c => c.StringIndex is not null || IsEmptyTarget(c)))
        {
            return CheckNestedFresh(fresh, constituents);
        }

        // only properties written in the literal are checked: a spread may bring more than the target asks for
        foreach (var m in fresh.OwnMembers.Where(m => !m.FromSpread))
        {
            bool known = constituents.Any(c => Store.FindProperty(c, m.Name) is not null);
            if (!known)
            {
                Err("TS2353", $"Object literal may only specify known properties, and '{m.Name}' does not exist in type '{target}'.", m.Span);
                return false;
            }
        }

        return CheckNestedFresh(fresh, constituents);
    }

    private static bool IsEmptyTarget(TypeSymbol c) => c.Kind == TypeKind.Object && c.OwnMembers.Count == 0 && c.CallSignatures.Count == 0 && c.ConstructSignatures.Count == 0 && c.BaseTypes.Count == 0;

    private bool CheckNestedFresh(TypeSymbol fresh, List<TypeSymbol> targets)
    {
        foreach (var m in fresh.OwnMembers)
        {
            if (!m.Type.IsFreshObject)
            {
                continue;
            }

            var tps = targets.Select(c => Store.FindProperty(c, m.Name)).Where(p => p is not null).Select(p => p!.Type).ToList();
            if (tps.Count > 0 && !ReportExcess(m.Type, Store.Union(tps)))
            {
                return false;
            }
        }

        return true;
    }
}
