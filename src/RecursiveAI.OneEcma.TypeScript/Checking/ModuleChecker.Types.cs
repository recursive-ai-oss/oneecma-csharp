using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed class FnInfo
{
    public Node Node { get; init; } = null!;

    public SignatureSymbol Sig { get; init; } = null!;

    public Scope Scope { get; init; } = null!;

    public Ctx Ctx { get; init; } = null!;

    public bool Checked { get; set; }

    public bool Resolving { get; set; }

    public TypeSymbol? Inferred { get; set; }

    public bool ReturnAnnotated { get; init; }

    public TypeSymbol? ThisOverride { get; set; }

    /// <summary>Parameter types used when the body is checked (contextually typed arrows differ from the declared signature).</summary>
    public List<Sym> ParamSyms { get; } = [];
}

internal sealed partial class ModuleChecker
{
    // ---------- type references ----------

    internal TypeSymbol ResolveType(TypeNode n)
    {
        DeepSource.Check();
        switch (n)
        {
            case KeywordType k:
                return k.Keyword switch
                {
                    "any" => Store.Any,
                    "unknown" => Store.Unknown,
                    "never" => Store.Never,
                    "void" => Store.Void,
                    "string" => Store.String,
                    "number" => Store.Number,
                    "boolean" => Store.Boolean,
                    "bigint" => Store.BigInt,
                    "symbol" => Store.Symbol,
                    "object" => Store.NonPrimitive,
                    "undefined" => Store.Undefined,
                    "null" => Store.Null,
                    "this" => ThisTypeHere(k),
                    _ => Unsupported($"Type '{k.Keyword}'", k),
                };
            case TypeReferenceType r:
                return ResolveTypeReference(r);
            case LiteralType l:
                return LiteralTypeOf(l.Literal);
            case ArrayType a:
                return Store.ArrayOf(Deferred(() => ResolveType(a.ElementType)));
            case TupleType t:
                return Deferred(() => ResolveTuple(t));
            case UnionType u:
                return Store.Union(u.Types.Select(ResolveType).ToList());
            case IntersectionType i:
                return Store.Intersection(i.Types.Select(ResolveType).ToList());
            case ParenthesizedType p:
                return ResolveType(p.Type);
            case FunctionType f:
                return Deferred(() => ResolveFunctionType(f));
            case TypeLiteral tl:
                return Deferred(() => ResolveTypeLiteral(tl.Members, tl));
            case TypeQuery q:
                return ResolveTypeQuery(q);
            case TypeOperator op:
                {
                    var inner = ResolveType(op.Type);
                    switch (op.Operator)
                    {
                        case "keyof": return Store.KeyOf(inner);
                        case "unique": return Store.Symbol;
                        case "readonly":
                            if (TypeStore.IsArrayReference(inner) && !TypeStore.IsReadonlyArrayReference(inner))
                            {
                                return Store.ReadonlyArrayOf(inner.TypeArguments[0]);
                            }

                            if (inner.Kind == TypeKind.Tuple)
                            {
                                return Store.Tuple(inner.Types, inner.TupleElements, true);
                            }

                            return inner;
                    }

                    return inner;
                }

            case IndexedAccessType ia:
                {
                    var obj = ResolveType(ia.ObjectType);
                    var idx = ResolveType(ia.IndexType);
                    var r = Store.IndexedAccess(obj, idx);
                    if (!r.IsGeneric && r.Kind == TypeKind.IndexedAccess)
                    {
                        Err("TS2536", $"Type '{idx}' cannot be used to index type '{obj}'.", ia);
                        return Store.Error;
                    }

                    if (r.Kind == TypeKind.IndexedAccess && !obj.IsGeneric && !idx.IsGeneric)
                    {
                        Err("TS2536", $"Type '{idx}' cannot be used to index type '{obj}'.", ia);
                        return Store.Error;
                    }

                    return r;
                }

            case ConditionalType ct:
                return ResolveConditional(ct);
            case MappedType m:
                return ResolveMapped(m);
            case TypePredicate pr:
                return Store.Boolean;
            case ImportType it:
                return ResolveImportType(it);
            case InferType inf:
                {
                    // declared by the conditional type whose `extends` clause it is in
                    if (CurrentScope.LookupType(inf.TypeParameter.Name.Name)?.GetDeclaredType() is { Kind: TypeKind.TypeParameter } declared)
                    {
                        return declared;
                    }

                    Err("TS1338", "'infer' declarations are only permitted in the 'extends' clause of a conditional type.", inf);
                    return Store.Error;
                }

            case TemplateLiteralType tl:
                return Store.TemplateType(tl.Texts, tl.Types.Select(x => Deferred(() => ResolveType(x))).ToList());
            case ErrorType:
                return Store.Error;
        }

        return Unsupported($"Type syntax {n.GetType().Name}", n);
    }

    private TypeSymbol ResolveConditional(ConditionalType ct)
    {
        var check = ResolveType(ct.CheckType);
        bool distributive = check.Kind == TypeKind.TypeParameter;
        var declared = new List<TypeParameter>();
        CollectInfer(ct.ExtendsType, declared);

        // a branch may name the alias being declared: the reference is only followed once a branch is taken
        TypeSymbol Branch(TypeNode n) => IsSameInstance(n) ? ResolveType(n) : Deferred(() => ResolveType(n));
        if (declared.Count == 0)
        {
            var ext = ResolveType(ct.ExtendsType);
            var tt = Branch(ct.TrueType);
            return Store.Conditional(check, ext, tt, Branch(ct.FalseType), distributive);
        }

        var scope = NewScope();
        var (e, t, infer) = InScope(scope, () =>
        {
            var unique = declared.GroupBy(d => d.Name.Name).Select(g => g.FirstOrDefault(d => d.Constraint is not null) ?? g.First()).ToList();
            var tps = DeclareTypeParams(unique, scope);
            var ext = Deferred(() => ResolveType(ct.ExtendsType));
            return (ext, Branch(ct.TrueType), tps);
        });
        return Store.Conditional(check, e, t, Branch(ct.FalseType), distributive, infer);
    }

    /// <summary>Whether a type names the alias being resolved with its own parameters, which makes a branch that is nothing else circular.</summary>
    private bool IsSameInstance(TypeNode n) =>
        n is TypeReferenceType { Name: Identifier id } r
        && CurrentScope.LookupType(id.Name)?.Resolved().Alias is { Resolving: true, TypeParameters: { } tps } alias
        && r.TypeArguments.Count == tps.Count
        && r.TypeArguments.Select((a, i) => a is TypeReferenceType { Name: Identifier an, TypeArguments.Count: 0 } && an.Name == alias.Node.TypeParameters[i].Name.Name).All(b => b);

    private static void CollectInfer(Node n, List<TypeParameter> into)
    {
        DeepSource.Check();
        if (n is InferType inf)
        {
            into.Add(inf.TypeParameter);
        }

        if (n is ConditionalType nested)
        {
            // a nested `extends` clause declares for its own conditional type
            CollectInfer(nested.CheckType, into);
            CollectInfer(nested.TrueType, into);
            CollectInfer(nested.FalseType, into);
            return;
        }

        SyntaxWalk.ForEachChild(n, child => CollectInfer(child, into));
    }

    private TypeSymbol ThisTypeHere(Node n)
    {
        var decl = _ctx.Classes.Count > 0 ? _ctx.Classes[^1] : null;
        if (decl is null)
        {
            Err("TS2526", "A 'this' type is available only in a non-static member of a class or interface.", n);
            return Store.Error;
        }

        decl.UsesThisType = true;
        return Store.ThisParamOf(decl);
    }

    private TypeSymbol LiteralTypeOf(Expression lit)
    {
        switch (lit)
        {
            case LiteralExpression { Kind: LiteralKind.String } s: return Store.Literal(s.Value);
            case LiteralExpression { Kind: LiteralKind.Number } n: return Store.Literal(n.Number);
            case LiteralExpression { Kind: LiteralKind.True }: return Store.True;
            case LiteralExpression { Kind: LiteralKind.False }: return Store.False;
            case LiteralExpression { Kind: LiteralKind.BigInt } b: return Store.BigIntLiteral(b.Raw.TrimEnd('n'));
            case LiteralExpression { Kind: LiteralKind.Null }: return Store.Null;
            case UnaryExpression { Operator: "-", Operand: LiteralExpression { Kind: LiteralKind.Number } nn }: return Store.Literal(-nn.Number);
            case UnaryExpression { Operator: "-", Operand: LiteralExpression { Kind: LiteralKind.BigInt } nb }: return Store.BigIntLiteral("-" + nb.Raw.TrimEnd('n'));
        }

        return Unsupported("Literal type", lit);
    }

    private TypeSymbol ResolveTuple(TupleType t)
    {
        var elems = new List<TypeSymbol>();
        var infos = new List<TupleElementInfo>();
        foreach (var e in t.Elements)
        {
            var ty = ResolveType(e.Type);
            if (e.IsRest)
            {
                if (ty.IsArrayLike && ty.Kind != TypeKind.Tuple)
                {
                    elems.Add(ty.ArrayElementType!);
                    infos.Add(new TupleElementInfo(e.Label?.Name, false, true));
                }
                else if (ty.Kind == TypeKind.Tuple)
                {
                    for (int i = 0; i < ty.Types.Count; i++)
                    {
                        elems.Add(ty.Types[i]);
                        infos.Add(ty.TupleElements[i]);
                    }
                }
                else if (ty.IsGeneric)
                {
                    elems.Add(ty);
                    infos.Add(new TupleElementInfo(e.Label?.Name, false, false) { IsVariadic = true });
                }
                else
                {
                    if (ty.Kind != TypeKind.Any && !ty.IsError)
                    {
                        Err("TS2574", "A rest element type must be an array type.", e);
                    }

                    elems.Add(ty.Kind == TypeKind.Any ? ty : Store.Error);
                    infos.Add(new TupleElementInfo(e.Label?.Name, false, true));
                }
            }
            else
            {
                elems.Add(ty);
                infos.Add(new TupleElementInfo(e.Label?.Name, e.IsOptional, false));
            }
        }

        return Store.Tuple(elems, infos);
    }

    private TypeSymbol ResolveTypeQuery(TypeQuery q)
    {
        if (q.Name is Identifier { Name: "this" } || q.Name is QualifiedName first && first.FullName.StartsWith("this.", StringComparison.Ordinal))
        {
            return TypeofThis(q.Name);
        }

        if (q.Name is Identifier id)
        {
            var sym = CurrentScope.LookupValue(id.Name);
            if (sym is null)
            {
                Err("TS2304", $"Cannot find name '{id.Name}'.", id);
                return Store.Error;
            }

            return sym.GetValueType() ?? Store.Error;
        }

        if (q.Name is QualifiedName qn)
        {
            string[] parts = qn.FullName.Split('.');
            var sym = CurrentScope.LookupValue(parts[0]);
            if (sym is null)
            {
                Err("TS2304", $"Cannot find name '{parts[0]}'.", qn);
                return Store.Error;
            }

            return PropertyPath(sym.GetValueType() ?? Store.Error, parts, 1, qn);
        }

        return Store.Error;
    }

    private TypeSymbol PropertyPath(TypeSymbol t, string[] parts, int from, Node at)
    {
        for (int i = from; i < parts.Length; i++)
        {
            var p = Store.FindProperty(t, parts[i]);
            if (p is null)
            {
                Err("TS2339", $"Property '{parts[i]}' does not exist on type '{t}'.", at);
                return Store.Error;
            }

            t = p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type;
        }

        return t;
    }

    /// <summary><c>typeof this.a.b</c>: what reading it here would give, narrowing included.</summary>
    private TypeSymbol TypeofThis(Expression name)
    {
        var self = _ctx.This;
        if (self is null || self.Kind == TypeKind.Undefined)
        {
            return Store.Any;
        }

        string[] parts = name is QualifiedName qualified ? qualified.FullName.Split('.') : ["this"];
        Expression read = new ThisExpression { Span = name.Span };
        var t = _ctx.Flow.Narrowed.TryGetValue("this", out var own) ? own : self;
        for (int i = 1; i < parts.Length; i++)
        {
            read = new MemberExpression { Object = read, Property = new Identifier { Name = parts[i], Span = name.Span }, Span = name.Span };
            var holder = RemoveNullish(t);
            if (HasNullish(t))
            {
                Err("TS18048", $"'{string.Join('.', parts.Take(i))}' is possibly 'undefined'.", name);
            }

            if (Store.FindProperty(holder, parts[i]) is not { } p)
            {
                Err("TS2339", $"Property '{parts[i]}' does not exist on type '{holder}'.", name);
                return Store.Error;
            }

            t = RefKey(read) is { } key && _ctx.Flow.Narrowed.TryGetValue(key, out var narrowed) ? narrowed : p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type;
        }

        return t;
    }

    /// <summary>Resolves a type in a position where a recursive alias may refer to itself (see <see cref="AliasInfo.Placeholder"/>).</summary>
    private T Deferred<T>(Func<T> resolve)
    {
        Session.DeferDepth++;
        try
        {
            return resolve();
        }
        finally
        {
            Session.DeferDepth--;
        }
    }

    private TypeSymbol ResolveTypeReference(TypeReferenceType r)
    {
        Sym? sym;
        if (r.Name is Identifier id)
        {
            sym = CurrentScope.LookupType(id.Name);
            if (sym is null)
            {
                if (id.Name == "const")
                {
                    return Store.Error;
                }

                if (CurrentScope.LookupAny(id.Name)?.Resolved().Namespace is not null)
                {
                    Err("TS2709", $"Cannot use namespace '{id.Name}' as a type.", id);
                }
                else if (CurrentScope.LookupValue(id.Name) is { } vs)
                {
                    Err("TS2749", $"'{id.Name}' refers to a value, but is being used as a type here. Did you mean 'typeof {id.Name}'?", r);
                }
                else
                {
                    Err("TS2304", $"Cannot find name '{id.Name}'.", id);
                }

                return Store.Error;
            }
        }
        else
        {
            var qn = (QualifiedName)r.Name;
            if (qn.Left is Identifier el && CurrentScope.LookupType(el.Name)?.Resolved().GetDeclaredType() is { Kind: TypeKind.Enum } en
                && en.Types.FirstOrDefault(m => m.Name == qn.Right.Name) is { } member)
            {
                return member;
            }

            sym = ResolveQualifiedTypeSym(qn);
            if (sym is null)
            {
                return Store.Error;
            }
        }

        return ReferenceTo(sym, r);
    }

    private TypeSymbol ReferenceTo(Sym sym, TypeReferenceType r)
    {
        var target = sym.Resolved();
        if (target.Alias is { } alias)
        {
            return InstantiateAlias(alias, r);
        }

        var declType = target.GetDeclaredType();
        if (declType is null)
        {
            return Store.Error;
        }

        if (target.Kind == SymKind.TypeParameter)
        {
            if (r.TypeArguments.Count > 0)
            {
                Err("TS2315", $"Type '{r.NameText}' is not generic.", r);
            }

            return declType;
        }

        var tps = declType.TypeParameters;
        if (tps.Count == 0)
        {
            if (r.TypeArguments.Count > 0)
            {
                Err("TS2315", $"Type '{r.NameText}' is not generic.", r);
            }

            return declType;
        }

        var args = Deferred(() => ResolveTypeArguments(tps, r.TypeArguments, r.NameText, r));
        return Store.Reference(declType, args);
    }

    /// <summary><c>import("m").A.B&lt;T&gt;</c> and <c>typeof import("m").a.b</c>: names looked up among what the module exports.</summary>
    private TypeSymbol ResolveImportType(ImportType it)
    {
        if (Session.LoadFrom(Path, it.Argument) is not { } module)
        {
            Err("TS2307", $"Cannot find module '{it.Argument}' or its corresponding type declarations.", it);
            return Store.Error;
        }

        if (module.IsUntyped)
        {
            return Store.Any;
        }

        string[] parts = it.Qualifier switch
        {
            Identifier one => [one.Name],
            QualifiedName more => more.FullName.Split('.'),
            _ => [],
        };
        if (parts.Length == 0 && it.IsTypeOf)
        {
            return ModuleNamespaceType(module);
        }

        // without a name it is what `export =` gives
        var sym = module.ResolveExport(parts.Length == 0 ? "export=" : parts[0]);
        for (int i = 1; sym is not null && i < parts.Length; i++)
        {
            var left = sym.Resolved();
            if (it.IsTypeOf && left.HasValueFacet)
            {
                return PropertyPath(left.GetValueType() ?? Store.Error, parts, i, it);
            }

            if (i == parts.Length - 1 && left.HasType && left.GetDeclaredType() is { Kind: TypeKind.Enum } en
                && en.Types.FirstOrDefault(m => m.Name == parts[i]) is { } member)
            {
                return member;
            }

            sym = left.Namespace is { } space
                ? space.Exports.GetValueOrDefault(parts[i])
                : left.NamespaceModule?.Invoke()?.ResolveExport(parts[i]);
        }

        if (sym is null)
        {
            if (parts.Length == 0)
            {
                Err("TS1340", $"Module '{it.Argument}' does not refer to a type, but is used as a type here. Did you mean 'typeof import('{it.Argument}')'?", it);
            }
            else
            {
                Err("TS2694", $"Namespace '\"{it.Argument}\"' has no exported member '{string.Join('.', parts)}'.", it);
            }

            return Store.Error;
        }

        var found = sym.Resolved();
        if (it.IsTypeOf ? !found.HasValueFacet : found.Alias is null && (!found.HasType || found.GetDeclaredType() is null))
        {
            Err("TS2694", $"Namespace '\"{it.Argument}\"' has no exported member '{string.Join('.', parts)}'.", it);
            return Store.Error;
        }

        if (it.IsTypeOf)
        {
            return found.GetValueType() ?? Store.Error;
        }

        var name = new Identifier { Name = parts.Length == 0 ? found.Name : parts[^1], Span = it.Span };
        return ReferenceTo(found, new TypeReferenceType { Name = name, TypeArguments = it.TypeArguments, Span = it.Span });
    }

    private Sym? ResolveQualifiedTypeSym(QualifiedName qn)
    {
        DeepSource.Check();
        Sym? left;
        if (qn.Left is Identifier li)
        {
            left = CurrentScope.LookupAny(li.Name);
            if (left is null)
            {
                Err("TS2503", $"Cannot find namespace '{li.Name}'.", li);
                return null;
            }
        }
        else
        {
            left = ResolveQualifiedTypeSym((QualifiedName)qn.Left);
            if (left is null)
            {
                return null;
            }
        }

        if (left.Resolved().Namespace is { } space)
        {
            if (space.Exports.TryGetValue(qn.Right.Name, out var member))
            {
                return member;
            }

            Err("TS2694", $"Namespace '{left.Name}' has no exported member '{qn.Right.Name}'.", qn.Right);
            return null;
        }

        var module = left.Resolved().NamespaceModule?.Invoke();
        if (module is null)
        {
            Err("TS2503", $"Cannot find namespace '{(qn.Left is Identifier i2 ? i2.Name : ((QualifiedName)qn.Left).FullName)}'.", qn.Left);
            return null;
        }

        var exp = module.ResolveExport(qn.Right.Name);
        if (exp is null)
        {
            Err("TS2694", $"Namespace '{left.Name}' has no exported member '{qn.Right.Name}'.", qn.Right);
        }

        return exp;
    }

    private List<TypeSymbol> ResolveTypeArguments(IReadOnlyList<TypeSymbol> tps, IReadOnlyList<TypeNode> argNodes, string name, Node at)
    {
        int required = tps.Count(tp => tp.Default is null);
        if (argNodes.Count < required || argNodes.Count > tps.Count)
        {
            Err("TS2314", required == tps.Count
                ? $"Generic type '{name}' requires {tps.Count} type argument(s)."
                : $"Generic type '{name}' requires between {required} and {tps.Count} type arguments.", at);
        }

        var args = new List<TypeSymbol>();
        var mapper = TypeMapper.Empty;
        for (int i = 0; i < tps.Count; i++)
        {
            TypeSymbol a;
            if (i < argNodes.Count)
            {
                a = ResolveType(argNodes[i]);
                if (tps[i].Constraint is { } c && !a.IsError)
                {
                    var given = a;
                    // the parameter itself included: `N<T extends N<T>>` asks whether the argument is an N of itself
                    var before = new TypeMapper(tps.Take(i + 1).ToList(), [.. args, a]);
                    var node = argNodes[i];
                    if (Store.Substitute(c, new TypeMapper(tps.Take(i).ToList(), args.ToList())).IsGeneric)
                    {
                        // a constraint that names its parameter leads back to declarations that may be half read here, the
                        // argument among them (`class V implements Cmp<V>`): it is asked when the file has been checked
                        _selfChecks.Add(() => CheckConstraint(given, c, before, node, namesItself: true));
                    }
                    else if (_heritageChecks is { } later)
                    {
                        later.Add(() => CheckConstraint(given, c, before, node));
                    }
                    else
                    {
                        CheckConstraint(given, c, before, node);
                    }
                }
            }
            else if (tps[i].Default is { } d)
            {
                a = Store.Substitute(d, new TypeMapper(tps.Take(i).ToList(), args.ToList()));
            }
            else
            {
                a = Store.Error;
            }

            args.Add(a);
        }

        _ = mapper;
        return args;
    }

    private void CheckConstraint(TypeSymbol argument, TypeSymbol constraint, TypeMapper before, TypeNode at, bool namesItself = false)
    {
        var cons = Store.Substitute(constraint, before);
        if (!cons.IsGeneric && !argument.IsGeneric && !Store.IsAssignable(argument, cons))
        {
            Err("TS2344", $"Type '{argument}' does not satisfy the constraint '{cons}'.", at);
        }
        else if (namesItself && !cons.IsGeneric && !argument.IsGeneric && SharesNoProperty(argument, cons))
        {
            Err("TS2559", $"Type '{argument}' has no properties in common with type '{cons}'.", at);
        }
    }

    // TypeScript's rule for a type whose properties are all optional: what has properties, and none of those, is not one
    private bool SharesNoProperty(TypeSymbol argument, TypeSymbol weak)
    {
        if (weak.Kind is not (TypeKind.Interface or TypeKind.Class or TypeKind.Object)
            || weak.Members.Count == 0 || weak.Members.Values.Any(m => !m.IsOptional)
            || weak.CallSignatures.Count > 0 || weak.ConstructSignatures.Count > 0 || weak.StringIndex is not null || weak.NumberIndex is not null
            // the global `Object` says nothing about what its values have
            || ReferenceEquals(argument, Store.GlobalType("Object")))
        {
            return false;
        }

        bool hasProperties = argument.Kind is TypeKind.String or TypeKind.Number or TypeKind.BigInt or TypeKind.Symbol
            or TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigIntLiteral
            || (argument.Kind is TypeKind.Interface or TypeKind.Class or TypeKind.Object && argument.Members.Count > 0);
        return hasProperties && weak.Members.Keys.All(name => Store.FindProperty(argument, name) is null);
    }

    // set while an interface reads what it extends: what its arguments satisfy is asked once it has its members, so that
    // nothing takes a list of them gathered too early (`interface E extends N<E>`)
    private List<Action>? _heritageChecks;

    private readonly List<Action> _selfChecks = [];

    private void RunSelfChecks()
    {
        // one may lead to more
        for (int i = 0; i < _selfChecks.Count; i++)
        {
            DeepSource.Check();
            _selfChecks[i]();
        }

        _selfChecks.Clear();
    }

    // `T extends T`, two that extend each other, or `T extends L<T>['a']` where `a` is a `T`, which reads as `T`
    private void CheckCircularConstraints(List<TypeSymbol> tps, IReadOnlyList<TypeParameter> nodes)
    {
        for (int i = 0; i < tps.Count; i++)
        {
            var c = tps[i].Constraint;
            for (int step = 0; step < tps.Count && c is { Kind: TypeKind.TypeParameter } && tps.Contains(c); step++)
            {
                if (c == tps[i])
                {
                    Err("TS2313", $"Type parameter '{tps[i].Name}' has a circular constraint.", nodes[i].Constraint!);
                    tps[i].Constraint = null;
                    break;
                }

                c = c.Constraint;
            }
        }
    }

    // ---------- aliases ----------

    private TypeSymbol AliasDeclaredType(AliasInfo alias)
    {
        // an alias used without arguments
        var body = AliasBody(alias);
        return body;
    }

    private static IReadOnlyList<TypeSymbol> AliasTypeParams(AliasInfo alias)
    {
        EnsureAlias(alias);
        return alias.TypeParameters!;
    }

    private static void EnsureAlias(AliasInfo alias)
    {
        if (alias.TypeParameters is not null)
        {
            return;
        }

        // a default or constraint that needs the parameters it is part of would ask for them again, for ever
        if (alias.Declaring)
        {
            throw new TypeLimitException("TS2589", $"Type instantiation of '{alias.Name}' is excessively deep and possibly infinite.")
            {
                DeclaredIn = alias.Owner,
                DeclaredAt = alias.Node.Name.Span,
            };
        }

        var scope = new Scope(alias.Scope);
        var ctx = alias.Owner._ctx with { Scope = scope };
        alias.Declaring = true;
        bool declared = false;
        try
        {
            alias.Owner.Run(ctx, () =>
            {
                // as for a class or interface, the constraints may name the alias itself
                alias.Owner.DeclareTypeParams(alias.Node.TypeParameters, scope, listed =>
                {
                    alias.TypeParameters = listed;
                    alias.AliasScope = scope;
                });
                declared = true;
                return 0;
            });
        }
        finally
        {
            alias.Declaring = false;
            if (!declared)
            {
                alias.TypeParameters = null;
            }
        }
    }

    private TypeSymbol AliasBody(AliasInfo alias)
    {
        EnsureAlias(alias);
        if (alias.Body is not null)
        {
            return alias.Body;
        }

        using var hold = alias.Owner.IsShared ? CheckCancellation.HoldShared() : default(CheckCancellation.HoldScope?);

        if (alias.Resolving)
        {
            // a self-reference inside a deferring position is a recursive type (tsc accepts it); anywhere else it is a real cycle
            if (Session.DeferDepth > alias.DeferAtStart && (alias.TypeParameters?.Count ?? 0) == 0 && !alias.IsIntrinsic)
            {
                alias.Placeholder ??= Store.NewPlaceholder(alias.Name);
                return alias.Placeholder;
            }

            alias.Owner.Err("TS2456", $"Type alias '{alias.Name}' circularly references itself.", alias.Node.Name.Span);
            return Store.Error;
        }

        // an alias resolved inside this one may hold this one's stand-in: if this one fails, those are resolved again
        var completed = Store.CompletedAliases;
        int mark = completed.Count;
        Store.AliasBodyNesting++;
        bool done = false;
        try
        {
            var result = ResolveAliasBody(alias);
            completed.Add(alias);
            done = true;
            return result;
        }
        finally
        {
            if (!done)
            {
                for (int i = completed.Count - 1; i >= mark; i--)
                {
                    completed[i].Body = null;
                    completed[i].Placeholder = null;
                }

                completed.RemoveRange(mark, completed.Count - mark);
            }

            if (--Store.AliasBodyNesting == 0)
            {
                completed.Clear();
            }
        }
    }

    private TypeSymbol ResolveAliasBody(AliasInfo alias)
    {
        alias.Resolving = true;
        alias.DeferAtStart = Session.DeferDepth;
        bool resolved = false;
        try
        {
            var ctx = alias.Owner._ctx with { Scope = alias.AliasScope! };
            alias.Body = alias.Owner.Run(ctx, () =>
            {
                if (alias.Node.Type is KeywordType { Keyword: "intrinsic" })
                {
                    alias.IsIntrinsic = true;
                    return Store.Error;
                }

                var t = alias.Owner.ResolveType(alias.Node.Type);
                return t;
            });
            resolved = true;
        }
        finally
        {
            // not a catch that throws again, here or below: see DeepSource
            alias.Resolving = false;
            if (!resolved)
            {
                alias.Placeholder = null;
                alias.Pending.Clear();
            }
        }

        bool finished = false;
        try
        {
            FinishAlias(alias);
            finished = true;
        }
        finally
        {
            if (!finished)
            {
                alias.Body = null;
                alias.Placeholder = null;
                alias.Pending.Clear();
            }
        }

        return alias.Body!;
    }

    private void FinishAlias(AliasInfo alias)
    {
        if (alias.TypeParameters!.Count > 0 && !alias.Recursive && MentionsItself(alias))
        {
            // members of an object-literal body resolve later than the body, so the self-reference is met after the alias is complete: decide up front
            alias.Recursive = true;
        }

        if (alias.Pending.Count > 0)
        {
            // the body mentions the generic alias inside itself: each such reference becomes the instantiation of the finished body with its arguments
            var mapperTps = alias.TypeParameters!;
            alias.Recursive = true;
            foreach (var (pending, pargs) in alias.Pending)
            {
                // a generic conditional or mapped type stays as written: unfolding it now would not end
                bool asIs = pargs.Zip(mapperTps).All(p => ReferenceEquals(p.First, p.Second)) || (alias.Body!.Kind is TypeKind.Conditional or TypeKind.Mapped && pargs.Any(a => a.IsGeneric));
                var filled = asIs ? alias.Body! : Store.Substitute(alias.Body!, new TypeMapper(mapperTps, pargs));
                if (!pending.BecomeCopyOf(filled))
                {
                    Err("TS2456", $"Type alias '{alias.Name}' circularly references itself.", alias.Node.Name.Span);
                }
            }

            alias.Pending.Clear();
        }

        if (alias.Placeholder is { } ph)
        {
            // the body mentions the alias inside itself: from now on the alias IS the placeholder, which stands for the body and prints by name
            if (ReferenceEquals(alias.Body, ph))
            {
                Err("TS2456", $"Type alias '{alias.Name}' circularly references itself.", alias.Node.Name.Span);
                alias.Body = Store.Error;
            }
            else
            {
                if (ph.BecomeCopyOf(alias.Body!))
                {
                    ph.DisplayName = alias.Name;
                    alias.Body = ph;
                }
                else
                {
                    Err("TS2456", $"Type alias '{alias.Name}' circularly references itself.", alias.Node.Name.Span);
                    alias.Body = Store.Error;
                }
            }
        }
    }

    private TypeSymbol InstantiateAlias(AliasInfo alias, TypeReferenceType r)
    {
        var tps = AliasTypeParams(alias);
        if (tps.Count == 0)
        {
            if (r.TypeArguments.Count > 0)
            {
                Err("TS2315", $"Type '{alias.Name}' is not generic.", r);
            }

            return AliasBody(alias);
        }

        var args = ResolveTypeArguments(tps, r.TypeArguments, alias.Name, r);
        return alias.Owner.InstantiateAliasWith(alias, args);
    }

    /// <summary>Whether the alias's own text applies the alias by name (`Tree&lt;T&gt;` inside `type Tree&lt;T&gt; = ...`). Conservative: a false positive only names the instances.</summary>
    private static bool MentionsItself(AliasInfo alias)
    {
        var text = alias.Owner.File.File.Slice(alias.Node.Type.Span);
        return System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![\w$.])" + System.Text.RegularExpressions.Regex.Escape(alias.Name) + @"\s*<");
    }

    private const int InstanceNameLimit = 500;

    // an argument that is itself an instance puts its whole name in this one, so names must be cut or they double at every level
    private static string InstanceName(AliasInfo alias, IReadOnlyList<TypeSymbol> args)
    {
        var name = new System.Text.StringBuilder(alias.Name).Append('<');
        for (int i = 0; i < args.Count && name.Length <= InstanceNameLimit; i++)
        {
            name.Append(i > 0 ? ", " : "").Append(TypePrinter.Beginning(args[i], InstanceNameLimit));
        }

        if (name.Length <= InstanceNameLimit)
        {
            return name.Append('>').ToString();
        }

        name.Length = InstanceNameLimit - (char.IsHighSurrogate(name[InstanceNameLimit - 1]) ? 1 : 0);
        return name.Append("...>").ToString();
    }

    private TypeSymbol NewAliasInstance(AliasInfo alias, IReadOnlyList<TypeSymbol> args)
    {
        Store.CountAliasInstance();
        var ph = Store.NewPlaceholder(InstanceName(alias, args));
        ph.AliasArgs = args;
        ph.IsGeneric = args.Any(a => a.IsGeneric);
        ph.AliasInstantiate = a => alias.Owner.InstantiateAliasWith(alias, a);
        return ph;
    }

    private const int AliasNestingLimit = 250;

    internal TypeSymbol InstantiateAliasWith(AliasInfo alias, IReadOnlyList<TypeSymbol> args)
    {
        DeepSource.Check();
        using var hold = IsShared ? CheckCancellation.HoldShared() : default(CheckCancellation.HoldScope?);
        // aliases that lead to each other are not seen as recursive by any one of them: their nesting is bounded here
        Store.CountInstantiation(Store.InstanceNesting >= AliasNestingLimit);
        var added = Store.AddedInstances;
        int mark = added.Count;
        Store.InstanceNesting++;
        bool made = false, limited = false;
        bool Limit() => limited = Store.LimitHit = true;
        try
        {
            var instance = InstantiateAliasCore(alias, args);
            made = true;
            return instance;
        }
        catch (TypeLimitException) when (!Limit())
        {
            throw; // unreachable: the filter only notes that a limit passed through
        }
        finally
        {
            // an instance left half made, and whatever was made meanwhile that may point at it, is made again. After a limit they
            // stay until the next check, so that this one says it once
            if (!made && !limited)
            {
                for (int i = added.Count - 1; i >= mark; i--)
                {
                    added[i].Cache.Remove(added[i].Key);
                }

                added.RemoveRange(mark, added.Count - mark);
            }

            Store.InstanceNesting--;
        }
    }

    private TypeSymbol InstantiateAliasCore(AliasInfo alias, IReadOnlyList<TypeSymbol> args)
    {
        if (alias.Resolving && Session.DeferDepth > alias.DeferAtStart && !alias.IsIntrinsic)
        {
            // `Tree<T>` inside Tree's own body, in a deferring position: a stand-in that is filled when the body is done
            string pkey = string.Join(",", args.Select(a => a.Id));
            if (!alias.Cache.TryGetValue(pkey, out var existing))
            {
                existing = NewAliasInstance(alias, args);
                alias.Cache.Set(pkey, args, existing);
                Store.AddedInstances.Add((alias.Cache, pkey));
                alias.Pending.Add((existing, args));
            }

            return existing;
        }

        var body = AliasBody(alias);
        if (alias.IsIntrinsic)
        {
            return Store.Intrinsic(alias.Name, args[0], args.Count > 1 ? args[1] : null);
        }

        string key = string.Join(",", args.Select(a => a.Id));
        if (alias.Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (alias.Recursive)
        {
            // register before substituting: the body names the alias again, and that reference must find this instance
            if (Session.InstantiationDepth >= 100)
            {
                // give up on the whole expansion: returning an error type here would let every other branch run to the same depth,
                // and there are exponentially many of them
                throw new TypeLimitException("TS2589", $"Type instantiation of '{alias.Name}' is excessively deep and possibly infinite.")
                {
                    DeclaredIn = this,
                    DeclaredAt = alias.Node.Name.Span,
                };
            }

            var inst = NewAliasInstance(alias, args);
            alias.Cache.Set(key, args, inst);
            Store.AddedInstances.Add((alias.Cache, key));
            Session.InstantiationDepth++;
            bool limited = false;
            bool Limit() => limited = true;
            try
            {
                var filled = Store.Substitute(body, new TypeMapper(alias.TypeParameters!, args));
                if (ReferenceEquals(filled, inst))
                {
                    Err("TS2456", $"Type alias '{alias.Name}' circularly references itself.", alias.Node.Name.Span);
                    return Store.Error;
                }

                if (!inst.BecomeCopyOf(filled))
                {
                    // unfolding it asked for itself again, as a member of what it unfolds to: there is no end to that
                    throw new TypeLimitException("TS2589", $"Type instantiation of '{alias.Name}' is excessively deep and possibly infinite.")
                    {
                        DeclaredIn = this,
                        DeclaredAt = alias.Node.Name.Span,
                    };
                }

                if (filled.Kind is not (TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Union or TypeKind.Intersection or TypeKind.Tuple or TypeKind.Conditional or TypeKind.Mapped))
                {
                    // a recursion that ends in a plain type is that type, not a copy of it
                    alias.Cache.Set(key, args, filled);
                    Store.AddedInstances.Add((alias.Cache, key));
                    return filled;
                }
            }
            catch (TypeLimitException) when (!Limit())
            {
                throw; // unreachable: the filter only notes that a limit passed through
            }
            finally
            {
                // an instance left half built must not be found again, least of all by a later cell, which would then accept the type
                // without a word; whoever already holds it gets an error type, which nothing else complains about
                if (limited)
                {
                    alias.Cache.Remove(key);
                    inst.BecomeCopyOf(Store.Error);
                }

                Session.InstantiationDepth--;
            }

            return inst;
        }

        var t = Store.Substitute(body, new TypeMapper(alias.TypeParameters!, args));
        alias.Cache.Set(key, args, t);
        Store.AddedInstances.Add((alias.Cache, key));
        return t;
    }

    // ---------- type parameters ----------

    internal IReadOnlyList<TypeSymbol> DeclareTypeParams(IReadOnlyList<TypeParameter> nodes, Scope scope, Action<IReadOnlyList<TypeSymbol>>? listed = null)
    {
        var list = new List<TypeSymbol>();
        foreach (var n in nodes)
        {
            var tp = Store.NewTypeParameter(n.Name.Name);
            tp.Span = n.Span;
            tp.IsConstParameter = n.IsConst;
            list.Add(tp);
            var sym = new Sym(n.Name.Name, SymKind.TypeParameter, this) { HasType = true, Decl = n, Span = n.Name.Span };
            sym.SetDeclaredType(tp);
            scope.Symbols[n.Name.Name] = sym;
        }

        scope.TypeParamsInScope = [.. scope.TypeParamsInScope, .. list];

        // a class or interface may be named in its own constraints (`N<T extends N<T> = any>`): it says how many parameters it
        // has before they are read, and reads the defaults first, which tell how many of them may be left out
        listed?.Invoke(list);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var tp = list[i];
            var ctx = _ctx with { Scope = scope };
            Run(ctx, () =>
            {
                if (listed is not null && node.Default is not null)
                {
                    tp.Default = ResolveType(node.Default);
                }

                if (node.Constraint is not null)
                {
                    tp.Constraint = ResolveType(node.Constraint);
                }

                if (listed is null && node.Default is not null)
                {
                    tp.Default = ResolveType(node.Default);
                }

                return 0;
            });
        }

        CheckCircularConstraints(list, nodes);

        return list;
    }

    // ---------- function types and type literals ----------

    private TypeSymbol ResolveFunctionType(FunctionType f)
    {
        var scope = NewScope();
        return InScope(scope, () =>
        {
            var tps = DeclareTypeParams(f.TypeParameters, scope);
            var sig = new SignatureSymbol { TypeParameters = tps, Span = f.Span };
            sig.Parameters = BuildParameterSymbols(f.Parameters, sig, null);
            ApplyReturn(sig, f.ReturnType, f.Parameters);
            var fn = Store.FunctionOf(sig, scope.TypeParamsInScope);
            if (f.IsConstructor)
            {
                return Store.NewObject([], [], [sig], null, null, scope.TypeParamsInScope);
            }

            return fn;
        });
    }

    /// <summary>Sets the signature's return type (and predicate) from an annotation node.</summary>
    private void ApplyReturn(SignatureSymbol sig, TypeNode? ret, IReadOnlyList<Parameter> ps)
    {
        if (ret is TypePredicate pr)
        {
            int idx = pr.ParameterName.Name == "this" ? -1 : ps.ToList().FindIndex(p => p.Name is Identifier pi && pi.Name == pr.ParameterName.Name);
            if (idx < -1 || (idx == -1 && pr.ParameterName.Name != "this"))
            {
                Err("TS1225", $"Cannot find parameter '{pr.ParameterName.Name}'.", pr.ParameterName);
                sig.ReturnType = Store.Boolean;
                return;
            }

            // `this` parameters are not counted in Parameters; adjust the index for them
            if (idx >= 0)
            {
                int thisCount = ps.Take(idx).Count(p => p.Name is Identifier { Name: "this" });
                idx -= thisCount;
            }

            sig.Predicate = new TypePredicateInfo { ParameterIndex = idx, IsAsserts = pr.IsAsserts, Type = pr.Type is null ? null : ResolveType(pr.Type) };
            sig.ReturnType = pr.IsAsserts ? Store.Void : Store.Boolean;
            return;
        }

        sig.ReturnType = ret is null ? Store.Any : ResolveType(ret);
    }

    /// <summary>Creates parameter symbols from nodes. Contextual types fill in unannotated parameters.</summary>
    private List<ParameterSymbol> BuildParameterSymbols(IReadOnlyList<Parameter> nodes, SignatureSymbol sig, SignatureSymbol? contextual)
    {
        var list = new List<ParameterSymbol>();
        int ci = 0;
        foreach (var p in nodes)
        {
            if (p.Name is Identifier { Name: "this" })
            {
                sig.ThisType = p.Type is null ? null : ResolveType(p.Type);
                continue;
            }

            string name = p.Name is Identifier id ? id.Name : "arg" + list.Count;
            TypeSymbol type;
            if (p.Type is not null)
            {
                type = ResolveType(p.Type);
            }
            else if (contextual is not null && Store.ParamTypeAtForContext(contextual, ci, p.IsRest) is { } ct)
            {
                type = ct;
            }
            else if (p.Initializer is not null)
            {
                type = Store.Widen(CheckExpr(p.Initializer, null));
            }
            else if (p.Name is not Identifier)
            {
                // the elements of a pattern are what lack a type; an empty pattern has none
                foreach (var element in NamesWithoutDefault(p.Name))
                {
                    Err("TS7031", $"Binding element '{element.Name}' implicitly has an 'any' type.", element.Span);
                }

                type = Store.Error;
            }
            else
            {
                Err("TS7006", $"Parameter '{name}' implicitly has an 'any' type.", p.Name.Span);
                type = Store.Error;
            }

            // `...args: infer A` stands for whatever the parameters are
            if (p.IsRest && p.Type is not InferType && !TypeStore.IsRestType(type))
            {
                Err("TS2370", "A rest parameter must be of an array type.", p);
            }

            bool optional = p.IsOptional || p.Initializer is not null || (p.Type is null && contextual is not null && ci < contextual.Parameters.Count && contextual.Parameters[ci].IsOptional && false);
            list.Add(new ParameterSymbol(name, type, optional, p.IsRest, p.JsDoc?.Summary));
            ci++;
        }

        return list;
    }

    /// <summary>The names in a pattern that nothing gives a type: those without a default, outside a pattern that collects a rest.</summary>
    private static IEnumerable<Identifier> NamesWithoutDefault(Expression pattern)
    {
        DeepSource.Check();
        var elements = pattern switch
        {
            ObjectBindingPattern o => o.Elements,
            ArrayBindingPattern a when !a.Elements.Any(e => e?.IsRest == true) => a.Elements.OfType<BindingElement>(),
            _ => [],
        };
        foreach (var element in elements)
        {
            if (element.Initializer is not null)
            {
                continue;
            }

            if (element.Name is Identifier id)
            {
                yield return id;
            }

            foreach (var nested in NamesWithoutDefault(element.Name))
            {
                yield return nested;
            }
        }
    }

    private TypeSymbol ResolveTypeLiteral(IReadOnlyList<MemberNode> members, Node at)
    {
        var scope = NewScope();
        var ctx = _ctx with { Scope = scope };
        var outer = scope.TypeParamsInScope;
        var ml = new List<MemberSymbol>();
        var calls = new List<SignatureSymbol>();
        var ctors = new List<SignatureSymbol>();
        IndexInfo? si = null, ni = null;
        var seenMethods = new Dictionary<string, List<MethodSignature>>();
        foreach (var m in members)
        {
            switch (m)
            {
                case PropertySignature ps:
                    {
                        string? name = PropertyKeyName(ps.Name);
                        if (name is null)
                        {
                            Unsupported("Computed property name in a type", ps);
                            continue;
                        }

                        var node = ps;
                        var member = new MemberSymbol(Session.Universe, name, () => Run(ctx, () => node.Type is null ? Store.Error : ResolveType(node.Type)))
                        {
                            IsOptional = ps.IsOptional, IsReadonly = ps.IsReadonly, Kind = MemberKind.Property, Doc = MemberDoc(ps.JsDoc, ps.Decorators), Span = ps.Span, Declaration = ps,
                            OnCircular = () => CircularAnnotation(name, node.Span),
                        };
                        ml.RemoveAll(x => x.Name == name);
                        ml.Add(member);
                        break;
                    }

                case MethodSignature ms:
                    {
                        string? name = PropertyKeyName(ms.Name);
                        if (name is null)
                        {
                            Unsupported("Computed method name in a type", ms);
                            continue;
                        }

                        if (!seenMethods.TryGetValue(name, out var group))
                        {
                            seenMethods[name] = group = [];
                        }

                        group.Add(ms);
                        break;
                    }

                case CallSignature cs:
                    {
                        var node = cs;
                        var sig = Run(ctx, () => BuildSigFromNodes(node.TypeParameters, node.Parameters, node.ReturnType, node, false, MemberDoc(node.JsDoc, node.Decorators), isMethod: false).Sig);
                        (cs.IsConstruct ? ctors : calls).Add(sig);
                        break;
                    }

                case IndexSignature isg:
                    {
                        var keyT = Run(ctx, () => isg.Parameters[0].Type is null ? Store.String : ResolveType(isg.Parameters[0].Type!));
                        var valT = Run(ctx, () => isg.Type is null ? Store.Error : ResolveType(isg.Type));
                        if (keyT.Kind == TypeKind.Number)
                        {
                            ni = new IndexInfo(keyT, valT, isg.IsReadonly);
                        }
                        else
                        {
                            si = new IndexInfo(keyT, valT, isg.IsReadonly);
                        }

                        break;
                    }
            }
        }

        foreach (var (name, group) in seenMethods)
        {
            var g = group;
            var first = g[0];
            var kind = first.Kind;
            var member = new MemberSymbol(Session.Universe, name, () => Run(ctx, () =>
            {
                var sigs = g.Select(x => BuildSigFromNodes(x.TypeParameters, x.Parameters, x.ReturnType, x, false, MemberDoc(x.JsDoc, x.Decorators), isMethod: true).Sig).ToList();
                return Store.NewObject([], sigs, [], null, null, scope.TypeParamsInScope);
            }))
            {
                IsOptional = first.IsOptional,
                Kind = kind == MethodKind.Method ? MemberKind.Method : MemberKind.Accessor,
                Doc = MemberDoc(first.JsDoc, first.Decorators),
                Span = first.Span,
                Declaration = first,
                OnCircular = () => CircularAnnotation(name, first.Span),
            };
            if (kind != MethodKind.Method)
            {
                // `get x(): T` / `set x(v: T)` in an interface: a property
                var gm = g.FirstOrDefault(x => x.Kind == MethodKind.Get);
                var sm = g.FirstOrDefault(x => x.Kind == MethodKind.Set);
                member = new MemberSymbol(Session.Universe, name, () => Run(ctx, () =>
                    gm?.ReturnType is { } rt ? ResolveType(rt) : ((sm?.Parameters is [var head, ..] ? head.Type : null) is { } pt ? ResolveType(pt) : Store.Error)))
                {
                    Kind = MemberKind.Property, IsReadonly = sm is null, IsOptional = first.IsOptional, Doc = MemberDoc(first.JsDoc, first.Decorators), Span = first.Span, Declaration = first,
                    OnCircular = () => CircularAnnotation(name, first.Span),
                };
            }

            ml.RemoveAll(x => x.Name == name);
            ml.Add(member);
        }

        _ = at;
        return Store.NewObject(ml, calls, ctors, si, ni, outer);
    }

    private TypeSymbol CircularAnnotation(string name, SourceSpan span)
    {
        Err("TS2502", $"'{name}' is referenced directly or indirectly in its own type annotation.", span);
        return Store.Error;
    }

    private TypeSymbol ResolveMapped(MappedType m)
    {
        var scope = NewScope();
        return InScope(scope, () =>
        {
            // `[K in keyof X]` keeps X, so modifiers, arrays and tuples carry over even when X is already known
            TypeSymbol? keyed = m.Parameter.Constraint is TypeOperator { Operator: "keyof" } op ? ResolveType(op.Type) : null;
            var constraint = keyed is not null ? Store.KeyOf(keyed) : ResolveType(m.Parameter.Constraint!);
            var tp = Store.NewTypeParameter(m.Parameter.Name.Name);
            tp.Constraint = constraint;
            var sym = new Sym(tp.Name!, SymKind.TypeParameter, this) { HasType = true };
            sym.SetDeclaredType(tp);
            scope.Symbols[tp.Name!] = sym;
            scope.TypeParamsInScope = [.. scope.TypeParamsInScope, tp];
            var template = m.Type is null ? Store.Any : Deferred(() => ResolveType(m.Type));
            TypeSymbol? source = keyed;
            if (source is null && constraint.Kind == TypeKind.KeyOf)
            {
                source = constraint.Operand;
            }
            else if (source is null && constraint.Kind == TypeKind.TypeParameter && constraint.Constraint is { Kind: TypeKind.KeyOf } kc)
            {
                source = kc.Operand;
            }

            var nameType = m.NameType is null ? null : ResolveType(m.NameType);

            var info = new MappedInfo
            {
                Parameter = tp,
                Constraint = constraint,
                Template = template,
                NameType = nameType,
                ReadonlyModifier = m.ReadonlyModifier,
                OptionalModifier = m.OptionalModifier,
                Source = source,
            };
            return Store.MappedType(info, scope.TypeParamsInScope.Where(x => !ReferenceEquals(x, tp)).ToList());
        });
    }
}
